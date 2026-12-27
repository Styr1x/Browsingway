using System.Runtime.InteropServices;

namespace Browsingway.Tests;

/// <summary>
/// Finds windows outside of the game, there should never be one.
/// </summary>
internal static partial class NativeWindows
{
	private delegate int WindowCallback(nint window, nint parameter);

	/// <summary>
	/// Gets the titles of all visible windows of a process.
	/// </summary>
	public static unsafe List<string> GetTitles(int processId)
	{
		List<string> titles = [];
		WindowCallback callback = (window, _) =>
		{
			GetWindowThreadProcessId(window, out uint owner);
			if (owner == processId && IsWindowVisible(window) != 0)
			{
				char* title = stackalloc char[256];
				titles.Add(new string(title, 0, GetWindowTextW(window, title, 256)));
			}

			return 1;
		};
		EnumWindows(Marshal.GetFunctionPointerForDelegate(callback), 0);
		GC.KeepAlive(callback);
		return titles;
	}

	[LibraryImport("user32.dll")]
	private static partial int EnumWindows(nint callback, nint parameter);

	[LibraryImport("user32.dll")]
	private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

	[LibraryImport("user32.dll")]
	private static partial int IsWindowVisible(nint window);

	[LibraryImport("user32.dll")]
	private static unsafe partial int GetWindowTextW(nint window, char* text, int maxLength);
}