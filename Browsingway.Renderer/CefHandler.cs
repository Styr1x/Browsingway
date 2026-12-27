using CefSharp;
using CefSharp.Handler;
using CefSharp.OffScreen;
using System.Reflection;

namespace Browsingway.Renderer;

internal static class CefHandler
{
	public static string RootCachePath { get; private set; } = null!;

	/// <returns>False if Chromium could not be started, e.g. because another process still uses the cache.</returns>
	public static bool Initialise(string cefAssemblyPath, string cefCacheDir, int parentPid, IEnumerable<string> localEndpoints, int remoteDebuggingPort)
	{
		CefSettings settings = new()
		{
			BrowserSubprocessPath = Path.Combine(cefAssemblyPath, "CefSharp.BrowserSubprocess.exe"),
			RootCachePath = cefCacheDir,
#if !DEBUG
			LogSeverity = LogSeverity.Fatal,
#endif
		};
		RootCachePath = settings.RootCachePath;
		settings.CefCommandLineArgs["autoplay-policy"] = "no-user-gesture-required";

		// Chromium never lets websites with http:// connect to local programs, and there is no question that we could answer.
		// Treating the programs as a part of the internet is the only official way around it.
		settings.CefCommandLineArgs["ip-address-space-overrides"] = string.Join(',', localEndpoints.Select(e => $"{e}=public"));
		if (Environment.IsPrivilegedProcess)
		{
			Console.Error.WriteLine(
				"The game is running as a privileged process (e.g. as admin). This is a big security risk. It will also weaken CEF's security features. Please restart the game as a normal user.");
			settings.CefCommandLineArgs.Add("do-not-de-elevate");
		}

#if DEBUG
		// Never enable this in release builds: every local program could take over the pages, including their logins
		if (remoteDebuggingPort > 0)
		{
			settings.RemoteDebuggingPort = remoteDebuggingPort;
			Console.WriteLine($"Pages can be inspected at http://localhost:{remoteDebuggingPort}");
		}
#endif

		settings.EnableAudio();
		settings.SetOffScreenRenderingBestPerformanceArgs();
		settings.UserAgentProduct = $"Chrome/{Cef.ChromiumVersion} Browsingway/{Assembly.GetEntryAssembly()?.GetName().Version} (ffxiv_pid {parentPid}; renderer_pid {Environment.ProcessId})";

		return Cef.Initialize(settings, false, new ProcessHandler());
	}

	public static void Shutdown()
	{
		Cef.Shutdown();
	}

	private class ProcessHandler : BrowserProcessHandler
	{
		/// <summary>
		/// Another renderer was started with the same cache. By default Chromium opens a window here with the parameters of the other one.
		/// </summary>
		protected override bool OnAlreadyRunningAppRelaunch(IReadOnlyDictionary<string, string> commandLine, string currentDirectory) => true;
	}
}