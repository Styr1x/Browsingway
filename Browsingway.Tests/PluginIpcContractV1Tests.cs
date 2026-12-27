using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Plugins that were written for API version 1 have to work with every later release.
/// NEVER change these requests and answers after the release of 2.0, only add new ones.
/// </summary>
public sealed class PluginIpcContractV1Tests : PluginIpcTestBase
{
	private readonly string _webContent;

	public PluginIpcContractV1Tests(RendererFixture fixture) : base(fixture)
	{
		Ipc.Start();
		Allow();
		_webContent = CreateWebContent("""{ "html": "<body style='background: white'>" }""");
	}

	[RendererTheory]
	[InlineData("GetInfo", "{}",
		"""{ "success": true, "apiVersion": 1, "pluginVersion": "2.0.0", "features": ["webContent.draw", "webContent.texture", "webContent.input", "webContent.html", "webContent.folder", "webContent.window", "overlay.suggest"], "permission": "granted" }""")]
	[InlineData("RequestPermission", "{}", """{ "success": true, "permission": "granted" }""")]
	[InlineData("WebContent.Create", """{ "url": "https://localhost" }""", """{ "success": true, "webContent": "0" }""")]
	[InlineData("WebContent.Create", """{ "folder": "C:/" }""", """{ "success": true, "webContent": "0" }""")]
	[InlineData("WebContent.Create",
		"""
		{
			"html": "a", "name": "a", "width": 1, "height": 8192, "zoom": 10, "framerate": 144, "muted": true, "transparent": false, "paused": true, "css": "a", "js": "a",
			"window": { "placement": "free", "anchor": "topLeft", "x": 5, "y": 5.5, "width": 640, "height": 480, "visible": true, "opacity": 0, "locked": true, "clickThrough": true, "typeThrough": true }
		}
		""", """{ "success": true, "webContent": "0" }""")]
	[InlineData("WebContent.Create", """{ "html": "", "window": { "placement": "anchored", "anchor": "top", "x": -100, "y": 100, "width": 1, "height": 100 } }""", """{ "success": true, "webContent": "0" }""")]
	[InlineData("WebContent.Create", """{ "html": "", "window": { "placement": "fullscreen" } }""", """{ "success": true, "webContent": "0" }""")]
	[InlineData("WebContent.Update", """{ "webContent": "$" }""", """{ "success": true }""")]
	[InlineData("WebContent.Update", """{ "webContent": "$", "url": "http://localhost", "muted": true, "window": { "visible": false } }""", """{ "success": true }""")]
	[InlineData("WebContent.Update", """{ "webContent": "$", "window": null }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "navigate", "url": "http://localhost" }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "reload" }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "reload", "ignoreCache": true }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "back" }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "forward" }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "executeJs", "js": "1" }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "postMessage", "message": { "hp": 12345, "job": "WHM" } }""", """{ "success": true }""")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "postMessage", "message": null }""", """{ "success": true }""")]
	[InlineData("WebContent.Draw", """{ "webContent": "$", "width": 800, "height": 600 }""", """{ "success": true, "drawn": true, "hovered": false, "focused": false }""")]
	[InlineData("WebContent.Draw", """{ "webContent": "$", "width": 0, "height": -5.5, "opacity": 50, "input": false }""", """{ "success": true, "drawn": true, "hovered": false, "focused": false }""")]
	[InlineData("WebContent.GetTexture", """{ "webContent": "$" }""", """{ "success": true, "texture": 0, "width": 800, "height": 600 }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseMove", "x": 1, "y": 1.5 }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseDown", "x": 1, "y": 1 }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseDown", "x": 1, "y": 1, "button": "right", "clicks": 2 }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseUp", "x": 1, "y": 1, "button": "middle" }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseWheel", "x": 1, "y": 1, "deltaX": 0.5, "deltaY": -1 }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseLeave" }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "focus", "focused": true }""", """{ "success": true }""")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "text", "text": "a" }""", """{ "success": true }""")]
	[InlineData("WebContent.Remove", """{ "webContent": "$" }""", """{ "success": true }""")]
	[InlineData("Overlay.Suggest", """{ "name": "a", "url": "https://localhost" }""", """{ "success": true }""")]
	[InlineData("Overlay.Suggest",
		"""
		{
			"name": "a", "url": "https://localhost", "zoom": 100, "framerate": 60, "muted": false, "css": "", "js": "", "window": { "placement": "fullscreen" }, "visibility": "disabled",
			"visibilityRules": [{ "trigger": "inPvp", "action": "hide" }, { "trigger": "inCombat", "action": "enable", "enabled": true, "negated": false, "delay": 0 }]
		}
		""", """{ "success": true }""")]
	public void OldRequestsKeepWorking(string function, string request, string expected)
	{
		WaitUntil(() => (long)Succeed("WebContent.GetTexture", $$"""{ "webContent": "{{_webContent}}" }""")["texture"]! != 0, "there is a picture");

		JsonObject? answer = null;
		DrawContent = () => answer ??= Succeed(function, request.Replace("$", _webContent));
		Run(0.1);

		// Additional fields are allowed
		foreach ((string name, JsonNode? value) in JsonNode.Parse(expected)!.AsObject())
		{
			if (name is "features")
			{
				Assert.Subset(answer![name]!.AsArray().Select(f => f!.ToString()).ToHashSet(), value!.AsArray().Select(f => f!.ToString()).ToHashSet());
			}
			else if (name is "webContent" or "texture" or "pluginVersion")
			{
				Assert.Equal(value!.GetValueKind(), answer![name]!.GetValueKind());
			}
			else
			{
				Assert.Equal(value!.ToJsonString(), answer![name]!.ToJsonString());
			}
		}
	}
}