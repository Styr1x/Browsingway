using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Browsingway.Tests;

/// <summary>
/// Local web server which counts the requests. Pages report events by requesting other paths.
/// </summary>
internal sealed class TestServer : IDisposable
{
	private readonly HttpListener _listener;
	private readonly ConcurrentDictionary<string, int> _hits = new();
	private readonly ConcurrentDictionary<string, (string Type, byte[] Data)> _files = new();
	private readonly ConcurrentDictionary<string, string> _redirects = new();
	private readonly ConcurrentDictionary<string, System.Collections.Specialized.NameValueCollection> _headers = new();
	private readonly string _root;
	private readonly string _otherRoot;

	public TestServer(int? fixedPort = null)
	{
		while (true)
		{
			int port = fixedPort ?? FindFreePort();
			_root = $"http://localhost:{port}";
			_otherRoot = $"http://127.0.0.1:{port}";
			_listener = new HttpListener();
			_listener.Prefixes.Add(_root + "/");
			_listener.Prefixes.Add(_otherRoot + "/");
			try
			{
				_listener.Start();
				break;
			}
			catch (HttpListenerException) when (fixedPort == null)
			{
				// Another test process was faster
			}
		}

		_ = Task.Run(Run);
	}

	public void Dispose() => _listener.Close();

	/// <summary>
	/// Finds a port that is used later. Windows would assign one from 49152 on, where another program can get the same port in the meantime.
	/// </summary>
	public static int FindFreePort()
	{
		while (true)
		{
			int port = Random.Shared.Next(20000, 49152);
			try
			{
				using TcpListener listener = new(IPAddress.Loopback, port);
				listener.Start();
				return port;
			}
			catch (SocketException)
			{
				// Already used or reserved, try another one
			}
		}
	}

	public string Url(string path) => _root + path;

	/// <summary>The same page on another site.</summary>
	public string OtherUrl(string path) => _otherRoot + path;

	public int Hits(string path) => _hits.GetValueOrDefault(path);

	public string? LastHeader(string path, string name) => _headers[path][name];

	public TestServer Page(string path, string html)
	{
		return File(path, "text/html", Encoding.UTF8.GetBytes(html));
	}

	public TestServer File(string path, string type, byte[] data)
	{
		_files[path] = (type, data);
		return this;
	}

	public TestServer Redirect(string path, string target)
	{
		_redirects[path] = target;
		return this;
	}

	private async Task Run()
	{
		while (_listener.IsListening)
		{
			try
			{
				HttpListenerContext context = await _listener.GetContextAsync();
				string path = context.Request.Url!.AbsolutePath;
				_headers[path] = context.Request.Headers;
				_hits.AddOrUpdate(path, 1, (_, count) => count + 1);

				context.Response.Headers["Cache-Control"] = "no-store";
				if (_redirects.TryGetValue(path, out string? target))
				{
					context.Response.Redirect(target);
				}
				else
				{
					(string type, byte[] data) = _files.GetValueOrDefault(path, ("text/html", []));
					context.Response.ContentType = type;
					await context.Response.OutputStream.WriteAsync(data);
				}

				context.Response.Close();
			}
			catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
			{
				// Request was aborted or the server is shutting down
			}
		}
	}
}
