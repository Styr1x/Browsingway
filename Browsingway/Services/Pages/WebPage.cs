using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using TerraFX.Interop.Windows;
using Cursor = Browsingway.Common.Ipc.Cursor;

namespace Browsingway.Services.Pages;

/// <summary>
/// Result of <see cref="WebPage.Draw"/>.
/// </summary>
internal readonly record struct PageDrawResult(bool IsDrawn, bool IsHovered, bool HasFocus);

/// <summary>
/// A page that belongs to another plugin. It has no window: it is either drawn into the current ImGui window, or used as a texture.
/// </summary>
internal sealed class WebPage
{
	/// <summary>A page that is not used for this long doesn't get painted anymore.</summary>
	private static readonly TimeSpan UnusedAfter = TimeSpan.FromSeconds(0.5);

	/// <summary>Others may still use a texture they got in the same frame.</summary>
	private const int FramesUntilTextureDisposal = 3;

	private readonly ServiceContainer _services;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly Action _requestSync;
	private readonly PageInput _input;
	private readonly Queue<(int Frame, ImGuiSharedTexture Texture)> _oldTextures = [];

	private ImGuiSharedTexture? _texture;
	private Cursor _cursor = Cursor.Default;
	private long? _lastUse;
	private int? _contentSentTo; // number of the renderer that has the current content

