using Browsingway.Services;
using System.Text.RegularExpressions;

namespace Browsingway.Commands;

/// <summary>
/// Handles overlay-related chat commands.
/// </summary>
internal sealed partial class OverlayCommandHandler
{
	[GeneratedRegex(@"\s+")]
	private static partial Regex WhitespaceRegex();

	private readonly ServiceContainer _services;
	private readonly OverlayManager _overlayManager;
	private readonly Func<Configuration> _getConfig;
	private readonly Action<OverlayConfiguration> _saveConfig;

	public OverlayCommandHandler(
		ServiceContainer services,
		OverlayManager overlayManager,
		Func<Configuration> getConfig,
		Action<OverlayConfiguration> saveConfig)
	{
		_services = services;
		_overlayManager = overlayManager;
		_getConfig = getConfig;
		_saveConfig = saveConfig;
	}

	/// <summary>
	/// Handles overlay commands from chat.
	/// </summary>
	public void Handle(string rawArgs)
	{
		string[] args = rawArgs.Split(null as char[], 3, StringSplitOptions.RemoveEmptyEntries);

		if (args.Length < 2 || (args[1] != "reload" && args.Length < 3))
		{
			_services.Chat.PrintError("Invalid overlay command. Supported syntax: '[overlayCommandName] [setting] [value]'");
			return;
		}

		var config = _getConfig();
		string commandName = args[0];
		var targetConfig = config.Overlays.Find(o =>
			WhitespaceRegex().Replace(o.Name, "").Equals(commandName, StringComparison.OrdinalIgnoreCase));

		if (targetConfig == null)
		{
			_services.Chat.PrintError($"Unknown overlay '{args[0]}'.");
			return;
		}

		bool handled = true;
		bool needsReload = false;

		switch (args[1])
		{
			case "url":
				targetConfig.Url = args[2];
				needsReload = true;
				break;
			case "locked":
				handled = TrySetBoolean(args[2], ref targetConfig.Locked);
				break;
			case "visibility":
				handled = TrySetVisibility(args[2], targetConfig);
				break;
			case "hidden":
				handled = TrySetHidden(args[2], targetConfig);
				break;
			case "disabled":
				handled = TrySetDisabled(args[2], targetConfig);
				break;
			case "typethrough":
				handled = TrySetBoolean(args[2], ref targetConfig.TypeThrough);
				break;
			case "fullscreen":
				handled = TrySetFullscreen(args[2], targetConfig);
				break;
			case "clickthrough":
				handled = TrySetBoolean(args[2], ref targetConfig.ClickThrough);
				break;
			case "muted":
				handled = TrySetBoolean(args[2], ref targetConfig.Muted);
				break;
			case "reload":
				_overlayManager.NavigateOverlay(targetConfig.Guid, targetConfig.Url);
				return; // Don't save for reload
			default:
				_services.Chat.PrintError(
					$"Unknown setting '{args[1]}'. Valid settings are: url,visibility,hidden,disabled,locked,fullscreen,clickthrough,typethrough,muted.");
				return;
		}

		if (handled)
		{
			_saveConfig(targetConfig);

			if (needsReload)
			{
				_overlayManager.NavigateOverlay(targetConfig.Guid, targetConfig.Url);
			}
		}
	}

	private bool TrySetBoolean(string value, ref bool target)
	{
		switch (value)
		{
			case "on":
				target = true;
				return true;
			case "off":
				target = false;
				return true;
			case "toggle":
				target = !target;
				return true;
			default:
				_services.Chat.PrintError($"Unknown boolean value '{value}'. Valid values are: on,off,toggle.");
				return false;
		}
	}

	private bool TrySetFullscreen(string value, OverlayConfiguration config)
	{
		bool isFullscreen = config.PositionMode == ScreenPositionMode.Fullscreen;
		switch (value)
		{
			case "on":
				config.PositionMode = ScreenPositionMode.Fullscreen;
				return true;
			case "off":
				config.PositionMode = ScreenPositionMode.System;
				return true;
			case "toggle":
				config.PositionMode = isFullscreen ? ScreenPositionMode.System : ScreenPositionMode.Fullscreen;
				return true;
			default:
				_services.Chat.PrintError($"Unknown boolean value '{value}'. Valid values are: on,off,toggle.");
				return false;
		}
	}

	// "hidden" and "disabled" were separate settings in 1.x, existing macros still use them

	private bool TrySetHidden(string value, OverlayConfiguration config)
	{
		bool isHidden = config.BaseVisibility == BaseVisibility.Hidden;
		if (!TrySetBoolean(value, ref isHidden)) return false;

		// Never starts a disabled overlay, same as the visibility rules
		if (config.BaseVisibility != BaseVisibility.Disabled)
		{
			config.BaseVisibility = isHidden ? BaseVisibility.Hidden : BaseVisibility.Visible;
		}

		return true;
	}

	private bool TrySetDisabled(string value, OverlayConfiguration config)
	{
		bool wasDisabled = config.BaseVisibility == BaseVisibility.Disabled;
		bool isDisabled = wasDisabled;
		if (!TrySetBoolean(value, ref isDisabled)) return false;

		if (isDisabled != wasDisabled)
		{
			config.BaseVisibility = isDisabled ? BaseVisibility.Disabled : BaseVisibility.Visible;
		}

		return true;
	}

	private bool TrySetVisibility(string value, OverlayConfiguration config)
	{
		switch (value.ToLowerInvariant())
		{
			case "visible":
				config.BaseVisibility = BaseVisibility.Visible;
				return true;
			case "hidden":
				config.BaseVisibility = BaseVisibility.Hidden;
				return true;
			case "disabled":
				config.BaseVisibility = BaseVisibility.Disabled;
				return true;
			default:
				_services.Chat.PrintError($"Unknown visibility value '{value}'. Valid values are: visible,hidden,disabled.");
				return false;
		}
	}
}
