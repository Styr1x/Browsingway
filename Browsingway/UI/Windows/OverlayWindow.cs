using Browsingway;
using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Browsingway.UI.Windows;

internal class OverlayWindow : Window, IDisposable
{
	private readonly OverlayConfiguration _overlayConfig;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly ServiceContainer _services;
	private readonly ISharedImmediateTexture? _texErrorIcon;
	private readonly Action? _onSizeChanged;

	private static readonly Vector2 _defaultSize = new(640, 480);
	private static readonly Vector2 _defaultPosition = new(60, 60); // fixed in ImGui

	private bool _captureCursor;
	private ImGuiMouseCursor _cursor;
	private bool _mouseInWindow;
	private Vector2 _size;
	private (Vector2 Position, Vector2 Size)? _bounds;
	private bool _hasRenderError;
	private ImGuiTexture? _textureHandler;
	private bool _ownsTexture;
	private Exception? _textureRenderException;
	private bool _windowFocused;
	private BaseVisibility _computedVisibility;

	public OverlayWindow(ServiceContainer services, RenderProcessManager renderProcessManager, OverlayConfiguration overlayConfig, string pluginDir, Action? onSizeChanged = null,
		string? windowId = null)
		: base($"{overlayConfig.Name}###{windowId ?? overlayConfig.Guid.ToString()}",
			ImGuiWindowFlags.NoTitleBar
			| ImGuiWindowFlags.NoCollapse
			| ImGuiWindowFlags.NoScrollbar
			| ImGuiWindowFlags.NoScrollWithMouse
			| ImGuiWindowFlags.NoBringToFrontOnFocus
			| ImGuiWindowFlags.NoFocusOnAppearing)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_onSizeChanged = onSizeChanged;
		_renderProcessManager.Crashed += OnRendererCrashed;

		_overlayConfig = overlayConfig;
		_texErrorIcon = _services.TextureProvider.GetFromFile(Path.Combine(pluginDir, "dead.png"));

		// Configure window for borderless appearance
		Size = _defaultSize;
		SizeCondition = ImGuiCond.FirstUseEver;
		RespectCloseHotkey = false;
		DisableWindowSounds = true;

