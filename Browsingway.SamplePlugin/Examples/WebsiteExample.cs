using BrowsingwayApi;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Browsingway.SamplePlugin.Examples;

/// <summary>
/// The easy way: a website inside of a normal ImGui window. Mouse and keyboard just work.
/// </summary>
internal sealed class WebsiteExample : IExample
{
	private string _url = "https://dalamud.dev";
	private string _error = "";

	public WebsiteExample(BrowsingwayClient client)
	{
		// Websites expect a white background, transparency is made for your own content
		Content = client.CreateWebContent(new WebContentOptions { Url = _url, Transparent = false });
		Content.Loaded += (url, _) => (_url, _error) = (url, "");
		Content.LoadFailed += (url, reason) => _error = $"{url} could not be loaded: {reason}";

		// Links to new windows do nothing unless you handle them, we open them here
		Content.WindowRequested += Content.Navigate;
	}

	public string Name => "Website";
	public string Description => "A website in the window of this plugin. Drawing it is a single call per frame.";
	public WebContent Content { get; }

	public void Draw()
	{
		if (ImGui.Button("<")) Content.GoBack();
		ImGui.SameLine();
		if (ImGui.Button(">")) Content.GoForward();
		ImGui.SameLine();
		if (ImGui.Button("Reload")) Content.Reload();
		ImGui.SameLine();
		ImGui.SetNextItemWidth(-1);
		if (ImGui.InputText("##Url", ref _url, 1000, ImGuiInputTextFlags.EnterReturnsTrue)) Content.Navigate(_url);

		if (_error.Length > 0) ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), _error);

		Content.Draw(ImGui.GetContentRegionAvail());
	}
}