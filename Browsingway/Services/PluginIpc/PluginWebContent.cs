using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cursor = Browsingway.Common.Ipc.Cursor;

namespace Browsingway.Services.PluginIpc;

/// <summary>
/// Result of <see cref="PluginWebContent.Draw"/>.
/// </summary>
internal readonly record struct WebContentDrawResult(bool IsDrawn, bool IsHovered, bool HasFocus);

/// <summary>
/// Web content that belongs to another plugin. It is either drawn into the current ImGui window, used as a texture, or shown in a window of ours.
/// </summary>
internal sealed class PluginWebContent
{
	/// <summary>It doesn't get painted anymore if it is not used for this long.</summary>
	private static readonly TimeSpan _unusedAfter = TimeSpan.FromSeconds(0.5);

	/// <summary>Maximum width and height in pixels.</summary>
	public const int MaxSize = 8192;

	/// <summary>Others may still use a texture they got in the same frame.</summary>
	public const int FramesUntilTextureDisposal = 3;

	private readonly ServiceContainer _services;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly Action _requestSync;
	private readonly WebContentInput _input;
	private readonly Queue<(int Frame, ImGuiTexture Texture)> _oldTextures = [];

	private ImGuiTexture? _texture;
	private Cursor? _cursor;
	private long? _lastUse;
	private int? _contentSentTo; // number of the renderer that has the current content

	public PluginWebContent(ServiceContainer services, RenderProcessManager renderProcessManager, string owner, PluginWebContentOptions options, Action requestSync)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_requestSync = requestSync;
		_input = new WebContentInput(services, renderProcessManager);
		Owner = owner;
		Options = options;
	}

	public Guid Id { get; } = Guid.NewGuid();

	/// <summary>Internal name of the plugin.</summary>
	public string Owner { get; }

	public PluginWebContentOptions Options { get; private set; }

	/// <summary>Set if it is shown in a window of Browsingway.</summary>
	public PluginWebContentWindow? Window { get; private set; }

	private bool IsWindowVisible => Window?.ComputedVisibility == BaseVisibility.Visible;

	/// <summary>
	/// Something happened, raised on the framework thread. The data is described in IPC_API.md.
	/// </summary>
	public event Action<JsonObject>? EventRaised;

	private bool IsPaused => Options.Paused || _lastUse == null || Stopwatch.GetElapsedTime(_lastUse.Value) > _unusedAfter;
	private bool _wasPaused = true;

	#region Changes

	public void Update(PluginWebContentOptions options)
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

	/// <summary>
	/// Sets the window that shows it as well, or removes it. The caller has to dispose the old one.
	/// </summary>
	public void SetWindow(PluginWebContentWindow? window)
	{
		Window = window;
		if (window == null) return;

		// It gets the next changes, but has to know the current state
		if (_texture != null) window.SetTexture(_texture);
		if (_cursor != null) window.SetCursor(_cursor.Value);
	}

	public void OnWindowResized()
	{
		if (Window?.GetContentSize() is { } size) Resize(size);
	}

	private void Resize(Vector2 size) =>
		Update(Options with { Width = Math.Clamp((int)size.X, 1, MaxSize), Height = Math.Clamp((int)size.Y, 1, MaxSize) });

	/// <summary>
	/// Opens an address, even if it is the one that was requested the last time and the page has moved on since then.
	/// </summary>
	public void Navigate(string url)
	{
		// Part of the options as well, the next sync would go back otherwise
		Options = Options with { Url = url, Html = null, Folder = null };
		Send(_renderProcessManager.Rpc?.Navigate(Id, url));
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
	/// Draws it at the cursor of the current ImGui window.
	/// </summary>
	/// <param name="size">Size in pixels, it is resized to that unless its window is visible.</param>
	/// <param name="opacity">0 to 1.</param>
	/// <param name="hasInput">Whether mouse and keyboard are forwarded.</param>
	public WebContentDrawResult Draw(Vector2 size, float opacity, bool hasInput)
	{
		size = Vector2.Clamp(size, Vector2.One, new Vector2(MaxSize));
		if (!IsWindowVisible) Resize(size);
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
			_texture.Update();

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
				ImGui.SetMouseCursor(BrowserInputHelper.DecodeCursor(_cursor ?? Cursor.Default));
			}
		}

		return new WebContentDrawResult(_texture != null, isHovered, hasInput && _input.HasFocus);
	}

	/// <summary>
	/// Gets the current picture, it is only valid for this frame.
	/// </summary>
	public ImGuiTexture? GetTexture()
	{
		MarkUsed();
		_texture?.Update();
		return _texture;
	}

	public void MarkUsed()
	{
		_input.MarkDrawn();
		_lastUse = Stopwatch.GetTimestamp();
		if (_wasPaused && !IsPaused)
		{
			_requestSync();
		}
	}

	#endregion

	#region Input if it is used as a texture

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

	public Interop.WndProcResult HandleWndProc(Interop.WindowsMessage msg, ulong wParam, long lParam)
	{
		Interop.WndProcResult result = _input.HandleWndProc(Id, msg, wParam, lParam);
		return result.Handled ? result : Window?.WndProcMessage(msg, wParam, lParam) ?? result;
	}

	#endregion

	#region Renderer

	/// <summary>
	/// Gets the state for the renderer. Sends the content first if it is new, it has to be there when the renderer creates it.
	/// </summary>
	/// <param name="renderer">Changes with every start of the renderer, a new one doesn't have the content yet.</param>
	public WebContentState GetState(int renderer)
	{
		if (_contentSentTo != renderer && (Options.Html != null || Options.Folder != null))
		{
			Send(_renderProcessManager.Rpc?.SetPluginContent(Id, Options.Html, Options.Folder));
			_contentSentTo = renderer;
		}

		_wasPaused = IsPaused;
		return new WebContentState
		{
			Guid = Id.ToByteArray(),
			// Name of the storage. The dot avoids conflicts with overlays, they use their name.
			Id = $".plugin-{Owner}",
			Url = Options.Url ?? PluginContentConstants.Address,
			Width = Options.Width,
			Height = Options.Height,
			Framerate = Options.Framerate,
			Zoom = Options.Zoom,
			Muted = Options.Muted,
			CustomCss = Options.Css,
			CustomJs = Options.Js,
			Kind = WebContentKind.Plugin,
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

	public void SetTexture(UpdateFrameMessage msg)
	{
		ImGuiTexture texture;
		try
		{
			texture = _renderProcessManager.Textures.Create(msg);
		}
		catch (Exception e)
		{
			// Keep using the old one, it was probably resized again
			_services.PluginLog.Warning(e, "Failed to create the texture of a web content");
			return;
		}

		RetireTexture();
		_texture = texture;

		// One texture for both, the frame data in shared memory can only be taken once
		Window?.SetTexture(texture);
	}

	public void SetCursor(Cursor cursor)
	{
		_cursor = cursor;
		Window?.SetCursor(cursor);
		RaiseEvent(new JsonObject { ["event"] = "cursor", ["cursor"] = GetCssName(cursor) });
	}

	public void RaiseEvent(JsonObject data) => EventRaised?.Invoke(data);

	/// <summary>
	/// It is removed. Returns the textures, they have to be disposed later.
	/// </summary>
	public IEnumerable<(int Frame, ImGuiTexture Texture)> Close()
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