		// Start open
		IsOpen = true;
	}

	public Guid RenderGuid => _overlayConfig.Guid;
	public BaseVisibility ComputedVisibility => _computedVisibility;
	internal bool HasRenderError => _hasRenderError;
	internal ImGuiTexture? Texture => _textureHandler;

	/// <summary>
	/// Gets the current content size of the window.
	/// Returns null if the window hasn't been sized yet.
	/// </summary>
	public Vector2? GetContentSize()
	{
		if (_size == Vector2.Zero) return null;
		return _size;
	}

	/// <summary>
	/// Where the window was drawn the last time, in percent of the game. Null if it wasn't visible yet.
	/// </summary>
	public (Vector2 Position, Vector2 Size)? Bounds => _bounds;

	/// <summary>
	/// Gets where a window is going to appear that wasn't visible yet, in percent of the game: at its saved position, or where ImGui puts new windows.
	/// </summary>
	public static (Vector2 Position, Vector2 Size) GetExpectedBounds(Guid guid)
	{
		ImGuiViewportPtr screen = ImGui.GetMainViewport();
		Vector2 position = _defaultPosition;
		Vector2 size = _defaultSize * ImGuiHelpers.GlobalScale;

		ImGuiWindowSettingsPtr saved = ImGuiP.FindWindowSettings(ImGuiP.ImHashStr($"###{guid}"));
		if (!saved.IsNull && saved.Size is { X: > 0, Y: > 0 })
		{
			position = new Vector2(saved.Pos.X, saved.Pos.Y);
			size = new Vector2(saved.Size.X, saved.Size.Y);
			// Only set if the window can leave the game (multi-monitor windows of Dalamud)
			if (saved.ViewportId != 0) position += new Vector2(saved.ViewportPos.X, saved.ViewportPos.Y) - screen.Pos;
		}

		return (position / screen.Size * 100, size / screen.Size * 100);
	}

	/// <summary>
	/// Gets the size that a hidden overlay is going to have as well as possible. It was never drawn, but its page has to run already.
	/// </summary>
	public Vector2? EstimateContentSize()
	{
		Vector2 screen = ImGui.GetMainViewport().Size;
		Vector2 size = _overlayConfig.PositionMode switch
		{
			ScreenPositionMode.System => _defaultSize * ImGuiHelpers.GlobalScale,
			ScreenPositionMode.Fullscreen => screen,
			_ => screen * new Vector2(_overlayConfig.PositionWidth, _overlayConfig.PositionHeight) / 100f
		};
		return size is { X: >= 1, Y: >= 1 } ? size : null;
	}

	/// <summary>
	/// Sets the size externally for headless/hidden overlays that don't draw their own window.
	/// Used by BrowserWindow to set the size of tab overlays.
	/// </summary>
	public void SetSize(Vector2 size)
	{
		if (size == _size) return;
		_size = size;
		_onSizeChanged?.Invoke();
	}

	private void OnRendererCrashed(object? sender, EventArgs e)
	{
		_hasRenderError = true;
	}

	public void Dispose()
	{
		_renderProcessManager.Crashed -= OnRendererCrashed;
		if (_ownsTexture) _textureHandler?.Dispose();
		// Overlay removal is handled by sync - when overlay is removed from manager,
		// next sync will not include it, and renderer will remove it
	}

	/// <summary>
	/// Imperatively navigate to a new URL (user action).
	/// </summary>
	public void Navigate(string newUrl)
	{
		_renderProcessManager.Rpc?.Navigate(RenderGuid, newUrl).FireAndForget(_services.PluginLog);
	}

	/// <summary>
	/// Imperatively open DevTools (user action).
	/// </summary>
	public void Debug()
	{
		_renderProcessManager.Rpc?.Debug(RenderGuid).FireAndForget(_services.PluginLog);
	}

	/// <summary>
	/// Imperatively go back in browser history (user action).
	/// </summary>
	public void GoBack()
	{
		_renderProcessManager.Rpc?.GoBack(RenderGuid).FireAndForget(_services.PluginLog);
	}

	/// <summary>
	/// Imperatively go forward in browser history (user action).
	/// </summary>
	public void GoForward()
	{
		_renderProcessManager.Rpc?.GoForward(RenderGuid).FireAndForget(_services.PluginLog);
	}

	/// <summary>
	/// Imperatively reload the page (user action).
	/// </summary>
	public void Reload(bool ignoreCache = false)
	{
		_renderProcessManager.Rpc?.Reload(RenderGuid, ignoreCache).FireAndForget(_services.PluginLog);
	}

	public void SetCursor(Cursor cursor)
	{
		_captureCursor = cursor != Cursor.BrowsingwayNoCapture;
		_cursor = BrowserInputHelper.DecodeCursor(cursor);
	}

	public WndProcResult WndProcMessage(WindowsMessage msg, ulong wParam, long lParam)
	{
		if (msg == WindowsMessage.WM_LBUTTONDOWN)
		{
			// this message is only generated when someone clicked on a non-ImGui window, meaning we want to lose focus here
			_windowFocused = false;
		}

		// Bail if we're not focused or we're typethrough
		// TODO: Revisit the focus check for UI stuff, might not hold
		if (!_windowFocused || _overlayConfig.TypeThrough)
		{
			return WndProcResult.NotHandled;
		}

		KeyEventType? eventType = msg switch
		{
			WindowsMessage.WM_KEYDOWN or WindowsMessage.WM_SYSKEYDOWN => KeyEventType.KeyDown,
			WindowsMessage.WM_KEYUP or WindowsMessage.WM_SYSKEYUP => KeyEventType.KeyUp,
			WindowsMessage.WM_CHAR or WindowsMessage.WM_SYSCHAR => KeyEventType.Character,
			_ => null
		};

		// If the event isn't something we're tracking, bail early with no capture
		if (eventType == null)
		{
			return WndProcResult.NotHandled;
		}

		_renderProcessManager.Rpc?.KeyEvent(RenderGuid, (int)msg, (int)wParam, (int)lParam).FireAndForget(_services.PluginLog);

		// We've handled the input, signal. For these message types, `0` signals a capture.
		return WndProcResult.HandledWith(0);
	}

	public override bool DrawConditions()
	{
		// Check computed visibility (which factors in base visibility + rules)
		if (_computedVisibility != BaseVisibility.Visible)
		{
			// The game gets the keyboard back
			_windowFocused = false;
			_mouseInWindow = false;
			return false;
		}
		return true;
	}

	/// <summary>
	/// Updates the computed visibility based on the current environment.
	/// Called by OverlayManager when visibility environment changes.
	/// </summary>
	/// <returns>True if visibility changed, false otherwise.</returns>
	public bool UpdateVisibility(GameEnvironment environment)
	{
		var newVisibility = VisibilityEvaluator.ComputeVisibility(
			_overlayConfig.BaseVisibility,
			_overlayConfig.VisibilityRules,
			environment);

		if (newVisibility != _computedVisibility)
		{
			_computedVisibility = newVisibility;
			return true;
		}
		return false;
	}

	public override void PreDraw()
	{
		// Disable window padding
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(0, 0));
		
		// Update flags dynamically based on config state
		Flags = GetWindowFlags();
		
		// Handle positioning based on Position setting
		if (_overlayConfig.PositionMode == ScreenPositionMode.Fullscreen)
		{
			// Fullscreen: cover entire screen
			var screen = ImGui.GetMainViewport();
			float scale = ImGuiHelpers.GlobalScale;

			// ImGui always leaves a 1px transparent border around the window, so we need to account for that.
			// screen.Size is in physical pixels, Size property expects logical pixels
			var fsPos = new Vector2(screen.WorkPos.X - 1, screen.WorkPos.Y - 1);
			var fsSize = new Vector2(screen.Size.X / scale + 2, screen.Size.Y / scale + 2);

			Position = fsPos;
			PositionCondition = ImGuiCond.Always;
			Size = fsSize;
			SizeCondition = ImGuiCond.Always;
		}
		else if (_overlayConfig.PositionMode != ScreenPositionMode.System)
		{
			// Anchor-based positioning with percentage values
			var screen = ImGui.GetMainViewport();
			float scale = ImGuiHelpers.GlobalScale;

			// screen.Size is in physical pixels
			float screenWidth = screen.Size.X;
			float screenHeight = screen.Size.Y;

			// Convert percentage to physical pixels
			float overlayWidth = screenWidth * (_overlayConfig.PositionWidth / 100f);
			float overlayHeight = screenHeight * (_overlayConfig.PositionHeight / 100f);
			float offsetX = screenWidth * (_overlayConfig.PositionX / 100f);
			float offsetY = screenHeight * (_overlayConfig.PositionY / 100f);

			// Get anchor point on screen (physical pixels)
			var (anchorX, anchorY) = GetAnchorPoint(_overlayConfig.PositionMode, screenWidth, screenHeight);

			// Calculate overlay position based on anchor (physical pixels)
			float overlayLeft = _overlayConfig.PositionMode switch
			{
				ScreenPositionMode.TopLeft or ScreenPositionMode.CenterLeft or ScreenPositionMode.BottomLeft => anchorX + offsetX,
				ScreenPositionMode.Top or ScreenPositionMode.Center or ScreenPositionMode.BottomCenter => anchorX + offsetX - overlayWidth / 2f,
				ScreenPositionMode.TopRight or ScreenPositionMode.CenterRight or ScreenPositionMode.BottomRight => anchorX + offsetX - overlayWidth,
				_ => offsetX
			};

			float overlayTop = _overlayConfig.PositionMode switch
			{
				ScreenPositionMode.TopLeft or ScreenPositionMode.Top or ScreenPositionMode.TopRight => anchorY + offsetY,
				ScreenPositionMode.CenterLeft or ScreenPositionMode.Center or ScreenPositionMode.CenterRight => anchorY + offsetY - overlayHeight / 2f,
				ScreenPositionMode.BottomLeft or ScreenPositionMode.BottomCenter or ScreenPositionMode.BottomRight => anchorY + offsetY - overlayHeight,
				_ => offsetY
			};
			
			// Position: relative to the game window. It is only 0,0 as long as other windows can't leave the game (multi-monitor windows of Dalamud).
			// Size: needs to be in logical pixels (divide by scale)
			Position = screen.Pos + new Vector2(overlayLeft, overlayTop);
			PositionCondition = ImGuiCond.Always;
			Size = new Vector2(overlayWidth / scale, overlayHeight / scale);
			SizeCondition = ImGuiCond.Always;
		}
		else
		{
			// System positioning: let Dalamud/ImGui handle it
			PositionCondition = ImGuiCond.FirstUseEver;
			SizeCondition = ImGuiCond.FirstUseEver;
		}
	}

	/// <summary>
	/// Gets the anchor point in screen coordinates for a given position.
	/// </summary>
	private static (float x, float y) GetAnchorPoint(ScreenPositionMode positionMode, float screenWidth, float screenHeight)
	{
		return positionMode switch
		{
			ScreenPositionMode.TopLeft => (0, 0),
			ScreenPositionMode.Top => (screenWidth / 2f, 0),
			ScreenPositionMode.TopRight => (screenWidth, 0),
			ScreenPositionMode.CenterLeft => (0, screenHeight / 2f),
			ScreenPositionMode.Center => (screenWidth / 2f, screenHeight / 2f),
			ScreenPositionMode.CenterRight => (screenWidth, screenHeight / 2f),
			ScreenPositionMode.BottomLeft => (0, screenHeight),
			ScreenPositionMode.BottomCenter => (screenWidth / 2f, screenHeight),
			ScreenPositionMode.BottomRight => (screenWidth, screenHeight),
			_ => (0, 0)
		};
	}
	
	public override void Draw()
	{
		ImGuiViewportPtr screen = ImGui.GetMainViewport();
		_bounds = ((ImGui.GetWindowPos() - screen.Pos) / screen.Size * 100, ImGui.GetWindowSize() / screen.Size * 100);

		HandleWindowSize();

		if (_textureHandler != null && !_hasRenderError)
		{
			HandleMouseEvent();

			ImGui.PushStyleVar(ImGuiStyleVar.Alpha, _overlayConfig.Opacity / 100f);
			_textureHandler.Render();
			ImGui.PopStyleVar();
		}
		else if (_hasRenderError && _texErrorIcon is not null)
		{
			// Only show error state when renderer has actually crashed/errored,
			// not when texture simply hasn't arrived yet (startup)
			float lineHeight = ImGui.GetTextLineHeight();
			float size = float.Min(_size.X, _size.Y) - lineHeight * 5;
			ImGui.NewLine();
			ImGuiHelpers.CenterCursorFor(size);
			ImGui.Image(_texErrorIcon.GetWrapOrEmpty().Handle, new Vector2(size, size));

			ImGui.PushStyleColor(ImGuiCol.Text, 0xFF0000FF);
			if (_textureRenderException is not null)
			{
				ImGuiHelpers.CenteredText("An error occured while building the browser overlay texture:");
				ImGuiHelpers.CenteredText(_textureRenderException.Message);
			}
			else
			{
				ImGuiHelpers.CenteredText("An error occured while building the browser overlay texture. Check the log for more details.");
			}

			ImGui.PopStyleColor();
		}
		// When texture hasn't arrived yet (startup), draw nothing - window will be transparent
	}
	
	public override void PostDraw()
	{
		ImGui.PopStyleVar();
	}

	private ImGuiWindowFlags GetWindowFlags()
	{
		ImGuiWindowFlags flags = ImGuiWindowFlags.None
								 | ImGuiWindowFlags.NoTitleBar
								 | ImGuiWindowFlags.NoCollapse
								 | ImGuiWindowFlags.NoScrollbar
								 | ImGuiWindowFlags.NoScrollWithMouse
								 | ImGuiWindowFlags.NoBringToFrontOnFocus
								 | ImGuiWindowFlags.NoFocusOnAppearing;

		// ClickThrough / fullscreen / anchor-based positioning is implicitly locked
		bool isPositioned = _overlayConfig.PositionMode != ScreenPositionMode.System;
		bool locked = _overlayConfig.Locked || _overlayConfig.ClickThrough || isPositioned;

		if (locked)
		{
			flags |= ImGuiWindowFlags.None
					 | ImGuiWindowFlags.NoMove
					 | ImGuiWindowFlags.NoResize
					 | ImGuiWindowFlags.NoBackground;
		}

		if (_overlayConfig.ClickThrough || (!_captureCursor && locked))
		{
			flags |= ImGuiWindowFlags.NoMouseInputs | ImGuiWindowFlags.NoNav;
		}

		// don't think user wants a background when they decrease opacity
		if (_overlayConfig.Opacity < 100f)
			flags |= ImGuiWindowFlags.NoBackground;

		return flags;
	}

	/// <summary>
	/// Shows a texture that belongs to someone else, who has to keep it alive.
	/// </summary>
	public void SetTexture(ImGuiTexture texture)
	{
		_hasRenderError = false;
		_textureRenderException = null;
		if (_ownsTexture) _textureHandler?.Dispose();
		_textureHandler = texture;
		_ownsTexture = false;
	}

	/// <summary>
	/// Shows the texture that the renderer has announced.
	/// </summary>
	public void SetTexture(UpdateFrameMessage msg)
	{
		_hasRenderError = false;

		ImGuiTexture? oldTextureHandler = _ownsTexture ? _textureHandler : null;
		try
		{
			_textureHandler = _renderProcessManager.Textures.Create(msg);
			_ownsTexture = true;
			oldTextureHandler?.Dispose();
			_textureRenderException = null;
		}
		catch (Exception e)
		{
			_services.PluginLog.Error(e, $"Could not show the overlay {_overlayConfig.Name}");
			_textureRenderException = e;

			// Keep using old texture if new one failed
			_hasRenderError = _textureHandler == null;
		}
	}

	private void HandleMouseEvent()
	{
		// Render proc won't be ready on first boot
		// Totally skip mouse handling for click through overlays, as well
		if (_renderProcessManager == null || _overlayConfig.ClickThrough) { return; }

		ImGuiIOPtr io = ImGui.GetIO();
		Vector2 windowPos = ImGui.GetWindowPos();
		Vector2 mousePos = io.MousePos - windowPos - ImGui.GetWindowContentRegionMin();

		// Generally we want to use IsWindowHovered for hit checking, as it takes z-stacking into account -
		// but when cursor isn't being actively captured, imgui will always return false - so fall back
		// so a slightly more naive hover check, just to maintain a bit of flood prevention.
		// TODO: Need to test how this will handle overlaps... fully transparent _shouldn't_ be accepting
		//       clicks so shouuulllddd beee fineee???
		bool hovered = _captureCursor
			? ImGui.IsWindowHovered()
			: ImGui.IsMouseHoveringRect(windowPos, windowPos + ImGui.GetWindowSize());

		// manage focus
		MouseButton down = BrowserInputHelper.EncodeMouseButtons(io.MouseClicked);
		MouseButton double_ = BrowserInputHelper.EncodeMouseButtons(io.MouseDoubleClicked);
		MouseButton up = BrowserInputHelper.EncodeMouseButtons(io.MouseReleased);
		float wheelX = io.MouseWheelH;
		float wheelY = io.MouseWheel;
		if (down.HasFlag(MouseButton.Primary) || down.HasFlag(MouseButton.Secondary) || down.HasFlag(MouseButton.Tertiary))
		{
			_windowFocused = _mouseInWindow;
		}

		// If the cursor is outside the window, send a final mouse leave then noop
		if (!hovered)
		{
			if (_mouseInWindow)
			{
				_mouseInWindow = false;
				_renderProcessManager.Rpc?.MouseButton(new MouseButtonMessage { Guid = RenderGuid.ToByteArray(), X = (int)mousePos.X, Y = (int)mousePos.Y, Leaving = true })
					.FireAndForget(_services.PluginLog);
			}

			return;
		}

		_mouseInWindow = true;

		ImGui.SetMouseCursor(_cursor);

		// If the event boils down to no change, bail before sending
		if (io.MouseDelta == Vector2.Zero && down == MouseButton.None && double_ == MouseButton.None && up == MouseButton.None && wheelX == 0 && wheelY == 0)
		{
			return;
		}

		_renderProcessManager.Rpc?.MouseButton(new MouseButtonMessage
		{
			Guid = RenderGuid.ToByteArray(),
			X = mousePos.X,
			Y = mousePos.Y,
			Down = down,
			Double = double_,
			Up = up,
			WheelX = wheelX,
			WheelY = wheelY,
			Modifier = BrowserInputHelper.GetModifiers()
		}).FireAndForget(_services.PluginLog);
	}

	private void HandleWindowSize()
	{
		Vector2 currentSize = ImGui.GetWindowContentRegionMax() - ImGui.GetWindowContentRegionMin();
		if (currentSize == _size) { return; }

		_size = currentSize;

		// Notify that size changed - OverlayManager will trigger sync
		_onSizeChanged?.Invoke();
	}

}
