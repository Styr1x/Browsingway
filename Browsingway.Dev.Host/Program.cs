using Browsingway.Dev.Support;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Style;
using Newtonsoft.Json;
using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Windows.Forms;
using TerraFX.Interop.DirectX;

namespace Browsingway.Dev.Host;

/// <summary>
/// Runs the plugin and its sample plugin in a normal window, without the game.
/// </summary>
internal static unsafe class Program
{
	// Own config and browser cache, the installed plugin is not touched
	private static string _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Browsingway.Dev.Host");
	private static string ConfigFile => Path.Combine(_dataDir, "Browsingway.json");

	/// <param name="args">
	/// Commands to run at the start, e.g. "/bw browser".
	/// "--data directory" uses another directory for config and cache.
	/// "--screenshot file" saves a picture after a few seconds and exits.
	/// </param>
	[STAThread]
	private static void Main(string[] args)
	{
		Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
		if (GetOption(args, "--data") is { } dataDir) _dataDir = Path.GetFullPath(dataDir);
		Directory.CreateDirectory(_dataDir);
		LinkInstalledCef();

		using GameWindow window = new();
		FakeDalamud dalamud = new((nint)window.Device, window.Handle)
		{
			ConfigDirectory = _dataDir,
			ImageLoader = window.LoadImage,
			PixelLoader = (specification, pixels) => window.CreateTexture(specification.Width, specification.Height, (DXGI_FORMAT)specification.DxgiFormat, pixels.Span),
			SavedConfig = File.Exists(ConfigFile) ? JsonConvert.DeserializeObject<Configuration>(File.ReadAllText(ConfigFile)) : null
		};
		dalamud.ConfigSaved += () => File.WriteAllText(ConfigFile, JsonConvert.SerializeObject(dalamud.SavedConfig, Formatting.Indented));
		dalamud.LogWritten += Console.WriteLine;

		PluginHost plugins = new(dalamud);
		ControlPanel panel = new(dalamud, plugins);
		using Bitmap backdropImage = Backdrop.Create();
		(ImTextureID backdrop, _) = window.LoadImage(backdropImage);
		window.Attach(Path.Combine(_dataDir, "imgui.ini"), () =>
		{
			dalamud.Update();
			ImGui.GetBackgroundDrawList().AddImage(backdrop, Vector2.Zero, ImGui.GetIO().DisplaySize);
			if (!panel.IsUiHidden)
			{
				Fake.Raise(dalamud.UiBuilder, "Draw");
			}

			panel.Draw();
		});
		SetUpImGui(dalamud);
		ImGui.GetIO().Fonts.Build();
		window.RebuildFonts();

		plugins.Update();
		window.Show();
		foreach (string command in args.Where(a => a.StartsWith('/')))
		{
			dalamud.RunCommand(command);
		}

		string? screenshot = GetOption(args, "--screenshot");
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (!window.IsCloseRequested)
		{
			Application.DoEvents();
			plugins.Update();
			window.RenderFrame();

			if (screenshot != null && stopwatch.Elapsed.TotalSeconds > 6)
			{
				window.SaveScreenshot(screenshot);
				break;
			}
		}

		plugins.Dispose();
	}

	private static string? GetOption(string[] args, string name)
	{
		int index = Array.IndexOf(args, name);
		return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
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
		string link = Path.Combine(_dataDir, "dependencies", "cef");
		if (Directory.Exists(link) || !DevPaths.IsCefInstalled) return;

		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		string target = Path.Combine(DevPaths.InstalledConfigDir, "dependencies", "cef");
		// Junctions don't need special permissions, unlike symbolic links
		using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
		process.WaitForExit();
	}
}
