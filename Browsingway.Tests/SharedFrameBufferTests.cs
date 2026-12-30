using Browsingway.Common;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;

namespace Browsingway.Tests;

/// <summary>
/// The frame data in shared memory, without the renderer.
/// </summary>
public sealed unsafe class SharedFrameBufferTests : IDisposable
{
	private const int _width = 64;
	private const int _height = 48;
	private static readonly FrameRect _everything = new(0, 0, _width, _height);

	private readonly SharedFrameWriter _writer = new(_width, _height);
	private readonly SharedFrameReader _reader;

	// What the page looks like, and what the game shows
	private readonly uint[] _page = new uint[_width * _height];
	private readonly uint[] _texture = new uint[_width * _height];
	private volatile bool _isRendererDone;

	public SharedFrameBufferTests()
	{
		_reader = Open(_writer.Handle, _writer.Id);
	}

	public void Dispose()
	{
		_reader.Dispose();
		_writer.Dispose();
	}

	[Fact]
	public void FirstFrameIsTakenCompletely()
	{
		Assert.Null(Take());

		Paint(new FrameRect(10, 10, 5, 5), 1);

		Assert.Equal(_everything, Take());
		Assert.Equal(_page, _texture);
		Assert.Null(Take());
	}

	[Fact]
	public void OnlyChangesAreTaken()
	{
		Paint(_everything, 1);
		Take();

		FrameRect changed = new(20, 8, 12, 30);
		Paint(changed, 2);

		Assert.Equal(changed, Take());
		Assert.Equal(_page, _texture);
	}

	[Fact]
	public void SkippedFramesAreIncluded()
	{
		Paint(_everything, 1);
		Take();

		// More frames than memory for them, so every part of it gets used again
		for (uint i = 0; i < 5; i++)
		{
			Paint(new FrameRect(4 + ((int)i * 10), 6, 3, 3 + (int)i), 2 + i);
		}

		Assert.Equal(new FrameRect(4, 6, 43, 7), Take());
		Assert.Equal(_page, _texture);
	}

	[Fact]
	public void EverythingIsTakenAfterALongPause()
	{
		Paint(_everything, 1);
		Take();

		for (uint i = 0; i < 30; i++)
		{
			Paint(new FrameRect((int)i, (int)i, 2, 2), 2 + i);
		}

		Assert.Equal(_everything, Take());
		Assert.Equal(_page, _texture);
	}

	[Fact]
	public void FrameInUseIsNotOverwritten()
	{
		Paint(_everything, 1);
		Assert.True(_reader.TryTake(out byte* pixels, out _));

		for (uint i = 0; i < 10; i++)
		{
			Paint(_everything, 2 + i);
		}

		Assert.All(new ReadOnlySpan<uint>(pixels, _page.Length).ToArray(), pixel => Assert.Equal(1u, pixel));
		_reader.Release();

		Take();
		Assert.Equal(_page, _texture);
	}

	/// <summary>
	/// E.g. the texture of the game had to be created again.
	/// </summary>
	[Fact]
	public void NewReaderStartsWithEverything()
	{
		Paint(_everything, 1);
		Take();
		Paint(new FrameRect(1, 1, 2, 2), 2);
		Array.Clear(_texture);

		using SharedFrameReader second = Open(_writer.Handle, _writer.Id);
		Assert.Equal(_everything, Take(second));
		Assert.Equal(_page, _texture);
	}

	[Fact]
	public void ChangesOutsideOfTheFrameAreIgnored()
	{
		Paint(_everything, 1);
		Take();

		Paint(new FrameRect(-10, 40, 30, 100), 2, new FrameRect(0, 40, 20, 8));

		Assert.Equal(new FrameRect(0, 40, 20, 8), Take());
		Assert.Equal(_page, _texture);
	}

	/// <summary>
	/// The renderer closes its memory when the size changes, the message with the handle can arrive later.
	/// </summary>
	[Fact]
	public void HandleOfSomethingElseIsRejected()
	{
		using SharedFrameWriter other = new(_width, _height);
		using EventWaitHandle noMemory = new(false, EventResetMode.ManualReset);

		Assert.Throws<InvalidDataException>(() => Open(other.Handle, _writer.Id));
		Assert.Throws<Win32Exception>(() => Open(noMemory.SafeWaitHandle.DangerousGetHandle(), _writer.Id));
		Assert.Throws<Win32Exception>(() => Open(0x7FFFFFF0, _writer.Id));
	}

