using System.Drawing;
using System.Drawing.Drawing2D;

namespace Browsingway.Dev.Host;

/// <summary>
/// Takes the place of the game world, to see what is transparent.
/// </summary>
internal static class Backdrop
{
	private const int _width = 1920;
	private const int _height = 1080;

	// From the back to the front
	private static readonly (float Y, float Size, Color Color)[] _hills =
	[
		(0.655f, 0.094f, Color.FromArgb(94, 66, 112)),
		(0.745f, 0.078f, Color.FromArgb(62, 50, 92)),
		(0.840f, 0.061f, Color.FromArgb(36, 34, 66)),
		(0.928f, 0.036f, Color.FromArgb(18, 20, 42))
	];

	public static Bitmap Create()
	{
		// Always the same picture, it depends on the order of the calls
		Random random = new(14);
		Bitmap image = new(_width, _height);
		using Graphics graphics = Graphics.FromImage(image);
		graphics.SmoothingMode = SmoothingMode.AntiAlias;

		DrawSky(graphics);
		DrawStars(graphics, random);
		DrawMoon(graphics, new PointF(_width * 0.294f, _height * 0.189f), _height * 0.051f);
		for (int i = 0; i < _hills.Length; i++)
		{
			DrawHills(graphics, random, i);
		}

		return image;
	}

	private static void DrawSky(Graphics graphics)
	{
		using LinearGradientBrush brush = new(new Rectangle(0, 0, _width, _height), Color.Black, Color.Black, LinearGradientMode.Vertical);
		brush.InterpolationColors = new ColorBlend
		{
			Colors = [Color.FromArgb(14, 18, 46), Color.FromArgb(48, 42, 92), Color.FromArgb(150, 82, 120), Color.FromArgb(236, 150, 120), Color.FromArgb(250, 196, 150)],
			Positions = [0, 0.4f, 0.62f, 0.78f, 1]
		};
		graphics.FillRectangle(brush, 0, 0, _width, _height);
	}

	private static void DrawStars(Graphics graphics, Random random)
	{
		for (int i = 0; i < 420; i++)
		{
			float size = (random.NextSingle() * 1.9f) + 0.6f;
			using SolidBrush brush = new(Color.FromArgb(random.Next(50, 220), 255, 250, 235));
			float x = random.NextSingle() * _width;
			float y = MathF.Pow(random.NextSingle(), 1.6f) * _height * 0.5f; // more of them at the top
			graphics.FillEllipse(brush, x, y, size, size);
		}
	}

	private static void DrawMoon(Graphics graphics, PointF center, float radius)
	{
		RectangleF Circle(float r) => new(center.X - r, center.Y - r, 2 * r, 2 * r);

		using GraphicsPath path = new();
		path.AddEllipse(Circle(radius * 7));
		using PathGradientBrush glow = new(path);
		glow.CenterColor = Color.FromArgb(120, 255, 235, 215);
		glow.SurroundColors = [Color.FromArgb(0, 255, 235, 215)];
		glow.SetSigmaBellShape(1, 0.9f);
		graphics.FillPath(glow, path);

		using SolidBrush brush = new(Color.FromArgb(255, 240, 220));
		graphics.FillEllipse(brush, Circle(radius));
	}

	private static void DrawHills(Graphics graphics, Random random, int index)
	{
		(float y, float size, Color color) = _hills[index];
		float[] phases = [.. Enumerable.Range(0, 8).Select(_ => random.NextSingle() * MathF.Tau)];
		List<PointF> points = [new(0, _height)];
		for (int x = 0; x <= _width; x += 4)
		{
			float position = x / (float)_width * MathF.Tau * (1.1f + (0.35f * index));
			float waves = Enumerable.Range(1, 7).Sum(i => MathF.Sin((position * i) + phases[i]) / MathF.Pow(i, 1.3f));
			points.Add(new PointF(x, _height * (y + (size * waves))));
		}

		points.Add(new PointF(_width, _height));
		using SolidBrush brush = new(color);
		graphics.FillPolygon(brush, [.. points]);
	}
}
