using Browsingway.Common;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Browsingway.UI;

/// <summary>
/// Texture of the game that gets the frame data of the renderer from shared memory. For systems where the game can't open
/// the textures of the renderer (Wine). Copying the changes takes time in the thread that draws.
/// </summary>
internal sealed unsafe class ImGuiUploadedTexture : ImGuiTexture
{
	private const int _bytesPerPixel = 4;

	private readonly SharedFrameReader _frames;

	/// <param name="frames">Gets disposed with the texture.</param>
	public ImGuiUploadedTexture(SharedFrameReader frames)
	{
		_frames = frames;

		ID3D11Device* device = DxHandler.Device;
		if (device == null)
		{
			throw new Exception("Device is null");
		}

		// Same as the textures of the renderer
		D3D11_TEXTURE2D_DESC desc = new()
		{
			Width = (uint)frames.Width,
			Height = (uint)frames.Height,
			MipLevels = 1,
			ArraySize = 1,
			Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
			SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
			Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
			BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE
		};

		ID3D11Texture2D* texture;
		HRESULT hr = device->CreateTexture2D(&desc, null, &texture);
		if (hr.FAILED)
		{
			throw new Exception($"Could not create a texture with {frames.Width}x{frames.Height}: {hr}");
		}

		SetTexture(texture);

		// The renderer only tells us about the memory once it contains a frame
		Update();
	}

	public override void Update()
	{
		if (Texture == null || !_frames.TryTake(out byte* pixels, out FrameRect rect))
		{
			return;
		}

		if (!rect.IsEmpty)
		{
			D3D11_BOX box = new()
			{
				left = (uint)rect.X,
				top = (uint)rect.Y,
				right = (uint)(rect.X + rect.Width),
				bottom = (uint)(rect.Y + rect.Height),
				front = 0,
				back = 1
			};

			int rowPitch = _frames.Width * _bytesPerPixel;
			ID3D11DeviceContext* context;
			DxHandler.Device->GetImmediateContext(&context);
			context->UpdateSubresource((ID3D11Resource*)Texture, 0, &box, pixels + ((long)rect.Y * rowPitch) + (rect.X * _bytesPerPixel), (uint)rowPitch, 0);
			context->Release();
		}

		_frames.Release();
	}

	public override void Dispose()
	{
		base.Dispose();
		_frames.Dispose();
	}
}
