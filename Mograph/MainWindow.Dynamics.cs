using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;

namespace Mograph;

// Free fall and the spacetime solve run in SceneSimulation (Mograph.Controls), the same for the console app. The window
// keeps the solve button, its progress bar and status text, and the status line.
public partial class MainWindow
{
    SceneSimulation _sim = null!;
    CancellationTokenSource? _solveCts;

    bool SolvedCurrent => _sim.SolvedCurrent;

    void SetupDynamics()
    {
        _sim = new SceneSimulation(Preview, _anim);
        _sim.MotionEvent += SetStatus;
        // the simulation placed itself in Prepare; the window adds the solve's "out of date" after each placement
        Preview.Prepare = t =>
        {
            _sim.Apply(t);
            if (_sim.OutOfDate && _solveCts is null) SolveStatusText.Text = "out of date";
        };
        void Span() => _sim.SolveSpan = (double)(SolveSpanBox.Value ?? 20);
        Span();
        SolveSpanBox.ValueChanged += (_, _) => Span();
        SolveButton.Click += async (_, _) => await SolveSpacetime((SolveQuality)Math.Max(0, SolveQualityBox.SelectedIndex));
    }

    void ApplyDynamics(double t) => Preview.Prepare!(t);

    /// <summary>Solve the scene's spacetime (or cancel the solve running); see <see cref="SceneSimulation.SolveAsync"/>.</summary>
    async Task<string> SolveSpacetime(SolveQuality quality, bool wait = false, string? loadFrom = null, string? saveTo = null)
    {
        if (_solveCts is not null) { _solveCts.Cancel(); return "cancelled"; }
        _solveCts = new CancellationTokenSource(); var ct = _solveCts.Token;
        SolveButton.Content = "Cancel"; SolveProgress.IsVisible = true; SolveProgress.Value = 0;
        var progress = new Progress<(double F, string Note)>(p => { SolveProgress.Value = p.F; SolveStatusText.Text = $"{p.F:P0}"; Avalonia.Controls.ToolTip.SetTip(SolveStatusText, p.Note); });
        try
        {
            var r = await _sim.SolveAsync(quality, progress, ct, loadFrom, saveTo);
            if (r.Ok && r.Solved is { } s)
            {
                SolveStatusText.Text = s.Crashed ? $"unstable at {s.EndT / Preview.LightSpeed:0.#} s" : "current";
                Avalonia.Controls.ToolTip.SetTip(SolveStatusText, r.Message);
                SetStatus(s.Events.Count > 0 ? "Spacetime solved. " + s.Events[0] : "Spacetime solved.");
                Preview.Invalidate();
                return r.Message;
            }
            if (r.Message.StartsWith("Nothing to solve", StringComparison.Ordinal)) { SolveStatusText.Text = "no masses"; return r.Message; }
            if (r.Message == "Cancelled.") { SolveStatusText.Text = _sim.Solved is null ? "not solved" : "out of date"; return r.Message; }
            SolveStatusText.Text = "failed";
            var why = r.Message.StartsWith("Failed: ", StringComparison.Ordinal) ? r.Message["Failed: ".Length..] : r.Message;
            SetStatus("The spacetime solve failed: " + why);
            return "Failed: " + why;
        }
        finally { _solveCts.Dispose(); _solveCts = null; SolveButton.Content = "Solve"; SolveProgress.IsVisible = false; }
    }
}
