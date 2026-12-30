using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.DirectX.D3D11_CREATE_DEVICE_FLAG;
using static TerraFX.Interop.DirectX.D3D_DRIVER_TYPE;

namespace Browsingway.Renderer;

internal static unsafe class DxHandler
{
	private static ID3D11Device* _device;
	private static ID3D11Texture2D* _probeTexture;

	public static ID3D11Device* Device => _device;

	public static bool Initialise(LUID adapterLuid)
	{
		// Find the adapter matching the luid from the parent process
		IDXGIFactory1* factory;
		Guid factoryGuid = typeof(IDXGIFactory1).GUID;
		HRESULT hr = CreateDXGIFactory1(&factoryGuid, (void**)&factory);
		if (hr.FAILED)
		{
			Console.Error.WriteLine($"FATAL: Could not create DXGI factory: {hr}");
			return false;
		}

		IDXGIAdapter* gameAdapter = null;
		List<LUID> foundLuids = new();

		uint i = 0;
		IDXGIAdapter* adapter;
		while (factory->EnumAdapters(i, &adapter) != DXGI.DXGI_ERROR_NOT_FOUND)
		{
			DXGI_ADAPTER_DESC desc;
			adapter->GetDesc(&desc);
			foundLuids.Add(desc.AdapterLuid);

			if (desc.AdapterLuid.HighPart == adapterLuid.HighPart && desc.AdapterLuid.LowPart == adapterLuid.LowPart)
			{
				gameAdapter = adapter;
				break;
			}

			adapter->Release();
			i++;
		}

		if (gameAdapter == null)
		{
			factory->Release();
			string foundLuidsStr = string.Join(",", foundLuids);
			Console.Error.WriteLine($"FATAL: Could not find adapter matching game adapter LUID {adapterLuid}. Found: {foundLuidsStr}.");
			return false;
		}

		// Use the adapter to build the device we'll use
		D3D11_CREATE_DEVICE_FLAG flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
#if DEBUG
		flags |= D3D11_CREATE_DEVICE_DEBUG;
#endif

		ID3D11Device* device;
		ID3D11DeviceContext* context;
		hr = D3D11CreateDevice(
			gameAdapter,
			D3D_DRIVER_TYPE_UNKNOWN, // Must be UNKNOWN when adapter is specified
			HMODULE.NULL,
			(uint)flags,
			null,
			0,
			D3D11.D3D11_SDK_VERSION,
			&device,
			null,
			&context);

		gameAdapter->Release();
		factory->Release();

		if (hr.FAILED)
		{
			Console.Error.WriteLine($"FATAL: Could not create D3D11 device: {hr}");
			return false;
		}

		// Release the immediate context - we get it as needed
		context->Release();

		_device = device;
		return true;
	}

	/// <summary>
	/// Creates a small shared texture that stays until the end. The plugin tries to open it, to find out if textures
	/// can be shared on this system (not with every version of Wine).
	/// </summary>
	/// <returns>Its handle, or zero if it failed.</returns>
	public static IntPtr CreateProbeTexture()
	{
		if (_probeTexture != null)
		{
			_probeTexture->Release();
			_probeTexture = null;
		}

		D3D11_TEXTURE2D_DESC desc = new()
		{
			Width = 16,
			Height = 16,
			MipLevels = 1,
			ArraySize = 1,
			Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
			SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
			Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
			BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
			MiscFlags = (uint)D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_SHARED
		};

		ID3D11Texture2D* texture;
		HRESULT hr = _device->CreateTexture2D(&desc, null, &texture);
		if (hr.FAILED)
		{
			Console.Error.WriteLine($"Could not create a shared texture: {hr}");
			return IntPtr.Zero;
		}

		_probeTexture = texture;

		IDXGIResource* resource;
		Guid resourceGuid = typeof(IDXGIResource).GUID;
		HANDLE handle = HANDLE.NULL;
		if (((IUnknown*)texture)->QueryInterface(&resourceGuid, (void**)&resource).SUCCEEDED)
		{
			resource->GetSharedHandle(&handle);
			resource->Release();
		}

		// Other devices only see what was submitted
		ID3D11DeviceContext* context;
		_device->GetImmediateContext(&context);
		context->Flush();
		context->Release();

		return (IntPtr)handle.Value;
	}

	public static void Shutdown()
	{
		if (_probeTexture != null)
		{
			_probeTexture->Release();
			_probeTexture = null;
		}

		if (_device != null)
		{
			_device->Release();
			_device = null;
		}
	}
}