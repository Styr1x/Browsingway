using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Browsingway.Common;

/// <summary>
/// Chromium paints with premultiplied alpha: 50% white is stored as 50% gray. ImGui expects straight alpha and would apply
/// the transparency twice, everything half transparent would be too dark.
/// </summary>
public static class StraightAlpha
{
	private const uint _alphaMask = 0xFF000000;

	/// <summary>
	/// Converts pixels with 4 bytes each, alpha is the last one.
	/// </summary>
	public static void Convert(ReadOnlySpan<uint> premultiplied, Span<uint> straight)
	{
		int i = 0;
		if (Vector256.IsHardwareAccelerated)
		{
			ref uint source = ref MemoryMarshal.GetReference(premultiplied);
			ref uint destination = ref MemoryMarshal.GetReference(straight[..premultiplied.Length]);
			for (; i <= premultiplied.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
			{
				Vector256<uint> pixels = Vector256.LoadUnsafe(ref source, (nuint)i);
				Vector256<uint> alpha = pixels & Vector256.Create(_alphaMask);

				// Most pixels are completely opaque or completely transparent
				bool isUnchanged = Vector256.EqualsAll(alpha, Vector256.Create(_alphaMask)) || Vector256.EqualsAll(pixels, Vector256<uint>.Zero);
				(isUnchanged ? pixels : Convert(pixels, alpha)).StoreUnsafe(ref destination, (nuint)i);
			}
		}

		for (; i < premultiplied.Length; i++)
		{
			straight[i] = Convert(premultiplied[i]);
		}
	}

	private static Vector256<uint> Convert(Vector256<uint> pixels, Vector256<uint> alpha)
	{
		// Max: avoids a division by zero, the colors are zero as well then
		Vector256<float> factor = Vector256.Create(255f) / Vector256.Max(Vector256.ConvertToSingle((alpha >>> 24).AsInt32()), Vector256<float>.One);
		return alpha | ConvertChannel(pixels, 0, factor) | ConvertChannel(pixels, 8, factor) | ConvertChannel(pixels, 16, factor);
	}

	private static Vector256<uint> ConvertChannel(Vector256<uint> pixels, int shift, Vector256<float> factor)
	{
		Vector256<int> value = ((pixels >>> shift) & Vector256.Create(0xFFu)).AsInt32();
		Vector256<float> result = Vector256.Min((Vector256.ConvertToSingle(value) * factor) + Vector256.Create(0.5f), Vector256.Create(255f));
		return Vector256.ConvertToInt32(result).AsUInt32() << shift;
	}

	private static uint Convert(uint pixel)
	{
		uint alpha = pixel >> 24;
		if (alpha is 0 or 255)
		{
			return pixel;
		}

		float factor = 255f / alpha;
		return (pixel & _alphaMask) | ConvertChannel(0) | ConvertChannel(8) | ConvertChannel(16);

		uint ConvertChannel(int shift) => (uint)Math.Min((((pixel >> shift) & 0xFF) * factor) + 0.5f, 255f) << shift;
	}
}