using Browsingway.Common;
using Browsingway.Common.Ipc;
using CefSharp;
using CefSharp.Structs;
using Size = System.Drawing.Size;

namespace Browsingway.Renderer;

/// <summary>
/// Copies the frame data into shared memory, the plugin uploads it to a texture of the game. For systems where the game
/// can't open our textures (Wine), and if there is no graphics device. Slower, the upload takes time in the game.
/// </summary>
internal sealed unsafe class SharedMemorySink(Size size) : FrameSink
{
	private const int _bytesPerPixel = 4;

	private readonly SharedFrameWriter _writer = new(size.Width, size.Height);

	// Where the last frame has the popup instead of the page
	private FrameRect _popup;

	public override FrameSource Source => new(FrameTransport.SharedMemory, _writer.Handle, _writer.Id);

	public override void Dispose() => _writer.Dispose();

	public override void SetPopupSize(Size popupSize)
	{
	}

	public override void Paint(PaintElementType type, Rect dirtyRect, in PaintLayers layers)
	{
		// Nothing of it is shown until it was painted
		FrameRect popup = layers.IsPopupVisible
			? new FrameRect(layers.PopupPosition.X, layers.PopupPosition.Y, layers.PopupWidth, layers.PopupHeight)
			: default;

		FrameRect changed = type == PaintElementType.View
			? new FrameRect(dirtyRect.X, dirtyRect.Y, dirtyRect.Width, dirtyRect.Height)
			: new FrameRect(popup.X + dirtyRect.X, popup.Y + dirtyRect.Y, dirtyRect.Width, dirtyRect.Height);

		// The popup was moved or closed, the page comes back where it was
		if (popup != _popup)
		{
			changed = FrameRect.Union(changed, FrameRect.Union(popup, _popup));
			_popup = popup;
		}

		byte* frame = _writer.Begin(changed, out FrameRect rect);
		Copy(layers.View, layers.ViewWidth, layers.ViewHeight, 0, 0, frame, rect);
		if (!popup.IsEmpty)
		{
			Copy(layers.Popup, popup.Width, popup.Height, popup.X, popup.Y, frame, rect);
		}

		_writer.Publish();
	}

	/// <summary>
	/// Copies the part of a layer that is inside of a rectangle of the frame.
	/// </summary>
	/// <param name="x">Position of the layer in the frame.</param>
	/// <param name="rect">Inside of the frame.</param>
	private void Copy(byte[] source, int width, int height, int x, int y, byte* frame, FrameRect rect)
	{
		// During a resize the layer can still have another size than the frame
		int left = Math.Max(rect.X, x);
		int top = Math.Max(rect.Y, y);
		int right = Math.Min(rect.X + rect.Width, Math.Min(x + width, _writer.Width));
		int bottom = Math.Min(rect.Y + rect.Height, Math.Min(y + height, _writer.Height));
		if (left >= right)
		{
			return;
		}

		int length = (right - left) * _bytesPerPixel;
		for (int row = top; row < bottom; row++)
		{
			ReadOnlySpan<byte> sourceRow = source.AsSpan((((row - y) * width) + (left - x)) * _bytesPerPixel, length);
			sourceRow.CopyTo(new Span<byte>(frame + ((((long)row * _writer.Width) + left) * _bytesPerPixel), length));
		}
	}
}
