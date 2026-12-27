using Browsingway.Dev.Support;
using Browsingway.Services;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Browsingway.Tests;

public sealed class ChatLinkTests : IDisposable
{
	private readonly FakeDalamud _dalamud = new();
	private readonly Configuration _config = new() { Version = 1, OpenLinksFromChat = true };
	private readonly List<string> _opened = [];
	private readonly ChatLinkHandler _handler;

	public ChatLinkTests()
	{
		_handler = new ChatLinkHandler(_dalamud.Services, _config, _opened.Add);
	}

	public void Dispose() => _handler.Dispose();

	[Theory]
	[InlineData("https://example.com", "https://example.com")]
	[InlineData("look: http://example.com/a/b?c=d&e=%20#f ok", "http://example.com/a/b?c=d&e=%20#f")]
	[InlineData("HTTPS://EXAMPLE.COM/Path", "HTTPS://EXAMPLE.COM/Path")]
	[InlineData("www.example.com works too", "https://www.example.com")]
	[InlineData("(see https://example.com).", "https://example.com")]
	[InlineData("https://example.com, or not?", "https://example.com")]
	[InlineData("https://en.wikipedia.org/wiki/Final_Fantasy_(series)", "https://en.wikipedia.org/wiki/Final_Fantasy_(series)")]
	[InlineData("(https://en.wikipedia.org/wiki/Final_Fantasy_(series))", "https://en.wikipedia.org/wiki/Final_Fantasy_(series)")]
	[InlineData("https://example.com/abc\u3092\u898b\u3066", "https://example.com/abc")]
	[InlineData("\ue040https://example.com\ue041", "https://example.com")]
	[InlineData("http://192.168.0.1:8080/x", "http://192.168.0.1:8080/x")]
	public void ClickingALinkOpensIt(string text, string expectedUrl)
	{
		SeString message = _dalamud.ReceiveChatMessage(Text(text));

		_dalamud.ClickLink(Assert.Single(FakeDalamud.GetLinks(message)));

		Assert.Equal(text, message.TextValue);
		Assert.Equal(expectedUrl, Assert.Single(_opened));
	}

	[Theory]
	[InlineData("You hit the striking dummy for 1234 damage.")]
	[InlineData("https:// is not an address")]
	[InlineData("ftp://example.com")]
	[InlineData("file:///C:/Windows")]
	[InlineData("javascript:alert(1)//www")]
	[InlineData("mail@www.example.com")]
	[InlineData("https://google.com@example.com")]
	[InlineData("https://\u0430pple.com")]
	public void OtherTextIsNotChanged(string text)
	{
		SeString original = Text(text);

		SeString message = _dalamud.ReceiveChatMessage(original);

		Assert.Equal(original.Encode(), message.Encode());
	}

	[Fact]
	public void SeveralLinksInOneMessage()
	{
		SeString message = _dalamud.ReceiveChatMessage(Text("https://a.com and https://b.com/x, bye"));

		foreach (SeString link in FakeDalamud.GetLinks(message))
		{
			_dalamud.ClickLink(link);
		}

		Assert.Equal("https://a.com and https://b.com/x, bye", message.TextValue);
		Assert.Equal(["https://a.com", "https://b.com/x"], _opened);
	}

	[Fact]
	public void ExistingLinksAndColorsAreKept()
	{
		SeString original = new(
			new UIForegroundPayload(45),
			new MapLinkPayload(1, 2, 3, 4),
			new TextPayload("https://inside.com"),
			RawPayload.LinkTerminator,
			UIForegroundPayload.UIForegroundOff,
			new TextPayload(" https://outside.com"));

		SeString message = _dalamud.ReceiveChatMessage(original);

		SeString link = Assert.Single(FakeDalamud.GetLinks(message));
		Assert.Equal("https://outside.com", link.TextValue);
		Assert.Equal(original.TextValue, message.TextValue);
		Assert.Equal(original.Payloads.Take(5).SelectMany(p => p.Encode()), message.Payloads.Take(5).SelectMany(p => p.Encode()));
	}

	[Fact]
	public void SettingTurnsItOffImmediately()
	{
		_config.OpenLinksFromChat = false;
		_handler.ApplyConfig();
		Assert.Empty(FakeDalamud.GetLinks(_dalamud.ReceiveChatMessage(Text("https://example.com"))));

		_config.OpenLinksFromChat = true;
		_handler.ApplyConfig();
		_handler.ApplyConfig();
		Assert.Single(FakeDalamud.GetLinks(_dalamud.ReceiveChatMessage(Text("https://example.com"))));
	}

	[Fact]
	public void NothingIsLeftAfterDispose()
	{
		SeString link = FakeDalamud.GetLinks(_dalamud.ReceiveChatMessage(Text("https://example.com")))[0];

		_handler.Dispose();

		_dalamud.ClickLink(link);
		Assert.Empty(_opened);
		Assert.Empty(FakeDalamud.GetLinks(_dalamud.ReceiveChatMessage(Text("https://example.com"))));
	}

	private static SeString Text(string text) => new(new TextPayload(text));
}