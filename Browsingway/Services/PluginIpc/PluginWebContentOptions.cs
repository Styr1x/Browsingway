namespace Browsingway.Services.PluginIpc;

/// <summary>
/// Options of a web content, see WebContent.Create in IPC_API.md. Exactly one of <see cref="Url"/>, <see cref="Html"/> and
/// <see cref="Folder"/> has to be set.
/// </summary>
internal sealed record PluginWebContentOptions
{
	public string? Url { get; init; }
	public string? Html { get; init; }
	public string? Folder { get; init; }

	public string Name { get; init; } = "";
	public int Width { get; init; } = 800;
	public int Height { get; init; } = 600;
	public float Zoom { get; init; } = 100;
	public int Framerate { get; init; } = 60;
	public bool Muted { get; init; }
	public bool Transparent { get; init; } = true;
	public bool Paused { get; init; }
	public string Css { get; init; } = "";
	public string Js { get; init; } = "";

	/// <summary>Shows it in a window of Browsingway.</summary>
	public PluginWebContentWindowOptions? Window { get; init; }
}

internal enum WindowPlacement
{
	Free,
	Anchored,
	Fullscreen
}

/// <summary>
/// See the window option in IPC_API.md.
/// </summary>
internal sealed record PluginWebContentWindowOptions
{
	public WindowPlacement Placement { get; init; }
	public ScreenPositionMode Anchor { get; init; } = ScreenPositionMode.Center;
	public float? X { get; init; }
	public float? Y { get; init; }
	public float? Width { get; init; }
	public float? Height { get; init; }
	public bool Visible { get; init; } = true;
	public float Opacity { get; init; } = 100;
	public bool Locked { get; init; }
	public bool ClickThrough { get; init; }
	public bool TypeThrough { get; init; }

	/// <summary>
	/// Writes the options to the configuration of an overlay.
	/// </summary>
	public void ApplyTo(OverlayConfiguration config)
	{
		config.PositionMode = Placement switch
		{
			WindowPlacement.Fullscreen => ScreenPositionMode.Fullscreen,
			WindowPlacement.Anchored => Anchor,
			_ => ScreenPositionMode.System
		};
		if (Placement == WindowPlacement.Anchored)
		{
			config.PositionX = X ?? 0;
			config.PositionY = Y ?? 0;
			config.PositionWidth = Width ?? 50;
			config.PositionHeight = Height ?? 50;
		}

		config.BaseVisibility = Visible ? BaseVisibility.Visible : BaseVisibility.Hidden;
		config.Opacity = Opacity;
		config.Locked = Locked;
		config.ClickThrough = ClickThrough;
		config.TypeThrough = TypeThrough;
	}
}