using Mograph.Controls.Preview;

namespace Mograph.Tests;

public class KerrShaderTests
{
    /// <summary>The preview kernel compiles as the app compiles it (at run time, with the bodies' looks spliced in).</summary>
    [Fact]
    public void Kernel_Compiles()
    {
        using var r = new MetalKerrRenderer();
        Assert.NotEqual(0, r.Device);
    }
}
