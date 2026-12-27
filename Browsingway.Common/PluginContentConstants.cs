namespace Browsingway.Common;

/// <summary>
/// Constants for the own content of other plugins, see IPC_API.md.
/// </summary>
public static class PluginContentConstants
{
	/// <summary>
	/// Address of content that is passed directly instead of loaded from a website. Only exists inside of the renderer.
	/// </summary>
	public const string Address = "https://plugin.browsingway/";

	/// <summary>
	/// Maximum size of HTML, may contain embedded pictures.
	/// </summary>
	public const int MaxHtmlLength = 10 * 1024 * 1024;

	/// <summary>
	/// Maximum size of everything else, e.g. messages. They can be sent all the time.
	/// </summary>
	public const int MaxLength = 1024 * 1024;
}