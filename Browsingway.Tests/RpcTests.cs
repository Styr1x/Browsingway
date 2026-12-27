using Browsingway.Common;
using System.Collections.Concurrent;

namespace Browsingway.Tests;

/// <summary>
/// Both ends of the IPC channel in one process, without a renderer.
/// </summary>
public sealed class RpcTests : IDisposable
{
	private readonly BrowsingwayRpc _plugin;
	private readonly RendererRpc _renderer;

	public RpcTests()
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

	/// <summary>
	/// With Wine a crashed renderer can stay around until its error message is closed.
	/// </summary>
	[Fact]
	public async Task NewRendererIsIndependentOfTheOldOne()
	{
		ConcurrentQueue<int> oldReceived = new();
		ConcurrentQueue<int> received = new();
		ConcurrentQueue<string> urls = new();
		_renderer.KeyEvent += msg => oldReceived.Enqueue(msg.WParam);
		_plugin.UrlChanged += msg => urls.Enqueue(msg.Url);
		await _plugin.KeyEvent(Guid.Empty, 0, 1, 0).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

		string name = $"BrowsingwayTests{Guid.NewGuid():N}";
		_plugin.Reconnect(name);
		using RendererRpc renderer = new(name);
		renderer.KeyEvent += msg => received.Enqueue(msg.WParam);
		await _plugin.KeyEvent(Guid.Empty, 0, 2, 0).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
		await renderer.UrlChanged(Guid.Empty, "new").WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

		Assert.Equal([1], oldReceived);
		Assert.Equal([2], received);
		Assert.Equal(["new"], urls);
	}

	[Fact]
	public async Task FullBufferOfADeadRendererDoesntBlockTheNewOne()
	{
		string name = $"BrowsingwayTests{Guid.NewGuid():N}";
		using BrowsingwayRpc plugin = new(name); // nobody reads it
		string text = new('a', 100_000);
		for (int i = 0; i < 20; i++) _ = plugin.InsertText(Guid.Empty, text);
		await Task.Delay(200, TestContext.Current.CancellationToken);

		name = $"BrowsingwayTests{Guid.NewGuid():N}";
		plugin.Reconnect(name);
		using RendererRpc renderer = new(name);
		await plugin.KeyEvent(Guid.Empty, 0, 1, 0).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
	}
}
