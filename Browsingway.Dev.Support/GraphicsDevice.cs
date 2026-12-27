using Browsingway.UI;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace Browsingway.Dev.Support;

/// <summary>
/// D3D11 device that takes the place of the game's device.
/// </summary>
internal sealed unsafe class GraphicsDevice
{
	private readonly object _contextLock = new();
	private readonly ID3D11DeviceContext* _context;

	public GraphicsDevice()
	{
		ID3D11Device* device;
		ID3D11DeviceContext* context;
		D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, HMODULE.NULL, (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
			null, 0, D3D11.D3D11_SDK_VERSION, &device, null, &context).ThrowIfFailed();
		Device = device;
		_context = context;
	}

	public ID3D11Device* Device { get; }

	/// <summary>
	/// Reads a pixel as 0xAARRGGBB.
	/// </summary>
	public uint ReadPixel(ImGuiSharedTexture texture, int x, int y)
	{
		lock (_contextLock)
		{
			D3D11_TEXTURE2D_DESC desc;
			texture.Texture->GetDesc(&desc);
			desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
			desc.BindFlags = 0;
			desc.MiscFlags = 0;
			desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;

			ID3D11Texture2D* copy;
			Device->CreateTexture2D(&desc, null, &copy).ThrowIfFailed();
			_context->CopyResource((ID3D11Resource*)copy, (ID3D11Resource*)texture.Texture);

			D3D11_MAPPED_SUBRESOURCE mapped;
			_context->Map((ID3D11Resource*)copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped).ThrowIfFailed();
			uint pixel = *(uint*)((byte*)mapped.pData + (y * mapped.RowPitch) + (x * 4));
			_context->Unmap((ID3D11Resource*)copy, 0);
			copy->Release();
			return pixel;
		}
	}
}

internal static class HResultExtensions
{
	public static void ThrowIfFailed(this HRESULT hr) => System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
}
