namespace Browsingway.Common;

/// <summary>
/// Constants for pages of other plugins, see IPC_API.md.
/// </summary>
public static class PageContent
{
	/// <summary>
	/// Address of content that is passed directly instead of loaded from a website. Only exists inside of the renderer.
	/// </summary>
	public const string Address = "https://plugin.browsingway/";

	/// <summary>
	/// Maximum size of messages and HTML.
	/// </summary>
	public const int MaxLength = 1024 * 1024;
}