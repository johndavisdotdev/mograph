using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;

namespace Mograph.Tests;

public class GridLayoutTests
{
    // level 0: 96 nodes, core spacing 1, core ±20 cells, outer edge at 200
    static readonly GridMap G0 = GridMap.Make(96, 1, 20, 200, new D3(3, -2, 1));
    const long Plenty = 1L << 40;

    static void CheckNesting(List<Box> boxes)
    {
        Assert.Equal(0, boxes[0].Level); Assert.Equal(-1, boxes[0].Parent);
        for (var i = 1; i < boxes.Count; i++)
        {
            var b = boxes[i]; var p = boxes[b.Parent];
            Assert.Equal(b.Level - 1, p.Level);
            Assert.Equal(G0.H / Math.Pow(2, b.Level), b.H, 12);
            Assert.True((b.N - 1) % 2 == 0, "an even number of cells");
            if (p.Level == 0)
            {
                // inside level 0's core
                for (var a = 0; a < 3; a++) Assert.True(b.Lo[a] >= G0.Center[a] - 20 - 1e-9 && b.Hi[a] <= G0.Center[a] + 20 + 1e-9, $"box {i} leaves the core");
                continue;
            }
            for (var a = 0; a < 3; a++)
            {
                var k = (b.Origin[a] - p.Origin[a]) / p.H;
                Assert.Equal(Math.Round(k), k, 9);                                       // its origin is a node of its parent
                Assert.True(b.Lo[a] >= p.Lo[a] + GridLayout.Margin * p.H - 1e-9 && b.Hi[a] <= p.Hi[a] - GridLayout.Margin * p.H + 1e-9, $"box {i} is too near its parent's face");
            }
        }
        // no two boxes of one level overlap or nearly touch
        for (var i = 1; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
            {
                if (boxes[i].Level != boxes[j].Level) continue;
                var gap = Enumerable.Range(0, 3).Max(a => Math.Max(boxes[i].Lo[a] - boxes[j].Hi[a], boxes[j].Lo[a] - boxes[i].Hi[a]));
                Assert.True(gap >= GridLayout.Margin * boxes[i].H - 1e-9, $"boxes {i} and {j} touch");
            }
    }

    [Fact]
    public void OneCentre_MakesANestedTower()
    {
        var notes = new List<string>(); var c = new Centre(new D3(4.3, -1.1, 0.7), .125, 1.5);
        var boxes = GridLayout.Make(G0, [c], 32, 6, Plenty, notes);
        Assert.Equal(4, boxes.Count);                         // level 0 and levels 1–3 (spacing 1/8)
        CheckNesting(boxes);
        Assert.Empty(notes);
        foreach (var b in boxes.Skip(1)) Assert.True(b.Holds(c.X, 8), $"level {b.Level} does not hold its centre well inside");
        var finest = boxes[^1];
        Assert.True(finest.Holds(c.X + new D3(1.5, 0, 0)) && finest.Holds(c.X - new D3(0, 0, 1.5)));
    }

    [Fact]
    public void TwoFarCentres_MakeTwoTowersThatShareNoLevel()
    {
        var boxes = GridLayout.Make(G0, [new Centre(new D3(-9, -2, 1), .25, 1), new Centre(new D3(15, -2, 1), .25, 1)], 16, 6, Plenty, []);
        CheckNesting(boxes);
        Assert.Equal(2, boxes.Count(b => b.Level == 1)); Assert.Equal(2, boxes.Count(b => b.Level == 2));
    }

    [Fact]
    public void TwoNearCentres_MergeAtTheLevelsWhereTheyTouch_AndOnlyThere()
    {
        var boxes = GridLayout.Make(G0, [new Centre(new D3(1, -2, 1), .125, .5), new Centre(new D3(6, -2, 1), .125, .5)], 16, 6, Plenty, []);
        CheckNesting(boxes);
        Assert.Equal(1, boxes.Count(b => b.Level == 1));      // ±8 around each: one box
        Assert.Equal(2, boxes.Count(b => b.Level == 3));      // ±1 around each: two
        var both = boxes.Single(b => b.Level == 1);
        Assert.True(both.Holds(new D3(1, -2, 1), 4) && both.Holds(new D3(6, -2, 1), 4));
    }

    [Fact]
    public void ABoxNeverLeavesTheCore()
    {
        var notes = new List<string>();
        var near = GridLayout.Make(G0, [new Centre(new D3(3 + 17, -2, 1), .5, 1)], 16, 6, Plenty, notes);
        CheckNesting(near); Assert.Equal(2, near.Count); Assert.Empty(notes);    // shifted inward, still holding its centre
        Assert.True(near[1].Holds(new D3(20, -2, 1)));
        var outside = GridLayout.Make(G0, [new Centre(new D3(3, -2, 1), .25, 30)], 16, 6, Plenty, notes);   // must reach ±30: wider than the core
        Assert.Single(outside); Assert.Single(notes);
    }

    [Fact]
    public void TooMuchMemory_DropsTheFinestLevel_WithANote()
    {
        var notes = new List<string>(); var c = new Centre(new D3(3, -2, 1), .125, 1);
        var all = GridLayout.Make(G0, [c], 32, 6, Plenty, []);
        long bytes = all.Sum(b => 4L * b.N * b.N * b.N);
        var less = GridLayout.Make(G0, [c], 32, 6, bytes - 1, notes);
        Assert.Equal(all.Max(b => b.Level) - 1, less.Max(b => b.Level));
        Assert.Single(notes); CheckNesting(less);
    }

    [Fact]
    public void NoCentres_GivesLevel0Only()
    {
        Assert.Single(GridLayout.Make(G0, [], 32, 6, Plenty, []));
        Assert.Single(GridLayout.Make(G0, [new Centre(default, 2, 1)], 32, 6, Plenty, []));   // level 0 is fine enough
    }

    [Fact]
    public void ATowerAtTheCoresEdge_StaysNested()
    {
        // the body is 2 from the core's edge: its level-1 box is pushed inward, and the finer ones must follow it
        var notes = new List<string>(); var x = new D3(3 + 18, -2, 1);
        var boxes = GridLayout.Make(G0, [new Centre(x, .125, 1.5)], 32, 6, Plenty, notes);
        CheckNesting(boxes);
        // every box that is kept holds the body; the levels that could not are dropped, and that is said
        Assert.InRange(boxes.Count, 1, 3);
        Assert.All(boxes.Skip(1), b => Assert.True(b.Holds(x)));
        Assert.Contains(notes, n => n.Contains("too far"));
    }

    [Fact]
    public void ABodyItsBoxesCannotReach_LosesThem_WithANote()
    {
        // 1 from the core's edge, wanting five levels: the level-1 box is pushed 7 inward and the finest ones would miss the body
        var notes = new List<string>();
        var x = new D3(3 + 19.5, -2, 1);
        var boxes = GridLayout.Make(G0, [new Centre(x, 1.0 / 32, 2.5)], 32, 5, Plenty, notes);
        Assert.Contains(notes, n => n.Contains("too far"));
        Assert.True(boxes.Count < 6);
        Assert.All(boxes.Skip(1), b => Assert.True(b.Holds(x)));
    }
}
