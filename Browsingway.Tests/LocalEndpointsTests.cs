using Browsingway.Services;

namespace Browsingway.Tests;

public class LocalEndpointsTests
{
	private static readonly string[] _default = ["127.0.0.1:10501", "[::1]:10501"];

	[Theory]
	[InlineData("http://proxy.iinact.com/overlay/cactbot/ui/config/config.html?OVERLAY_WS=ws://127.0.0.1:10502/ws", "127.0.0.1:10502")]
	[InlineData("http://proxy.iinact.com/overlay/ember_overlay/?HOST_PORT=ws://127.0.0.1:10502", "127.0.0.1:10502")]
	[InlineData("https://example.com/?a=1&OVERLAY_WS=ws%3A%2F%2F127.0.0.1%3A10502%2Fws&b=2", "127.0.0.1:10502")]
	[InlineData("https://example.com/#/overlay?ws=wss://192.168.1.5:8443/ws", "192.168.1.5:8443")]
	[InlineData("https://example.com/?api=http://127.0.0.1/data", "127.0.0.1:80")]
	[InlineData("https://example.com/?ws=ws://[::1]:10502/ws", "[::1]:10502")]
	[InlineData("https://example.com/?ws=ws://localhost:10502/ws", "127.0.0.1:10502", "[::1]:10502")]
	[InlineData("https://example.com/?a=ws://127.0.0.1:1&b=ws://127.0.0.1:2", "127.0.0.1:1", "127.0.0.1:2")]
	public void EndpointsInParametersAreFound(string url, params string[] expected)
	{
		Assert.Equal(_default.Concat(expected).Order(), LocalEndpoints.Find([url]).Order());
	}

	[Theory]
	[InlineData("")]
	[InlineData("example.com")]
	[InlineData("https://example.com/?OVERLAY_WS=ws://127.0.0.1:10501/ws")]
	[InlineData("http://127.0.0.1:8080/overlay.html")] // the page itself
	[InlineData("https://example.com/?ws=ws://my-pc:10502/ws")] // Chromium needs the IP address
	[InlineData("https://example.com/?ws=ws://127.0.0.1:99999/ws&x=%")]
	public void OnlyTheDefaultIsUsedOtherwise(string url)
	{
		Assert.Equal(_default.Order(), LocalEndpoints.Find([url]).Order());
	}
}
