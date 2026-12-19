using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Anthropic;
using Anthropic.Core;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Lattice.Controls;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using AiMessage = Microsoft.Extensions.AI.ChatMessage;
using UiMessage = Lattice.Controls.ChatMessage;

namespace Mograph;

/// <summary>
/// The assistant tab: a Lattice chat thread driven by a Microsoft Agent Framework agent on Claude, with the scene tools.
/// One agent session lives for the life of the panel, so the conversation carries across turns.
/// </summary>
public sealed class AgentChatPanel : UserControl
{
    public const string DefaultModel = "claude-opus-5-5";

    const string Instructions = """
You are the assistant inside Mograph, a playground for rendering 3D scenes in non-Euclidean space: around black holes,
wormholes and other gravitational lenses. The scene (meshes, lights, volume and screen shader layers) is ray traced
along light paths bent by gravity. Gravity is built in: every mesh layer has mass and spin parameters (geometric units,
G = c = 1, lengths in scene units), and light follows the geodesics of the superposed Kerr–Schild field of all massive
meshes. A mesh whose radius is inside its own horizon r₊ = M + √(M² − a²) collapses into a black hole (its surface is
no longer drawn); spinning holes also have a Cauchy horizon r₋, a ring singularity and a repulsive r < 0 region beyond
the ring, all from the same metric. Light takes time to arrive (render setting "light speed"), so moving meshes are seen
where they were, red/blueshifted by gravity and motion. A mesh's motion is "free" (new meshes) or "keyframed" (set with
set_mesh_motion). A free mesh's start position (tx, ty, tz), start velocity (vx, vy, vz, units/s) and acceleration
(ax, ay, az, units/s², the thrust an on-board accelerometer reads; may be keyed) are initial conditions at film time 0;
after that its path is a geodesic of every other mass's field (boosted Kerr–Schild, superposed), so orbits precess,
infalling meshes cross horizons and are swallowed (their mass joins the hole). A circular orbit at radius r around mass M
needs speed √(M/r) × light speed. Keyframed massive meshes still pull on free ones. That superposed field is the fast
approximation; solve_spacetime (minutes on the GPU) instead solves Einstein's field equations for the whole film: black
holes as moving punctures, other massive meshes as relativistic fluid, so binaries radiate gravitational waves, inspiral
and merge, changes in gravity travel outward at light speed, and stars can be tidally torn. While that solve is current,
every massive or free mesh moves as it says (keyframes on massive meshes are ignored) and final renders with "solve the
field equations" trace light through it; any edit to masses, motion or light speed makes it out of date. A body that
falls into a spinning hole can pass through the ring inside it to the r < 0 side. Light speed is always finite. An accretion disk layer orbits a massive mesh; a star field
layer is the sky. create_mesh_layer with path "primitive:sphere" makes a unit sphere. A wormhole layer
(create_wormhole_layer) is part of the same gravity: two mouths (a.* and b.* parameters: position, start velocity,
rotation, spin ±0.95, mass) joined by a throat of areal radius `radius` and length `length`. Light, free meshes and the
camera pass through it; each mouth drags frames, falls freely, and has a mass that grows by whatever enters it and
shrinks by whatever leaves it (a mouth whose mass reaches radius/π is a black hole). A mass near one mouth does not pull
through the throat as a whole: only a weak tidal (dipole) part leaks, and the two mouths' clocks drift apart, so `offset`
(seconds mouth B is later than A) changes over the film. A custom spacetime layer (Metal,
defining metric_lower, observer and trace) replaces the built-in gravity for other exotic metrics. The
coordinate plane (axes and the z = 0 grid) is a viewport guide; set_coordinate_plane shows or hides it.

Use the tools to look at and change the scene. Prefer looking before changing: list_layers and describe_layer give
names and parameters; get_viewport_preview shows the frame (call it again after a change to check the result).
Times can be given as seconds or timecode (HH:MM:SS:FF or MM:SS:FF, 30 fps). Keyframes live on per-property curves; a
property with keys follows its curve while playing or scrubbing, so update its keys rather than only its value.
Custom shader layers are Metal: a struct Params (each field a keyable slider, annotated // @param min= max= default=)
and float4 volume(VolumeIn in, constant Params& p) and/or float4 screen(ScreenIn in, constant Params& p), and/or a
spacetime: float4 metric_lower(float4 v, float3 x, constant Params& p), float4 observer(float3 x, constant Params& p) and
int trace(thread Ray& ray, thread float4& emit, thread float& emitT, constant Params& p) (read the black hole's source
for a worked example), plus optional float3 background(float3 dir, constant Params& p). Helpers fbm,
vnoise, h13 and blackbody are available. After update_shader_source, read the build result it returns and fix errors.
Keep replies short; say what you changed.

If the user's request could not be achieved in an acceptable manner, or if a better or different result is possible that
might lead to a more desirable outcome, explain the situation, and format the question (i.e. "What course would you like to take?")
and the answers in a custom XML block:
<question title="What course would you like to take?">
    <answer value="Re-solve at normal or high quality">so the grid can resolve the hole. This will take longer than the draft's 68 minutes.</answer>
    <answer value="Make the black hole heavier">or example mass 5–10 instead of 1. It would be bigger on the grid and would pull the star in faster.</answer>
    <answer value="Skip the solve and use the faster built-in gravity.">This draft solve is now saved, so the scene follows it until it's out of date. Changing a mass or the motion settings will switch it back to the built-in gravity, which should show the star falling in, but without gravitational waves or tidal tearing.</answer>
</question>

If the user is also allowed to provide a freeform other answer, include <other /> inside the question block. Content inside the answer blocks can contain markdown formatted text.
Multiple independent questions can be chained in a series to ask several questions without a back-and-forth conversation with the user.

If your response needs to display an image to the user, use the common image markdown syntax ![](<image_url>), where image_url can be an https:// URI or a file:// URI.

For explaining some of the advanced math required, use the common math markdown syntax $$<math>$$, where math is the LaTeX representation of the math.
""";

