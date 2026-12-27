using BrowsingwayApi;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Browsingway.SamplePlugin.Examples;

/// <summary>
/// The free way: the picture of a page is a normal texture, you can draw it wherever and in whatever shape you like.
/// </summary>
internal sealed class TextureExample(BrowsingwayClient client, BrowsingwayPage website) : IExample
{
	private const string _hudHtml =
		"""
		<style>
			body { margin: 0; height: 100vh; display: flex; align-items: center; justify-content: center; font: bold 28px sans-serif; color: white; }
			div { padding: 12px 28px; border-radius: 40px; background: rgba(20, 30, 60, 0.6); animation: glow 2s infinite alternate; }
			@keyframes glow { to { box-shadow: 0 0 24px #6cf; } }
		</style>
		<div></div>
		<script>
			function update() { document.querySelector("div").textContent = new Date().toLocaleTimeString(); }
			update();
			setInterval(update, 200);
		</script>
		""";

	private BrowsingwayPage? _hud;
	private bool _isHudVisible;
	private bool _isRotating = true;
	private float _angle = -8;
	private float _opacity = 100;
	private bool _isMouseInside;

	public string Name => "Free drawing";
	public string Description => "The website of the first tab again, but this time it is only a texture. It still reacts to the mouse, try to scroll or to click a link.";

	public void Draw()
	{
		if (ImGui.Checkbox("Show a clock at the top of the screen, without any window", ref _isHudVisible) && _isHudVisible)
		{
			_hud ??= client.CreatePage(new PageOptions { Html = _hudHtml, Width = 500, Height = 160 });
		}

		ImGui.Checkbox("Rotate", ref _isRotating);
		ImGui.SameLine();
		ImGui.SetNextItemWidth(150);
		ImGui.SliderFloat("Angle", ref _angle, -180, 180, "%.0f");
		ImGui.SameLine();
		ImGui.SetNextItemWidth(150);
		ImGui.SliderFloat("Opacity", ref _opacity, 0, 100, "%.0f%%");

		if (website.GetTexture() is not { } texture) return;

		// Fits into the window, even if it is rotated
		Vector2 available = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
		float scale = MathF.Min(available.X, available.Y) / texture.Size.Length();
		Vector2 center = ImGui.GetCursorScreenPos() + available / 2;
		if (_isRotating) _angle = (_angle + ImGui.GetIO().DeltaTime * 10 + 180) % 360 - 180;

		Matrix3x2 toScreen = Matrix3x2.CreateTranslation(-texture.Size / 2) * Matrix3x2.CreateScale(scale)
			* Matrix3x2.CreateRotation(float.DegreesToRadians(_angle)) * Matrix3x2.CreateTranslation(center);
		ImGui.GetWindowDrawList().AddImageQuad(texture.Handle,
			Vector2.Transform(Vector2.Zero, toScreen),
			Vector2.Transform(texture.Size with { Y = 0 }, toScreen),
			Vector2.Transform(texture.Size, toScreen),
			Vector2.Transform(texture.Size with { X = 0 }, toScreen),
			Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY,
			ImGui.GetColorU32(new Vector4(1, 1, 1, _opacity / 100)));

		// Dragging moves the window without it
		ImGui.InvisibleButton("Page", available);
		SendMouse(toScreen, texture.Size, ImGui.IsItemHovered());
	}

	public void DrawOutside()
	{
		if (!_isHudVisible || _hud?.GetTexture() is not { } texture) return;

		ImGuiViewportPtr screen = ImGui.GetMainViewport();
		Vector2 position = screen.Pos + new Vector2((screen.Size.X - texture.Size.X) / 2, 20);
		ImGui.GetBackgroundDrawList().AddImage(texture.Handle, position, position + texture.Size);
	}

	/// <summary>
	/// Converts the mouse position back to the page.
	/// </summary>
	private void SendMouse(Matrix3x2 toScreen, Vector2 size, bool isHovered)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		Matrix3x2.Invert(toScreen, out Matrix3x2 toPage);
		Vector2 position = Vector2.Transform(io.MousePos, toPage);
		if (!isHovered || position.X < 0 || position.Y < 0 || position.X >= size.X || position.Y >= size.Y)
		{
			if (_isMouseInside) website.MouseLeave();
			_isMouseInside = false;
			return;
		}

		_isMouseInside = true;
		website.MouseMove(position);
		if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) website.MouseDown(position);
		if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) website.MouseUp(position);
		if (io.MouseWheel != 0) website.MouseWheel(position, new Vector2(0, io.MouseWheel));
		if (website.Cursor == "pointer") ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
	}
}