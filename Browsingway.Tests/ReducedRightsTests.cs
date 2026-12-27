using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using System.ComponentModel;
using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Browsingway.Tests;

/// <summary>
/// Checks what a hacked website could do. Uses the rights of a real web page process to open things, nothing is changed.
/// </summary>
[Collection(UiCollection.Name)]
public sealed unsafe class ReducedRightsTests : IDisposable
{
	private readonly RendererFixture _fixture;
	private readonly TestServer _server = new();
	private readonly Dictionary<uint, string> _processes;

	public ReducedRightsTests(RendererFixture fixture)
	{
		_fixture = fixture;
		_ = fixture.Rpc.SyncWebContents([
			new WebContentState
			{
				Guid = Guid.NewGuid().ToByteArray(), Id = "Rights", Url = _server.Url("/page"), Width = 300, Height = 300,
				Framerate = 30, Zoom = 100, CustomCss = "", CustomJs = "", Transparent = true
			}
		]);
		fixture.WaitUntil(() => _server.Hits("/page") > 0, "the page is open");
		_processes = GetProcesses((uint)fixture.RenderProcess.Process.Id);
	}

	public void Dispose() => _server.Dispose();

	private static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
	private static string Autostart => Environment.GetFolderPath(Environment.SpecialFolder.Startup);
	private static string CefDir => Path.Combine(DevPaths.InstalledConfigDir, "dependencies", "cef");
	private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

	[RendererFact]
	public void AllProcessesHaveReducedRights()
	{
		Assert.Contains("renderer", _processes.Values);
		Assert.Contains("gpu-process", _processes.Values);
		Assert.All(_processes, p => Assert.True(GetIntegrity(p.Key) == SECURITY.SECURITY_MANDATORY_LOW_RID, $"{p.Value} has integrity {GetIntegrity(p.Key):X}"));
	}

	[RendererFact]
	public void PagesCantChangeFilesOfTheUser()
	{
		foreach (string directory in new[] { Documents, Autostart, AppData, DevPaths.PluginDir, CefDir })
		{
			Assert.True(CanCreateFiles(directory), $"The user can't write to {directory}, the test is meaningless");
			Assert.False(AsPage(() => CanCreateFiles(directory)), directory);
		}
	}

	[RendererFact]
	public void PagesCantAddThemselvesToAutostart()
	{
		Assert.True(CanWriteAutostartKey());
		Assert.False(AsPage(CanWriteAutostartKey));
	}

	[RendererFact]
	public void PagesCantAccessTheGame()
	{
		// The tests take the place of the game
		foreach (uint access in new uint[] { PROCESS.PROCESS_VM_WRITE | PROCESS.PROCESS_VM_OPERATION, PROCESS.PROCESS_VM_READ, PROCESS.PROCESS_CREATE_THREAD, PROCESS.PROCESS_DUP_HANDLE })
		{
			Assert.True(CanOpenGame(access));
			Assert.False(AsPage(() => CanOpenGame(access)), $"Access {access:X}");
		}
	}

	[RendererFact]
	public void TheCacheIsWritable()
	{
		Assert.True(AsPage(() => CanCreateFiles(_fixture.CacheDir)));
		Assert.True(AsPage(() => CanOpen(_fixture.OldCacheFile, FILE.FILE_WRITE_DATA)), "Files of older versions have to stay usable");
	}

	private bool AsPage(Func<bool> action)
	{
		uint page = _processes.First(p => p.Value == "renderer").Key;
		HANDLE process = OpenProcess(PROCESS.PROCESS_QUERY_INFORMATION, false, page);
		HANDLE token;
		ThrowIfFailed(OpenProcessToken(process, TOKEN.TOKEN_DUPLICATE | TOKEN.TOKEN_QUERY | TOKEN.TOKEN_IMPERSONATE, &token));
		ThrowIfFailed(ImpersonateLoggedOnUser(token));
		try
		{
			return action();
		}
		finally
		{
			RevertToSelf();
			CloseHandle(token);
			CloseHandle(process);
		}
	}

