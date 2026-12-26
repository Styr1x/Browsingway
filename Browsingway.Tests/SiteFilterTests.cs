using Browsingway.Common;

namespace Browsingway.Tests;

public class SiteFilterTests
{
	[Theory]
	[InlineData("example.com", "example.com")]
	[InlineData("  Example.COM ", "example.com")]
	[InlineData("https://www.example.com/page?q=1", "example.com")]
	[InlineData("*.example.com", "example.com")]
	[InlineData("example.com:8080", "example.com")]
	[InlineData("wiki.example.com", "wiki.example.com")]
	[InlineData("www.com", "www.com")]
	[InlineData("localhost", "localhost")]
	[InlineData("192.168.0.1", "192.168.0.1")]
	[InlineData("m\u00fcller.de", "xn--mller-kva.de")]
	[InlineData("com", null)]
	[InlineData("", null)]
	[InlineData("not a site", null)]
	[InlineData("file:///C:/Windows", null)]
	public void SitesAreNormalized(string text, string? expected) => Assert.Equal(expected, SiteFilter.GetSite(text));

	[Theory]
	[InlineData("https://example.com/", true)]
	[InlineData("http://example.com:8080/page", true)]
	[InlineData("https://a.b.example.com/", true)]
	[InlineData("https://EXAMPLE.com./", true)]
	[InlineData("about:blank", true)]
	[InlineData("https://badexample.com/", false)]
	[InlineData("https://example.com.evil.org/", false)]
	[InlineData("https://example.com@evil.org/", false)]
	[InlineData("https://evil.org/example.com", false)]
	[InlineData("https://ex\u0430mple.com/", false)]
	[InlineData("data:text/html,example.com", false)]
	[InlineData("file:///C:/example.com", false)]
	[InlineData("javascript:alert(1)", false)]
	[InlineData("", false)]
	public void OnlyTheSiteAndItsSubdomainsAreAllowed(string url, bool expected) => Assert.Equal(expected, SiteFilter.IsAllowed(url, ["example.com"]));

	[Fact]
	public void NothingIsAllowedWithAnEmptyList() => Assert.False(SiteFilter.IsAllowed("https://example.com", []));
}