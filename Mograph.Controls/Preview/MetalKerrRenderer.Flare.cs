using System.Runtime.Versioning;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Controls.Preview;

/// <summary>The star looks' flares (RHI-2044): the light speed each star's flare is delayed by, and, before the frame,
/// the probe pass that finds where the stars' images land on the sensor (Task 3).</summary>
internal sealed partial class MetalKerrRenderer
{
    /// <summary>The looks buffer for a frame: the scene's looks, each star's H.w set to the light speed (its flare reaches a
    /// planet late by their distance over it), and after the terminator the flare sources the probe found.</summary>
    GpuLook[] FlareLooks(SceneData scene, in KerrUniforms u)
    {
        if (scene.Looks.Length == 0) return [default];
        var looks = (GpuLook[])scene.Looks.Clone();
        for (var i = 0; i < looks.Length && looks[i].Info.Y != BodyLook.End; i++)
            if (looks[i].Info.Y == BodyLook.Star) looks[i].H.W = u.LightSpeed;
        return looks;
    }
}
