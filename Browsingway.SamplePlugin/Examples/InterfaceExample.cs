using BrowsingwayApi;
using Dalamud.Bindings.ImGui;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.SamplePlugin.Examples;

/// <summary>
/// An interface made with HTML that belongs to the plugin. The files are in the folder "web". Both sides send each other messages.
/// </summary>
internal sealed class InterfaceExample : IExample
{
	private static readonly TimeSpan _updateInterval = TimeSpan.FromSeconds(0.25);

	private readonly WebContent _content;
	private long _lastUpdate;
	private Vector4 _color = new(0.4f, 0.8f, 1, 1);
	private int _clicks;

	public InterfaceExample(BrowsingwayClient client, string webDir)
	{
		_content = client.CreateWebContent(new WebContentOptions { Folder = webDir });

		// The page forgets everything when it is loaded again
		_content.Loaded += (_, _) => SendState();
		_content.MessageReceived += OnMessage;
	}

	public string Name => "Own interface";
	public string Description => "The lower part is a web page that comes with this plugin. Change something on one side and look at the other one.";

	public void Draw()
	{
		if (ImGui.ColorEdit4("Color", ref _color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha)) SendState();
		ImGui.SameLine();
		ImGui.TextColored(_color, $"The button in the page was clicked {_clicks} times.");
		ImGui.SameLine();
		if (ImGui.Button("Reset"))
		{
			_clicks = 0;
			SendState();
		}

		if (Stopwatch.GetElapsedTime(_lastUpdate) > _updateInterval)
		{
			_lastUpdate = Stopwatch.GetTimestamp();
			_content.PostMessage(new { Type = "framerate", Value = ImGui.GetIO().Framerate });
		}

		_content.Draw(ImGui.GetContentRegionAvail());
	}

	/// <summary>
	/// Any object can be a message, it arrives as { type: "state", clicks: 5, color: "#66ccff" }.
	/// </summary>
	private void SendState() => _content.PostMessage(new { Type = "state", Clicks = _clicks, Color = ToHex(_color) });

	private void OnMessage(JsonNode? message, string url)
	{
		switch ((string?)message?["type"])
		{
			case "click":
				_clicks++;
				SendState();
				break;
			case "color":
				_color = FromHex((string)message["value"]!);
				break;
		}
	}

	private static string ToHex(Vector4 color) => $"#{(int)(color.X * 255):x2}{(int)(color.Y * 255):x2}{(int)(color.Z * 255):x2}";

	private static Vector4 FromHex(string hex)
	{
		int color = Convert.ToInt32(hex[1..], 16);
		return new Vector4((color >> 16) / 255f, (color >> 8 & 0xFF) / 255f, (color & 0xFF) / 255f, 1);
	}
}