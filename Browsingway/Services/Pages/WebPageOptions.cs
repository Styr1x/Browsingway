namespace Browsingway.Services.Pages;

/// <summary>
/// Options of a page, see Page.Create in IPC_API.md. Exactly one of <see cref="Url"/>, <see cref="Html"/> and
/// <see cref="Folder"/> has to be set.
/// </summary>
internal sealed record WebPageOptions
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
}