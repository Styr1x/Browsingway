using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.UI;
using Dalamud.Plugin.Services;
using TerraFX.Interop.Windows;

namespace Browsingway.Services;

/// <summary>
/// Creates the textures for the frame data of the renderer, and decides how it gets from there to the game.
/// Everything has to be called in the thread that draws.
/// </summary>
/// <param name="getRendererProcess">Gets a handle of the current render process.</param>
internal sealed class TextureFactory(IPluginLog log, Func<nint> getRendererProcess)
{
	// Found out with every start of the renderer, unknown until then
	private bool? _canShareTextures;
	private FrameTransportSetting _setting;

	/// <summary>
	/// Raised when <see cref="Transport"/> has changed, the renderer has to know about it.
	/// </summary>
	public event Action? TransportChanged;

	/// <summary>What the user wants.</summary>
	public FrameTransportSetting Setting
	{
		get => _setting;
		set => Change(() => _setting = value);
	}

	/// <summary>How the renderer should send its frame data.</summary>
	public FrameTransport Transport => Setting switch
	{
		FrameTransportSetting.SharedTexture => FrameTransport.SharedTexture,
		FrameTransportSetting.SharedMemory => FrameTransport.SharedMemory,
		_ => AutoTransport ?? FrameTransport.SharedTexture
	};

	/// <summary>What <see cref="FrameTransportSetting.Auto"/> uses on this system. Null until the renderer has started.</summary>
	public FrameTransport? AutoTransport => _canShareTextures switch
	{
		true => FrameTransport.SharedTexture,
		false => FrameTransport.SharedMemory,
		null => null
	};

	/// <summary>
	/// Checks if the game can open textures of this renderer. That doesn't work with every version of Wine.
	/// </summary>
	public void OnRendererReady(RendererReadyMessage msg)
	{
		bool canShare = msg.HasDxSharedTexturesSupport;
		string reason = "The render process has no graphics device";
		if (canShare)
		{
			try
			{
				new ImGuiSharedTexture((HANDLE)msg.ProbeTextureHandle).Dispose();
			}
			catch (Exception e)
			{
				canShare = false;
				reason = $"The game can't use textures of the render process ({e.Message})";
			}
		}

		if (!canShare)
		{
			log.Warning(Setting == FrameTransportSetting.SharedTexture
				? $"{reason}, but the settings demand it. Browsingway will probably not show anything."
				: $"{reason}. The frame data is copied through shared memory instead, that is slower.");
		}

		Change(() => _canShareTextures = canShare);
	}

	/// <summary>
	/// Creates the texture that the renderer has announced. Throws if that isn't possible, e.g. because the renderer has already replaced it.
	/// </summary>
	public ImGuiTexture Create(UpdateFrameMessage msg)
	{
		if (msg.Transport != FrameTransport.SharedMemory)
		{
			return new ImGuiSharedTexture((HANDLE)msg.Handle);
		}

		SharedFrameReader frames = SharedFrameReader.Open(getRendererProcess(), (nint)msg.Handle, msg.BufferId);
		try
		{
			return new ImGuiUploadedTexture(frames);
		}
		catch
		{
			frames.Dispose();
			throw;
		}
	}

	private void Change(Action change)
	{
		FrameTransport old = Transport;
		change();
		if (Transport != old)
		{
			TransportChanged?.Invoke();
		}
	}
}
