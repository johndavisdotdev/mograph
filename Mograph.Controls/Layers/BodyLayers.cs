namespace Mograph.Controls.Layers;

/// <summary>
/// A look that rides on a mesh layer: it is drawn as the exact sphere that bounds the mesh, wherever the mesh is (its
/// keys, or the simulation when it moves freely), and the mesh's own triangles are no longer drawn. The mesh keeps
/// its mass, spin and motion: the look only changes what it looks like.
/// </summary>
public abstract class BodyLookLayer : Layer
{
    string? _target;
    /// <summary>The mesh layer the look is drawn on.</summary>
    public string? TargetLayerId { get => _target; set { _target = value; Touch(LayerChange.Structure | LayerChange.Light | LayerChange.Material); } }

    double _seed = 1;
    /// <summary>Picks a different pattern of the same kind (granules and spots, or continents and clouds).</summary>
    public double Seed { get => _seed; set { _seed = Math.Clamp(value, 0, 1000); Touch(LayerChange.Material); } }

    protected LayerParam Mat(string id, string name, string group, Func<double> get, Action<double> set, double min, double max, string unit = "", string format = "0.00") =>
        P(id, name, group, get, v => { set(Math.Clamp(v, min, max)); Touch(LayerChange.Material | LayerChange.Light); }, min, max, unit, format: format);
}

/// <summary>
/// A star's photosphere on a mesh: its colour and brightness from its effective temperature (Planck's law through the
/// CIE observer), limb darkening from a grey atmosphere at that temperature, convection cells (granulation and the
/// larger supergranulation network), cool starspots and a faint chromosphere and corona above the limb. The star is the
/// light of the scene from where its mesh is.
/// </summary>
public sealed class StarLayer : BodyLookLayer
{
    public override string KindLabel => "Star surface";
    public override string Glyph => "☼";
    public StarLayer() { Name = "Star surface"; }

    public double Temperature { get; private set; } = 3100;
    /// <summary>The disk's mean luminance in scene radiance units (what lights the scene; the centre is brighter).</summary>
    public double Brightness { get; private set; } = 400;
    /// <summary>The star's physical radius (km), so that granules and the chromosphere have their real sizes.</summary>
    public double RadiusKm { get; private set; } = 150000;
    /// <summary>Granulation: RMS temperature contrast of the convection cells (K) and their typical size (km).</summary>
    public double GranuleContrast { get; private set; } = 70;
    public double GranuleSizeKm { get; private set; } = 300;
    /// <summary>Starspots: the fraction of the surface they cover, and how much cooler the umbra is (K).</summary>
    public double SpotCoverage { get; private set; } = .08;
    public double SpotContrast { get; private set; } = 500;
    /// <summary>How fast the granules turn over (1 = a few minutes for the real ones; film seconds are compressed).</summary>
    public double Evolution { get; private set; } = 1;
    /// <summary>Chromosphere: brightness of the Hα rim and its height (km); corona: brightness of the faint outer glow.</summary>
    public double Chromosphere { get; private set; } = 1;
    public double ChromosphereKm { get; private set; } = 2000;
    public double Corona { get; private set; } = 1;
    public double Faculae { get; private set; } = 1;
    /// <summary>How strongly the camera's lens answers the star in view: glare, a six-bladed starburst and ghosts.</summary>
    public double Flare { get; private set; } = 1;
    /// <summary>Scales the grey atmosphere's limb darkening (1 = the grey atmosphere at this temperature; it darkens
    /// M dwarfs' limbs somewhat more than non-grey model atmospheres do).</summary>
    public double LimbDarkening { get; private set; } = 1;
    /// <summary>A flare event (RHI-2044, StellarFlare): the film time of its peak (s), its peak as the green (V-like) band's
    /// fractional brightening with the kernel at the disc's centre (0: no flare, the default), its full width at half
    /// maximum t½ (s), the kernel's blackbody temperature (K), and where the kernel sits in the star's own frame (deg).</summary>
    public double FlareTime { get; private set; }
    public double FlarePeak { get; private set; }
    public double FlareHalf { get; private set; } = 120;
    public double FlareTemp { get; private set; } = 9000;
    public double FlareLat { get; private set; }
    public double FlareLon { get; private set; }

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const string L = "Light", S = "Surface", A = "Above the surface";
        yield return Mat("temperature", "Temperature", L, () => Temperature, v => Temperature = v, 2000, 12000, "K", "0");
        yield return Mat("brightness", "Brightness (mean luminance)", L, () => Brightness, v => Brightness = v, 0, 20000, "", "0.0");
        yield return Mat("limb", "Limb darkening", L, () => LimbDarkening, v => LimbDarkening = v, 0, 1.5, "×");
        yield return Mat("radiusKm", "Physical radius", S, () => RadiusKm, v => RadiusKm = v, 10000, 2000000, "km", "0");
        yield return Mat("granuleContrast", "Granule contrast", S, () => GranuleContrast, v => GranuleContrast = v, 0, 400, "K", "0");
        yield return Mat("granuleSize", "Granule size", S, () => GranuleSizeKm, v => GranuleSizeKm = v, 20, 20000, "km", "0");
        yield return Mat("evolution", "Granule evolution", S, () => Evolution, v => Evolution = v, 0, 20, "×");
        yield return Mat("spots", "Spot coverage", S, () => SpotCoverage, v => SpotCoverage = v, 0, .6, "", "0%");
        yield return Mat("spotContrast", "Spot cooling", S, () => SpotContrast, v => SpotContrast = v, 0, 1500, "K", "0");
        yield return Mat("faculae", "Faculae", S, () => Faculae, v => Faculae = v, 0, 4, "×");
        yield return Mat("chromosphere", "Chromosphere", A, () => Chromosphere, v => Chromosphere = v, 0, 20, "×");
        yield return Mat("chromosphereKm", "Chromosphere height", A, () => ChromosphereKm, v => ChromosphereKm = v, 100, 50000, "km", "0");
        yield return Mat("corona", "Corona", A, () => Corona, v => Corona = v, 0, 50, "×");
        yield return Mat("flare", "Lens flare", "Camera", () => Flare, v => Flare = v, 0, 4, "×");
        const string E = "Flare event";
        yield return Mat("flareTime", "Flare peak time", E, () => FlareTime, v => FlareTime = v, -100000, 100000, "s", "0.00");
        yield return Mat("flarePeak", "Flare peak (V brightening)", E, () => FlarePeak, v => FlarePeak = v, 0, 50, "×", "0.00");
        yield return Mat("flareHalf", "Flare half-width t½", E, () => FlareHalf, v => FlareHalf = v, 1, 100000, "s", "0.0");
        yield return Mat("flareTemp", "Flare temperature", E, () => FlareTemp, v => FlareTemp = v, 4000, 40000, "K", "0");
        yield return Mat("flareLat", "Flare latitude", E, () => FlareLat, v => FlareLat = v, -90, 90, "°", "0.0");
        yield return Mat("flareLon", "Flare longitude", E, () => FlareLon, v => FlareLon = v, -180, 180, "°", "0.0");
        yield return Mat("seed", "Pattern", "Pattern", () => Seed, v => Seed = v, 0, 1000, "", "0.0");
    }
}

