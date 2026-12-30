using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Browsingway;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
	// Current version of the configuration schema
	private const int _currentVersion = 1;

	/// <summary>Storage of the browser window.</summary>
	public const string BrowserStorageName = "Browser Tab";

	public int Version { get; set; }

	/// <summary>The settings come from 1.x and the user hasn't closed the notice about the changes yet.</summary>
	public bool IsUpdateNoticePending { get; set; }

	// General
	public RenderingBackend Backend { get; set; } = RenderingBackend.CEF;
	public FrameTransportSetting FrameTransport { get; set; } = FrameTransportSetting.Auto;

	// Browser
	public bool OpenLinksFromChat { get; set; }
	public string BrowserStartPage { get; set; } = "about:blank";
	public bool OnlyAllowedSites { get; set; }
	public List<string> AllowedSites { get; init; } = [];

	// Other plugins that asked to show web content
	public List<PluginPermission> PluginPermissions { get; init; } = [];

	// legacy config, import only
	public List<InlayConfiguration> Inlays { get; init; } = [];
	public List<OverlayConfiguration> Overlays { get; init; } = [];

	/// <summary>
	/// Defines all configuration migrations in order.
	/// Each migration transforms from version n to version n+1.
	/// </summary>
	private static readonly Dictionary<int, Func<Configuration, bool>> _migrations = new()
	{
		// Version 0 -> 1: Migrate Inlays to Overlays, add Position enum, percentage-based positioning
		[0] = config => MigrateV0ToV1(config),
		// Future migrations can be added here:
		// [1] = config => MigrateV1ToV2(config),
	};

	/// <summary>
	/// Migrates the configuration to the current version.
	/// Returns true if any migration was performed and config should be saved.
	/// </summary>
	public bool Migrate()
	{
		var migrationPerformed = false;

		// Run all migrations sequentially until we reach the current version
		while (Version < _currentVersion)
		{
			if (_migrations.TryGetValue(Version, out var migration))
			{
				if (migration(this))
				{
					migrationPerformed = true;
				}
			}
			else
			{
				// If no specific migration exists, just bump the version
				Version++;
				migrationPerformed = true;
			}
		}

		return migrationPerformed;
	}

	/// <summary>
	/// Migration from version 0 to version 1.
	/// - Converts legacy Inlay configurations to Overlay configurations
	/// - Converts Fullscreen bool to Position enum
	/// - Sets up percentage-based positioning defaults
	/// - Keeps the storage, it had the name of the overlay
	/// </summary>
	private static bool MigrateV0ToV1(Configuration config)
	{
		// Migrate Inlays to Overlays if present
		if (config.Inlays.Count > 0)
		{
			foreach (var inlay in config.Inlays)
			{
				var cfg = new OverlayConfiguration
				{
					Guid = inlay.Guid,
					Name = inlay.Name,
					Url = inlay.Url,
					Zoom = inlay.Zoom,
					Opacity = inlay.Opacity,
					Framerate = inlay.Framerate,
					BaseVisibility = inlay.Disabled ? BaseVisibility.Disabled : (inlay.Hidden ? BaseVisibility.Hidden : BaseVisibility.Visible),
					Locked = inlay.Locked,
					Muted = inlay.Muted,
					TypeThrough = inlay.TypeThrough,
					ClickThrough = inlay.ClickThrough,
					PositionMode = inlay.Fullscreen ? ScreenPositionMode.Fullscreen : ScreenPositionMode.System,
					CustomCss = inlay.CustomCss,
				};

				// Other names never had a usable storage on their own, these get a new one
				if (IsUsableAsStorageName(inlay.Name))
				{
					cfg.StorageName = inlay.Name;
				}

				// None of these rules can start a disabled overlay
				if (inlay.HideOutOfCombat)
				{
					cfg.VisibilityRules.Add(new VisibilityRule {Negated = true, Trigger = VisibilityTrigger.InCombat, Action = VisibilityAction.Hide, DelaySeconds = inlay.HideDelay});
				}

				if (inlay.HideInPvP)
				{
					cfg.VisibilityRules.Add(new VisibilityRule {Trigger = VisibilityTrigger.InPvp, Action = VisibilityAction.Hide});
				}

				if (inlay.ActOptimizations)
				{
					cfg.VisibilityRules.Add(new VisibilityRule {Negated = true, Trigger = VisibilityTrigger.ActAvailable, Action = VisibilityAction.Disable});
				}

				config.Overlays.Add(cfg);
			}

			config.Inlays.Clear();
		}

		config.Version = 1;
		return true;
	}

	private static bool IsUsableAsStorageName(string name)
	{
		return !string.IsNullOrWhiteSpace(name)
			&& name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
			&& !name.StartsWith('.') // web contents of plugins
			&& !name.Equals(BrowserStorageName, StringComparison.OrdinalIgnoreCase);
	}
}

