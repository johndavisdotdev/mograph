namespace Mograph.Controls.Swarm;

/// <summary>The film's beats the swarm keeps time by: the trip's arrival (the calm begins) and the collapse key.</summary>
public readonly record struct SwarmTimeline(double Arrive, double Collapse);

/// <summary>A craft's clip at a film time: which clip, how far into it, and the rig's channels there.</summary>
public readonly record struct ClipState(string Clip, double ClipTime, ChannelState Ch);

/// <summary>
/// Ruling 6. Idle (looping, the craft's own phase) until its crew's first brace cycle; from the arrival every crew
/// braces, charges and pulses every 6 s, starting at its own phase in [0, 6) s (wingmen ±0.15 s), so the crews join the
/// brace one by one over the first period. At the collapse key every craft starts the escape burn, holds its last frame
/// (full burn) for 20 s, then flames out (and holds the end of that).
/// </summary>
public static class ClipSchedule
{
    public const string Idle = "KS_idle", Brace = "KS_brace_charge_pulse", Escape = "KS_escape_burn", Flameout = "KS_flameout";
    public const double Period = 6, Hold = 20;

    public static ClipState At(Craft c, double t, SwarmTimeline k, KeystoneChannels ch)
    {
        string clip; double ct;
        if (t >= k.Collapse)
        {
            var tau = t - k.Collapse; var esc = ch.Duration(Escape);
            if (tau < esc + Hold) { clip = Escape; ct = Math.Min(tau, esc); }
            else { clip = Flameout; ct = tau - esc - Hold; }
        }
        else if (t >= k.Arrive + c.PhaseBrace)
        {
            clip = Brace; ct = (t - k.Arrive - c.PhaseBrace) % Period;
        }
        else { clip = Idle; ct = t + c.PhaseIdle; }
        return new ClipState(clip, ct, ch.At(clip, ct));
    }
}