    readonly ChatThread _thread = new();
    readonly ObservableCollection<UiMessage> _messages = [];
    readonly IList<AITool> _tools;
    // The raw text of each assistant reply, by message id: what Copy copies (the chat shows a rendered form).
    readonly Dictionary<string, string> _rawReplies = [];
    AgentQuestionPanel? _questionPanel;
    AIAgent? _agent;
    AgentSession? _session;
    CancellationTokenSource? _cts;
    int _ids;

    public AgentChatPanel(IList<AITool> tools)
    {
        _tools = tools;
        _thread.Messages = _messages;
        _thread.Greeting = "Ask about the scene, or tell me what to change.";
        _thread.Placeholder = "Message the assistant…";
        _thread.Suggestions =
        [
            "Show me the viewport and describe what you see",
            "List the layers and their keyframes",
            "Add a warm point light above the ship",
            "Key the camera's field of view at the playhead",
        ];
        _thread.SendCommand = new Relay(p => { if (p is string s && !string.IsNullOrWhiteSpace(s)) _ = SendAsync(s.Trim()); }, _ => !_thread.IsRunning);
        _thread.CancelCommand = new Relay(_ => _cts?.Cancel());
        _thread.CopyCommand = new Relay(p => { if (p is UiMessage m) _ = CopyAsync(m); });
        // Markdown images: math, local files and web images (Lattice's markdown leaves images to the host).
        Styles.Add(new Style(x => x.OfType<MarkdownText>())
        {
            Setters = { new Setter(MarkdownText.ImageFactoryProperty, (Func<MarkdownTextImageContext, Control?>)MarkdownMedia.Build) },
        });
        Content = _thread;
        SizeChanged += (_, _) => FitQuestions();
    }

    /// <summary>The model, from MOGRAPH_AGENT_MODEL or the default.</summary>
    public static string Model => DotEnv.Get("MOGRAPH_AGENT_MODEL") is { Length: > 0 } m ? m : DefaultModel;

    string NextId(string prefix) => $"{prefix}{++_ids}";

    AIAgent? EnsureAgent(out string? problem)
    {
        problem = null;
        if (_agent is not null) return _agent;
        var key = DotEnv.Get("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            problem = "The assistant needs an Anthropic API key. Put **ANTHROPIC_API_KEY=…** in Mograph/.env (or set the environment variable) and start Mograph again " +
                      "(for example, launch it from a terminal where the variable is exported). The tools work without it; only the chat needs it.";
            return null;
        }
        IChatClient client = new AnthropicClient(new ClientOptions { ApiKey = key }).AsIChatClient(Model, 16_000);
        _agent = client.AsAIAgent(new ChatClientAgentOptions
        {
            Name = "Mograph",
            ChatOptions = new ChatOptions { Instructions = Instructions, Tools = [.. _tools], MaxOutputTokens = 16_000 },
        });
        return _agent;
    }

