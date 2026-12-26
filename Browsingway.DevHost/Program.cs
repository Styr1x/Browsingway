using Browsingway.DevSupport;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;
using Newtonsoft.Json;
using System.Diagnostics;
using System.Windows.Forms;

namespace Browsingway.DevHost;

/// <summary>
/// Runs the plugin in a normal window, without the game.
/// </summary>
internal static unsafe class Program
{
	// Own config and browser cache, the installed plugin is not touched
	private static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Browsingway.DevHost");
	private static readonly string ConfigFile = Path.Combine(DataDir, "Browsingway.json");

	/// <param name="args">
	/// Commands to run at the start, e.g. "/bw browser".
	/// "--screenshot file" saves a picture after a few seconds and exits.
	/// </param>
	[STAThread]
	private static void Main(string[] args)
	{
		Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
		Directory.CreateDirectory(DataDir);
		LinkInstalledCef();

		using GameWindow window = new();
		FakeDalamud dalamud = new((nint)window.Device, window.Handle)
		{
			ConfigDirectory = DataDir,
			TextureLoader = window.LoadTexture,
			SavedConfig = File.Exists(ConfigFile) ? JsonConvert.DeserializeObject<Configuration>(File.ReadAllText(ConfigFile)) : null
		};
		dalamud.ConfigSaved += () => File.WriteAllText(ConfigFile, JsonConvert.SerializeObject(dalamud.SavedConfig, Formatting.Indented));
		dalamud.LogWritten += Console.WriteLine;

		ControlPanel panel = new(dalamud);
		window.Attach(Path.Combine(DataDir, "imgui.ini"), () =>
		{
			dalamud.Update();
			if (!panel.IsUiHidden)
			{
				Fake.Raise(dalamud.UiBuilder, "Draw");
			}

			panel.Draw();
		});
		SetUpImGui(dalamud);
		ImGui.GetIO().Fonts.Build();
		window.RebuildFonts();

		Plugin plugin = new(dalamud.Services.PluginInterface);
		window.Show();
		foreach (string command in args.Where(a => a.StartsWith('/')))
		{
			dalamud.RunCommand(command);
		}

		int screenshotArg = Array.IndexOf(args, "--screenshot");
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (!window.IsCloseRequested)
		{
			Application.DoEvents();
			window.RenderFrame();

			if (screenshotArg >= 0 && stopwatch.Elapsed.TotalSeconds > 6)
			{
				window.SaveScreenshot(args[screenshotArg + 1]);
				break;
			}
		}

		plugin.Dispose();
	}

	private static void SetUpImGui(FakeDalamud dalamud)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		// Off by default in Dalamud as well
		io.ConfigFlags &= ~ImGuiConfigFlags.ViewportsEnable;
		StyleModelV1.DalamudStandard.Apply();

		// Fonts of the installed Dalamud, with the default size
		string? fontDir = Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "dalamudAssets"))
			.Select(d => Path.Combine(d, "UIRes")).FirstOrDefault(d => File.Exists(Path.Combine(d, "FontAwesomeFreeSolid.otf")));
		if (fontDir == null)
		{
			io.Fonts.AddFontDefault();
			return;
		}

		const float FontSize = 17;
		io.Fonts.AddFontFromFileTTF(Path.Combine(fontDir, "NotoSansCJKjp-Medium.otf"), FontSize);

		// Has to stay in memory until the fonts are built
		ushort* iconRange = (ushort*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(3, sizeof(ushort));
		iconRange[0] = 0xE000;
		iconRange[1] = 0xF8FF;
		ImFontPtr iconFont = io.Fonts.AddFontFromFileTTF(Path.Combine(fontDir, "FontAwesomeFreeSolid.otf"), FontSize, null, iconRange);
		dalamud.PushIconFont = () =>
		{
			ImGui.PushFont(iconFont);
			return Fake.Create<IDisposable>(("Dispose", _ =>
			{
				ImGui.PopFont();
				return null;
			}));
		};
	}

	/// <summary>
	/// Uses the CEF binaries of the installed plugin. If there are none, the plugin offers to download them to our own directory.
	/// </summary>
	private static void LinkInstalledCef()
	{
		string link = Path.Combine(DataDir, "dependencies", "cef");
		if (Directory.Exists(link) || !DevPaths.IsCefInstalled) return;

		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		string target = Path.Combine(DevPaths.InstalledConfigDir, "dependencies", "cef");
		// Junctions don't need special permissions, unlike symbolic links
		using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
		process.WaitForExit();
	}
}
