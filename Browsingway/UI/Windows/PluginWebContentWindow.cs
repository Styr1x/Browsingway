using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using System.Numerics;

namespace Browsingway.UI.Windows;

/// <summary>
/// Window for the web content of another plugin, works like the overlays of the user.
/// </summary>
internal sealed class PluginWebContentWindow : OverlayWindow
{
	private readonly PluginWebContent _webContent;
	private readonly OverlayConfiguration _config;
	private readonly bool _isPositionSaved;

	/// <param name="windowId">ImGui remembers the position with it, null if there is no ID that stays the same.</param>
	public PluginWebContentWindow(ServiceContainer services, RenderProcessManager renderProcessManager, PluginWebContent webContent, PluginWebContentWindowOptions options, string pluginDir, string? windowId)
		: this(services, renderProcessManager, webContent, CreateConfig(webContent), options, pluginDir, windowId)
	{
	}

	private PluginWebContentWindow(ServiceContainer services, RenderProcessManager renderProcessManager, PluginWebContent webContent, OverlayConfiguration config, PluginWebContentWindowOptions options,
		string pluginDir, string? windowId)
		: base(services, renderProcessManager, config, pluginDir, webContent.OnWindowResized, windowId)
	{
		_webContent = webContent;
		_config = config;
		_isPositionSaved = windowId != null;
		WindowId = windowId;

		// Only used for the first time, the user can move it afterwards
		if (options.Placement == WindowPlacement.Free)
		{
			if (options.X != null || options.Y != null) Position = new Vector2(options.X ?? 0, options.Y ?? 0);
			Size = new Vector2(options.Width ?? webContent.Options.Width, options.Height ?? webContent.Options.Height) / ImGuiHelpers.GlobalScale;
		}

		Apply(options);
	}

	public string? WindowId { get; }

	public void Apply(PluginWebContentWindowOptions options)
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
		_webContent.MarkUsed();
		base.Draw();
	}

	private static OverlayConfiguration CreateConfig(PluginWebContent webContent) => new() { Guid = webContent.Id, Name = webContent.Options.Name };
}