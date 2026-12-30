using Dalamud.Bindings.ImGui;
using System.Numerics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Browsingway.UI;

/// <summary>
/// Texture of the game's device with the current frame of a web content.
/// </summary>
internal abstract unsafe class ImGuiTexture : IDisposable
{
	private ID3D11ShaderResourceView* _view;
	private ID3D11Texture2D* _texture;
	private Vector2 _size;
	private ImTextureID _textureId;

	internal ID3D11Texture2D* Texture => _texture;
	internal Vector2 Size => _size;
	internal ImTextureID Id => _textureId;

	/// <summary>
	/// Takes a texture over, it gets released in any case.
	/// </summary>
	protected void SetTexture(ID3D11Texture2D* texture)
	{
		// Get the texture description
		D3D11_TEXTURE2D_DESC texDesc;
		texture->GetDesc(&texDesc);

		// Create the shader resource view
		D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc = new()
		{
			Format = texDesc.Format, ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D, Texture2D = new D3D11_TEX2D_SRV {MostDetailedMip = 0, MipLevels = texDesc.MipLevels}
		};

		ID3D11ShaderResourceView* view;
		HRESULT hr = DxHandler.Device->CreateShaderResourceView((ID3D11Resource*)texture, &srvDesc, &view);
		if (hr.FAILED)
		{
			texture->Release();
			throw new Exception($"Could not create shader resource view: {hr}");
		}

		_texture = texture;
		_view = view;
		_size = new Vector2(texDesc.Width, texDesc.Height);
		_textureId = new ImTextureID((nint)_view);
	}

	/// <summary>
	/// Makes sure that it shows the newest frame. Has to be called before it is drawn, in the thread that draws.
	/// </summary>
	public virtual void Update()
	{
	}

	public virtual void Dispose()
	{
		if (_texture == null)
		{
			return;
		}

		_view->Release();
		_texture->Release();
		_view = null;
		_texture = null;
	}

	public void Render()
	{
		Update();
		ImGui.Image(_textureId, _size);
	}
}
