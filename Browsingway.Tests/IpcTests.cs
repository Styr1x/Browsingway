using Browsingway.Common;
using System.Collections.Concurrent;

namespace Browsingway.Tests;

/// <summary>
/// Both ends of the IPC channel in one process, without a renderer.
/// </summary>
public sealed class IpcTests : IDisposable
{
	private readonly BrowsingwayRpc _plugin;
	private readonly RendererRpc _renderer;

	public IpcTests()
	{
		string name = $"BrowsingwayTests{Guid.NewGuid():N}";
		_plugin = new BrowsingwayRpc(name);
		_renderer = new RendererRpc(name);
	}

	public void Dispose()
	{
		_renderer.Dispose();
		_plugin.Dispose();
	}

	[Fact]
	public async Task MessagesToTheRendererKeepTheirOrder()
	{
		ConcurrentQueue<int> received = new();
		_renderer.KeyEvent += msg => received.Enqueue(msg.WParam);

		await Task.WhenAll(Enumerable.Range(0, 5000).Select(i => _plugin.KeyEvent(Guid.Empty, 0, i, 0))).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

		Assert.Equal(Enumerable.Range(0, 5000), received);
	}

	[Fact]
	public async Task MessagesToThePluginKeepTheirOrder()
	{
		ConcurrentQueue<string> received = new();
		_plugin.UrlChanged += msg => received.Enqueue(msg.Url);

		await Task.WhenAll(Enumerable.Range(0, 5000).Select(i => _renderer.UrlChanged(Guid.Empty, $"{i}"))).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

		Assert.Equal(Enumerable.Range(0, 5000).Select(i => $"{i}"), received);
	}
}
