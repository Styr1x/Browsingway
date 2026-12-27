using Browsingway.SamplePlugin.Examples;
using BrowsingwayApi;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Browsingway.SamplePlugin;

internal sealed class SampleWindow : Window
{
	private readonly BrowsingwayClient _client;
	private readonly string _webDir;
	private IExample[] _examples = [];

	public SampleWindow(BrowsingwayClient client, string webDir) : base("Browsingway Sample###BrowsingwaySample")
	{
		_client = client;
		_webDir = webDir;
		Size = new Vector2(760, 560);
		SizeCondition = ImGuiCond.FirstUseEver;
	}

	/// <summary>
	/// The first web content makes Browsingway ask the user for permission. That's why they are created here and not when the plugin is loaded:
	/// the question should appear when the user knows what it is about.
	/// </summary>
	public override void OnOpen()
	{
		if (_examples.Length > 0) return;

		WebsiteExample website = new(_client);
		_examples = [website, new InterfaceExample(_client, _webDir), new TextureExample(_client, website.Content), new WindowExample(_client)];
	}

	public override void Draw()
	{
		if (!DrawState()) return;

		if (!ImGui.BeginTabBar("Examples")) return;

		foreach (IExample example in _examples)
		{
			if (!ImGui.BeginTabItem(example.Name)) continue;

			ImGui.TextWrapped(example.Description);
			ImGui.Spacing();
			example.Draw();
			ImGui.EndTabItem();
		}

		ImGui.EndTabBar();
	}

	/// <summary>
	/// Draws everything that is not part of the window.
	/// </summary>
	public void DrawOutside()
	{
		foreach (IExample example in _examples)
		{
			example.DrawOutside();
		}
	}

	/// <summary>
	/// Tells the user why there is nothing to see.
	/// </summary>
	private bool DrawState()
	{
		if (!_client.IsAvailable)
		{
			ImGui.TextWrapped("This plugin needs Browsingway. Please install it, or wait until it has started.");
			return false;
		}

		switch (_client.Permission)
		{
			case BrowsingwayPermission.Undecided:
				ImGui.TextWrapped("Browsingway asks you whether this plugin may show web content.");
				if (ImGui.Button("Ask again")) _client.RequestPermission();
				return false;
			case BrowsingwayPermission.Denied:
				ImGui.TextWrapped("You don't allow this plugin to show web content. You can change that in the settings of Browsingway.");
				return false;
			default:
				return true;
		}
	}
}