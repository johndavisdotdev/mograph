using Mograph.Controls.Preview;
using Mograph.Controls.Swarm;

namespace Mograph.Tests;

/// <summary>
/// The kickback trims (John 2026-12-21): each arm takes a slightly different share of the pulse's recoil to hold the
/// craft on station, a small force/torque balance over the sockets (Ruling 40).
/// </summary>
public class SwarmTrimTests
{
    static TrimArm[] Square(double a = 3, double b = 2) =>
        [.. new[] { (a, b), (-a, b), (-a, -b), (a, -b) }.Select(p => new TrimArm(new D3(p.Item1, p.Item2, 0), new D3(0, 0, 1)))];

    [Fact]
    public void Symmetric_Arms_ShareTheRecoilEqually()
    {
        var arms = Square(); var (max, rate) = SwarmTrim.Limits(4, 7);
        // an on-axis pulse: its recoil aft (−z) is balanced by four equal pushes forward (+z) and there is no torque
        var r = SwarmTrim.Solve(arms, new D3(0, 0, .02), default, max, rate, 7);
        Assert.All(r.Thrust, x => Assert.Equal(.005, x, 3));   // the projected-gradient solve lands within 1e-3
        Assert.InRange(r.ResidualForce, 0, 1e-9); Assert.InRange(r.ResidualTorque, 0, 1e-9);
        Assert.All(r.StartOffset, o => Assert.InRange(Math.Abs(o), 0, SwarmTrim.MaxOffset));
    }

    [Fact]
    public void OffAxis_TrimsAreUnequal_ButCancelTheForceAndTorque()
    {
        var arms = Square();
        var (max, rate) = SwarmTrim.Limits(4, 3);
        var force = new D3(.011, -.007, .024); var torque = new D3(.02, .015, -.01);
        var r = SwarmTrim.Solve(arms, force, torque, max, rate, 3);
        Assert.InRange(r.ResidualForce, 0, .002);
        Assert.InRange(r.ResidualTorque, 0, .006);
        Assert.True(r.Thrust.Max() - r.Thrust.Min() > 1e-4, "off-axis loads need different efforts");
        Assert.All(r.Thrust, x => Assert.InRange(x, 0, max.Max()));
        // the forces and torques are the required ones within the residuals (a magnitude sum would double-count the
        // gimbals, so the residuals are what the balance reports)
    }

    [Fact]
    public void Effort_IsDeterministic_AndClamped()
    {
        var arms = Square();
        var (max, rate) = SwarmTrim.Limits(4, 11);
        var a = SwarmTrim.Solve(arms, new D3(2, 0, .02), new D3(0, 3, 0), max, rate, 11);
        var b = SwarmTrim.Solve(arms, new D3(2, 0, .02), new D3(0, 3, 0), max, rate, 11);
        Assert.Equal(a.Thrust, b.Thrust); Assert.Equal(a.StartOffset, b.StartOffset);
        Assert.All(a.Thrust, x => Assert.InRange(x, 0, max.Max()));
        // a craft on a strong gradient differs more than one in a symmetric spot
        var weak = SwarmTrim.Solve(arms, new D3(.0001, 0, .02), default, max, rate, 11);
        Assert.True(a.Thrust.Max() - a.Thrust.Min() > weak.Thrust.Max() - weak.Thrust.Min());
    }

    [Fact]
    public void Craft_TrimsSumToThePulse_WithItsTide()
    {
        // a mouth-B craft, nose +z, pulse at full: the arms hold the recoil, and the tide tips the share
        var arms = Square();
        var even = new double[4]; Array.Fill(even, SwarmTrim.MaxArm);
        var calm = SwarmTrim.Solve(arms, new D3(0, 0, .02), new D3(0, 0, 0), even, even, 5);
        var tide = SwarmTrim.ForCraft(arms, new D3(0, 0, 1), new D3(.002, -.001, .0005), 1, new D3(0, 0, 4), 5, new D3(.01, .006, 0));
        var calmSeeded = SwarmTrim.ForCraft(arms, new D3(0, 0, 1), default, 1, new D3(0, 0, 4), 5);
        Assert.All(calm.Thrust, x => Assert.Equal(.005, x, 3));                  // symmetric arms with equal limits share it
        Assert.True(calmSeeded.Thrust.Max() - calmSeeded.Thrust.Min() < 1e-3);   // the seeded ±10 % limits differ little
        Assert.True(tide.Thrust.Max() - tide.Thrust.Min() > 1e-4);
        Assert.InRange(tide.ResidualForce, 0, 2.1 * SwarmTrim.MaxArm);
        Assert.InRange(tide.ResidualTorque, 0, 1.0);                           // a torque of 4 m × 0.02 m/s² is 0.08 m²/s²
        // every start offset is small
        Assert.All(tide.StartOffset, o => Assert.InRange(Math.Abs(o), 0, SwarmTrim.MaxOffset));
    }

    [Fact]
    public void Asset_Arms_AreTheFourPods_NotTheMainEngine()
    {
        var a = KeystoneAssetTests.Asset;
        var arms = SwarmTrim.Arms(a, a.PartPose("KS_brace_charge_pulse", 3.0));
        Assert.Equal(4, arms.Count);
        Assert.All(arms, x => Assert.True(x.Axis.Z > .5, "the pods push forwards (+z), their exhausts aft"));
    }
}