/// <summary>
/// A rocky planet on a mesh: procedural terrain at every scale down to the pixel (continents, mountain ranges, detail),
/// oceans, clouds, and a Rayleigh + Mie (+ ozone) atmosphere that is lit by the scene's star looks: a lit limb, a sky
/// whose colour comes from scattering the star's own spectrum, the star reddened low on the horizon, a soft terminator
/// and a dark night side.
/// </summary>
public sealed class PlanetLayer : BodyLookLayer
{
    public override string KindLabel => "Planet surface and air";
    public override string Glyph => "◍";
    public PlanetLayer() { Name = "Planet"; }

    public double RadiusKm { get; private set; } = 6371;
    // the air (Earth's, by default)
    public double AtmosphereKm { get; private set; } = 100;
    public double AirDensity { get; private set; } = 1;
    public double RayleighScaleKm { get; private set; } = 8;
    public double Haze { get; private set; } = 1;
    public double HazeScaleKm { get; private set; } = 1.2;
    public double HazeAnisotropy { get; private set; } = .8;
    public double Ozone { get; private set; } = 1;
    public double MultipleScattering { get; private set; } = 1;
    // the ground
    public double Ocean { get; private set; } = .6;
    public double ReliefKm { get; private set; } = 6;
    public double Ice { get; private set; } = .5;
    public double Vegetation { get; private set; } = .5;
    // clouds
    public double Clouds { get; private set; } = .5;
    public double CloudKm { get; private set; } = 4;
    public double CloudOpacity { get; private set; } = 1;
    /// <summary>Airglow and starlight on the night side, as a fraction of the day side's light.</summary>
    public double NightGlow { get; private set; } = 2e-4;
    // the halogen world (world = 1): a chlorine world whose air and ground the physics below set; Relief is its peak height
    /// <summary>The kind of world: 0 earth-like (the air, ground and clouds above), 1 halogen (chlorine vapour, rifts, storms); 0.5 and up is halogen.</summary>
    public bool IsHalogen => World >= .5;
    /// <summary>See <see cref="IsHalogen"/>.</summary>
    public double World { get; private set; }
    public double Gravity { get; private set; } = 3.71;
    public double O2Bar { get; private set; } = .8;
    public double DatumK { get; private set; } = 200;
    public double LapseKPerKm { get; private set; } = 3;
    public double TropopauseKm { get; private set; } = 20;
    public double Humidity { get; private set; } = .5;
    public double RiftKm { get; private set; } = 9;
    public double StormCover { get; private set; } = .3;
    public double StormTopKm { get; private set; } = 12;
    /// <summary>The erosion filter's switch: 0.5 and up cuts the gullies into a halogen world's terrain (the default),
    /// under it the terrain is the base field alone. The shader and the camera's placement both read it (Ruling BO).</summary>
    public double Erosion { get; private set; } = 1;

