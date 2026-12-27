using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Browsingway.Tests;

/// <summary>
/// Draws plugin windows against the real renderer, with simulated input.
/// </summary>
[Collection(UiCollection.Name)]
public abstract partial class UiTest : IDisposable
{
	private readonly GameEnvTracker _environment;

	protected UiTest(RendererFixture fixture)
	{
		Fixture = fixture;
		unsafe
		{
			Dalamud = new FakeDalamud((nint)fixture.Graphics.Device);
		}

		AllowedSites = new AllowedSites(Config, () => SavedConfigs++);
		_environment = new GameEnvTracker(Dalamud.Services, new ActManager(Dalamud.Services));
		Overlays = new OverlayManager(Dalamud.Services, fixture.RenderProcess, DevPaths.PluginDir, WindowSystem, _environment, AllowedSites);
		fixture.Rpc.RendererReady += OnRendererReady;
	}

	private protected RendererFixture Fixture { get; }
	private protected FakeDalamud Dalamud { get; }
	private protected OverlayManager Overlays { get; }
	private protected Configuration Config { get; } = new() { Version = 1 };
	private protected AllowedSites AllowedSites { get; }
	private protected int SavedConfigs { get; private set; }
	private protected WindowSystem WindowSystem { get; } = new("Tests");
	private protected TestServer Server { get; } = new();

	/// <summary>Screen position of the page.</summary>
	protected abstract Vector2 ContentPos { get; }

	protected abstract void Draw();

	protected virtual void DisposeWindow()
	{
	}

	public void Dispose()
	{
		HoldKeys();
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddMouseButtonEvent(0, false);
		io.AddMousePosEvent(1500, 900);
		for (int i = 0; i < 3; i++) Frame();

		Fixture.Rpc.RendererReady -= OnRendererReady;
		DisposeWindow();
		Overlays.Dispose();
		_environment.Dispose();
		Server.Dispose();
	}

	// Same as in the plugin
	private void OnRendererReady(RendererReadyMessage _) => Dalamud.Services.Framework.RunOnFrameworkThread(Overlays.SyncNow);

	protected void MoveMouse(float x, float y)
	{
		ImGui.GetIO().AddMousePosEvent(ContentPos.X + x, ContentPos.Y + y);
		Run(0.02);
	}

	protected void Click()
	{
		Run(0.1);
		ImGui.GetIO().AddMouseButtonEvent(0, true);
		Run(0.05);
		ImGui.GetIO().AddMouseButtonEvent(0, false);
		Run(0.05);
	}

	/// <summary>
	/// Sets the held keys. This only affects the current thread, not the real keyboard.
	/// </summary>
	protected static void HoldKeys(params int[] virtualKeys)
	{
		byte[] state = new byte[256];
		foreach (int key in virtualKeys) state[key] = 0x80;
		SetKeyboardState(state);
	}

	protected void WaitUntil(Func<bool> condition, string description, int seconds = 10) => Fixture.WaitUntil(condition, description, seconds, Frame);
	protected void Run(double seconds) => Fixture.Run(seconds, Frame);

	protected void Frame()
	{
		Dalamud.Update();
		ImGui.NewFrame();
		Draw();
		ImGui.EndFrame();
	}

	[LibraryImport("user32.dll")]
	private static partial int SetKeyboardState([In] byte[] state);
}
