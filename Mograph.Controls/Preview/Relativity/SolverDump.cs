using System.Globalization;
using System.Text;

namespace Mograph.Controls.Preview.Relativity;

/// <summary>
/// Writes what another implementation of this solver needs to be compared with it (the Julia port: see
/// docs/superpowers/specs/2026-12-13-julia-solver-design.md, "Equality"): the grids, the numbers the kernels share, the
/// starting state, one right-hand side and the constraint on it, and the state after some steps. The solve it is
/// called from goes on as if it had not been: only scratch buffers are written, and the state is put back.
/// </summary>
internal static unsafe class SolverDump
{
    /// <summary>Where to write (null: nowhere). Tests set this around a solve.</summary>
    public static string? Dir;
    public const int Steps = 16;

    static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture) is var s && (s.Contains('.') || s.Contains('E') || s.Contains("NaN") || s.Contains("Infinity")) ? s.Replace("E", "e") : s + ".0";
    static string V(D3 x) => $"[{F(x.X)}, {F(x.Y)}, {F(x.Z)}]";

    static void Write(string path, float* p, long count)
    {
        using var f = File.Create(path);
        for (long o = 0; o < count;) { var c = (int)Math.Min(count - o, 1 << 24); f.Write(new ReadOnlySpan<byte>(p + o, c * 4)); o += c; }
    }
    static void Write(string path, double[] a) => File.WriteAllBytes(path, System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()).ToArray());

    /// <summary>What the starting data were solved from and what the solve gave, for the manifest (and the box solve's u).</summary>
    public static string Start(string dir, IReadOnlyList<Puncture> holes, IReadOnlyList<StarData> stars, InitialData id, D3 centre, double halfWidth, double hTarget, double lc, bool relaxed, IReadOnlyList<string> notes)
    {
        Directory.CreateDirectory(dir);
        Write(Path.Combine(dir, "id_u.bin"), id.U);
        var t = new StringBuilder();
        t.AppendLine($"\n[start]\ncentre = {V(centre)}\nhalfwidth = {F(halfWidth)}\nhtarget = {F(hTarget)}\nlc = {F(lc)}\nnb = {id.Nb}\nhb = {F(id.Hb)}\nlo = {V(id.Lo)}\nmonopole = {F(id.MonopoleC)}\nbaremass = [{string.Join(", ", id.BareMass.Select(F))}]\nrelaxed = {(relaxed ? "true" : "false")}");
        t.AppendLine($"relaxnote = \"{notes.LastOrDefault(n => n.Contains("starting data relaxed") || n.Contains("relaxing the starting data") || n.Contains("starting data with wormholes")) ?? ""}\"");
        foreach (var h in holes) t.AppendLine($"\n[[puncture]]\nx = {V(h.X)}\nmass = {F(h.Mass)}\np = {V(h.P)}\ns = {V(h.S)}");
        foreach (var s in stars) t.AppendLine($"\n[[star]]\nx = {V(s.X)}\nradius = {F(s.Radius)}\nmass = {F(s.Mass)}\nv = {V(s.V)}\ntag = {s.Tag}\ngamma = {F(s.Gamma)}");
        return t.ToString();
    }

    public static void Run(string dir, MetalCompute M, GridSet gs, NRU uni, IReadOnlyList<Centre>? centres, D3? anchor, int boxN, int levels, long maxBytesPerVar, double hamStart, string start)
    {
        Directory.CreateDirectory(dir);
        var map = gs.Grids[0].Map!;
        var t = new StringBuilder();
        t.AppendLine($"nv = {gs.Nv}\nhydro = {(gs.Hydro ? "true" : "false")}\nflags = {uni.flags}\nsteps = {Steps}");
        t.AppendLine($"sigma = {F(uni.sigma)}\neta = {F(uni.eta)}\ngamma = {F(uni.gamma)}\nrhoatm = {F(uni.rhoAtm)}\ndt = {F(uni.dt)}\nalphaexc = {F(uni.alphaExc)}\nwmax = {F(uni.wMax)}\nchifloor = {F(uni.chiFloor)}");
        t.AppendLine($"boxn = {boxN}\nlevels = {levels}\nmaxbytespervar = {maxBytesPerVar}\nham = {F(hamStart)}\nwormholes = {(gs.Atlas is null ? "false" : "true")}");
        if (anchor is { } an) t.AppendLine($"anchor = {V(an)}");
        t.AppendLine($"\n[map]\nn = {map.N}\nh = {F(map.H)}\ncore = {F(map.CoreCells)}\nk = {F(map.K)}\nouter = {F(map.Outer)}\ncenter = {V(map.Center)}");
        foreach (var g in gs.Grids) t.AppendLine($"\n[[box]]\nlevel = {g.Box.Level}\nn = {g.N}\nh = {F(g.Box.H)}\norigin = {V(g.Box.Origin)}\nparent = {g.Parent}");
        foreach (var c in centres ?? []) t.AppendLine($"\n[[centre]]\nx = {V(c.X)}\nspacing = {F(c.Spacing)}\nreach = {F(c.Reach)}");
        if (gs.Atlas is { } at)
        {
            t.AppendLine($"\n[atlas]\nperiods = [{string.Join(", ", at.Periods.Select(F))}]");
            foreach (var m in at.Mouths) t.AppendLine($"\n[[mouth]]\nc = {V(m.C)}\nex = {V(m.Ex)}\ney = {V(m.Ey)}\nez = {V(m.Ez)}\na = {F(m.A)}\nain = {F(m.AIn)}\ndepth = {F(m.Depth)}\nwormhole = {m.Wormhole}\nside = {m.Side}");
        }
        t.Append(start);
        File.WriteAllText(Path.Combine(dir, "manifest.toml"), t.ToString());
        Write(Path.Combine(dir, "map_x.bin"), map.X); Write(Path.Combine(dir, "map_j.bin"), map.J); Write(Path.Combine(dir, "map_c2.bin"), map.C2);

        // the starting state, and one right-hand side on it (with the constraint)
        var saved = new float[gs.Grids.Count][];
        {
            var bt = M.Begin();
            foreach (var g in gs.Grids)
            {
                bt.Run("bssn_rhs", g.N3, g.Uni, g.U, g.K, g.MapBuf, g.Mat, g.Ham, gs.Mouths);
                if (gs.Hydro) bt.Run("hydro_rhs", g.N3, g.Uni, g.U, g.Prim, g.Mat, g.K, g.MapBuf);
            }
            bt.Commit();
        }
        for (var gi = 0; gi < gs.Grids.Count; gi++)
        {
            var g = gs.Grids[gi]; long len = (long)gs.Nv * g.N3;
            Write(Path.Combine(dir, $"start_{gi}.bin"), g.u, len);
            Write(Path.Combine(dir, $"rhs_{gi}.bin"), MetalCompute.Ptr<float>(g.K), len);
            if (gs.Hydro) { Write(Path.Combine(dir, $"prim_{gi}.bin"), MetalCompute.Ptr<float>(g.Prim), 9L * g.N3); Write(Path.Combine(dir, $"mat_{gi}.bin"), MetalCompute.Ptr<float>(g.Mat), 10L * g.N3); }
            saved[gi] = new ReadOnlySpan<float>(g.u, checked((int)len)).ToArray();
        }
        {
            var bt = M.Begin();
            foreach (var g in gs.Grids) { var us = g.Uni; us.flags = (g.Uni.flags & (8 | 32 | 64)) | 1; bt.Run("bssn_rhs", g.N3, us, g.U, g.K, g.MapBuf, g.Mat, g.Ham, gs.Mouths); }
            bt.Commit();
        }
        for (var gi = 0; gi < gs.Grids.Count; gi++) Write(Path.Combine(dir, $"ham_{gi}.bin"), MetalCompute.Ptr<float>(gs.Grids[gi].Ham), gs.Grids[gi].N3);

        // some steps on, then back
        { var bt = M.Begin(); gs.Step(bt, Steps); bt.Commit(); }
        for (var gi = 0; gi < gs.Grids.Count; gi++) Write(Path.Combine(dir, $"after_{gi}.bin"), gs.Grids[gi].u, (long)gs.Nv * gs.Grids[gi].N3);
        for (var gi = 0; gi < gs.Grids.Count; gi++) saved[gi].AsSpan().CopyTo(new Span<float>(gs.Grids[gi].u, saved[gi].Length));
        if (gs.Hydro) { var bt = M.Begin(); foreach (var g in gs.Grids) bt.Run("hydro_c2p", g.N3, g.Uni, g.U, g.Prim, g.Mat); bt.Commit(); }
    }
}
