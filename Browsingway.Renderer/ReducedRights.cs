using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Browsingway.Renderer;

/// <summary>
/// Lets this process and all processes of Chromium run with low integrity.
/// CefSharp doesn't support Chromium's sandbox. Without this, a harmful website that exploits a bug in Chromium could do
/// everything the user can do, including changes to the game process. With low integrity Windows denies write access to
/// nearly everything, and any access to the memory of other processes. Reading files is still possible.
/// </summary>
internal static unsafe class ReducedRights
{
	// SDDL strings (Security Descriptor Definition Language), the text form of permissions in Windows:
	// S: system part, ML mandatory label, OICI inherited by files and directories, NW no write from below, LW low integrity
	private const string _lowIntegrity = "S:(ML;;NW;;;LW)";
	private const string _lowIntegrityWithChildren = "S:(ML;OICI;NW;;;LW)";
	private const uint _labelSecurityInformation = 0x10;

	/// <summary>
	/// Gives up the rights of this process. There is no way back, so everything that needs them has to be opened before,
	/// and Chromium has to be started afterwards. Keeps the normal rights if something goes wrong.
	/// </summary>
	/// <param name="cacheDir">The only directory that stays writable.</param>
	public static void Apply(string cacheDir)
	{
		try
		{
			// The user's temp directory won't be writable
			string tempDir = Path.Combine(cacheDir, ".temp");
			Directory.CreateDirectory(tempDir);
			MakeWritable(cacheDir);

			// The processes of CefSharp watch this one and exit if they are not allowed to
			SetProcessLabel();
			LowerToken();

			Environment.SetEnvironmentVariable("TEMP", tempDir);
			Environment.SetEnvironmentVariable("TMP", tempDir);
			Console.WriteLine("Running with reduced rights.");
		}
		catch (Exception e)
		{
			Console.Error.WriteLine($"Could not reduce the rights of the render process, websites are less isolated from your PC: {e.Message}");
		}
	}

	/// <summary>
	/// Marks a directory as writable for processes with low integrity. New files inherit that from their directory.
	/// </summary>
	private static void MakeWritable(string directory)
	{
		// Written last, an interrupted run starts over
		string marker = Path.Combine(directory, ".low-integrity");
		if (File.Exists(marker))
		{
			return;
		}

		Console.WriteLine("Preparing the browser cache, this is only done once and can take a few seconds.");
		Stopwatch stopwatch = Stopwatch.StartNew();
		SetFileLabel(directory, _lowIntegrityWithChildren);

		EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
		int count = 0;
		foreach (FileSystemInfo entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
		{
			SetFileLabel(entry.FullName, entry is DirectoryInfo ? _lowIntegrityWithChildren : _lowIntegrity);
			count++;
		}

		File.WriteAllText(marker, "");
		Console.WriteLine($"Prepared {count} files in {stopwatch.ElapsedMilliseconds} ms.");
	}

	private static void SetFileLabel(string path, string label)
	{
		using SecurityDescriptor descriptor = new(label);
		fixed (char* pathPointer = path)
		{
			uint error = SetNamedSecurityInfoW(pathPointer, SE_OBJECT_TYPE.SE_FILE_OBJECT, _labelSecurityInformation, null, null, null, descriptor.GetLabel());
			if (error is not (TerraFX.Interop.Windows.ERROR.ERROR_SUCCESS or TerraFX.Interop.Windows.ERROR.ERROR_FILE_NOT_FOUND or TerraFX.Interop.Windows.ERROR.ERROR_PATH_NOT_FOUND))
			{
				throw new Win32Exception((int)error, $"{path}: {new Win32Exception((int)error).Message}");
			}
		}
	}

	private static void SetProcessLabel()
	{
		using SecurityDescriptor descriptor = new(_lowIntegrity);
		ThrowIfFailed(SetKernelObjectSecurity(GetCurrentProcess(), _labelSecurityInformation, descriptor.Handle));
	}

	private static void LowerToken()
	{
		HANDLE token;
		ThrowIfFailed(OpenProcessToken(GetCurrentProcess(), TOKEN.TOKEN_ADJUST_DEFAULT | TOKEN.TOKEN_QUERY, &token));
		try
		{
			byte* sid = stackalloc byte[(int)SECURITY.SECURITY_MAX_SID_SIZE];
			uint sidSize = SECURITY.SECURITY_MAX_SID_SIZE;
			ThrowIfFailed(CreateWellKnownSid(WELL_KNOWN_SID_TYPE.WinLowLabelSid, null, sid, &sidSize));

			TOKEN_MANDATORY_LABEL label = new() { Label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = SE.SE_GROUP_INTEGRITY } };
			ThrowIfFailed(SetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, &label, (uint)sizeof(TOKEN_MANDATORY_LABEL) + sidSize));
		}
		finally
		{
			CloseHandle(token);
		}
	}

	private static void ThrowIfFailed(BOOL result)
	{
		if (!result)
		{
			throw new Win32Exception(Marshal.GetLastSystemError());
		}
	}

	private sealed class SecurityDescriptor : IDisposable
	{
		public SecurityDescriptor(string definition)
		{
			void* handle;
			fixed (char* definitionPointer = definition)
			{
				ThrowIfFailed(ConvertStringSecurityDescriptorToSecurityDescriptorW(definitionPointer, SDDL.SDDL_REVISION_1, &handle, null));
			}

			Handle = handle;
		}

		public void* Handle { get; }

		public ACL* GetLabel()
		{
			BOOL isPresent;
			BOOL isDefaulted;
			ACL* acl;
			ThrowIfFailed(GetSecurityDescriptorSacl(Handle, &isPresent, &acl, &isDefaulted));
			return acl;
		}

		public void Dispose() => LocalFree((HLOCAL)Handle);
	}
}