/// <summary>
/// Answer of the user whether another plugin may show web content.
/// </summary>
[Serializable]
internal sealed class PluginPermission
{
	public string InternalName { get; init; } = "";
	public string Name { get; set; } = "";
	public bool IsAllowed { get; set; }
}

/// <summary>
/// Legacy configuration, only used for importing old config files
/// </summary>
[Serializable]
#pragma warning disable 0649
internal sealed class InlayConfiguration
{
	public Guid Guid = Guid.NewGuid();
	public string Name = "New overlay";
	public string Url = "about:blank";

	// Rendering
	public float Zoom = 100f;
	public float Opacity = 100f;
	public int Framerate = 60;

	// Behavior flags
	public bool Disabled;
	public bool Hidden;
	public bool Locked;
	public bool Muted;
	public bool TypeThrough;
	public bool ClickThrough;
	public bool Fullscreen;

	// Combat/PvP visibility
	public bool ActOptimizations;
	public bool HideOutOfCombat;
	public bool HideInPvP;
	public int HideDelay;

	// Advanced
	public string CustomCss = "";
}
#pragma warning restore

// The names of all enums below are stored in the settings, renaming them breaks existing files. The order doesn't matter.

[JsonConverter(typeof(StringEnumConverter))]
public enum VisibilityTrigger
{
	ActAvailable,
	InCombat,
	InPvp,
	InDuty,
	LoggedIn
}

[JsonConverter(typeof(StringEnumConverter))]
public enum VisibilityAction
{
	Hide,
	Disable,
	Enable,
	Show
}

[JsonConverter(typeof(StringEnumConverter))]
public enum RenderingBackend
{
	CEF
}

/// <summary>
/// How the frame data gets from the render process to the game, see <see cref="Common.Ipc.FrameTransport"/>.
/// </summary>
[JsonConverter(typeof(StringEnumConverter))]
public enum FrameTransportSetting
{
	/// <summary>Shared textures if they work on this system, shared memory otherwise.</summary>
	Auto,
	SharedTexture,
	SharedMemory
}

[JsonConverter(typeof(StringEnumConverter))]
public enum BaseVisibility
{
	Visible,
	Hidden,
	Disabled
}

[JsonConverter(typeof(StringEnumConverter))]
public enum ScreenPositionMode
{
	System,
	Fullscreen,
	TopLeft,
	Top,
	TopRight,
	CenterLeft,
	Center,
	CenterRight,
	BottomLeft,
	BottomCenter,
	BottomRight
}

[Serializable]
public sealed class VisibilityRule
{
	public bool Enabled = true;
	public bool Negated;
	public VisibilityTrigger Trigger;
	public VisibilityAction Action;
	public int DelaySeconds;
}

/// <summary>
/// Configuration for a single overlay.
/// Note: Fields are used instead of properties because ImGui bindings require ref parameters.
/// </summary>
[Serializable]
internal sealed class OverlayConfiguration
{
	public Guid Guid = Guid.NewGuid();
	public string Name = "New overlay";
	public string Url = "about:blank";

	/// <summary>Directory with cookies, logins and settings of the page. Never changes, otherwise all of that is lost.</summary>
	public string StorageName = Guid.NewGuid().ToString("N");

	// Rendering
	public float Zoom = 100f;
	public float Opacity = 100f;
	public int Framerate = 60;

	// Behavior flags
	public BaseVisibility BaseVisibility;
	public bool Locked;
	public bool Muted;
	public bool TypeThrough;
	public bool ClickThrough;

	// Positioning
	public ScreenPositionMode PositionMode = ScreenPositionMode.System;
	/// <summary>X offset from anchor point as percentage of screen width (-100 to +100)</summary>
	public float PositionX;
	/// <summary>Y offset from anchor point as percentage of screen height (-100 to +100)</summary>
	public float PositionY;
	/// <summary>Overlay width as percentage of screen width (0 to 100)</summary>
	public float PositionWidth = 50f;
	/// <summary>Overlay height as percentage of screen height (0 to 100)</summary>
	public float PositionHeight = 50f;

	// Advanced
	public string CustomCss = "";
	public string CustomJs = "";

	public List<VisibilityRule> VisibilityRules = [];
}