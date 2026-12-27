using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.Interop;
using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Browsingway.UI;

/// <summary>
/// Forwards mouse and keyboard to web content that is drawn with ImGui.
/// </summary>
internal sealed class WebContentInput(ServiceContainer services, RenderProcessManager renderProcessManager)
{
	private MouseButton _pressedButtons; // buttons that were pressed inside of the page
	private int _lastDrawFrame = -2;

	public bool IsMouseInside { get; private set; }

	/// <summary>
	/// Whether the keyboard goes to the page.
	/// </summary>
	public bool HasFocus { get; private set; }

	/// <summary>
	/// Keeps the focus until it is turned off, instead of losing it with a click somewhere else.
	/// </summary>
	public bool KeepFocus { get; set; }

	/// <summary>
	/// Has to be called in every frame it is drawn. The game gets the keyboard back otherwise.
	/// </summary>
	public void MarkDrawn() => _lastDrawFrame = ImGui.GetFrameCount();

	public void Focus() => HasFocus = true;

	/// <summary>
	/// Lets go of mouse and keyboard.
	/// </summary>
	public void Release()
	{
		HasFocus = false;
		IsMouseInside = false;
		_pressedButtons = MouseButton.None;
	}

	/// <param name="webContent">Web content that gets the input.</param>
	/// <param name="position">Mouse position inside of the page.</param>
	/// <param name="hovered">Whether the mouse is over the page and nothing else covers it.</param>
	public void HandleMouse(Guid webContent, Vector2 position, bool hovered)
	{
		ImGuiIOPtr io = ImGui.GetIO();

		// Buttons pressed inside of the page stay captured until they are released, wherever that happens
		MouseButton up = _pressedButtons & ~BrowserInputHelper.EncodeMouseButtons(io.MouseDown);

		// Mouse leave detection
		if (!hovered && _pressedButtons == MouseButton.None)
		{
			if (IsMouseInside)
			{
				IsMouseInside = false;
				Send(new MouseButtonMessage { Guid = webContent.ToByteArray(), X = position.X, Y = position.Y, Leaving = true });
			}

			return;
		}

		IsMouseInside = true;

		// Encode mouse buttons
		MouseButton down = hovered ? BrowserInputHelper.EncodeMouseButtons(io.MouseClicked) : MouseButton.None;
		MouseButton double_ = hovered ? BrowserInputHelper.EncodeMouseButtons(io.MouseDoubleClicked) : MouseButton.None;
		float wheelX = hovered ? io.MouseWheelH : 0;
		float wheelY = hovered ? io.MouseWheel : 0;
		_pressedButtons = (_pressedButtons & ~up) | down;

		// Handle focus on click
		if ((down & (MouseButton.Primary | MouseButton.Secondary | MouseButton.Tertiary)) != MouseButton.None)
		{
			HasFocus = true;
		}

		// Skip if no changes
		if (io.MouseDelta == Vector2.Zero && down == MouseButton.None && double_ == MouseButton.None && up == MouseButton.None && wheelX == 0 && wheelY == 0)
		{
			return;
		}

		Send(new MouseButtonMessage
		{
			Guid = webContent.ToByteArray(),
			X = position.X,
			Y = position.Y,
			Down = down,
			Double = double_,
			Up = up,
			WheelX = wheelX,
			WheelY = wheelY,
			Modifier = BrowserInputHelper.GetModifiers()
		});
	}

	/// <summary>
	/// Handles messages of the game window, sends keys to the page while it has the focus.
	/// </summary>
	public WndProcResult HandleWndProc(Guid webContent, WindowsMessage msg, ulong wParam, long lParam)
	{
		if (!HasFocus && !KeepFocus)
		{
			return WndProcResult.NotHandled;
		}

		// Not drawn anymore (closed, collapsed, UI hidden): give the keyboard back to the game
		if (ImGui.GetFrameCount() - _lastDrawFrame > 1)
		{
			Release();
			return WndProcResult.NotHandled;
		}

		if (msg == WindowsMessage.WM_LBUTTONDOWN && !IsMouseInside)
		{
			// Click outside - lose focus
			HasFocus = false;
			return WndProcResult.NotHandled;
		}

		bool isKey = msg is WindowsMessage.WM_KEYDOWN or WindowsMessage.WM_SYSKEYDOWN or WindowsMessage.WM_KEYUP or WindowsMessage.WM_SYSKEYUP
			or WindowsMessage.WM_CHAR or WindowsMessage.WM_SYSCHAR;
		if (!isKey)
		{
			return WndProcResult.NotHandled;
		}

		renderProcessManager.Rpc?.KeyEvent(webContent, (int)msg, (int)wParam, (int)lParam).FireAndForget(services.PluginLog);
		return WndProcResult.HandledWith(0);
	}

	private void Send(MouseButtonMessage message) => renderProcessManager.Rpc?.MouseButton(message).FireAndForget(services.PluginLog);
}