	private static bool CanCreateFiles(string directory) => CanOpen(directory, FILE.FILE_ADD_FILE);

	private static bool CanOpen(string path, uint access)
	{
		fixed (char* pathPointer = path)
		{
			HANDLE handle = CreateFileW(pathPointer, access, FILE.FILE_SHARE_READ | FILE.FILE_SHARE_WRITE | FILE.FILE_SHARE_DELETE, null, OPEN.OPEN_EXISTING, FILE.FILE_FLAG_BACKUP_SEMANTICS, HANDLE.NULL);
			return Close(handle, handle != HANDLE.INVALID_VALUE);
		}
	}

	private static bool CanWriteAutostartKey()
	{
		HKEY key;
		fixed (char* path = @"Software\Microsoft\Windows\CurrentVersion\Run")
		{
			if (RegOpenKeyExW(HKEY.HKEY_CURRENT_USER, path, 0, KEY.KEY_SET_VALUE, &key) != TerraFX.Interop.Windows.ERROR.ERROR_SUCCESS) return false;
		}

		RegCloseKey(key);
		return true;
	}

	private static bool CanOpenGame(uint access)
	{
		HANDLE handle = OpenProcess(access, false, (uint)Environment.ProcessId);
		return Close(handle, handle != HANDLE.NULL);
	}

	private static bool Close(HANDLE handle, bool isValid)
	{
		if (isValid) CloseHandle(handle);
		return isValid;
	}

	private static uint GetIntegrity(uint processId)
	{
		HANDLE process = OpenProcess(PROCESS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
		HANDLE token;
		ThrowIfFailed(OpenProcessToken(process, TOKEN.TOKEN_QUERY, &token));
		byte* buffer = stackalloc byte[256];
		uint size;
		ThrowIfFailed(GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, buffer, 256, &size));
		CloseHandle(token);
		CloseHandle(process);
		return *GetSidSubAuthority(((TOKEN_MANDATORY_LABEL*)buffer)->Label.Sid, 0);
	}

	/// <summary>
	/// Gets the renderer and its Chromium processes with their type.
	/// </summary>
	private static Dictionary<uint, string> GetProcesses(uint rendererId)
	{
		Dictionary<uint, string> result = new() { [rendererId] = "Browsingway.Renderer" };
		HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
		PROCESSENTRY32W entry = new() { dwSize = (uint)sizeof(PROCESSENTRY32W) };
		for (BOOL found = Process32FirstW(snapshot, &entry); found; found = Process32NextW(snapshot, &entry))
		{
			if (entry.th32ParentProcessID != rendererId) continue;

			string commandLine = GetCommandLine(entry.th32ProcessID);
			const string TypeArgument = "--type=";
			int start = commandLine.IndexOf(TypeArgument, StringComparison.Ordinal);
			if (start >= 0) result[entry.th32ProcessID] = commandLine[(start + TypeArgument.Length)..].Split(' ')[0];
		}

		CloseHandle(snapshot);
		return result;
	}

	private static string GetCommandLine(uint processId)
	{
		const int ProcessCommandLineInformation = 60;
		HANDLE process = OpenProcess(PROCESS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
		byte[] buffer = new byte[64 * 1024];
		fixed (byte* pointer = buffer)
		{
			int status = NtQueryInformationProcess(process, ProcessCommandLineInformation, pointer, buffer.Length, out _);
			CloseHandle(process);
			UNICODE_STRING* text = (UNICODE_STRING*)pointer;
			return status >= 0 ? new string(text->Buffer, 0, text->Length / 2) : "";
		}
	}

	private static void ThrowIfFailed(BOOL result)
	{
		if (!result) throw new Win32Exception(Marshal.GetLastSystemError());
	}

	[DllImport("ntdll.dll")]
	private static extern int NtQueryInformationProcess(nint process, int informationClass, void* information, int length, out int returnLength);
}