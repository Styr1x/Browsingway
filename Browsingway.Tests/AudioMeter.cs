using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Browsingway.Tests;

/// <summary>
/// Measures the sound Chromium really plays, using the mixer of Windows.
/// </summary>
internal static class AudioMeter
{
	private const int _allContexts = 23;

	public static bool IsAvailable => GetDevice() != null;

	/// <summary>
	/// Gets the current volume of all renderers that were started by this process, 0 to 1.
	/// </summary>
	public static float GetPeak()
	{
		if (GetDevice() is not { } device) return 0;

		Guid managerId = typeof(IAudioSessionManager2).GUID;
		Marshal.ThrowExceptionForHR(device.Activate(ref managerId, _allContexts, 0, out object manager));
		Marshal.ThrowExceptionForHR(((IAudioSessionManager2)manager).GetSessionEnumerator(out IAudioSessionEnumerator sessions));
		Marshal.ThrowExceptionForHR(sessions.GetCount(out int count));

		float peak = 0;
		DateTime start = Process.GetCurrentProcess().StartTime;
		for (int i = 0; i < count; i++)
		{
			Marshal.ThrowExceptionForHR(sessions.GetSession(i, out object session));
			((IAudioSessionControl2)session).GetProcessId(out uint processId);
			if (!IsOwnSubprocess(processId, start)) continue;

			((IAudioMeterInformation)session).GetPeakValue(out float value);
			peak = Math.Max(peak, value);
		}

		return peak;
	}

	private static bool IsOwnSubprocess(uint processId, DateTime start)
	{
		try
		{
			using Process process = Process.GetProcessById((int)processId);
			return process.ProcessName == "CefSharp.BrowserSubprocess" && process.StartTime > start;
		}
		catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			// Already gone, or a process of the system
			return false;
		}
	}

	private static IMMDevice? GetDevice() => ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 0, out IMMDevice device) == 0 ? device : null;

	#region Windows

	[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
	private class MMDeviceEnumerator;

	[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IMMDeviceEnumerator
	{
		void EnumAudioEndpoints();
		[PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
	}

	[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IMMDevice
	{
		[PreserveSig] int Activate(ref Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
	}

	[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IAudioSessionManager2
	{
		void GetAudioSessionControl();
		void GetSimpleAudioVolume();
		[PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
	}

	[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IAudioSessionEnumerator
	{
		[PreserveSig] int GetCount(out int count);
		[PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
	}

	[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IAudioSessionControl2
	{
		void GetState();
		void GetDisplayName();
		void SetDisplayName();
		void GetIconPath();
		void SetIconPath();
		void GetGroupingParam();
		void SetGroupingParam();
		void RegisterAudioSessionNotification();
		void UnregisterAudioSessionNotification();
		void GetSessionIdentifier();
		void GetSessionInstanceIdentifier();
		[PreserveSig] int GetProcessId(out uint processId);
	}

	[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IAudioMeterInformation
	{
		[PreserveSig] int GetPeakValue(out float peak);
	}

	#endregion
}