    public override IEnumerable<LayerParam> Params()
    {
        yield return OpacityParam();
        const string A = "Atmosphere", G = "Ground", C = "Clouds", H = "Halogen world";
        yield return Mat("world", "World type (0 earth-like, 1 halogen)", G, () => World, v => World = v, 0, 1, "", "0");
        yield return Mat("radiusKm", "Physical radius", G, () => RadiusKm, v => RadiusKm = v, 500, 70000, "km", "0");
        yield return Mat("ocean", "Ocean", G, () => Ocean, v => Ocean = v, 0, 1, "", "0%");
        yield return Mat("relief", "Relief", G, () => ReliefKm, v => ReliefKm = v, 0, 30, "km", "0.0");
        yield return Mat("ice", "Ice caps", G, () => Ice, v => Ice = v, 0, 1, "", "0%");
        yield return Mat("vegetation", "Vegetation", G, () => Vegetation, v => Vegetation = v, 0, 1, "", "0%");
        yield return Mat("atmosphereKm", "Atmosphere height", A, () => AtmosphereKm, v => AtmosphereKm = v, 0, 1000, "km", "0");
        yield return Mat("density", "Air density (Earth = 1)", A, () => AirDensity, v => AirDensity = v, 0, 20, "×");
        yield return Mat("rayleighH", "Air scale height", A, () => RayleighScaleKm, v => RayleighScaleKm = v, 1, 60, "km", "0.0");
        yield return Mat("haze", "Haze (aerosols)", A, () => Haze, v => Haze = v, 0, 20, "×");
        yield return Mat("hazeH", "Haze scale height", A, () => HazeScaleKm, v => HazeScaleKm = v, .2, 20, "km", "0.0");
        yield return Mat("hazeG", "Haze forward scattering", A, () => HazeAnisotropy, v => HazeAnisotropy = v, 0, .95);
        yield return Mat("ozone", "Ozone", A, () => Ozone, v => Ozone = v, 0, 10, "×");
        yield return Mat("multiScatter", "Multiple scattering", A, () => MultipleScattering, v => MultipleScattering = v, 0, 3, "×");
        yield return Mat("clouds", "Cloud cover", C, () => Clouds, v => Clouds = v, 0, 1, "", "0%");
        yield return Mat("cloudKm", "Cloud height", C, () => CloudKm, v => CloudKm = v, .5, 40, "km", "0.0");
        yield return Mat("cloudOpacity", "Cloud opacity", C, () => CloudOpacity, v => CloudOpacity = v, 0, 1, "", "0%");
        yield return Mat("nightGlow", "Night glow", "Night", () => NightGlow, v => NightGlow = v, 0, .05, "", "0.00000");
        yield return Mat("gravity", "Gravity", H, () => Gravity, v => Gravity = v, .5, 30, "m/s²", "0.00");
        yield return Mat("o2Bar", "O₂ pressure", H, () => O2Bar, v => O2Bar = v, 0, 10, "bar");
        yield return Mat("datumK", "Datum temperature", H, () => DatumK, v => DatumK = v, 100, 320, "K", "0");
        yield return Mat("lapse", "Lapse rate", H, () => LapseKPerKm, v => LapseKPerKm = v, 0, 10, "K/km");
        yield return Mat("tropopauseKm", "Tropopause", H, () => TropopauseKm, v => TropopauseKm = v, 1, 60, "km", "0.0");
        yield return Mat("humidity", "Cl₂ humidity", H, () => Humidity, v => Humidity = v, 0, 1, "", "0%");
        yield return Mat("riftKm", "Rift depth", H, () => RiftKm, v => RiftKm = v, 0, 15, "km", "0.0");
        yield return Mat("stormCover", "Storm cover", H, () => StormCover, v => StormCover = v, 0, 1, "", "0%");
        yield return Mat("stormTopKm", "Storm top", H, () => StormTopKm, v => StormTopKm = v, 1, 30, "km", "0.0");
        yield return Mat("erosion", "Erosion (0 off, 1 gullies)", H, () => Erosion, v => Erosion = v, 0, 1, "", "0");
        yield return Mat("seed", "Pattern", "Pattern", () => Seed, v => Seed = v, 0, 1000, "", "0.0");
    }
}