	public WebPage(ServiceContainer services, RenderProcessManager renderProcessManager, string owner, WebPageOptions options, Action requestSync)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_requestSync = requestSync;
		_input = new PageInput(services, renderProcessManager);
		Owner = owner;
		Options = options;
	}

	public Guid Id { get; } = Guid.NewGuid();

	/// <summary>Internal name of the plugin.</summary>
	public string Owner { get; }

	public WebPageOptions Options { get; private set; }

	/// <summary>
	/// Something happened, raised on the framework thread. The data is described in IPC_API.md.
	/// </summary>
	public event Action<JsonObject>? EventRaised;

	private bool IsPaused => Options.Paused || _lastUse == null || Stopwatch.GetElapsedTime(_lastUse.Value) > UnusedAfter;
	private bool _wasPaused = true;

	#region Changes

	public void Update(WebPageOptions options)
	{
		if (options == Options)
		{
			return;
		}

		bool hasNewContent = options.Html != Options.Html || options.Folder != Options.Folder;
		Options = options;
		if (hasNewContent)
		{
			_contentSentTo = null;
		}

		_requestSync();
	}

	public void ExecuteJs(string js) => Send(_renderProcessManager.Rpc?.ExecuteJs(Id, js));

	public void Reload(bool ignoreCache) => Send(_renderProcessManager.Rpc?.Reload(Id, ignoreCache));

	public void GoBack() => Send(_renderProcessManager.Rpc?.GoBack(Id));

	public void GoForward() => Send(_renderProcessManager.Rpc?.GoForward(Id));

	public void OpenDevTools() => Send(_renderProcessManager.Rpc?.Debug(Id));

	/// <summary>
	/// Sends a message to the page, it arrives there as "browsingway" event.
	/// </summary>
	public void PostMessage(JsonNode? message)
	{
		string json = message?.ToJsonString() ?? "null";
		ExecuteJs($"window.dispatchEvent(new CustomEvent('browsingway', {{ detail: {json} }}));");
	}

	#endregion

	#region Drawing

	/// <summary>
	/// Draws the page at the cursor of the current ImGui window.
	/// </summary>
	/// <param name="size">Size in pixels, the page is resized to it.</param>
	/// <param name="opacity">0 to 1.</param>
	/// <param name="hasInput">Whether mouse and keyboard are forwarded.</param>
	public PageDrawResult Draw(Vector2 size, float opacity, bool hasInput)
	{
		Update(Options with { Width = Math.Max((int)size.X, 1), Height = Math.Max((int)size.Y, 1) });
		MarkUsed();

		Vector2 position = ImGui.GetCursorScreenPos();
		bool isHovered = false;
		if (hasInput)
		{
			// A button: dragging inside of the page must not move the window
			ImGui.InvisibleButton($"##{Id}", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
			isHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
			if (isHovered)
			{
				// Scrolls the page instead of the window
				ImGuiP.SetItemUsingMouseWheel();
			}
		}
		else
		{
			ImGui.Dummy(size);
		}

		if (_texture != null)
		{
			// The texture has another size for a moment after resizing
			ImDrawListPtr drawList = ImGui.GetWindowDrawList();
			drawList.PushClipRect(position, position + size, true);
			drawList.AddImage(_texture.Id, position, position + _texture.Size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, opacity)));
			drawList.PopClipRect();
		}

		if (hasInput)
		{
			_input.HandleMouse(Id, ImGui.GetIO().MousePos - position, isHovered);
			if (_input.IsMouseInside)
			{
				ImGui.SetMouseCursor(BrowserInputHelper.DecodeCursor(_cursor));
			}
		}

		return new PageDrawResult(_texture != null, isHovered, hasInput && _input.HasFocus);
	}

	/// <summary>
	/// Gets the current picture, it is only valid for this frame.
	/// </summary>
	public ImGuiSharedTexture? GetTexture()
	{
		MarkUsed();
		return _texture;
	}

	private void MarkUsed()
	{
		_input.MarkDrawn();
		_lastUse = Stopwatch.GetTimestamp();
		if (_wasPaused && !IsPaused)
		{
			_requestSync();
		}
	}

	#endregion

	#region Input for pages that are used as a texture

	/// <param name="position">Position in pixels of the texture.</param>
	public void SendMouse(Vector2 position, MouseButton down = MouseButton.None, MouseButton up = MouseButton.None, MouseButton doubleClicked = MouseButton.None,
		Vector2 wheel = default, bool isLeaving = false)
	{
		Send(_renderProcessManager.Rpc?.MouseButton(new MouseButtonMessage
		{
			Guid = Id.ToByteArray(),
			X = position.X,
			Y = position.Y,
			Down = down,
			Up = up,
			Double = doubleClicked,
			WheelX = wheel.X,
			WheelY = wheel.Y,
			Leaving = isLeaving,
			Modifier = BrowserInputHelper.GetModifiers()
		}));
	}

	public void SetKeyboardFocus(bool hasFocus) => _input.KeepFocus = hasFocus;

	public void InsertText(string text) => Send(_renderProcessManager.Rpc?.InsertText(Id, text));

	public Interop.WndProcResult HandleWndProc(Interop.WindowsMessage msg, ulong wParam, long lParam) => _input.HandleWndProc(Id, msg, wParam, lParam);

	#endregion

	#region Renderer

	/// <summary>
	/// Gets the state for the renderer. Sends the content first if it is new, it has to be there when the page is created.
	/// </summary>
	/// <param name="renderer">Changes with every start of the renderer, a new one doesn't have the content yet.</param>
	public OverlayState GetState(int renderer)
	{
		if (_contentSentTo != renderer && (Options.Html != null || Options.Folder != null))
		{
			Send(_renderProcessManager.Rpc?.SetPageContent(Id, Options.Html, Options.Folder));
			_contentSentTo = renderer;
		}

		_wasPaused = IsPaused;
		return new OverlayState
		{
			Guid = Id.ToByteArray(),
			// Name of the storage. The dot avoids conflicts with overlays, they use their name.
			Id = $".plugin-{Owner}",
			Url = Options.Url ?? PageContent.Address,
			Width = Options.Width,
			Height = Options.Height,
			Framerate = Options.Framerate,
			Zoom = Options.Zoom,
			Muted = Options.Muted,
			CustomCss = Options.Css,
			CustomJs = Options.Js,
			Kind = PageKind.Plugin,
			Transparent = Options.Transparent,
			Paused = _wasPaused
		};
	}

	/// <summary>
	/// Has to be called in every frame.
	/// </summary>
	public void Tick()
	{
		if (IsPaused != _wasPaused)
		{
			_requestSync();
		}

		while (_oldTextures.TryPeek(out var old) && ImGui.GetFrameCount() - old.Frame > FramesUntilTextureDisposal)
		{
			_oldTextures.Dequeue().Texture.Dispose();
		}
	}

	public void SetTexture(HANDLE handle)
	{
		ImGuiSharedTexture texture;
		try
		{
			texture = new ImGuiSharedTexture(handle);
		}
		catch (Exception e)
		{
			// Keep using the old one, the page was probably resized again
			_services.PluginLog.Warning(e, "Failed to create texture for a page");
			return;
		}

		RetireTexture();
		_texture = texture;
	}

	public void SetCursor(Cursor cursor)
	{
		_cursor = cursor;
		RaiseEvent(new JsonObject { ["event"] = "cursor", ["cursor"] = GetCssName(cursor) });
	}

	public void RaiseEvent(JsonObject data) => EventRaised?.Invoke(data);

	/// <summary>
	/// The page is removed. Returns the textures, they have to be disposed later.
	/// </summary>
	public IEnumerable<(int Frame, ImGuiSharedTexture Texture)> Close()
	{
		_input.Release();
		_input.KeepFocus = false;
		RetireTexture();
		_texture = null;
		return _oldTextures;
	}

	private void RetireTexture()
	{
		if (_texture != null)
		{
			_oldTextures.Enqueue((ImGui.GetFrameCount(), _texture));
		}
	}

	private void Send(Task? task) => task.FireAndForget(_services.PluginLog);

	private static string GetCssName(Cursor cursor) => cursor switch
	{
		// A transparent part of the page
		Cursor.BrowsingwayNoCapture => "default",
		_ => JsonNamingPolicy.KebabCaseLower.ConvertName(cursor.ToString())
	};

	#endregion
}