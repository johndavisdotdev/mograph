using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Mograph;

/// <summary>One question the assistant asked with a &lt;question&gt; block.</summary>
public sealed record AgentQuestion(string Title, IReadOnlyList<AgentAnswer> Answers, bool AllowOther);

/// <summary>One answer to pick: its value (the label) and the optional text after it.</summary>
public sealed record AgentAnswer(string Value, string? Detail);

/// <summary>
/// Turns the assistant's raw reply into what the chat shows: &lt;question&gt; blocks are taken out (they become a
/// question flow), and math ($$…$$, \[…\]) and local images (file://) become markdown images on a private host, which
/// <see cref="MarkdownMedia"/> draws. Lattice's markdown only loads http(s) images and has no math, so this is the
/// bridge. The raw text is what the model sees in its history.
/// </summary>
public static partial class ReplyMarkup
{
    /// <summary>The private host of the rewritten links; never fetched.</summary>
    public const string Host = "mograph.local";

    // Payloads by id: math source or a local file path. Ids are content hashes, so a re-render yields the same link
    // and Lattice keeps the block it already built.
    static readonly ConcurrentDictionary<string, string> s_payloads = new();

    /// <summary>The math source or file path behind a rewritten link, by its id.</summary>
    public static string? Payload(string id) => s_payloads.TryGetValue(id, out var v) ? v : null;

    /// <summary>The markdown to show, and the questions to ask (complete blocks only).</summary>
    public static (string Markdown, List<AgentQuestion> Questions) Render(string raw, bool streaming)
    {
        var questions = new List<AgentQuestion>();
        var text = TakeQuestions(raw, streaming, questions);
        return (RewriteOutsideCode(text, streaming), questions);
    }

    /// <summary>Only the questions of a reply.</summary>
    public static List<AgentQuestion> Questions(string raw)
    {
        var list = new List<AgentQuestion>();
        TakeQuestions(raw, false, list);
        return list;
    }

    // ---- questions ----

