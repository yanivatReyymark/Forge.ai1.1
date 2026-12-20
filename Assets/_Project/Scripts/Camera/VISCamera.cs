using UnityEngine;

public class VISCamera : SimulationCamera
{
    protected override string RenderTextureName => "VISRenderTexture";
    protected override RenderTextureFormat RenderTextureFormat => RenderTextureFormat.RGB565;
}
