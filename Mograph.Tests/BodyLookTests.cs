using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Tests;

/// <summary>Star and planet layers ride on mesh layers: they take the mesh's (simulated) place, the star becomes the
/// scene's light there, and the mesh's own triangles stop being drawn.</summary>
public class BodyLookTests
{
    static readonly KerrCamera Cam = new(new Vec3(0, -50, 0), 90, 0, 0, 50);

    static (LayerStack Stack, MeshLayer Star, MeshLayer Planet, StarLayer S, PlanetLayer P) Scene()
    {
        var stack = new LayerStack();
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star", Mass = .5 };
        star.Params().First(p => p.Id == "scale").Set(20);
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet", Mass = .001, Motion = MeshMotion.Free };
        planet.Params().First(p => p.Id == "scale").Set(4);
        planet.SetTranslate(new Vector3(300, 0, 0));
        stack.Add(star); stack.Add(planet);
        var s = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id };
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        stack.Add(s); stack.Add(p);
        return (stack, star, planet, s, p);
    }

    [Fact]
    public void Looks_FollowTheSimulatedMesh()
    {
        var (stack, star, planet, _, _) = Scene();
        var compiler = new SceneCompiler();
        planet.SimTranslate = new Vector3(120, 250, -7);           // where the simulation has it now, not its start
        var d = compiler.Compile(stack, Cam, 3, false);
        var looks = d.Looks.TakeWhile(l => l.Info.Y != 0).ToList();
        Assert.Equal(2, looks.Count);
        var pl = looks.Single(l => l.Info.Y == BodyLook.Planet);
        var inst = d.Instances[pl.Info.X];
        Assert.Equal(new Vector3(120, 250, -7), inst.O2W.Translation);
        Assert.Equal(1, pl.A.X, 4);                                 // object-space radius of the unit sphere
        // the planet is lit by the star look
        var st = looks.IndexOf(looks.Single(l => l.Info.Y == BodyLook.Star));
        Assert.Equal(st, pl.Info.Z);
        // it moves on: the next frame the simulation has it elsewhere, and so has the look
        planet.SimTranslate = new Vector3(-80, 260, 3);
        d = compiler.Compile(stack, Cam, 4, false);
        pl = d.Looks.First(l => l.Info.Y == BodyLook.Planet);
        Assert.Equal(new Vector3(-80, 260, 3), d.Instances[pl.Info.X].O2W.Translation);
        // and the look meshes' own triangles are not drawn (the look draws the exact sphere instead)
        foreach (var l in new[] { star, planet })
        {
            var i = d.Instances.ToList().FindIndex(x => x.O2W.Translation == l.ObjectToWorld().Translation);
            Assert.True(d.Materials[d.Instances[i].Mat].P0 > 0);
        }
    }

    [Fact]
    public void Star_IsTheLight_AtItsSimulatedPlace_WithItsTemperaturesColour()
    {
        var (stack, star, _, s, _) = Scene();
        star.SimTranslate = new Vector3(10, -4, 2);
        s.Params().First(p => p.Id == "temperature").Set(3100);
        s.Params().First(p => p.Id == "brightness").Set(500);
        var d = new SceneCompiler().Compile(stack, Cam, 0, false);
        var light = Assert.Single(d.Lights);                       // the star is the scene's only light
        Assert.Equal(LightKind.Area, light.Type); Assert.Equal((int)AreaShape.Sphere, light.Shape);
        Assert.Equal(new Vector3(10, -4, 2), new Vector3(light.Pos.X, light.Pos.Y, light.Pos.Z));
        Assert.Equal(20, light.Pos.W, 3);                           // its radius
        // radiance: the disk's mean intensity at 3100 K, scaled to the brightness (mean luminance)
        var mean = LookTables.Star(3100).Mean * 500;
        Assert.Equal(mean.X, light.Color.X, mean.X * 1e-3); Assert.Equal(mean.Z, light.Color.Z, mean.Z * 1e-3);
        Assert.Equal(500, LookTables.Luminance(new Vector3(light.Color.X, light.Color.Y, light.Color.Z)), .5);
    }

    [Fact]
    public void A_Look_WithoutItsMesh_DrawsNothing_AndOldScenesAreUnchanged()
    {
        var (stack, star, planet, s, p) = Scene();
        stack.Remove(planet);
        var d = new SceneCompiler().Compile(stack, Cam, 0, false);
        Assert.Single(d.Looks, l => l.Info.Y != 0);
        // without looks: no terminator-only change to materials, and the mesh is drawn as before
        stack.Remove(s); stack.Remove(p);
        d = new SceneCompiler().Compile(stack, Cam, 0, false);
        Assert.Equal(0, d.Looks[0].Info.Y);
        Assert.All(d.Materials, m => Assert.Equal(-1, m.P0));
    }

    [Fact]
    public void Params_RoundTrip()
    {
        foreach (Layer l in new Layer[] { new StarLayer(), new PlanetLayer() })
            foreach (var p in l.Params())
            {
                var v = p.Min + .37 * (p.Max - p.Min); p.Set(v);
                Assert.Equal(v, p.Get(), 6);
            }
    }
}

/// <summary>The kernel with Bodies.metal spliced in builds on this machine's GPU.</summary>
public class BodyShaderTests
{
    [Fact]
    public void Kernel_WithBodies_Compiles()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new MetalKerrRenderer();                     // throws with the compiler's message if it does not build
        Assert.NotEqual(0, r.Device);
    }
}

/// <summary>The renderer carries Julia's tables (julia/MographLook, tested there) through to the shader unchanged.</summary>
public class LookTablesTests
{
    [Fact]
    public void Star_ReadsTheRow_AndInterpolatesBetweenRows()
    {
        var s = LookTables.Star(3100);
        Assert.Equal(2.36027881f, s.Centre.X, 5); Assert.Equal(1.07196736, s.LimbA[0], 6); Assert.Equal(-.662637205, s.LimbB[2], 6);
        Assert.Equal(1, LookTables.Luminance(s.Mean), 3);
        Assert.Equal(1.438777e-2 / (550e-9 * 3110), LookTables.Star(3110).X[1], 1e-5);   // x_c stays c₂/(λ_c Teff) between rows
        var a = LookTables.Star(3100).Centre; var b = LookTables.Star(3125).Centre; var m = LookTables.Star(3112.5).Centre;
        Assert.Equal((a.X + b.X) / 2, m.X, 5);
        Assert.Equal(LookTables.Star(2000).Centre, LookTables.Star(500).Centre);       // clamped to the table
    }

    [Fact]
    public void Planet_GetsTheAirScaledToItsRadiusAndSettings()
    {
        var air = LookTables.Air(3100);
        Assert.Equal(7.61659868e-06f, air.Rayleigh.X, 9);
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Id = "s" };
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Id = "p" };
        var look = new PlanetLayer { TargetLayerId = "p" };
        foreach (var q in look.Params()) if (q.Id == "density") q.Set(2);
        var (packed, _) = BodyLook.Pack([new StarLayer { TargetLayerId = "s" }, look], m => m == star ? 0 : 1, [star, planet], _ => (Vector3.Zero, 1));
        Assert.Equal(air.Rayleigh.Z * 2 * 6.371e6f, packed[1].B.Z, 1);
        Assert.Equal(1 + 100 / 6371f, packed[1].A.Z, 5);
    }
}