    /// <summary>Development aid: send a message as if typed, then return the turn as plain text (text, tool calls, results).</summary>
    public async Task<string> AskAsync(string text)
    {
        var before = _messages.Count;
        await SendAsync(text);
        var sb = new System.Text.StringBuilder();
        foreach (var m in _messages.Skip(before))
            foreach (var p in m.Parts)
                sb.AppendLine(p switch
                {
                    TextMessagePart t => $"{m.Role}: {t.Text}",
                    ToolCallMessagePart c => $"tool {c.ToolName} {c.ArgsText} → {c.Status}: {(c.ResultText is { Length: > 300 } r ? r[..300] + "…" : c.ResultText)}",
                    ImageMessagePart i => $"image {(i.Url.Length > 80 ? i.Url[..80] + "…" : i.Url)}",
                    ReasoningMessagePart r => $"(reasoning {r.Text.Length} chars)",
                    _ => p.GetType().Name,
                });
        return sb.ToString();
    }

    /// <summary>
    /// Development aid (MOGRAPH_AGENT_DEMO=file): plays <paramref name="raw"/> as an assistant reply, streamed in small
    /// pieces as the model would, without calling the model. Answers to its questions get a canned reply.
    /// </summary>
    public async Task PlayReplyAsync(string raw, int chunk = 7, int delayMs = 15)
    {
        _demo = true;
        var reply = new Reply(NextId("a"));
        _messages.Add(reply.Message);
        void Show() { var i = _messages.IndexOf(_messages.FirstOrDefault(m => m.Id == reply.Id)!); if (i >= 0) _messages[i] = reply.Message; }
        _thread.IsRunning = true;
        for (var i = 0; i < raw.Length; i += chunk)
        {
            reply.Add(new TextContent(raw.Substring(i, Math.Min(chunk, raw.Length - i))));
            Show();
            await Task.Delay(delayMs);
        }
        reply.Done = true;
        Show();
        _rawReplies[reply.Id] = reply.RawText;
        _thread.IsRunning = false;
        ShowQuestions(ReplyMarkup.Questions(reply.RawText));
    }

    bool _demo;

    /// <summary>The questions waiting for answers, if any (development aid).</summary>
    public IReadOnlyList<AgentQuestion>? PendingQuestions => _questionPanel?.Questions;

    /// <summary>Asks <paramref name="questions"/> in place of the composer; the answers are sent as the next message.</summary>
    public void ShowQuestions(IReadOnlyList<AgentQuestion> questions)
    {
        if (questions.Count == 0) { HideQuestions(); return; }
        _questionPanel = new AgentQuestionPanel(questions, answer => { HideQuestions(); _ = SendAsync(answer); }, HideQuestions);
        FitQuestions();
        _thread.ComposerContent = _questionPanel;
    }

    // The questions take at most about half the pane; the rest stays for the transcript.
    void FitQuestions()
    {
        if (_questionPanel is not null) _questionPanel.MaxHeight = Math.Max(180, Bounds.Height * 0.55);
    }

    void HideQuestions()
    {
        _questionPanel = null;
        _thread.ComposerContent = null;
    }

