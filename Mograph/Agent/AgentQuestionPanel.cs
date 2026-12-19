using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lattice.Controls;

namespace Mograph;

/// <summary>
/// Takes the composer's place while the assistant waits for answers to its &lt;question&gt; blocks: a Lattice
/// <see cref="QuestionFlow"/> asks them one at a time, and the answers go back to the assistant together as one message.
/// A question that allows another answer gets an "Other" option, which asks for the text after the last question.
/// "Reply in your own words" gives the composer back.
/// </summary>
public sealed class AgentQuestionPanel : UserControl
{
    const string OtherId = "other";

    readonly IReadOnlyList<AgentQuestion> _questions;
    readonly Action<string> _send;
    readonly QuestionFlow _flow;
    readonly StackPanel _others = new() { Spacing = 8, IsVisible = false };
    readonly Button _skip;

    public AgentQuestionPanel(IReadOnlyList<AgentQuestion> questions, Action<string> send, Action skip)
    {
        _questions = questions;
        _send = send;
        var steps = questions.Select((q, i) =>
        {
            var options = q.Answers.Select((a, j) => new OptionListOption($"a{j}", a.Value, a.Detail)).ToList();
            if (q.AllowOther) options.Add(new OptionListOption(OtherId, "Other", "Write your own answer"));
            return new QuestionFlowStep($"q{i}", q.Title, options);
        }).ToList();
        _flow = new QuestionFlow { Steps = steps, CompleteLabel = "Send", IsInteractionEnabled = true };
        _flow.Completed += OnCompleted;

        _skip = new Button
        {
            Content = "Reply in your own words instead",
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "subtle" },
            Padding = new Thickness(8, 3),
            Opacity = 0.8,
        };
        _skip.Click += (_, _) => skip();

        // Scrolls when the pane is short, so the transcript above stays in view.
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(0, 4, 0, 8),
                Children = { _flow, _others, _skip },
            },
        };
    }

    /// <summary>The questions as the steps' ids see them, for tests and the dev hook.</summary>
    public IReadOnlyList<AgentQuestion> Questions => _questions;

    void OnCompleted(object? sender, QuestionFlowCompletedEventArgs e)
    {
        var answers = e.Answers;
        var needText = _questions.Select((q, i) => (q, i)).Where(t => Picked(answers, t.i).Contains(OtherId)).ToList();
        if (needText.Count == 0)
        {
            _skip.IsVisible = false;
            _send(Format(answers, new Dictionary<int, string>()));
            return;
        }

        // Keep the flow pending (locked) until the "Other" answers are written.
        var done = new TaskCompletionSource();
        e.Defer(done.Task);
        _others.Children.Clear();
        var boxes = new Dictionary<int, TextBox>();
        foreach (var (q, i) in needText)
        {
            var box = new TextBox { PlaceholderText = "Your answer", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 34, MaxHeight = 160 };
            boxes[i] = box;
            _others.Children.Add(new TextBlock { Text = q.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
            _others.Children.Add(box);
        }
        var sendButton = new Button { Content = "Send", HorizontalAlignment = HorizontalAlignment.Right, Classes = { "accent" }, IsEnabled = false };
        void Validate() => sendButton.IsEnabled = boxes.Values.All(b => !string.IsNullOrWhiteSpace(b.Text));
        foreach (var b in boxes.Values) b.TextChanged += (_, _) => Validate();
        sendButton.Click += (_, _) =>
        {
            var texts = boxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text!.Trim());
            _others.IsVisible = false;
            _skip.IsVisible = false;
            done.TrySetResult();
            _send(Format(answers, texts));
        };
        _others.Children.Add(sendButton);
        _others.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => boxes.Values.First().Focus());
    }

    static IReadOnlyList<string> Picked(IReadOnlyDictionary<string, IReadOnlyList<string>> answers, int i) =>
        answers.TryGetValue($"q{i}", out var ids) ? ids : [];

    /// <summary>The answers as the message the assistant receives (and the user sees): one line per question.</summary>
    string Format(IReadOnlyDictionary<string, IReadOnlyList<string>> answers, IReadOnlyDictionary<int, string> otherText)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < _questions.Count; i++)
        {
            var q = _questions[i];
            var labels = Picked(answers, i).Select(id => id == OtherId
                    ? (otherText.TryGetValue(i, out var t) ? t : "Other")
                    : int.TryParse(id.AsSpan(1), out var j) && j < q.Answers.Count ? q.Answers[j].Value : id)
                .ToList();
            // Plain text: the chat shows the user's messages as typed.
            sb.Append(q.Title).Append(" → ").AppendLine(labels.Count == 0 ? "(no answer)" : string.Join("; ", labels));
        }
        return sb.ToString().TrimEnd();
    }
}
