using Browsingway.Common;
using Browsingway.Common.Ipc;
using CefSharp;
using CefSharp.Enums;
using CefSharp.OffScreen;
using CefSharp.Structs;
using System.Runtime.InteropServices;
using Range = CefSharp.Structs.Range;
using Size = System.Drawing.Size;

namespace Browsingway.Renderer;

internal unsafe class RenderHandler : IRenderHandler
{
	// CEF buffers are 32-bit BGRA
	private const byte _bytesPerPixel = 4;

	// TODO: replace with lockless implementation
	private readonly object _renderLock = new();

	// The current view with straight alpha, also used to look up the alpha at the cursor
	private byte[] _alphaLookupBuffer = Array.Empty<byte>();
	private int _alphaLookupBufferHeight;
	private int _alphaLookupBufferWidth;

	private Cursor _cursor;

	// Transparent background click-through state
	private bool _cursorOnBackground;

	// Makes the frame data available to the plugin, a new one for every size
	private FrameSink _sink;
	private List<FrameSink> _obsoleteSinks = [];
	private FrameTransport _transport;

	private Rect _popupRect;
	private bool _popupVisible;
	private byte[] _popupBuffer = Array.Empty<byte>();
	private int _popupBufferHeight;
	private int _popupBufferWidth;

	// Set until the current sink got its first full paint
	private bool _frameReadyPending = true;

	// Chromium can still call us while or after the browser gets closed
	private bool _isDisposed;

	public RenderHandler(Size size, FrameTransport transport)
	{
		Size = size;
		_transport = transport;
		_sink = CreateSink();
	}

	public Size Size { get; private set; }

	public event EventHandler<Cursor>? CursorChanged;

	/// <summary>
	/// Raised once a new sink has its first complete frame, the plugin shows the old one until then.
	/// </summary>
	public event EventHandler<FrameSource>? FrameReady;

	public void Dispose()
	{
		// Waits for a paint in progress
		lock (_renderLock)
		{
			if (_isDisposed)
			{
				return;
			}

			_isDisposed = true;
			_sink.Dispose();
			foreach (FrameSink sink in _obsoleteSinks)
			{
				sink.Dispose();
			}
		}
	}

	public Rect GetViewRect()
	{
		Size size = Size;
		return DpiScaling.ScaleViewRect(new Rect(0, 0, size.Width, size.Height));
	}

	public void OnAcceleratedPaint(PaintElementType type, Rect dirtyRect, AcceleratedPaintInfo acceleratedPaintInfo)
	{
		// TODO: use this instead of manual texture copying
		throw new NotImplementedException();
	}

	public void OnPaint(PaintElementType type, Rect dirtyRect, IntPtr buffer, int width, int height)
	{
		FrameSource? ready = null;

		lock (_renderLock)
		{
			if (_isDisposed)
			{
				return;
			}

			// Calculate offset multipliers for the current buffer
			int rowPitch = width * _bytesPerPixel;
			int depthPitch = rowPitch * height;

			// Only the changed part has to be converted, unless the buffer is new
			Rect convertRect = dirtyRect;
			byte[] pixels;
			switch (type)
			{
				case PaintElementType.View:
					if (_alphaLookupBufferWidth != width || _alphaLookupBufferHeight != height)
					{
						_alphaLookupBuffer = new byte[depthPitch];
						_alphaLookupBufferWidth = width;
						_alphaLookupBufferHeight = height;
						convertRect = new Rect(0, 0, width, height);
					}

					pixels = _alphaLookupBuffer;
					break;
				case PaintElementType.Popup:
					if (_popupBuffer.Length < depthPitch)
					{
						_popupBuffer = new byte[depthPitch];
					}

					_popupBufferWidth = width;
					_popupBufferHeight = height;
					pixels = _popupBuffer;
					break;
				default:
					throw new Exception($"Unknown paint type {type}");
			}

			ConvertToStraightAlpha(buffer, pixels, rowPitch, height, convertRect);

			_sink.Paint(type, dirtyRect, GetLayers());
			if (type == PaintElementType.View)
			{
				ready = Announce();
			}

			// Rendering is complete, clean up any obsolete sinks
			List<FrameSink> sinks = _obsoleteSinks;
			_obsoleteSinks = [];
			foreach (FrameSink sink in sinks)
			{
				sink.Dispose();
			}
		}

		if (ready != null)
		{
			FrameReady?.Invoke(this, ready.Value);
		}
	}

	private PaintLayers GetLayers()
	{
		return new PaintLayers(_alphaLookupBuffer, _alphaLookupBufferWidth, _alphaLookupBufferHeight, _popupBuffer, _popupBufferWidth, _popupBufferHeight,
			DpiScaling.ScaleScreenPoint(_popupRect.X, _popupRect.Y), _popupVisible);
	}

	/// <summary>
	/// Gets what the plugin has to know about a new sink, once it has a complete frame.
	/// </summary>
	private FrameSource? Announce()
	{
		if (!_frameReadyPending || !CoversFrame(_alphaLookupBufferWidth, _alphaLookupBufferHeight))
		{
			return null;
		}

		_sink.WaitUntilVisible();
		_frameReadyPending = false;
		return _sink.Source;
	}