    [GeneratedRegex("""<question\b(?<attrs>[^>]*)>(?<body>.*?)</question\s*>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex QuestionBlock();

    [GeneratedRegex("""<answer\b(?<attrs>[^>]*?)(?:/>|>(?<body>.*?)</answer\s*>)""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex AnswerBlock();

    [GeneratedRegex("""<other\b[^>]*?(?:/>|>.*?</other\s*>)""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex OtherTag();

    [GeneratedRegex("""(?<name>[\w-]+)\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)')""")]
    private static partial Regex Attribute();

    // A fence that holds nothing but question blocks (some models wrap XML in ```xml).
    [GeneratedRegex("""^[ \t]*(```|~~~)[\w-]*[ \t]*\n(?<inner>(?:\s*<question\b.*?</question\s*>)+\s*)\n?[ \t]*\1[ \t]*$""", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FencedQuestions();

    static string TakeQuestions(string raw, bool streaming, List<AgentQuestion> into)
    {
        var text = FencedQuestions().Replace(raw, m => m.Groups["inner"].Value);
        text = QuestionBlock().Replace(text, m =>
        {
            if (ParseQuestion(m.Groups["attrs"].Value, m.Groups["body"].Value) is { } q) into.Add(q);
            return "";
        });
        if (streaming)
        {
            // An open block still streaming, or the start of one ("<que"), is not shown.
            var open = text.IndexOf("<question", StringComparison.OrdinalIgnoreCase);
            if (open >= 0) text = text[..open];
            else
            {
                var lt = text.LastIndexOf('<');
                if (lt >= 0 && "<question".StartsWith(text[lt..], StringComparison.OrdinalIgnoreCase)) text = text[..lt];
            }
        }
        return CollapseBlankLines(text);
    }

    static AgentQuestion? ParseQuestion(string attrs, string body)
    {
        var title = Attr(attrs, "title");
        var answers = new List<AgentAnswer>();
        foreach (Match a in AnswerBlock().Matches(body))
        {
            var detail = Plain(a.Groups["body"].Value);
            var value = Attr(a.Groups["attrs"].Value, "value") ?? detail;
            if (string.IsNullOrWhiteSpace(value)) continue;
            answers.Add(new AgentAnswer(Plain(value), detail.Length > 0 && detail != Plain(value) ? detail : null));
        }
        var other = OtherTag().IsMatch(body);
        if (string.IsNullOrWhiteSpace(title))
        {
            // No title attribute: the text in the block outside its answers is the question.
            title = Plain(OtherTag().Replace(AnswerBlock().Replace(body, ""), ""));
        }
        if (string.IsNullOrWhiteSpace(title) || (answers.Count == 0 && !other)) return null;
        return new AgentQuestion(Plain(title), answers, other);
    }

    static string? Attr(string attrs, string name)
    {
        foreach (Match m in Attribute().Matches(attrs))
            if (m.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return WebUtility.HtmlDecode(m.Groups["v"].Value).Trim();
        return null;
    }

    [GeneratedRegex("""!\[([^\]]*)\]\([^)]*\)|\[([^\]]*)\]\([^)]*\)""")]
    private static partial Regex MdLink();

    [GeneratedRegex("""(\*\*|__|\*|_|~~|`)(?=\S)(.+?)(?<=\S)\1""")]
    private static partial Regex MdEmphasis();

    /// <summary>Markdown in an answer, as plain text (the option list draws plain text).</summary>
    static string Plain(string s)
    {
        s = WebUtility.HtmlDecode(s);
        s = MdLink().Replace(s, m => m.Groups[1].Success && m.Value.StartsWith('!') ? m.Groups[1].Value : m.Groups[2].Value);
        for (var i = 0; i < 3; i++) s = MdEmphasis().Replace(s, "$2");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    [GeneratedRegex("""\n{3,}""")]
    private static partial Regex BlankLines();

    static string CollapseBlankLines(string s) => BlankLines().Replace(s, "\n\n").TrimEnd();

    // ---- math and local images ----

    [GeneratedRegex("""!\[(?<alt>[^\]]*)\]\(\s*<?(?<url>file://[^)\s>]+|/(?:Users|tmp|private|var|Volumes)/[^)\s>]+)>?(?:\s+"[^"]*")?\s*\)""", RegexOptions.IgnoreCase)]
    private static partial Regex LocalImage();

    /// <summary>Rewrites math and local images, leaving fenced code blocks and code spans as they are.</summary>
    static string RewriteOutsideCode(string text, bool streaming)
    {
        var sb = new StringBuilder(text.Length);
        var lines = text.Split('\n');
        var prose = new StringBuilder();
        string? fence = null;
        void Flush()
        {
            if (prose.Length == 0) return;
            sb.Append(RewriteProse(prose.ToString(), streaming));
            prose.Clear();
        }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var nl = i < lines.Length - 1 ? "\n" : "";
            var t = line.TrimStart();
            if (fence is null && (t.StartsWith("```") || t.StartsWith("~~~")))
            {
                Flush();
                fence = t[..3];
                sb.Append(line).Append(nl);
            }
            else if (fence is not null)
            {
                if (t.StartsWith(fence)) fence = null;
                sb.Append(line).Append(nl);
            }
            else prose.Append(line).Append(nl);
        }
        Flush();
        return sb.ToString();
    }

    /// <summary>Prose (no fences): math and local images become private links; code spans are skipped.</summary>
    static string RewriteProse(string s, bool streaming)
    {
        var sb = new StringBuilder(s.Length);
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '`')
            {
                // A code span: copy through its closing run of the same length.
                var run = 1;
                while (i + run < s.Length && s[i + run] == '`') run++;
                var close = s.IndexOf(new string('`', run), i + run, StringComparison.Ordinal);
                var end = close < 0 ? i + run : close + run;
                sb.Append(s, i, end - i);
                i = end;
                continue;
            }
            if (c == '\\' && i + 1 < s.Length && s[i + 1] == '$') { sb.Append("\\$"); i += 2; continue; }
            string? open = null, closeTok = null;
            if (c == '$' && i + 1 < s.Length && s[i + 1] == '$') { open = "$$"; closeTok = "$$"; }
            else if (c == '\\' && i + 1 < s.Length && s[i + 1] == '[') { open = "\\["; closeTok = "\\]"; }
            else if (c == '\\' && i + 1 < s.Length && s[i + 1] == '(') { open = "\\("; closeTok = "\\)"; }
            if (open is not null)
            {
                var close = s.IndexOf(closeTok!, i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    if (streaming) break; // Still arriving: hide the unfinished formula.
                    sb.Append(s, i, 2); i += 2; continue;
                }
                var tex = s[(i + 2)..close].Trim();
                if (tex.Length == 0) { sb.Append(s, i, close + 2 - i); i = close + 2; continue; }
                var display = open != "\\(" && StandsAlone(s, i, close + 2);
                sb.Append(MathLink(tex, display));
                i = close + 2;
                continue;
            }
            if (c == '$' && SingleDollar(s, i) is var closing and > 0)
            {
                // $…$ inline math (pandoc's rule, so "$5 and $10" stays text).
                sb.Append(MathLink(s[(i + 1)..closing], display: false));
                i = closing + 1;
                continue;
            }
            if (c == '!' && i + 1 < s.Length && s[i + 1] == '[')
            {
                var m = LocalImage().Match(s, i);
                if (m.Success && m.Index == i)
                {
                    sb.Append(FileLink(m.Groups["alt"].Value, m.Groups["url"].Value));
                    i += m.Length;
                    continue;
                }
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// The closing '$' of inline math opened at <paramref name="i"/>, or -1: the opener is followed by a non-space, the
    /// closer is preceded by a non-space and not followed by a digit, both on one line.
    /// </summary>
    static int SingleDollar(string s, int i)
    {
        if (i + 1 >= s.Length || char.IsWhiteSpace(s[i + 1]) || s[i + 1] == '$') return -1;
        for (var j = i + 1; j < s.Length && s[j] != '\n'; j++)
        {
            if (s[j] == '\\') { j++; continue; }
            if (s[j] != '$') continue;
            if (char.IsWhiteSpace(s[j - 1]) || (j + 1 < s.Length && char.IsDigit(s[j + 1]))) return -1;
            return j;
        }
        return -1;
    }

    /// <summary>True when only white space shares the formula's line(s): display math.</summary>
    static bool StandsAlone(string s, int start, int end)
    {
        for (var j = start - 1; j >= 0 && s[j] != '\n'; j--) if (!char.IsWhiteSpace(s[j])) return false;
        for (var j = end; j < s.Length && s[j] != '\n'; j++) if (!char.IsWhiteSpace(s[j])) return false;
        return true;
    }

    static string Id(string kind, string payload)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\0" + payload));
        var id = Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
        s_payloads.TryAdd(id, payload);
        return id;
    }

    static string MathLink(string tex, bool display) =>
        $"![math](https://{Host}/{(display ? "math-display" : "math")}/{Id("math", tex)})";

    static string FileLink(string alt, string url)
    {
        string path;
        if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.IsFile) return $"![{alt}]({url})";
            path = u.LocalPath;
        }
        else path = Uri.UnescapeDataString(url);
        alt = alt.Replace("]", "");
        return $"![{alt}](https://{Host}/file/{Id("file", path)})";
    }
}
