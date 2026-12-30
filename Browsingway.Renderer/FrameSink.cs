using Browsingway.Common.Ipc;
using CefSharp;
using CefSharp.Structs;
using Size = System.Drawing.Size;

namespace Browsingway.Renderer;

/// <summary>
/// What Chromium has painted of a web content, with straight alpha: the view with the page, and a popup on top of it (e.g. an open dropdown).
/// </summary>
/// <param name="PopupWidth">0 until the popup was painted.</param>
/// <param name="PopupPosition">In pixels of the view.</param>
internal readonly record struct PaintLayers(
	byte[] View,
	int ViewWidth,
	int ViewHeight,
	byte[] Popup,
	int PopupWidth,
	int PopupHeight,
	Point PopupPosition,
	bool IsPopupVisible);

/// <summary>
/// Where the plugin gets the frames of a sink.
/// </summary>
/// <param name="Handle">Of a texture or of shared memory, depending on the transport.</param>
/// <param name="Id">Only for shared memory, see <see cref="Common.SharedFrameWriter.Id"/>.</param>
internal readonly record struct FrameSource(FrameTransport Transport, IntPtr Handle, ulong Id);

/// <summary>
/// Takes the frame data of a web content with a fixed size, and makes it available to the plugin. All calls need the lock of the render handler.
/// </summary>
internal abstract class FrameSink : IDisposable
{
	public abstract FrameSource Source { get; }

	/// <summary>
	/// Has to be called before a popup is painted.
	/// </summary>
	public abstract void SetPopupSize(Size size);

	/// <summary>
	/// Takes over a change.
	/// </summary>
	/// <param name="type">What was painted, the page or the popup.</param>
	/// <param name="dirtyRect">The part of it that has changed. Can be empty, e.g. if a popup was only closed.</param>
	public abstract void Paint(PaintElementType type, Rect dirtyRect, in PaintLayers layers);

	/// <summary>
	/// Waits until the plugin can see everything that was painted so far.
	/// </summary>
	public virtual void WaitUntilVisible()
	{
	}

	public abstract void Dispose();
}