	private FrameSink CreateSink()
	{
		FrameSink sink = _transport == FrameTransport.SharedMemory ? new SharedMemorySink(Size) : new SharedTextureSink(Size);
		if (_popupRect is { Width: > 0, Height: > 0 })
		{
			sink.SetPopupSize(new Size(_popupRect.Width, _popupRect.Height));
		}

		return sink;
	}

	private void ReplaceSink()
	{
		// The plugin shows the old one until the new one is painted
		_obsoleteSinks.Add(_sink);
		_sink = CreateSink();
		_frameReadyPending = true;
	}

	/// <summary>
	/// Changes how the frame data gets to the plugin. The page stays as it is.
	/// </summary>
	public void SetTransport(FrameTransport transport)
	{
		FrameSource? ready = null;

		lock (_renderLock)
		{
			if (_isDisposed || transport == _transport)
			{
				return;
			}

			_transport = transport;
			ReplaceSink();

			// Chromium only paints again when the page changes
			if (_alphaLookupBufferWidth > 0)
			{
				PaintLayers layers = GetLayers();
				_sink.Paint(PaintElementType.View, new Rect(0, 0, layers.ViewWidth, layers.ViewHeight), layers);
				if (_popupVisible && _popupBufferWidth > 0)
				{
					_sink.Paint(PaintElementType.Popup, new Rect(0, 0, layers.PopupWidth, layers.PopupHeight), layers);
				}

				ready = Announce();
			}
		}

		if (ready != null)
		{
			FrameReady?.Invoke(this, ready.Value);
		}
	}

	private static void ConvertToStraightAlpha(IntPtr source, byte[] destination, int rowPitch, int height, Rect rect)
	{
		int start = Math.Clamp(rect.X * _bytesPerPixel, 0, rowPitch);
		int length = Math.Clamp((rect.X + rect.Width) * _bytesPerPixel, start, rowPitch) - start;
		int end = Math.Min(rect.Y + rect.Height, height);
		for (int y = Math.Max(rect.Y, 0); y < end; y++)
		{
			int offset = (y * rowPitch) + start;
			ReadOnlySpan<byte> sourceRow = new((byte*)source + offset, length);
			StraightAlpha.Convert(MemoryMarshal.Cast<byte, uint>(sourceRow), MemoryMarshal.Cast<byte, uint>(destination.AsSpan(offset, length)));
		}
	}

	/// <summary>
	/// Checks if a paint has the size of the current sink. Paints which were already on their way
	/// during a resize still have the old size.
	/// </summary>
	private bool CoversFrame(int width, int height)
	{
		// DPI scaling rounds the view up to full logical pixels, so paints can be slightly larger than the frame
		int tolerance = (int)Math.Ceiling(DpiScaling.GetDeviceScale());
		Size size = Size;
		return width >= size.Width - 1 && width <= size.Width + tolerance
			&& height >= size.Height - 1 && height <= size.Height + tolerance;
	}

	public void OnPopupShow(bool show)
	{
		lock (_renderLock)
		{
			if (_isDisposed)
			{
				return;
			}

			_popupVisible = show;

			// Take it out of the frame right away, it would stay until Chromium paints the page the next time
			if (!show && _alphaLookupBufferWidth > 0)
			{
				_sink.Paint(PaintElementType.View, new Rect(), GetLayers());
			}
		}
	}

	public void OnPopupSize(Rect rect)
	{
		lock (_renderLock)
		{
			if (_isDisposed)
			{
				return;
			}

			_popupRect = DpiScaling.ScaleScreenRect(rect);

			// I'm really not sure if this happens. If it does, frequently - will probably need 2x shared textures and some jazz.
			if (_popupRect.Width > Size.Width || _popupRect.Height > Size.Height)
			{
				Console.Error.WriteLine(
					$"Trying to build popup layer ({_popupRect.Width}x{_popupRect.Height}) larger than primary surface ({Size.Width}x{Size.Height}).");
			}

			// Its old layer doesn't fit anymore
			_popupBufferWidth = 0;
			_popupBufferHeight = 0;
			_sink.SetPopupSize(new Size(_popupRect.Width, _popupRect.Height));
		}
	}

	public ScreenInfo? GetScreenInfo()
	{
		return new ScreenInfo {DeviceScaleFactor = DpiScaling.GetDeviceScale()};
	}

	public bool GetScreenPoint(int viewX, int viewY, out int screenX, out int screenY)
	{
		screenX = viewX;
		screenY = viewY;

		return false;
	}

	public void OnVirtualKeyboardRequested(IBrowser browser, TextInputMode inputMode)
	{
	}

	public void OnImeCompositionRangeChanged(Range selectedRange, Rect[] characterBounds)
	{
	}

	public void OnCursorChange(IntPtr cursorPtr, CursorType type, CursorInfo customCursorInfo)
	{
		_cursor = EncodeCursor(type);

		// If we're on background, don't flag a cursor change
		if (!_cursorOnBackground) { CursorChanged?.Invoke(this, _cursor); }
	}