	/// <summary>
	/// A website that took over the renderer must not get any further.
	/// </summary>
	[Fact]
	public void WrongDataOfTheWriterIsHarmless()
	{
		const ulong Id = 42;
		const int FrameSize = _width * _height * 4;
		using MemoryMappedFile memory = MemoryMappedFile.CreateNew(null, 128 + (3 * FrameSize));
		using MemoryMappedViewAccessor header = memory.CreateViewAccessor();
		nint handle = memory.SafeMemoryMappedFileHandle.DangerousGetHandle();
		void WriteHeader(int width, int height)
		{
			header.Write(0, 0x42465742u);
			header.Write(4, 1);
			header.Write(8, Id);
			header.Write(16, width);
			header.Write(20, height);
		}

		void Publish(long frame, int slot, FrameRect rect)
		{
			if (slot < 3)
			{
				int offset = 48 + (slot * 24);
				header.Write(offset, frame);
				header.Write(offset + 8, rect.X);
				header.Write(offset + 12, rect.Y);
				header.Write(offset + 16, rect.Width);
				header.Write(offset + 20, rect.Height);
			}

			header.Write(24, (frame << 8) | (uint)slot);
		}

		// More pixels than there is memory
		foreach ((int width, int height) in new[] { (_width, _height + 20), (100000, 100000), (0, 10), (-1, -1), (int.MaxValue, int.MaxValue) })
		{
			WriteHeader(width, height);
			Assert.Throws<InvalidDataException>(() => Open(handle, Id));
		}

		WriteHeader(_width, _height);
		using SharedFrameReader reader = Open(handle, Id);

		// The size can't be changed afterwards
		WriteHeader(10000, 10000);
		Publish(1, 0, _everything);
		Assert.Equal(_everything, Take(reader));

		Publish(2, 1, new FrameRect(-5, int.MaxValue, int.MaxValue, int.MaxValue));
		Assert.Equal(new FrameRect(0, _height, _width, 0), Take(reader));
		Publish(3, 2, new FrameRect(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue));
		Assert.True(Take(reader)!.Value.IsEmpty);
		Publish(4, 0, new FrameRect(60, 40, 1000, 1000));
		Assert.Equal(new FrameRect(60, 40, 4, 8), Take(reader));

		Publish(5, 3, _everything);
		Assert.Null(Take(reader));
		Publish(6, 255, _everything);
		Assert.Null(Take(reader));
		header.Write(24, -1L);
		Assert.Null(Take(reader));
	}

	/// <summary>
	/// The renderer paints as fast as it can while the game takes the frames. Depends on timing: a failure is a real bug, but a pass is no proof.
	/// </summary>
	[Fact]
	public void GameNeverSeesHalfPaintedFrames()
	{
		const int Frames = 30000;
		ConcurrentDictionary<long, ulong> expected = new();

		Thread renderer = new(() =>
		{
			Random random = new(1);
			for (uint frame = 1; frame <= Frames; frame++)
			{
				int x = random.Next(_width);
				int y = random.Next(_height);
				FrameRect changed = new(x, y, random.Next(1, _width - x + 1), random.Next(1, _height - y + 1));
				Fill(_page, changed, frame);
				expected[frame] = Hash(_page);

				uint* pixels = (uint*)_writer.Begin(changed, out FrameRect rect);
				Copy(_page, new Span<uint>(pixels, _page.Length), rect);
				_writer.Publish();
				if (frame % 64 == 0) Thread.Yield();
			}

			_isRendererDone = true;
		});
		renderer.Start();

		int taken = 0;
		List<string> errors = [];
		while (errors.Count < 5)
		{
			bool wasDone = _isRendererDone;
			if (!_reader.TryTake(out byte* pixels, out FrameRect rect))
			{
				if (wasDone) break;
				continue;
			}

			ReadOnlySpan<uint> frame = new(pixels, _texture.Length);
			ulong before = Hash(frame);
			Copy(frame, _texture, rect);
			ulong after = Hash(frame);
			_reader.Release();
			taken++;

			ulong painted = expected[_reader.Frame];
			if (before != painted || after != painted) errors.Add($"Frame {_reader.Frame} was changed while it was in use");
			if (Hash(_texture) != painted) errors.Add($"Frame {_reader.Frame} is wrong after taking over {rect}");
		}

		renderer.Join();
		Assert.Empty(errors);
		Assert.Equal(Frames, _reader.Frame);
		Assert.True(taken > 100, $"Only {taken} frames were taken");
	}

	private static SharedFrameReader Open(nint handle, ulong id)
	{
		using Process process = Process.GetCurrentProcess();
		return SharedFrameReader.Open(process.Handle, handle, id);
	}

	/// <summary>
	/// Paints like the renderer.
	/// </summary>
	/// <param name="visible">The part of the change that is inside of the frame.</param>
	private void Paint(FrameRect changed, uint color, FrameRect? visible = null)
	{
		Fill(_page, visible ?? changed, color);
		uint* pixels = (uint*)_writer.Begin(changed, out FrameRect rect);
		Copy(_page, new Span<uint>(pixels, _page.Length), rect);
		_writer.Publish();
	}

	/// <summary>
	/// Takes the newest frame like the plugin.
	/// </summary>
	/// <returns>What was copied, null if there was no new frame.</returns>
	private FrameRect? Take(SharedFrameReader? reader = null)
	{
		reader ??= _reader;
		if (!reader.TryTake(out byte* pixels, out FrameRect rect))
		{
			return null;
		}

		Copy(new ReadOnlySpan<uint>(pixels, _texture.Length), _texture, rect);
		reader.Release();
		return rect;
	}

	private static void Fill(Span<uint> pixels, FrameRect rect, uint color)
	{
		for (int y = rect.Y; y < rect.Y + rect.Height; y++)
		{
			pixels.Slice((y * _width) + rect.X, rect.Width).Fill(color);
		}
	}

	private static void Copy(ReadOnlySpan<uint> source, Span<uint> destination, FrameRect rect)
	{
		for (int y = rect.Y; y < rect.Y + rect.Height; y++)
		{
			int start = (y * _width) + rect.X;
			source.Slice(start, rect.Width).CopyTo(destination[start..]);
		}
	}

	private static ulong Hash(ReadOnlySpan<uint> pixels)
	{
		ulong hash = 14695981039346656037;
		foreach (uint pixel in pixels)
		{
			hash = (hash ^ pixel) * 1099511628211;
		}

		return hash;
	}
}
