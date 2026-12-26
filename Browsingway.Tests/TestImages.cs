namespace Browsingway.Tests;

/// <summary>
/// The same red square in different formats.
/// </summary>
internal static class TestImages
{
	public const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAGUlEQVR42mP4z8DwnxLMMGrAqAGjBgwXAwAwxP4QisZM5QAAAABJRU5ErkJggg==";

	public static readonly byte[] Png = Convert.FromBase64String(PngBase64);

	public static readonly byte[] Ico = Convert.FromBase64String("AAABAAEAEBAAAAEAIABSAAAAFgAAAIlQTkcNChoKAAAADUlIRFIAAAAQAAAAEAgGAAAAH/P/YQAAABlJREFUeNpj+M/A8J8SzDBqwKgBowYMFwMAMMT+EIrGTOUAAAAASUVORK5CYII=");

	public static readonly byte[] Svg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><rect width='10' height='10' fill='#f00'/></svg>"u8.ToArray();
}