	public bool StartDragging(IDragData dragData, DragOperationsMask mask, int x, int y)
	{
		// Returning false to abort drag operations.
		return false;
	}

	public void UpdateDragCursor(DragOperationsMask operation)
	{
	}

	public void Resize(Size size)
	{
		lock (_renderLock)
		{
			if (_isDisposed)
			{
				return;
			}

			Size = size;
			ReplaceSink();
		}
	}

	protected byte GetAlphaAt(int x, int y)
	{
		lock (_renderLock)
		{
			int rowPitch = _alphaLookupBufferWidth * _bytesPerPixel;

			// Get the offset for the alpha of the cursor's current position. Bitmap buffer is BGRA, so +3 to get alpha byte
			int cursorAlphaOffset = 0
			                        + (Math.Min(Math.Max(x, 0), _alphaLookupBufferWidth - 1) * _bytesPerPixel)
			                        + (Math.Min(Math.Max(y, 0), _alphaLookupBufferHeight - 1) * rowPitch)
			                        + 3;
			cursorAlphaOffset = cursorAlphaOffset < 0 ? 0 : cursorAlphaOffset;

			if (cursorAlphaOffset < _alphaLookupBuffer.Length)
			{
				return _alphaLookupBuffer[cursorAlphaOffset];
			}

			Console.WriteLine("Could not determine alpha value");
			return 255;
		}
	}

	public void SetMousePosition(int x, int y)
	{
		byte alpha = GetAlphaAt(x, y);

		// We treat 0 alpha as click through - if changed, fire off the event
		bool currentlyOnBackground = alpha == 0;
		if (currentlyOnBackground != _cursorOnBackground)
		{
			_cursorOnBackground = currentlyOnBackground;

			// EDGE CASE: if cursor transitions onto alpha:0 _and_ between two native cursor types, I guess this will be a race cond.
			// Not sure if should have two separate upstreams for them, or try and prevent the race. consider.
			CursorChanged?.Invoke(this, currentlyOnBackground ? Cursor.BrowsingwayNoCapture : _cursor);
		}
	}

	private Cursor EncodeCursor(CursorType cursor)
	{
		switch (cursor)
		{
			// CEF calls default "pointer", and pointer "hand".
			case CursorType.Pointer: return Cursor.Default;
			case CursorType.Cross: return Cursor.Crosshair;
			case CursorType.Hand: return Cursor.Pointer;
			case CursorType.IBeam: return Cursor.Text;
			case CursorType.Wait: return Cursor.Wait;
			case CursorType.Help: return Cursor.Help;
			case CursorType.EastResize: return Cursor.EResize;
			case CursorType.NorthResize: return Cursor.NResize;
			case CursorType.NortheastResize: return Cursor.NeResize;
			case CursorType.NorthwestResize: return Cursor.NwResize;
			case CursorType.SouthResize: return Cursor.SResize;
			case CursorType.SoutheastResize: return Cursor.SeResize;
			case CursorType.SouthwestResize: return Cursor.SwResize;
			case CursorType.WestResize: return Cursor.WResize;
			case CursorType.NorthSouthResize: return Cursor.NsResize;
			case CursorType.EastWestResize: return Cursor.EwResize;
			case CursorType.NortheastSouthwestResize: return Cursor.NeswResize;
			case CursorType.NorthwestSoutheastResize: return Cursor.NwseResize;
			case CursorType.ColumnResize: return Cursor.ColResize;
			case CursorType.RowResize: return Cursor.RowResize;

			// There isn't really support for panning right now. Default to all-scroll.
			case CursorType.MiddlePanning:
			case CursorType.EastPanning:
			case CursorType.NorthPanning:
			case CursorType.NortheastPanning:
			case CursorType.NorthwestPanning:
			case CursorType.SouthPanning:
			case CursorType.SoutheastPanning:
			case CursorType.SouthwestPanning:
			case CursorType.WestPanning:
				return Cursor.AllScroll;

			case CursorType.Move: return Cursor.Move;
			case CursorType.VerticalText: return Cursor.VerticalText;
			case CursorType.Cell: return Cursor.Cell;
			case CursorType.ContextMenu: return Cursor.ContextMenu;
			case CursorType.Alias: return Cursor.Alias;
			case CursorType.Progress: return Cursor.Progress;
			case CursorType.NoDrop: return Cursor.NoDrop;
			case CursorType.Copy: return Cursor.Copy;
			case CursorType.None: return Cursor.None;
			case CursorType.NotAllowed: return Cursor.NotAllowed;
			case CursorType.ZoomIn: return Cursor.ZoomIn;
			case CursorType.ZoomOut: return Cursor.ZoomOut;
			case CursorType.Grab: return Cursor.Grab;
			case CursorType.Grabbing: return Cursor.Grabbing;

			// Not handling custom for now
			case CursorType.Custom: return Cursor.Default;
		}

		// Unmapped cursor, log and default
		Console.WriteLine($"Switching to unmapped cursor type {cursor}.");
		return Cursor.Default;
	}
}