    async Task CopyAsync(UiMessage m)
    {
        var text = _rawReplies.TryGetValue(m.Id, out var raw) ? raw : m.Text;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    async Task SendAsync(string text)
    {
        HideQuestions();
        _messages.Add(UiMessage.FromText(NextId("u"), MessageRole.User, text));
        if (_demo) { await PlayReplyAsync("Got it, thanks. (Demo mode: the model was not called.)"); return; }
        var agent = EnsureAgent(out var problem);
        if (agent is null) { _messages.Add(UiMessage.FromText(NextId("a"), MessageRole.Assistant, problem!)); return; }

        _thread.IsRunning = true;
        _cts = new CancellationTokenSource();
        var reply = new Reply(NextId("a"));
        _messages.Add(reply.Message);
        void Show() { var i = _messages.IndexOf(_messages.FirstOrDefault(m => m.Id == reply.Id)!); if (i >= 0) _messages[i] = reply.Message; }
        try
        {
            _session ??= await agent.CreateSessionAsync(_cts.Token);
            await foreach (var update in agent.RunStreamingAsync([new AiMessage(ChatRole.User, text)], _session, cancellationToken: _cts.Token))
            {
                var changed = false;
                foreach (var c in update.Contents) changed |= reply.Add(c);
                if (changed) await Dispatcher.UIThread.InvokeAsync(Show);
            }
        }
        catch (OperationCanceledException) { reply.Note("_Stopped._"); reply.Stopped = true; }
        catch (Exception ex) { reply.Note($"**Error:** {ex.Message}"); reply.Stopped = true; }
        finally
        {
            reply.Done = true;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Show();
                _rawReplies[reply.Id] = reply.RawText;
                _thread.IsRunning = false;
                // Questions in the reply take the composer's place until they are answered.
                if (!reply.Stopped) ShowQuestions(ReplyMarkup.Questions(reply.RawText));
            });
            _cts.Dispose(); _cts = null;
        }
    }

    /// <summary>One assistant turn as it streams: text, tool calls and their results, in order.</summary>
    sealed class Reply(string id)
    {
        public string Id => id;
        readonly List<MessagePart> _parts = [];
        readonly Dictionary<string, int> _calls = [];
        public bool Done { get; set; }
        public bool Stopped { get; set; }

        /// <summary>The reply's text as the model wrote it (questions, math and all).</summary>
        public string RawText => string.Join("\n\n", _parts.OfType<TextMessagePart>().Select(t => t.Text.Trim()));

        /// <summary>
        /// The reply as the chat draws it: question blocks taken out (they become the question flow) and math and
        /// local images rewritten for <see cref="MarkdownMedia"/>.
        /// </summary>
        public UiMessage Message
        {
            get
            {
                var shown = new List<MessagePart>(_parts.Count);
                foreach (var p in _parts)
                {
                    if (p is TextMessagePart t)
                    {
                        var md = ReplyMarkup.Render(t.Text, streaming: !Done).Markdown;
                        if (md.Trim().Length > 0) shown.Add(new TextMessagePart(md));
                    }
                    else shown.Add(p);
                }
                return new(id, MessageRole.Assistant, [.. shown], DateTimeOffset.Now, IsStreaming: !Done);
            }
        }

        public void Note(string markdown) => _parts.Add(new TextMessagePart((_parts.Count > 0 ? "\n\n" : "") + markdown));

        public bool Add(AIContent content)
        {
            switch (content)
            {
                case TextContent { Text: { Length: > 0 } t }:
                    if (_parts.Count > 0 && _parts[^1] is TextMessagePart last) _parts[^1] = new TextMessagePart(last.Text + t);
                    else _parts.Add(new TextMessagePart(t));
                    return true;
                case TextReasoningContent { Text: { Length: > 0 } r }:
                    if (_parts.Count > 0 && _parts[^1] is ReasoningMessagePart lr) _parts[^1] = new ReasoningMessagePart(lr.Text + r);
                    else _parts.Add(new ReasoningMessagePart(r));
                    return true;
                case FunctionCallContent call:
                    var args = call.Arguments is null ? "{}" : JsonSerializer.Serialize(call.Arguments, AIJsonUtilities.DefaultOptions);
                    if (_calls.TryGetValue(call.CallId, out var at)) _parts[at] = ((ToolCallMessagePart)_parts[at]) with { ArgsText = args };
                    else { _calls[call.CallId] = _parts.Count; _parts.Add(new ToolCallMessagePart(call.CallId, call.Name, args, ToolCallStatus.Running)); }
                    return true;
                case FunctionResultContent result:
                    var (text, images) = Describe(result);
                    var failed = result.Exception is not null || text.StartsWith("Error:", StringComparison.Ordinal);
                    if (_calls.TryGetValue(result.CallId, out var i) && _parts[i] is ToolCallMessagePart tc)
                        _parts[i] = tc with { Status = failed ? ToolCallStatus.Error : ToolCallStatus.Complete, ResultText = text };
                    foreach (var img in images) _parts.Add(img);
                    return true;
                default: return false;
            }
        }

        static (string Text, List<MessagePart> Images) Describe(FunctionResultContent r)
        {
            var images = new List<MessagePart>();
            string Text(object? o) => o switch
            {
                null => r.Exception?.Message is { } m ? "Error: " + m : "",
                string s => s,
                TextContent t => t.Text,
                DataContent d when d.HasTopLevelMediaType("image") => SaveImage(d, images),
                IEnumerable<AIContent> list => string.Join("\n", list.Select(x => Text(x)).Where(x => x.Length > 0)),
                JsonElement e when e.ValueKind == JsonValueKind.String => e.GetString() ?? "",
                _ => JsonSerializer.Serialize(o, AIJsonUtilities.DefaultOptions),
            };
            return (Text(r.Result), images);
        }

        static string SaveImage(DataContent d, List<MessagePart> images)
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mograph-agent");
            Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"viewport-{DateTime.Now:HHmmss-fff}.png");
            var bytes = d.Data.ToArray();
            File.WriteAllBytes(file, bytes);
            // A data: URI: Lattice's ImagePart shows those without local-file access.
            images.Add(new ImageMessagePart($"data:{d.MediaType ?? "image/png"};base64,{Convert.ToBase64String(bytes)}", "Viewport preview"));
            return "[viewport image]";
        }
    }

    sealed class Relay(Action<object?> run, Func<object?, bool>? can = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => can?.Invoke(parameter) ?? true;
        public void Execute(object? parameter) => run(parameter);
    }
}
