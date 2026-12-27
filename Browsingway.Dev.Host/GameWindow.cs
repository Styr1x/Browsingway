using Browsingway.Dev.Support;
using Dalamud.Bindings.ImGui;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Browsingway.Dev.Host;

/// <summary>
/// Takes the place of the game window: owns the D3D11 device and passes messages to Dalamud's backend.
/// </summary>
internal sealed unsafe class GameWindow : Form
{
	private const DXGI_FORMAT _backBufferFormat = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;

	private readonly IDXGISwapChain* _swapChain;
	private readonly ID3D11DeviceContext* _context;
	private readonly ConcurrentQueue<nint> _unusedTextures = new();
	private DalamudBackend? _backend;
	private Size _backBufferSize;

	public GameWindow()
	{
		Text = "Browsingway";
		ClientSize = new Size(1600, 900);
		StartPosition = FormStartPosition.CenterScreen;
		_backBufferSize = ClientSize;

		DXGI_SWAP_CHAIN_DESC desc = new()
		{
			BufferCount = 2,
			BufferDesc = new DXGI_MODE_DESC { Width = (uint)ClientSize.Width, Height = (uint)ClientSize.Height, Format = _backBufferFormat },
			BufferUsage = DXGI.DXGI_USAGE_RENDER_TARGET_OUTPUT,
			OutputWindow = (HWND)Handle,
			SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
			SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_DISCARD,
			Windowed = BOOL.TRUE
		};
		IDXGISwapChain* swapChain;
		ID3D11Device* device;
		ID3D11DeviceContext* context;
		DirectX.D3D11CreateDeviceAndSwapChain(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, HMODULE.NULL, (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
			null, 0, D3D11.D3D11_SDK_VERSION, &desc, &swapChain, &device, null, &context).ThrowIfFailed();
		_swapChain = swapChain;
		_context = context;
		Device = device;
	}

	public ID3D11Device* Device { get; }

	/// <summary>Set when the user closes the window. The plugin has to be unloaded before the window is gone.</summary>
	public bool IsCloseRequested { get; private set; }

	public void Attach(string iniPath, Action buildUi) => _backend = new DalamudBackend(_swapChain, buildUi) { IniPath = iniPath };

	public void RebuildFonts() => _backend!.RebuildFonts();

	public void RenderFrame()
	{
		if (WindowState == FormWindowState.Minimized || ClientSize.IsEmpty)
		{
			Thread.Sleep(50);
			return;
		}

		if (ClientSize != _backBufferSize)
		{
			_backBufferSize = ClientSize;
			_backend!.Resize(ClientSize.Width, ClientSize.Height,
				() => _swapChain->ResizeBuffers(0, (uint)ClientSize.Width, (uint)ClientSize.Height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, 0).ThrowIfFailed());
		}

		// Covered by the backdrop
		ID3D11Texture2D* backBuffer = GetBackBuffer();
		ID3D11RenderTargetView* target;
		Device->CreateRenderTargetView((ID3D11Resource*)backBuffer, null, &target).ThrowIfFailed();
		float* color = stackalloc float[] { 0.20f, 0.35f, 0.45f, 1f };
		_context->ClearRenderTargetView(target, color);
		target->Release();
		backBuffer->Release();

		_backend!.Render();
		_swapChain->Present(1, 0);

		// Not earlier, the frame may have used them
		while (_unusedTextures.TryDequeue(out nint texture))
		{
			((ID3D11ShaderResourceView*)texture)->Release();
		}
	}

	/// <summary>
	/// Uploads an image file, see <see cref="FakeDalamud.ImageLoader"/>.
	/// </summary>
	public (ImTextureID Handle, Action Release) LoadImage(string path)
	{
		using Bitmap bitmap = new(path);
		return LoadImage(bitmap);
	}

	public (ImTextureID Handle, Action Release) LoadImage(Bitmap bitmap)
	{
		BitmapData pixels = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		try
		{
			return CreateTexture(bitmap.Width, bitmap.Height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, new ReadOnlySpan<byte>((void*)pixels.Scan0, pixels.Stride * pixels.Height));
		}
		finally
		{
			bitmap.UnlockBits(pixels);
		}
	}

	/// <summary>
	/// Uploads pixels with 4 bytes each, see <see cref="FakeDalamud.PixelLoader"/>.
	/// </summary>
	public (ImTextureID Handle, Action Release) CreateTexture(int width, int height, DXGI_FORMAT format, ReadOnlySpan<byte> pixels)
	{
		D3D11_TEXTURE2D_DESC desc = new()
		{
			Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format,
			SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }, BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE
		};
		ID3D11Texture2D* texture;
		fixed (byte* data = pixels)
		{
			D3D11_SUBRESOURCE_DATA content = new() { pSysMem = data, SysMemPitch = (uint)width * 4 };
			Device->CreateTexture2D(&desc, &content, &texture).ThrowIfFailed();
		}

		ID3D11ShaderResourceView* view;
		Device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view).ThrowIfFailed();
		texture->Release();
		nint handle = (nint)view;
		return (new ImTextureID(handle), () => _unusedTextures.Enqueue(handle));
	}

	public void SaveScreenshot(string path)
	{
		ID3D11Texture2D* backBuffer = GetBackBuffer();
		D3D11_TEXTURE2D_DESC desc;
		backBuffer->GetDesc(&desc);
		desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
		desc.BindFlags = 0;
		desc.MiscFlags = 0;
		desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
		ID3D11Texture2D* copy;
		Device->CreateTexture2D(&desc, null, &copy).ThrowIfFailed();
		_context->CopyResource((ID3D11Resource*)copy, (ID3D11Resource*)backBuffer);
		backBuffer->Release();

		D3D11_MAPPED_SUBRESOURCE mapped;
		_context->Map((ID3D11Resource*)copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped).ThrowIfFailed();
		using Bitmap bitmap = new((int)desc.Width, (int)desc.Height, PixelFormat.Format32bppRgb);
		for (int y = 0; y < bitmap.Height; y++)
		for (int x = 0; x < bitmap.Width; x++)
		{
			byte* pixel = (byte*)mapped.pData + (y * mapped.RowPitch) + (x * 4);
			bitmap.SetPixel(x, y, Color.FromArgb(pixel[0], pixel[1], pixel[2]));
		}

		_context->Unmap((ID3D11Resource*)copy, 0);
		copy->Release();
		bitmap.Save(path, ImageFormat.Png);
	}

	protected override void WndProc(ref Message m)
	{
		// The plugin hooks the window later than Dalamud, so it sees the messages first - like in the game
		if (_backend?.ProcessWndProc(m.HWnd, (uint)m.Msg, m.WParam, m.LParam) is { } result)
		{
			m.Result = result;
			return;
		}

		base.WndProc(ref m);
	}

	protected override void OnFormClosing(FormClosingEventArgs e)
	{
		IsCloseRequested = true;
		e.Cancel = true;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) _backend?.Dispose();
		base.Dispose(disposing);
	}

	// ImGui covers the whole window
	protected override void OnPaintBackground(PaintEventArgs e)
	{
	}

	private ID3D11Texture2D* GetBackBuffer()
	{
		ID3D11Texture2D* backBuffer;
		Guid guid = typeof(ID3D11Texture2D).GUID;
		_swapChain->GetBuffer(0, &guid, (void**)&backBuffer).ThrowIfFailed();
		return backBuffer;
	}
}
