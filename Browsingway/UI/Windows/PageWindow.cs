using Browsingway.Services;
using Browsingway.Services.Pages;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using System.Numerics;

namespace Browsingway.UI.Windows;

/// <summary>
/// Window for a page of another plugin, works like the overlays of the user.
/// </summary>
internal sealed class PageWindow : OverlayWindow
{
	private readonly WebPage _page;
	private readonly OverlayConfiguration _config;
	private readonly bool _isPositionSaved;

	/// <param name="windowId">ImGui remembers the position with it, null if there is no ID that stays the same.</param>
	public PageWindow(ServiceContainer services, RenderProcessManager renderProcessManager, WebPage page, WebPageWindowOptions options, string pluginDir, string? windowId)
		: this(services, renderProcessManager, page, CreateConfig(page), options, pluginDir, windowId)
	{
	}

	private PageWindow(ServiceContainer services, RenderProcessManager renderProcessManager, WebPage page, OverlayConfiguration config, WebPageWindowOptions options,
		string pluginDir, string? windowId)
		: base(services, renderProcessManager, config, pluginDir, page.OnWindowResized, windowId)
	{
		_page = page;
		_config = config;
		_isPositionSaved = windowId != null;
		WindowId = windowId;

		// Only used for the first time, the user can move it afterwards
		if (options.Placement == WindowPlacement.Free)
		{
			if (options.X != null || options.Y != null) Position = new Vector2(options.X ?? 0, options.Y ?? 0);
			Size = new Vector2(options.Width ?? page.Options.Width, options.Height ?? page.Options.Height) / ImGuiHelpers.GlobalScale;
		}

		Apply(options);
	}

	public string? WindowId { get; }

	public void Apply(WebPageWindowOptions options)
	{
		options.ApplyTo(_config);
		// There are no visibility rules, the plugin decides on its own
		UpdateVisibility(new GameEnvironment());
	}

	public override void PreDraw()
	{
		base.PreDraw();
		if (!_isPositionSaved) Flags |= ImGuiWindowFlags.NoSavedSettings;
	}

	public override void Draw()
	{
		_page.MarkUsed();
		base.Draw();
	}

	private static OverlayConfiguration CreateConfig(WebPage page) => new() { Guid = page.Id, Name = page.Options.Name };
}