using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Browsingway.UI;

/// <summary>
/// Texture of the renderer that the game has opened. The renderer paints directly into it.
/// </summary>
internal sealed unsafe class ImGuiSharedTexture : ImGuiTexture
{
	public ImGuiSharedTexture(HANDLE handle)
	{
		ID3D11Device* device = DxHandler.Device;
		if (device == null)
		{
			throw new Exception("Device is null");
		}

		// Open the shared resource
		Guid texture2DGuid = typeof(ID3D11Texture2D).GUID;
		void* texturePtr;
		HRESULT hr = device->OpenSharedResource(handle, &texture2DGuid, &texturePtr);
		if (hr.FAILED)
		{
			throw new Exception($"Could not open shared resource: {hr}");
		}

		SetTexture((ID3D11Texture2D*)texturePtr);
	}
}
