using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Plugins that were written for API version 1 have to work with every later release.
/// NEVER change these requests and answers after the release of 2.0, only add new ones.
/// </summary>
public sealed class IpcContractV1Tests : IpcTestBase
{
	private readonly string _page;

	public IpcContractV1Tests(RendererFixture fixture) : base(fixture)
	{
		Ipc.Start();
		Allow();
		_page = CreatePage("""{ "html": "<body style='background: white'>" }""");
	}

	[RendererTheory]
	[InlineData("GetInfo", "{}",
		"""{ "success": true, "apiVersion": 1, "pluginVersion": "2.0.0", "features": ["page.draw", "page.texture", "page.input", "page.html", "page.folder", "page.window", "overlay.suggest"], "permission": "granted" }""")]
	[InlineData("RequestPermission", "{}", """{ "success": true, "permission": "granted" }""")]
	[InlineData("Page.Create", """{ "url": "https://localhost" }""", """{ "success": true, "page": "0" }""")]
	[InlineData("Page.Create", """{ "folder": "C:/" }""", """{ "success": true, "page": "0" }""")]
	[InlineData("Page.Create",
		"""
		{
			"html": "a", "name": "a", "width": 1, "height": 8192, "zoom": 10, "framerate": 144, "muted": true, "transparent": false, "paused": true, "css": "a", "js": "a",
			"window": { "placement": "free", "anchor": "topLeft", "x": 5, "y": 5.5, "width": 640, "height": 480, "visible": true, "opacity": 0, "locked": true, "clickThrough": true, "typeThrough": true }
		}
		""", """{ "success": true, "page": "0" }""")]
	[InlineData("Page.Create", """{ "html": "", "window": { "placement": "anchored", "anchor": "top", "x": -100, "y": 100, "width": 1, "height": 100 } }""", """{ "success": true, "page": "0" }""")]
	[InlineData("Page.Create", """{ "html": "", "window": { "placement": "fullscreen" } }""", """{ "success": true, "page": "0" }""")]
	[InlineData("Page.Update", """{ "page": "$" }""", """{ "success": true }""")]
	[InlineData("Page.Update", """{ "page": "$", "url": "http://localhost", "muted": true, "window": { "visible": false } }""", """{ "success": true }""")]
	[InlineData("Page.Update", """{ "page": "$", "window": null }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "navigate", "url": "http://localhost" }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "reload" }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "reload", "ignoreCache": true }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "back" }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "forward" }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "executeJs", "js": "1" }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "postMessage", "message": { "hp": 12345, "job": "WHM" } }""", """{ "success": true }""")]
	[InlineData("Page.Action", """{ "page": "$", "action": "postMessage", "message": null }""", """{ "success": true }""")]
	[InlineData("Page.Draw", """{ "page": "$", "width": 800, "height": 600 }""", """{ "success": true, "drawn": true, "hovered": false, "focused": false }""")]
	[InlineData("Page.Draw", """{ "page": "$", "width": 0, "height": -5.5, "opacity": 50, "input": false }""", """{ "success": true, "drawn": true, "hovered": false, "focused": false }""")]
	[InlineData("Page.GetTexture", """{ "page": "$" }""", """{ "success": true, "texture": 0, "width": 800, "height": 600 }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseMove", "x": 1, "y": 1.5 }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseDown", "x": 1, "y": 1 }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseDown", "x": 1, "y": 1, "button": "right", "clicks": 2 }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseUp", "x": 1, "y": 1, "button": "middle" }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseWheel", "x": 1, "y": 1, "deltaX": 0.5, "deltaY": -1 }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseLeave" }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "focus", "focused": true }""", """{ "success": true }""")]
	[InlineData("Page.Input", """{ "page": "$", "type": "text", "text": "a" }""", """{ "success": true }""")]
	[InlineData("Page.Remove", """{ "page": "$" }""", """{ "success": true }""")]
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
		WaitUntil(() => (long)Succeed("Page.GetTexture", $$"""{ "page": "{{_page}}" }""")["texture"]! != 0, "there is a picture");

		JsonObject? answer = null;
		DrawContent = () => answer ??= Succeed(function, request.Replace("$", _page));
		Run(0.1);

		// Additional fields are allowed
		foreach ((string name, JsonNode? value) in JsonNode.Parse(expected)!.AsObject())
		{
			if (name is "features")
			{
				Assert.Subset(answer![name]!.AsArray().Select(f => f!.ToString()).ToHashSet(), value!.AsArray().Select(f => f!.ToString()).ToHashSet());
			}
			else if (name is "page" or "texture" or "pluginVersion")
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