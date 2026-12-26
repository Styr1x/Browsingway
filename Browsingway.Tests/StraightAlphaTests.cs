using Browsingway.Common;

namespace Browsingway.Tests;

public class StraightAlphaTests
{
	[Theory]
	[InlineData(0x80808080, 0x80FFFFFF)] // 50% white
	[InlineData(0x40400000, 0x40FF0000)] // 25% red
	[InlineData(0x80000000, 0x80000000)] // 50% black
	[InlineData(0xFF123456, 0xFF123456)]
	[InlineData(0x00000000, 0x00000000)]
	public void ColorsAreRestored(uint premultiplied, uint expected)
	{
		// More than 8 pixels: covers the fast path and the rest
		uint[] result = new uint[11];

		StraightAlpha.Convert(Enumerable.Repeat(premultiplied, result.Length).ToArray(), result);

		Assert.All(result, pixel => Assert.Equal($"{expected:X8}", $"{pixel:X8}"));
	}

	/// <summary>
	/// Blending the result has to look like what Chromium has painted.
	/// </summary>
	[Fact]
	public void EveryColorLooksLikeBefore()
	{
		uint[] pixels = (from alpha in Enumerable.Range(0, 256) from color in Enumerable.Range(0, alpha + 1) select ((uint)alpha << 24) | ((uint)color << 16) | (uint)(alpha - color)).ToArray();
		uint[] result = new uint[pixels.Length];

		StraightAlpha.Convert(pixels, result);

		for (int i = 0; i < pixels.Length; i++)
		{
			uint alpha = pixels[i] >> 24;
			Assert.Equal(alpha, result[i] >> 24);
			foreach (int shift in new[] { 0, 8, 16 })
			{
				double blended = ((result[i] >> shift) & 0xFF) * alpha / 255.0;
				Assert.InRange(blended, ((pixels[i] >> shift) & 0xFF) - 0.51, ((pixels[i] >> shift) & 0xFF) + 0.51);
			}
		}
	}
}