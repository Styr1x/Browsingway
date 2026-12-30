using Browsingway.Common.Ipc;
using CefSharp;
using CefSharp.Structs;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using System.Diagnostics;
using Size = System.Drawing.Size;

namespace Browsingway.Renderer;

/// <summary>
/// Paints into a texture that the game opens with its own device. Nothing is copied between the processes.
/// </summary>
internal sealed unsafe class SharedTextureSink : FrameSink
{
	// CEF buffers are 32-bit BGRA
	private const byte _bytesPerPixel = 4;

	private readonly ID3D11Texture2D* _sharedTexture;
	private readonly ID3D11Texture2D* _viewTexture;
	private ID3D11Texture2D* _popupTexture;
	private IntPtr _sharedTextureHandle = IntPtr.Zero;

	public SharedTextureSink(Size size)
	{
		_sharedTexture = BuildViewTexture(size, true);
		_viewTexture = BuildViewTexture(size, false);
	}

	public override FrameSource Source => new(FrameTransport.SharedTexture, SharedTextureHandle, 0);

	private IntPtr SharedTextureHandle
	{
		get
		{
			if (_sharedTextureHandle == IntPtr.Zero)
			{
				IDXGIResource* resource;
				Guid resourceGuid = typeof(IDXGIResource).GUID;
				HRESULT hr = ((IUnknown*)_sharedTexture)->QueryInterface(&resourceGuid, (void**)&resource);
				if (hr.SUCCEEDED)
				{
					HANDLE sharedHandle;
					resource->GetSharedHandle(&sharedHandle);
					_sharedTextureHandle = (IntPtr)sharedHandle.Value;
					resource->Release();
				}
			}

			return _sharedTextureHandle;
		}
	}

	public override void Dispose()
	{
		_sharedTexture->Release();
		_viewTexture->Release();
		if (_popupTexture != null)
		{
			_popupTexture->Release();
		}
	}

	public override void SetPopupSize(Size size)
	{
		// Get a reference to the old texture, we'll make sure to assign a new texture before disposing the old one.
		ID3D11Texture2D* oldTexture = _popupTexture;

		// Build a texture for the new sized popup
		_popupTexture = BuildViewTexture(size, false);

		if (oldTexture != null)
		{
			oldTexture->Release();
		}
	}

	public override void Paint(PaintElementType type, Rect dirtyRect, in PaintLayers layers)
	{
		bool isView = type == PaintElementType.View;
		ID3D11Texture2D* targetTexture = isView ? _viewTexture : _popupTexture;
		if (targetTexture == null)
		{
			throw new Exception($"Target texture is null for paint type {type}");
		}

		byte[] pixels = isView ? layers.View : layers.Popup;
		int width = isView ? layers.ViewWidth : layers.PopupWidth;
		int height = isView ? layers.ViewHeight : layers.PopupHeight;

		// Calculate offset multipliers for the current buffer
		int rowPitch = width * _bytesPerPixel;
		int depthPitch = rowPitch * height;

		// Build the destination region for the dirty rect that we'll draw to
		D3D11_TEXTURE2D_DESC texDesc;
		targetTexture->GetDesc(&texDesc);

		D3D11_BOX destinationBox = new()
		{
			top = (uint)Math.Min(dirtyRect.Y, (int)texDesc.Height),
			bottom = (uint)Math.Min(dirtyRect.Y + dirtyRect.Height, (int)texDesc.Height),
			left = (uint)Math.Min(dirtyRect.X, (int)texDesc.Width),
			right = (uint)Math.Min(dirtyRect.X + dirtyRect.Width, (int)texDesc.Width),
			front = 0,
			back = 1
		};

		// Draw to the target
		ID3D11DeviceContext* context;
		DxHandler.Device->GetImmediateContext(&context);

		if (destinationBox.left < destinationBox.right && destinationBox.top < destinationBox.bottom)
		{
			fixed (byte* source = pixels)
			{
				context->UpdateSubresource(
					(ID3D11Resource*)targetTexture,
					0,
					&destinationBox,
					source + (dirtyRect.X * _bytesPerPixel) + (dirtyRect.Y * rowPitch),
					(uint)rowPitch,
					(uint)depthPitch);
			}
		}

		// composite final picture
		// draw view layer, first
		context->CopySubresourceRegion(
			(ID3D11Resource*)_sharedTexture,
			0,
			0,
			0,
			0,
			(ID3D11Resource*)_viewTexture,
			0,
			null);

		// draw popup layer if required
		if (layers.IsPopupVisible && _popupTexture != null)
		{
			context->CopySubresourceRegion(
				(ID3D11Resource*)_sharedTexture,
				0,
				(uint)layers.PopupPosition.X,
				(uint)layers.PopupPosition.Y,
				0,
				(ID3D11Resource*)_popupTexture,
				0,
				null);
		}

		context->Flush();
		context->Release();
	}

	/// <summary>
	/// Waits until the GPU has executed everything so far. Flush only submits the work, and the game's device is not
	/// synchronized with ours: it could still see a blank texture.
	/// </summary>
	public override void WaitUntilVisible()
	{
		ID3D11DeviceContext* context;
		DxHandler.Device->GetImmediateContext(&context);

		D3D11_QUERY_DESC desc = new() { Query = D3D11_QUERY.D3D11_QUERY_EVENT };
		ID3D11Query* query;
		if (DxHandler.Device->CreateQuery(&desc, &query).SUCCEEDED)
		{
			context->End((ID3D11Asynchronous*)query);
			Stopwatch stopwatch = Stopwatch.StartNew();
			while (context->GetData((ID3D11Asynchronous*)query, null, 0, 0) == S.S_FALSE && stopwatch.ElapsedMilliseconds < 100)
			{
				Thread.Yield();
			}

			query->Release();
		}

		context->Release();
	}

	private static ID3D11Texture2D* BuildViewTexture(Size size, bool isShared)
	{
		// Build the texture. Most of these properties are defined to match how CEF exposes the render buffer.
		D3D11_TEXTURE2D_DESC desc = new()
		{
			Width = (uint)size.Width,
			Height = (uint)size.Height,
			MipLevels = 1,
			ArraySize = 1,
			Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
			SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
			Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
			BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
			CPUAccessFlags = 0,
			MiscFlags = isShared ? (uint)D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_SHARED : 0
		};

		ID3D11Texture2D* texture;
		HRESULT hr = DxHandler.Device->CreateTexture2D(&desc, null, &texture);
		if (hr.FAILED)
		{
			throw new Exception($"Failed to create texture: {hr}");
		}

		return texture;
	}
}
