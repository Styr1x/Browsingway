using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Browsingway.Common;

// Frame data of a web content in shared memory, for systems where the game can't open the textures of the renderer (Wine).
//
// The memory holds three frames. The renderer always has one to write to that the plugin neither reads nor has to read next,
// so nobody ever waits. The plugin takes the newest frame when it draws, frames it is too slow for are dropped.
// The memory has no name: names get lost with Wine, and the renderer can't open them with reduced rights.

/// <summary>
/// Rectangle in pixels of a frame.
/// </summary>
public readonly record struct FrameRect(int X, int Y, int Width, int Height)
{
	public bool IsEmpty => Width <= 0 || Height <= 0;

	public static FrameRect Union(FrameRect a, FrameRect b)
	{
		if (a.IsEmpty) return b;
		if (b.IsEmpty) return a;

		int x = Math.Min(a.X, b.X);
		int y = Math.Min(a.Y, b.Y);
		return new FrameRect(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
	}

	/// <summary>
	/// Gets the part that is inside of a frame with this size.
	/// </summary>
	public FrameRect Clamp(int width, int height)
	{
		int x = Math.Clamp(X, 0, width);
		int y = Math.Clamp(Y, 0, height);
		int right = (int)Math.Clamp((long)X + Width, x, width);
		int bottom = (int)Math.Clamp((long)Y + Height, y, height);
		return new FrameRect(x, y, right - x, bottom - y);
	}
}

[StructLayout(LayoutKind.Sequential)]
internal struct SharedFrameSlot
{
	public long Frame;

	// What a reader that has the acknowledged frame needs to be up to date
	public int X;
	public int Y;
	public int Width;
	public int Height;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SharedFrameHeader
{
	public const uint _magic = 0x42465742; // "BWFB"
	public const int _version = 1;
	public const int _slotCount = 3;
	public const int _bytesPerPixel = 4;
	public const int _maxSize = 16384;

	// The slots follow the header, there is room left
	public const int _pixelsOffset = 128;

	public uint Magic;
	public int Version;
	public ulong Id;
	public int Width;
	public int Height;

	// Newest complete frame: its number * 256 + its slot. 0 until the first one. Only the writer changes it.
	public long Published;

	// Number of the last frame the reader has taken over. Only the reader changes it.
	public long Acked;

	// Slot + 1 that the reader uses at the moment, 0 for none. Only the reader changes it.
	public int Reading;
	public int Reserved;

	private SharedFrameSlot _slot0;
	private SharedFrameSlot _slot1;
	private SharedFrameSlot _slot2;

	public static SharedFrameSlot* GetSlot(SharedFrameHeader* header, int slot) => &header->_slot0 + slot;

	public static long GetFrameSize(int width, int height) => (long)width * height * _bytesPerPixel;

	public static long GetSize(int width, int height) => _pixelsOffset + (_slotCount * GetFrameSize(width, height));

	public static bool IsValidSize(int width, int height) => width is >= 1 and <= _maxSize && height is >= 1 and <= _maxSize;
}

internal static unsafe partial class SharedFrameNative
{
	public const uint _pageReadWrite = 0x04;
	public const uint _fileMapReadWrite = 0x0002 | 0x0004;
	public const uint _duplicateSameAccess = 0x0002;

	[StructLayout(LayoutKind.Sequential)]
	public struct MemoryBasicInformation
	{
		public nint BaseAddress;
		public nint AllocationBase;
		public uint AllocationProtect;
		public ushort PartitionId;
		public nuint RegionSize;
		public uint State;
		public uint Protect;
		public uint Type;
	}

	[LibraryImport("kernel32.dll", SetLastError = true)]
	public static partial nint CreateFileMappingW(nint file, nint attributes, uint protect, uint maximumSizeHigh, uint maximumSizeLow, nint name);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	public static partial nint MapViewOfFile(nint mapping, uint access, uint offsetHigh, uint offsetLow, nuint bytes);

	[LibraryImport("kernel32.dll")]
	public static partial int UnmapViewOfFile(nint address);

	[LibraryImport("kernel32.dll")]
	public static partial int CloseHandle(nint handle);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	public static partial int DuplicateHandle(nint sourceProcess, nint source, nint targetProcess, out nint target, uint access, int inherit, uint options);

	[LibraryImport("kernel32.dll")]
	public static partial nint GetCurrentProcess();

	[LibraryImport("kernel32.dll")]
	public static partial nuint VirtualQuery(nint address, MemoryBasicInformation* info, nuint length);
}

/// <summary>
/// Side of the renderer: creates the memory and fills it. Not thread-safe, only one frame can be written at a time.
/// </summary>
public sealed unsafe class SharedFrameWriter : IDisposable
{
	private const int _historyLength = 8;

	private readonly nint _mapping;
	private SharedFrameHeader* _header;

	// What has changed since a slot was written the last time
	private readonly FrameRect[] _stale = new FrameRect[SharedFrameHeader._slotCount];

	// The last frames, with everything that has changed after them
	private readonly (long Frame, FrameRect Changed)[] _history = new (long, FrameRect)[_historyLength];

	private long _frame;
	private int _slot = -1;

	public SharedFrameWriter(int width, int height)
	{
		if (!SharedFrameHeader.IsValidSize(width, height))
		{
			throw new ArgumentException($"Invalid size of a frame: {width}x{height}");
		}

		long size = SharedFrameHeader.GetSize(width, height);
		_mapping = SharedFrameNative.CreateFileMappingW(-1, 0, SharedFrameNative._pageReadWrite, (uint)(size >> 32), (uint)size, 0);
		if (_mapping == 0)
		{
			throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not create shared memory for {width}x{height}");
		}

		_header = (SharedFrameHeader*)SharedFrameNative.MapViewOfFile(_mapping, SharedFrameNative._fileMapReadWrite, 0, 0, 0);
		if (_header == null)
		{
			int error = Marshal.GetLastPInvokeError();
			SharedFrameNative.CloseHandle(_mapping);
			throw new Win32Exception(error, $"Could not map shared memory for {width}x{height}");
		}

		Width = width;
		Height = height;
		Id = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
		Array.Fill(_stale, new FrameRect(0, 0, width, height));

		// New memory is filled with zeros, so the frames start transparent
		_header->Magic = SharedFrameHeader._magic;
		_header->Version = SharedFrameHeader._version;
		_header->Id = Id;
		_header->Width = width;
		_header->Height = height;
	}

	public int Width { get; }
	public int Height { get; }

	/// <summary>Handle of the memory in this process, the reader has to duplicate it.</summary>
	public nint Handle => _mapping;

	/// <summary>Tells the reader that a handle still belongs to this memory.</summary>
	public ulong Id { get; }

	/// <summary>
	/// Starts the next frame.
	/// </summary>
	/// <param name="changed">What is different from the frame before.</param>
	/// <param name="rect">What has to be written: everything that has changed since this memory was used the last time.</param>
	/// <returns>The pixels of the whole frame: BGRA with straight alpha, rows from top to bottom without gaps.</returns>
	public byte* Begin(FrameRect changed, out FrameRect rect)
	{
		ObjectDisposedException.ThrowIf(_header == null, this);

		changed = changed.Clamp(Width, Height);

		// Every slot misses this change now, also the one that gets written: it is two or three frames behind
		for (int i = 0; i < _stale.Length; i++)
		{
			_stale[i] = FrameRect.Union(_stale[i], changed);
		}

		// The same for a reader, whatever frame it has taken last. Entries that are not used yet don't matter.
		for (int i = 0; i < _history.Length; i++)
		{
			_history[i].Changed = FrameRect.Union(_history[i].Changed, changed);
		}

		// Two of the three slots can be in use: the one with the newest frame, the reader may take it at any moment,
		// and the one the reader has claimed. That is an older frame if it is still busy with it. So one is always free.
		long published = _header->Published;
		int publishedSlot = published == 0 ? -1 : (int)(published & 0xFF);

		// The reader can only claim the newest frame, never a free slot. If it does that right now, the slot found here stays free.
		// Nonsense in this field leads to a slot that is in use at worst, not outside of the memory.
		int readSlot = Volatile.Read(ref _header->Reading) - 1;
		_slot = 0;
		while (_slot == publishedSlot || _slot == readSlot)
		{
			_slot++;
		}

		// The caller only has to write what this slot misses, afterwards it is complete
		rect = _stale[_slot];
		_stale[_slot] = default;
		return (byte*)_header + SharedFrameHeader._pixelsOffset + (_slot * SharedFrameHeader.GetFrameSize(Width, Height));
	}

	/// <summary>
	/// Hands the frame over that was started with <see cref="Begin"/>.
	/// </summary>
	public void Publish()
	{
		ObjectDisposedException.ThrowIf(_header == null, this);
		if (_slot < 0)
		{
			throw new InvalidOperationException("No frame was started");
		}

		// Numbers start at 1 and only go up, 0 means that there is no frame
		long frame = ++_frame;

		// Tell the reader what it has to copy into its texture. It has the frame it acknowledged, or a newer one by now, and may have
		// skipped frames since then: it needs everything that has changed after that frame. If the frame is too old to be in the history,
		// or there is none yet, it needs the whole frame.
		long acked = Volatile.Read(ref _header->Acked);
		FrameRect upload = new(0, 0, Width, Height);
		foreach ((long historyFrame, FrameRect changed) in _history)
		{
			if (historyFrame == acked && acked != 0)
			{
				upload = changed;
			}
		}

		// Nobody reads the entry of this slot yet, it is not published
		SharedFrameSlot* slot = SharedFrameHeader.GetSlot(_header, _slot);
		slot->Frame = frame;
		slot->X = upload.X;
		slot->Y = upload.Y;
		slot->Width = upload.Width;
		slot->Height = upload.Height;

		// Collects the changes after this frame from now on, and replaces the oldest entry
		_history[frame % _historyLength] = (frame, default);

		// One write makes the frame visible, with its number: the reader notices a new frame even in a slot it knows already.
		// Has to be a full barrier, like the claim of the reader: both write their own field and then read the one of the other side,
		// so at least one of them notices the other. Here that is the next Begin, it must see a claim that was made before this write.
		Interlocked.Exchange(ref _header->Published, (frame << 8) | (uint)_slot);
		_slot = -1;
	}

	public void Dispose()
	{
		if (_header == null)
		{
			return;
		}

		// The memory lives on as long as the reader uses it
		SharedFrameNative.UnmapViewOfFile((nint)_header);
		SharedFrameNative.CloseHandle(_mapping);
		_header = null;
	}
}

/// <summary>
/// Side of the plugin: takes the newest frame without ever waiting. The other side is not trusted, everything it writes is checked.
/// </summary>
public sealed unsafe class SharedFrameReader : IDisposable
{
	private const int _maxAttempts = 3;

	private readonly nint _mapping;
	private SharedFrameHeader* _header;
	private long _taken;
	private long _pending;
	private bool _hasFrame;

	private SharedFrameReader(nint mapping, SharedFrameHeader* header, int width, int height)
	{
		_mapping = mapping;
		_header = header;
		Width = width;
		Height = height;
	}

	public int Width { get; }
	public int Height { get; }

	/// <summary>Number of the last frame that was taken, they only go up.</summary>
	public long Frame => _taken >> 8;

	/// <summary>
	/// Opens the memory of a writer.
	/// </summary>
	/// <param name="process">Handle of the process with the writer.</param>
	/// <param name="handle">Handle of the memory in that process.</param>
	/// <param name="id">ID of the memory, the handle may already belong to something else.</param>
	public static SharedFrameReader Open(nint process, nint handle, ulong id)
	{
		if (SharedFrameNative.DuplicateHandle(process, handle, SharedFrameNative.GetCurrentProcess(), out nint mapping, 0, 0, SharedFrameNative._duplicateSameAccess) == 0)
		{
			throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not get the shared memory of the renderer");
		}

		nint view = SharedFrameNative.MapViewOfFile(mapping, SharedFrameNative._fileMapReadWrite, 0, 0, 0);
		if (view == 0)
		{
			int error = Marshal.GetLastPInvokeError();
			SharedFrameNative.CloseHandle(mapping);
			throw new Win32Exception(error, "Could not map the shared memory of the renderer");
		}

		try
		{
			SharedFrameNative.MemoryBasicInformation info;
			if (SharedFrameNative.VirtualQuery(view, &info, (nuint)sizeof(SharedFrameNative.MemoryBasicInformation)) == 0 || info.RegionSize < SharedFrameHeader._pixelsOffset)
			{
				throw new InvalidDataException("The shared memory of the renderer is too small");
			}

			// Read once, it could change at any time
			SharedFrameHeader* header = (SharedFrameHeader*)view;
			int width = header->Width;
			int height = header->Height;
			if (header->Magic != SharedFrameHeader._magic || header->Version != SharedFrameHeader._version || header->Id != id)
			{
				throw new InvalidDataException("The shared memory of the renderer belongs to something else");
			}

			if (!SharedFrameHeader.IsValidSize(width, height) || (ulong)SharedFrameHeader.GetSize(width, height) > info.RegionSize)
			{
				throw new InvalidDataException($"The shared memory of the renderer is too small for {width}x{height}");
			}

			return new SharedFrameReader(mapping, header, width, height);
		}
		catch
		{
			SharedFrameNative.UnmapViewOfFile(view);
			SharedFrameNative.CloseHandle(mapping);
			throw;
		}
	}

	/// <summary>
	/// Takes the newest frame, if there is one that wasn't taken yet. It doesn't change until <see cref="Release"/> is called.
	/// </summary>
	/// <param name="pixels">The pixels of the whole frame, see <see cref="SharedFrameWriter.Begin"/>.</param>
	/// <param name="rect">The part that is different from the frame that was taken before.</param>
	public bool TryTake(out byte* pixels, out FrameRect rect)
	{
		pixels = null;
		rect = default;
		if (_header == null)
		{
			return false;
		}

		// The writer can publish a newer frame at any moment. So a frame is taken in three steps: look where the newest one is,
		// claim its slot, look again. If it is still the newest one, the writer sees the claim before it needs a slot the next time.
		for (int attempt = 0; attempt < _maxAttempts; attempt++)
		{
			// Number of the frame * 256 + its slot
			long published = Volatile.Read(ref _header->Published);
			int slot = (int)(published & 0xFF);

			// No frame yet, the one we already have, or nonsense from the other side
			if (published <= 0 || published == _taken || slot >= SharedFrameHeader._slotCount)
			{
				break;
			}

			// Has to be a full barrier, like Publish of the writer: both write their own field and then read the one of the other side,
			// so at least one of them notices the other
			Interlocked.Exchange(ref _header->Reading, slot + 1);

			// A newer frame was published meanwhile. The writer may not have seen the claim and already uses this slot again, take the newer one.
			if (Volatile.Read(ref _header->Published) != published)
			{
				continue;
			}

			// The slot is ours until Release. Its entry is copied once and checked, the other side could change it at any time.
			SharedFrameSlot info = *SharedFrameHeader.GetSlot(_header, slot);

			// The changes are only enough for a texture that has the frame before, a new one needs everything
			rect = _hasFrame ? new FrameRect(info.X, info.Y, info.Width, info.Height).Clamp(Width, Height) : new FrameRect(0, 0, Width, Height);
			pixels = (byte*)_header + SharedFrameHeader._pixelsOffset + (slot * SharedFrameHeader.GetFrameSize(Width, Height));
			_pending = published;
			return true;
		}

		// Nothing was taken, e.g. because the writer was faster every time. The game doesn't wait, the next call tries again.
		// The claim of the last attempt must not block the slot.
		Volatile.Write(ref _header->Reading, 0);
		return false;
	}

	/// <summary>
	/// Gives the frame back that was taken with <see cref="TryTake"/>.
	/// </summary>
	public void Release()
	{
		if (_header == null || _pending == 0)
		{
			return;
		}

		_taken = _pending;
		_pending = 0;
		_hasFrame = true;
		Volatile.Write(ref _header->Acked, _taken >> 8);
		Volatile.Write(ref _header->Reading, 0);
	}

	public void Dispose()
	{
		if (_header == null)
		{
			return;
		}

		SharedFrameNative.UnmapViewOfFile((nint)_header);
		SharedFrameNative.CloseHandle(_mapping);
		_header = null;
	}
}
