using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Mograph;

/// <summary>
/// Draws a LaTeX formula: a TeX-style layout of the common subset (scripts, fractions, roots, large operators with
/// limits, stretchy delimiters, accents, matrices and cases, Greek and the usual symbols, \text and font commands) in
/// STIX Two. Unknown commands are shown by name. The formula's descent hangs below the line, so inline math sits on the
/// text baseline.
/// </summary>
public sealed class MathView : Control
{
    readonly string _tex;
    readonly bool _display;
    Box? _box;
    double _size;
    IBrush? _brush;

    public MathView(string tex, bool display)
    {
        _tex = tex;
        _display = display;
        Avalonia.Automation.AutomationProperties.SetName(this, tex);
        ToolTip.SetTip(this, tex);
        InlineFit.Track(this);
    }

    // Shrinks a formula wider than its message (1 = natural size).
    double _scale = 1;

    public string Tex => _tex;

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = GetValue(TextElement.FontSizeProperty);
        var brush = GetValue(TextElement.ForegroundProperty) ?? Brushes.White;
        if (_box is null || size != _size || !ReferenceEquals(brush, _brush))
        {
            _size = size * (_display ? 1.15 : 1.05);
            _brush = brush;
            try { _box = new TexParser(_tex).Parse().Layout(new Ctx(_display ? MathStyle.Display : MathStyle.Text, _size)); }
            catch (Exception ex) { _box = new TextBox("[" + ex.Message + "] " + _tex, Fonts.Upright, _size, Brushes.OrangeRed); }
        }
        // Inline: hang the descent below the baseline. Display: a block with breathing room.
        var room = InlineFit.Width(this, double.PositiveInfinity) - 4;
        _scale = _box.Width > room && room > 40 ? Math.Max(0.4, room / _box.Width) : 1;
        var margin = _display ? new Thickness(2, _size * 0.35, 2, _size * 0.35) : new Thickness(1, 0, 1, -_box.Descent * _scale);
        if (Margin != margin) Margin = margin;
        return new Size(_box.Width * _scale, (_box.Ascent + _box.Descent) * _scale);
    }

    public override void Render(DrawingContext context)
    {
        if (_box is null) return;
        using (context.PushTransform(Matrix.CreateScale(_scale, _scale)))
            _box.Draw(context, 0, _box.Ascent, _brush ?? Brushes.White);
    }

    // ===================================================================== fonts

    static class Fonts
    {
        static readonly FontFamily Text = new("STIX Two Text, Times New Roman, serif");
        static readonly FontFamily Math = new("STIX Two Math, STIX Two Text, Times New Roman, serif");
        public static readonly Typeface Italic = new(Text, FontStyle.Italic);
        public static readonly Typeface Upright = new(Text);
        public static readonly Typeface Bold = new(Text, FontStyle.Normal, FontWeight.Bold);
        public static readonly Typeface BoldItalic = new(Text, FontStyle.Italic, FontWeight.Bold);
        public static readonly Typeface Symbol = new(Math);
        public static readonly Typeface Sans = new(new FontFamily("Helvetica Neue, Arial, sans-serif"));
        public static readonly Typeface Mono = new(new FontFamily("Menlo, Courier New, monospace"));
    }

    // ===================================================================== boxes

    abstract class Box
    {
        public double Width, Ascent, Descent;
        public double Height => Ascent + Descent;
        public abstract void Draw(DrawingContext dc, double x, double baseline, IBrush brush);
    }

    sealed class TextBox : Box
    {
        readonly FormattedText _ft;
        readonly IBrush? _color;
        public readonly double Italic;

        public TextBox(string text, Typeface face, double size, IBrush? color = null)
        {
            _color = color;
            _ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White);
            Width = _ft.WidthIncludingTrailingWhitespace;
            // Use the ink extents so tall symbols and scripts stack tightly.
            var baseline = _ft.Baseline;
            var bounds = _ft.BuildGeometry(new Point(0, 0))?.Bounds ?? default;
            if (bounds.Height > 0)
            {
                Ascent = Math.Max(baseline - bounds.Top, size * 0.25);
                Descent = Math.Max(bounds.Bottom - baseline, 0);
            }
            else
            {
                Ascent = size * 0.7;
                Descent = size * 0.2;
            }
            if (face.Style == FontStyle.Italic) Italic = size * 0.06;
        }

        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush)
        {
            _ft.SetForegroundBrush(_color ?? brush);
            dc.DrawText(_ft, new Point(x, baseline - _ft.Baseline));
        }
    }

    sealed class SpaceBox : Box
    {
        public SpaceBox(double w) { Width = w; }
        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush) { }
    }

    sealed class RuleBox : Box
    {
        public RuleBox(double w, double thickness, double raise) { Width = w; Ascent = raise + thickness; Descent = -raise; }
        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush) =>
            dc.FillRectangle(brush, new Rect(x, baseline - Ascent, Width, Ascent + Descent));
    }

    sealed class HBox : Box
    {
        readonly List<(Box Box, double Dx, double Dy)> _items = [];

        public void Add(Box b, double dy = 0)
        {
            _items.Add((b, Width, dy));
            Width += b.Width;
            Ascent = Math.Max(Ascent, b.Ascent - dy);
            Descent = Math.Max(Descent, b.Descent + dy);
        }

        public void Place(Box b, double dx, double dy)
        {
            _items.Add((b, dx, dy));
            Width = Math.Max(Width, dx + b.Width);
            Ascent = Math.Max(Ascent, b.Ascent - dy);
            Descent = Math.Max(Descent, b.Descent + dy);
        }

        public void Expand(double width) => Width = Math.Max(Width, width);

        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush)
        {
            foreach (var (b, dx, dy) in _items) b.Draw(dc, x + dx, baseline + dy, brush);
        }
    }

    /// <summary>A delimiter drawn as a path, any height.</summary>
    sealed class DelimBox : Box
    {
        readonly string _d;
        readonly double _stroke;

        public DelimBox(string d, double ascent, double descent, double size)
        {
            _d = d;
            Ascent = ascent;
            Descent = descent;
            _stroke = Math.Max(1, size * 0.06);
            var h = ascent + descent;
            Width = d switch
            {
                "." => size * 0.12,
                "|" => size * 0.3,
                "‖" => size * 0.45,
                "⟨" or "⟩" => Math.Min(size * 0.55, size * 0.25 + h * 0.12),
                "{" or "}" => Math.Min(size * 0.6, size * 0.3 + h * 0.08),
                "[" or "]" or "⌈" or "⌉" or "⌊" or "⌋" => size * 0.38,
                _ => Math.Min(size * 0.55, size * 0.3 + h * 0.08),
            };
        }

        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush)
        {
            if (_d == ".") return;
            var top = baseline - Ascent + _stroke * 0.5;
            var bot = baseline + Descent - _stroke * 0.5;
            var mid = (top + bot) / 2;
            var w = Width;
            var pen = new Pen(brush, _stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                double l = x + w * 0.25, r = x + w * 0.75;
                switch (_d)
                {
                    case "(":
                        c.BeginFigure(new Point(r, top), false);
                        c.CubicBezierTo(new Point(l - w * 0.1, top + (bot - top) * 0.2), new Point(l - w * 0.1, bot - (bot - top) * 0.2), new Point(r, bot));
                        c.EndFigure(false);
                        break;
                    case ")":
                        c.BeginFigure(new Point(l, top), false);
                        c.CubicBezierTo(new Point(r + w * 0.1, top + (bot - top) * 0.2), new Point(r + w * 0.1, bot - (bot - top) * 0.2), new Point(l, bot));
                        c.EndFigure(false);
                        break;
                    case "[": Poly(c, (r, top), (l, top), (l, bot), (r, bot)); break;
                    case "]": Poly(c, (l, top), (r, top), (r, bot), (l, bot)); break;
                    case "⌈": Poly(c, (r, top), (l, top), (l, bot)); break;
                    case "⌉": Poly(c, (l, top), (r, top), (r, bot)); break;
                    case "⌊": Poly(c, (l, top), (l, bot), (r, bot)); break;
                    case "⌋": Poly(c, (r, top), (r, bot), (l, bot)); break;
                    case "|": Poly(c, (x + w / 2, top), (x + w / 2, bot)); break;
                    case "‖":
                        Poly(c, (x + w * 0.35, top), (x + w * 0.35, bot));
                        Poly(c, (x + w * 0.65, top), (x + w * 0.65, bot));
                        break;
                    case "⟨": Poly(c, (r, top), (l, mid), (r, bot)); break;
                    case "⟩": Poly(c, (l, top), (r, mid), (l, bot)); break;
                    case "{":
                    case "}":
                    {
                        var s = _d == "{" ? 1 : -1;
                        double xo = _d == "{" ? r : l, xi = _d == "{" ? x + w * 0.5 : x + w * 0.5, xt = _d == "{" ? l : r;
                        var q = (bot - top) * 0.25;
                        c.BeginFigure(new Point(xo, top), false);
                        c.QuadraticBezierTo(new Point(xi, top), new Point(xi, top + q * 0.6));
                        c.LineTo(new Point(xi, mid - q * 0.4));
                        c.QuadraticBezierTo(new Point(xi, mid), new Point(xt, mid));
                        c.QuadraticBezierTo(new Point(xi, mid), new Point(xi, mid + q * 0.4));
                        c.LineTo(new Point(xi, bot - q * 0.6));
                        c.QuadraticBezierTo(new Point(xi, bot), new Point(xo, bot));
                        c.EndFigure(false);
                        _ = s;
                        break;
                    }
                }
            }
            dc.DrawGeometry(null, pen, g);
        }

        static void Poly(StreamGeometryContext c, params (double X, double Y)[] pts)
        {
            c.BeginFigure(new Point(pts[0].X, pts[0].Y), false);
            for (var i = 1; i < pts.Length; i++) c.LineTo(new Point(pts[i].X, pts[i].Y));
            c.EndFigure(false);
        }
    }

    /// <summary>A radical sign around its body, with an optional index.</summary>
    sealed class SqrtBox : Box
    {
        readonly Box _body;
        readonly Box? _index;
        readonly double _stroke, _hook, _lead, _top, _indexY;

        public SqrtBox(Box body, Box? index, double size)
        {
            _body = body;
            _index = index;
            _stroke = Math.Max(1, size * 0.055);
            _hook = size * 0.55;
            var gap = size * 0.12;
            _top = -(body.Ascent + gap + _stroke / 2);          // the overbar, relative to the baseline
            Ascent = body.Ascent + gap + _stroke;
            Descent = Math.Max(body.Descent, size * 0.05);
            if (index is not null)
            {
                var h = Descent - _top;
                _indexY = _top + h * 0.45 - index.Descent;      // the index's baseline
                _lead = Math.Max(0, index.Width - _hook * 0.5);
                Ascent = Math.Max(Ascent, index.Ascent - _indexY);
            }
            Width = _lead + _hook + body.Width + size * 0.08;
        }

        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush)
        {
            var top = baseline + _top;
            var bot = baseline + _body.Descent;
            var h = bot - top;
            var x0 = x + _lead;
            var pen = new Pen(brush, _stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x0, top + h * 0.62), false);
                c.LineTo(new Point(x0 + _hook * 0.25, top + h * 0.52));
                c.LineTo(new Point(x0 + _hook * 0.55, bot));
                c.LineTo(new Point(x0 + _hook, top));
                c.LineTo(new Point(x0 + _hook + _body.Width + 1, top));
                c.EndFigure(false);
            }
            dc.DrawGeometry(null, pen, g);
            _index?.Draw(dc, x0 + _hook * 0.5 - _index.Width, baseline + _indexY, brush);
            _body.Draw(dc, x0 + _hook, baseline, brush);
        }
    }

    /// <summary>An accent (hat, bar, vector arrow, dot, tilde, brace) over or under its body.</summary>
    sealed class AccentBox : Box
    {
        readonly Box _body;
        readonly string _kind;
        readonly double _size, _stroke;
        readonly bool _under;

        public AccentBox(Box body, string kind, double size)
        {
            _body = body;
            _kind = kind;
            _size = size;
            _stroke = Math.Max(1, size * 0.05);
            _under = kind is "underline" or "underbrace";
            Width = body.Width;
            var extra = kind switch { "overbrace" or "underbrace" => size * 0.35, "vec" or "overrightarrow" => size * 0.3, "dot" or "ddot" => size * 0.22, _ => size * 0.25 };
            Ascent = body.Ascent + (_under ? 0 : extra);
            Descent = body.Descent + (_under ? extra : 0);
            Width = Math.Max(body.Width, size * 0.4);
        }

        public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush)
        {
            var dx = (Width - _body.Width) / 2;
            _body.Draw(dc, x + dx, baseline, brush);
            var pen = new Pen(brush, _stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            double l = x + Width * 0.12, r = x + Width * 0.88, cx = x + Width / 2;
            if (Width < _size * 0.7) { l = cx - _size * 0.2; r = cx + _size * 0.2; }
            var y = _under ? baseline + _body.Descent + _size * 0.12 : baseline - _body.Ascent - _size * 0.12;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                switch (_kind)
                {
                    case "hat" or "widehat":
                        c.BeginFigure(new Point(l, y), false); c.LineTo(new Point(cx, y - _size * 0.14)); c.LineTo(new Point(r, y)); c.EndFigure(false); break;
                    case "check":
                        c.BeginFigure(new Point(l, y - _size * 0.14), false); c.LineTo(new Point(cx, y)); c.LineTo(new Point(r, y - _size * 0.14)); c.EndFigure(false); break;
                    case "bar" or "overline" or "underline":
                        c.BeginFigure(new Point(x, y), false); c.LineTo(new Point(x + Width, y)); c.EndFigure(false); break;
                    case "vec" or "overrightarrow":
                        c.BeginFigure(new Point(l, y - _size * 0.06), false); c.LineTo(new Point(r, y - _size * 0.06)); c.EndFigure(false);
                        c.BeginFigure(new Point(r - _size * 0.12, y - _size * 0.15), false); c.LineTo(new Point(r, y - _size * 0.06)); c.LineTo(new Point(r - _size * 0.12, y + _size * 0.03)); c.EndFigure(false); break;
                    case "tilde" or "widetilde":
                        c.BeginFigure(new Point(l, y - _size * 0.02), false);
                        c.CubicBezierTo(new Point(l + (r - l) * 0.3, y - _size * 0.18), new Point(l + (r - l) * 0.7, y + _size * 0.1), new Point(r, y - _size * 0.1)); c.EndFigure(false); break;
                    case "overbrace" or "underbrace":
                    {
                        var s = _under ? 1 : -1;
                        var d = _size * 0.12;
                        c.BeginFigure(new Point(x, y), false);
                        c.QuadraticBezierTo(new Point(x, y + s * d), new Point(x + d, y + s * d));
                        c.LineTo(new Point(cx - d, y + s * d));
                        c.QuadraticBezierTo(new Point(cx, y + s * d), new Point(cx, y + s * 2 * d));
                        c.QuadraticBezierTo(new Point(cx, y + s * d), new Point(cx + d, y + s * d));
                        c.LineTo(new Point(x + Width - d, y + s * d));
                        c.QuadraticBezierTo(new Point(x + Width, y + s * d), new Point(x + Width, y));
                        c.EndFigure(false);
                        break;
                    }
                }
            }
            dc.DrawGeometry(null, pen, g);
            if (_kind is "dot" or "ddot")
            {
                var rr = _size * 0.045;
                if (_kind == "dot") dc.DrawEllipse(brush, null, new Point(cx, y - _size * 0.04), rr, rr);
                else
                {
                    dc.DrawEllipse(brush, null, new Point(cx - _size * 0.1, y - _size * 0.04), rr, rr);
                    dc.DrawEllipse(brush, null, new Point(cx + _size * 0.1, y - _size * 0.04), rr, rr);
                }
            }
        }
    }

    // ===================================================================== layout context

    enum MathStyle { Display, Text, Script, ScriptScript }

    readonly record struct Ctx(MathStyle Style, double Base, Typeface? Font = null, bool Cramped = false)
    {
        public double Size => Style switch { MathStyle.Script => Base * 0.7, MathStyle.ScriptScript => Base * 0.5, _ => Base };
        public Ctx Sup => this with { Style = Style switch { MathStyle.Display or MathStyle.Text => MathStyle.Script, _ => MathStyle.ScriptScript } };
        public Ctx Sub => Sup with { Cramped = true };
        public Ctx Num => this with { Style = Style switch { MathStyle.Display => MathStyle.Text, MathStyle.Text => MathStyle.Script, _ => MathStyle.ScriptScript } };
        public Ctx Den => Num with { Cramped = true };
        public double Axis => Size * 0.25;
        public double Rule => Math.Max(0.8, Size * 0.045);
    }

    // ===================================================================== atoms

    enum Kind { Ord, Op, Bin, Rel, Open, Close, Punct, Inner }

    abstract class Atom
    {
        public Kind Kind = Kind.Ord;
        public Atom? Sup, Sub;
        public bool? Limits;
        public abstract Box Nucleus(Ctx ctx);
        public virtual bool IsLargeOp => false;
    }

    sealed class SymAtom : Atom
    {
        public string Text = "";
        public Typeface? Face;
        public bool Large;
        public override bool IsLargeOp => Large;

        public override Box Nucleus(Ctx ctx)
        {
            // A font command (\mathbf, \mathrm…) restyles letters and digits; symbols keep their face.
            var letterLike = Face is null || Face.Value.Equals(Fonts.Upright) || Face.Value.Equals(Fonts.Italic);
            var face = ctx.Font is { } f && letterLike ? f : Face ?? Fonts.Italic;
            if (Large)
            {
                var scale = ctx.Style == MathStyle.Display ? 1.55 : 1.15;
                var tb = new TextBox(Text, Fonts.Symbol, ctx.Size * scale);
                // Centre on the axis.
                var shift = (tb.Ascent - tb.Descent) / 2 - ctx.Axis;
                var h = new HBox();
                h.Add(tb, shift);
                return h;
            }
            return new TextBox(Text, face, ctx.Size);
        }
    }

    sealed class ListAtom(List<Atom> list) : Atom
    {
        public readonly List<Atom> List = list;
        public override Box Nucleus(Ctx ctx) => LayoutList(List, ctx);
    }

    sealed class FracAtom(List<Atom> num, List<Atom> den, bool rule = true, MathStyle? force = null) : Atom
    {
        public override Box Nucleus(Ctx ctx)
        {
            if (force is { } f) ctx = ctx with { Style = f };
            var n = LayoutList(num, ctx.Num);
            var d = LayoutList(den, ctx.Den);
            var w = Math.Max(n.Width, d.Width) + ctx.Size * 0.12;
            var t = rule ? ctx.Rule : 0;
            var gap = ctx.Style == MathStyle.Display ? ctx.Size * 0.12 : ctx.Size * 0.08;
            var h = new HBox();
            var axis = ctx.Axis;
            h.Place(n, (w - n.Width) / 2, -(axis + t / 2 + gap + n.Descent));
            h.Place(d, (w - d.Width) / 2, -(axis - t / 2 - gap - d.Ascent));
            if (rule) h.Place(new RuleBox(w, t, axis - t / 2), 0, 0);
            var outer = new HBox();
            outer.Add(new SpaceBox(ctx.Size * 0.06));
            outer.Add(h);
            outer.Add(new SpaceBox(ctx.Size * 0.06));
            return outer;
        }
    }

    sealed class SqrtAtom(List<Atom> body, List<Atom>? index) : Atom
    {
        public override Box Nucleus(Ctx ctx) =>
            new SqrtBox(LayoutList(body, ctx with { Cramped = true }), index is null ? null : LayoutList(index, ctx with { Style = MathStyle.ScriptScript }), ctx.Size);
    }

    sealed class AccentAtom(List<Atom> body, string kind) : Atom
    {
        public override Box Nucleus(Ctx ctx) => new AccentBox(LayoutList(body, ctx), kind, ctx.Size);
    }

    sealed class LeftRightAtom(string left, List<Atom> body, string right) : Atom
    {
        public override Box Nucleus(Ctx ctx)
        {
            var b = LayoutList(body, ctx);
            var axis = ctx.Axis;
            var half = Math.Max(Math.Max(b.Ascent - axis, b.Descent + axis), ctx.Size * 0.5) + ctx.Size * 0.08;
            var h = new HBox();
            h.Add(new DelimBox(left, axis + half, half - axis, ctx.Size));
            h.Add(b);
            h.Add(new DelimBox(right, axis + half, half - axis, ctx.Size));
            return h;
        }
    }

    /// <summary>A delimiter sized by \big, \Big, \bigg, \Bigg.</summary>
    sealed class BigDelimAtom(string delim, double scale) : Atom
    {
        public override Box Nucleus(Ctx ctx)
        {
            var half = ctx.Size * 0.6 * scale;
            return new DelimBox(delim, ctx.Axis + half, half - ctx.Axis, ctx.Size);
        }
    }

    sealed class SpaceAtom(double em) : Atom
    {
        public override Box Nucleus(Ctx ctx) => new SpaceBox(ctx.Size * em);
    }

    sealed class TextAtom(string text, Typeface face) : Atom
    {
        public override Box Nucleus(Ctx ctx) => new TextBox(text, face, ctx.Size);
    }

    sealed class StyleAtom(List<Atom> body, MathStyle style) : Atom
    {
        public override Box Nucleus(Ctx ctx) => LayoutList(body, ctx with { Style = style });
    }

    sealed class FontAtom(List<Atom> body, Typeface face) : Atom
    {
        public override Box Nucleus(Ctx ctx) => LayoutList(body, ctx with { Font = face });
    }

    sealed class ColorAtom(List<Atom> body, IBrush brush) : Atom
    {
        public override Box Nucleus(Ctx ctx) => new Tinted(LayoutList(body, ctx), brush);

        sealed class Tinted : Box
        {
            readonly Box _b; readonly IBrush _c;
            public Tinted(Box b, IBrush c) { _b = b; _c = c; Width = b.Width; Ascent = b.Ascent; Descent = b.Descent; }
            public override void Draw(DrawingContext dc, double x, double baseline, IBrush brush) => _b.Draw(dc, x, baseline, _c);
        }
    }

    /// <summary>matrix, pmatrix, bmatrix, cases, aligned, array…: rows of cells, optionally delimited.</summary>
    sealed class TableAtom(List<List<List<Atom>>> rows, string left, string right, string align, bool textCells) : Atom
    {
        public override Box Nucleus(Ctx ctx)
        {
            var cctx = ctx.Style == MathStyle.Display && !textCells ? ctx with { Style = MathStyle.Text } : ctx;
            var cells = rows.Select(r => r.Select(c => LayoutList(c, cctx)).ToList()).ToList();
            var cols = cells.Count == 0 ? 0 : cells.Max(r => r.Count);
            var colW = new double[cols];
            foreach (var r in cells) for (var j = 0; j < r.Count; j++) colW[j] = Math.Max(colW[j], r[j].Width);
            var rowGap = ctx.Size * 0.25;
            var colGap = align == "aligned" ? 0 : ctx.Size * 0.9;
            var heights = cells.Select(r => (A: r.Count == 0 ? ctx.Size * 0.7 : Math.Max(r.Max(c => c.Ascent), ctx.Size * 0.7),
                                             D: r.Count == 0 ? ctx.Size * 0.2 : Math.Max(r.Max(c => c.Descent), ctx.Size * 0.25))).ToList();
            var total = heights.Sum(h => h.A + h.D) + rowGap * Math.Max(0, heights.Count - 1);
            var grid = new HBox();
            var y = -total / 2 - ctx.Axis; // top relative to baseline
            for (var i = 0; i < cells.Count; i++)
            {
                y += heights[i].A;
                var x = 0.0;
                for (var j = 0; j < cells[i].Count; j++)
                {
                    var c = cells[i][j];
                    var a = j < align.Length && align != "aligned" ? align[j] : (align == "aligned" ? (j % 2 == 0 ? 'r' : 'l') : 'c');
                    var dx = a switch { 'l' => 0, 'r' => colW[j] - c.Width, _ => (colW[j] - c.Width) / 2 };
                    grid.Place(c, x + dx, y);
                    x += colW[j] + (j < cols - 1 ? colGap : 0);
                }
                y += heights[i].D + rowGap;
            }
            grid.Expand(colW.Sum() + colGap * Math.Max(0, cols - 1));
            if (left == "." && right == ".") return grid;
            return new LeftRightAtom(left, [new BoxAtom(grid)], right).Nucleus(ctx);
        }
    }

    sealed class BoxAtom(Box box) : Atom
    {
        public override Box Nucleus(Ctx ctx) => box;
    }

    // ===================================================================== list layout

    static readonly double[,] Spacing = BuildSpacing();

    static double[,] BuildSpacing()
    {
        // TeX's inter-atom spacing in mu/18 em (0 none, 3 thin, 4 medium, 5 thick), text style.
        var s = new double[8, 8];
        void Set(Kind a, Kind b, double v) => s[(int)a, (int)b] = v;
        foreach (var k in Enum.GetValues<Kind>())
        {
            Set(Kind.Op, k, 3); Set(k, Kind.Op, 3);
            Set(Kind.Rel, k, 5); Set(k, Kind.Rel, 5);
            Set(Kind.Bin, k, 4); Set(k, Kind.Bin, 4);
            Set(Kind.Punct, k, 3);
        }
        Set(Kind.Op, Kind.Open, 0); Set(Kind.Op, Kind.Punct, 0); Set(Kind.Op, Kind.Close, 0); Set(Kind.Op, Kind.Rel, 5);
        Set(Kind.Open, Kind.Op, 0); Set(Kind.Punct, Kind.Op, 3);
        Set(Kind.Rel, Kind.Rel, 0); Set(Kind.Rel, Kind.Close, 0); Set(Kind.Rel, Kind.Punct, 0); Set(Kind.Open, Kind.Rel, 0);
        Set(Kind.Rel, Kind.Op, 5);
        Set(Kind.Close, Kind.Op, 3); Set(Kind.Ord, Kind.Op, 3);
        Set(Kind.Inner, Kind.Ord, 3); Set(Kind.Ord, Kind.Inner, 3); Set(Kind.Inner, Kind.Inner, 3);
        return s;
    }

    static Box LayoutList(List<Atom> atoms, Ctx ctx)
    {
        // A binary operator with no operand on one side (at an end, or next to another operator) is ordinary.
        var real = atoms.Where(x => x is not SpaceAtom).ToList();
        for (var k = 0; k < real.Count; k++)
        {
            if (real[k].Kind != Kind.Bin) continue;
            var before = k == 0 ? (Kind?)null : real[k - 1].Kind;
            var after = k == real.Count - 1 ? (Kind?)null : real[k + 1].Kind;
            if (before is null or Kind.Bin or Kind.Op or Kind.Rel or Kind.Open or Kind.Punct || after is null or Kind.Rel or Kind.Close or Kind.Punct)
                real[k].Kind = Kind.Ord;
        }
        var h = new HBox();
        Kind? last = null;
        var scripted = ctx.Style is MathStyle.Script or MathStyle.ScriptScript;
        foreach (var a in atoms)
        {
            if (a is SpaceAtom) { h.Add(a.Nucleus(ctx)); continue; }
            if (last is { } l)
            {
                var mu = Spacing[(int)l, (int)a.Kind];
                if (scripted && mu > 3) mu = 0;
                if (mu > 0) h.Add(new SpaceBox(ctx.Size * mu / 18));
            }
            h.Add(Scripted(a, ctx));
            last = a.Kind;
        }
        if (h.Width == 0 && h.Ascent == 0) h.Add(new SpaceBox(0));
        return h;
    }

    static Box Scripted(Atom a, Ctx ctx)
    {
        var nuc = a.Nucleus(ctx);
        if (a.Sup is null && a.Sub is null) return nuc;
        var limits = a.Limits ?? (a.IsLargeOp && ctx.Style == MathStyle.Display);
        var sup = a.Sup is null ? null : LayoutAtomAlone(a.Sup, ctx.Sup);
        var sub = a.Sub is null ? null : LayoutAtomAlone(a.Sub, ctx.Sub);
        var h = new HBox();
        if (limits)
        {
            var w = Math.Max(nuc.Width, Math.Max(sup?.Width ?? 0, sub?.Width ?? 0));
            var gap = ctx.Size * 0.12;
            h.Place(nuc, (w - nuc.Width) / 2, 0);
            if (sup is not null) h.Place(sup, (w - sup.Width) / 2, -(nuc.Ascent + gap + sup.Descent));
            if (sub is not null) h.Place(sub, (w - sub.Width) / 2, nuc.Descent + gap + sub.Ascent);
            return h;
        }
        var italic = nuc is TextBox tb ? tb.Italic : 0;
        h.Add(nuc);
        var x = h.Width;
        var supShift = Math.Max(ctx.Cramped ? ctx.Size * 0.32 : ctx.Size * 0.38, nuc.Ascent - ctx.Size * 0.25);
        var subShift = Math.Max(ctx.Size * 0.18, nuc.Descent + ctx.Size * 0.1);
        if (sup is not null && sub is not null)
        {
            // Keep a gap between the two.
            var gap = (supShift - sup.Descent) - (sub.Ascent - subShift);
            var min = ctx.Size * 0.16;
            if (gap < min) { subShift += (min - gap) / 2; supShift += (min - gap) / 2; }
        }
        if (sup is not null) h.Place(sup, x + italic, -supShift);
        if (sub is not null) h.Place(sub, x, subShift);
        h.Expand(x + Math.Max((sup?.Width ?? 0) + italic, sub?.Width ?? 0) + ctx.Size * 0.04);
        return h;
    }

    static Box LayoutAtomAlone(Atom a, Ctx ctx) => a is ListAtom la ? LayoutList(la.List, ctx) : Scripted(a, ctx);

    // ===================================================================== parser

    sealed class Formula(List<Atom> atoms)
    {
        public List<Atom> Atoms => atoms;
        public Box Layout(Ctx ctx) => LayoutList(atoms, ctx);
    }

    sealed class TexParser(string src)
    {
        int _i;

        public Formula Parse()
        {
            var list = ParseList(null);
            return new Formula(list);
        }

        /// <summary>Atoms until <paramref name="stop"/> ("}" , "\right", "&", "\\", "\end") or the end.</summary>
        List<Atom> ParseList(Func<string, bool>? stop)
        {
            var list = new List<Atom>();
            while (true)
            {
                SkipSpace();
                if (_i >= src.Length) break;
                var save = _i;
                var tok = PeekToken();
                _i = save; // the caller reads the stop token itself
                if (stop is not null && stop(tok)) break;
                if (tok == "}") { _i++; continue; } // stray brace
                if (tok is "^" or "_")
                {
                    _i++;
                    var target = list.Count > 0 && list[^1] is not SpaceAtom ? list[^1] : Add(list, new ListAtom([]));
                    var arg = ParseScriptArg();
                    if (tok == "^")
                    {
                        if (target.Sup is null) target.Sup = arg;
                        else { target = Add(list, new ListAtom([])); target.Sup = arg; }
                    }
                    else
                    {
                        if (target.Sub is null) target.Sub = arg;
                        else { target = Add(list, new ListAtom([])); target.Sub = arg; }
                    }
                    continue;
                }
                if (tok == "'")
                {
                    // Primes: f' f''
                    _i++;
                    var n = 1;
                    while (_i < src.Length && src[_i] == '\'') { n++; _i++; }
                    var target = list.Count > 0 ? list[^1] : Add(list, new ListAtom([]));
                    var prime = new SymAtom { Text = new string('′', n), Face = Fonts.Upright };
                    target.Sup = target.Sup is null ? prime : new ListAtom([prime, target.Sup]);
                    continue;
                }
                var atom = ParseAtom(list);
                if (atom is not null) list.Add(atom);
            }
            return list;
        }

        static Atom Add(List<Atom> list, Atom a) { list.Add(a); return a; }

        Atom ParseScriptArg()
        {
            SkipSpace();
            if (_i < src.Length && src[_i] == '{') return new ListAtom(ParseGroup());
            var list = new List<Atom>();
            var a = ParseAtom(list);
            return a ?? new ListAtom([]);
        }

        void SkipSpace() { while (_i < src.Length && char.IsWhiteSpace(src[_i])) _i++; }

        string PeekToken()
        {
            if (_i >= src.Length) return "";
            var c = src[_i];
            if (c != '\\') { _i++; return c.ToString(); }
            if (_i + 1 >= src.Length) { _i++; return "\\"; }
            var j = _i + 1;
            if (char.IsLetter(src[j]))
            {
                while (j < src.Length && char.IsLetter(src[j])) j++;
                var t = src[_i..j];
                _i = j;
                return t;
            }
            _i = j + 1;
            return src[(j - 1)..(j + 1)];
        }

        string ReadToken() { SkipSpace(); return PeekToken(); }

        List<Atom> ParseGroup()
        {
            SkipSpace();
            if (_i < src.Length && src[_i] == '{')
            {
                _i++;
                var list = ParseList(t => t == "}");
                if (_i < src.Length && src[_i] == '}') _i++;
                return list;
            }
            var one = new List<Atom>();
            if (ParseAtom(one) is { } a) one.Add(a);
            return one;
        }

        string RawGroup()
        {
            SkipSpace();
            if (_i >= src.Length) return "";
            if (src[_i] != '{') { var t = PeekToken(); return t; }
            var depth = 0;
            var start = _i + 1;
            for (; _i < src.Length; _i++)
            {
                if (src[_i] == '\\') { _i++; continue; }
                if (src[_i] == '{') depth++;
                else if (src[_i] == '}' && --depth == 0) { _i++; return src[start..(_i - 1)]; }
            }
            return src[start..];
        }

        string? OptionalArg()
        {
            SkipSpace();
            if (_i >= src.Length || src[_i] != '[') return null;
            var depth = 0;
            var start = _i + 1;
            for (; _i < src.Length; _i++)
            {
                if (src[_i] == '[') depth++;
                else if (src[_i] == ']' && --depth == 0) { _i++; return src[start..(_i - 1)]; }
            }
            return src[start..];
        }

        string Delim()
        {
            var t = ReadToken();
            return t switch
            {
                "(" or ")" or "[" or "]" or "|" or "." or "/" => t,
                "\\{" or "\\lbrace" => "{",
                "\\}" or "\\rbrace" => "}",
                "\\|" or "\\Vert" or "\\lVert" or "\\rVert" => "‖",
                "\\vert" or "\\lvert" or "\\rvert" or "\\mid" => "|",
                "\\langle" or "<" => "⟨",
                "\\rangle" or ">" => "⟩",
                "\\lceil" => "⌈", "\\rceil" => "⌉", "\\lfloor" => "⌊", "\\rfloor" => "⌋",
                "\\lbrack" => "[", "\\rbrack" => "]",
                _ => ".",
            };
        }

        Atom? ParseAtom(List<Atom> list)
        {
            SkipSpace();
            if (_i >= src.Length) return null;
            var tok = PeekToken();
            switch (tok)
            {
                case "{": _i--; return new ListAtom(ParseGroup());
                case "}": return null;
                case "&": return null;
                case "~": return new SpaceAtom(0.33);
            }
            if (tok.Length == 1)
            {
                var c = tok[0];
                if (char.IsDigit(c) || c == '.')
                {
                    // A number stays together: 3.14
                    var sb = new StringBuilder(tok);
                    while (_i < src.Length && (char.IsDigit(src[_i]) || (src[_i] == '.' && _i + 1 < src.Length && char.IsDigit(src[_i + 1])))) sb.Append(src[_i++]);
                    return new SymAtom { Text = sb.ToString(), Face = Fonts.Upright };
                }
                if (char.IsLetter(c)) return new SymAtom { Text = tok };
                return c switch
                {
                    '+' => Sym("+", Kind.Bin),
                    '-' => Sym("−", Kind.Bin),
                    '*' => Sym("∗", Kind.Bin),
                    '/' => Sym("/", Kind.Ord),
                    '=' => Sym("=", Kind.Rel),
                    '<' => Sym("<", Kind.Rel),
                    '>' => Sym(">", Kind.Rel),
                    ':' => Sym(":", Kind.Rel),
                    ',' => Sym(",", Kind.Punct),
                    ';' => Sym(";", Kind.Punct),
                    '!' => Sym("!", Kind.Close),
                    '?' => Sym("?", Kind.Close),
                    '(' or '[' => Sym(tok, Kind.Open),
                    ')' or ']' => Sym(tok, Kind.Close),
                    '|' => Sym("|", Kind.Ord),
                    _ => Sym(tok, Kind.Ord),
                };
            }
            return Command(tok, list);
        }

        static SymAtom Sym(string text, Kind kind, Typeface? face = null) => new() { Text = text, Kind = kind, Face = face ?? Fonts.Upright };

        Atom? Command(string cmd, List<Atom> list)
        {
            var name = cmd[1..];
            if (Symbols.TryGetValue(name, out var s)) return Sym(s.Text, s.Kind, s.Italic ? Fonts.Italic : Fonts.Symbol);
            if (LargeOps.TryGetValue(name, out var op)) return new SymAtom { Text = op.Text, Kind = Kind.Op, Large = true, Limits = op.Limits ? null : false, Face = Fonts.Symbol };
            if (Functions.Contains(name))
            {
                var limits = name is "lim" or "limsup" or "liminf" or "max" or "min" or "sup" or "inf" or "det" or "gcd" or "Pr" or "argmax" or "argmin";
                return new FuncAtom(name switch { "limsup" => "lim sup", "liminf" => "lim inf", "argmax" => "arg max", "argmin" => "arg min", _ => name }, limits) { Kind = Kind.Op };
            }
            switch (name)
            {
                case ",": case "thinspace": return new SpaceAtom(3.0 / 18);
                case ":": case ">": case "medspace": return new SpaceAtom(4.0 / 18);
                case ";": case "thickspace": return new SpaceAtom(5.0 / 18);
                case "!": case "negthinspace": return new SpaceAtom(-3.0 / 18);
                case " ": return new SpaceAtom(0.33);
                case "quad": return new SpaceAtom(1);
                case "qquad": return new SpaceAtom(2);
                case "\\": case "newline": case "cr": return null;
                case "{": return Sym("{", Kind.Open);
                case "}": return Sym("}", Kind.Close);
                case "|": return Sym("‖", Kind.Ord);
                case "%": case "$": case "#": case "&": case "_": return Sym(name, Kind.Ord);
                case "frac": case "dfrac": case "tfrac": case "cfrac":
                {
                    var n = ParseGroup(); var d = ParseGroup();
                    return new FracAtom(n, d, true, name == "dfrac" || name == "cfrac" ? MathStyle.Display : name == "tfrac" ? MathStyle.Text : null) { Kind = Kind.Inner };
                }
                case "binom": case "dbinom": case "tbinom":
                {
                    var n = ParseGroup(); var d = ParseGroup();
                    return new LeftRightAtom("(", [new FracAtom(n, d, false, name == "dbinom" ? MathStyle.Display : name == "tbinom" ? MathStyle.Text : null)], ")");
                }
                case "sqrt":
                {
                    var idx = OptionalArg();
                    var body = ParseGroup();
                    return new SqrtAtom(body, idx is null ? null : new TexParser(idx).Parse().Atoms);
                }
                case "left":
                {
                    var l = Delim();
                    var body = ParseList(t => t == "\\right");
                    var r = ".";
                    if (_i < src.Length) { PeekToken(); r = Delim(); }
                    return new LeftRightAtom(l, body, r) { Kind = Kind.Inner };
                }
                case "right": return null;
                case "middle": return new BigDelimAtom(Delim(), 1.2) { Kind = Kind.Rel };
                case "big": case "bigl": case "bigr": case "bigm": return new BigDelimAtom(Delim(), 1.0) { Kind = name.EndsWith('l') ? Kind.Open : name.EndsWith('r') ? Kind.Close : Kind.Ord };
                case "Big": case "Bigl": case "Bigr": case "Bigm": return new BigDelimAtom(Delim(), 1.4) { Kind = name.EndsWith('l') ? Kind.Open : name.EndsWith('r') ? Kind.Close : Kind.Ord };
                case "bigg": case "biggl": case "biggr": case "biggm": return new BigDelimAtom(Delim(), 1.9) { Kind = name.EndsWith('l') ? Kind.Open : name.EndsWith('r') ? Kind.Close : Kind.Ord };
                case "Bigg": case "Biggl": case "Biggr": case "Biggm": return new BigDelimAtom(Delim(), 2.4) { Kind = name.EndsWith('l') ? Kind.Open : name.EndsWith('r') ? Kind.Close : Kind.Ord };
                case "text": case "textrm": case "mbox": case "textnormal": case "hbox": return new TextAtom(Unescape(RawGroup()), Fonts.Upright);
                case "textit": case "emph": return new TextAtom(Unescape(RawGroup()), Fonts.Italic);
                case "textbf": return new TextAtom(Unescape(RawGroup()), Fonts.Bold);
                case "texttt": return new TextAtom(Unescape(RawGroup()), Fonts.Mono);
                case "textsf": return new TextAtom(Unescape(RawGroup()), Fonts.Sans);
                case "mathrm": case "rm": case "mathup": return new FontAtom(ParseGroup(), Fonts.Upright);
                case "mathit": case "it": return new FontAtom(ParseGroup(), Fonts.Italic);
                case "mathbf": case "bf": case "boldsymbol": case "bm": return new FontAtom(ParseGroup(), name == "mathbf" ? Fonts.Bold : Fonts.BoldItalic);
                case "mathsf": return new FontAtom(ParseGroup(), Fonts.Sans);
                case "mathtt": return new FontAtom(ParseGroup(), Fonts.Mono);
                case "mathcal": case "mathscr": return MapLetters(RawGroup(), Script);
                case "mathbb": return MapLetters(RawGroup(), DoubleStruck);
                case "mathfrak": return MapLetters(RawGroup(), Fraktur);
                case "operatorname": return new FuncAtom(Unescape(RawGroup()).Replace("*", ""), false) { Kind = Kind.Op };
                case "hat": case "widehat": case "bar": case "overline": case "underline": case "vec": case "overrightarrow":
                case "tilde": case "widetilde": case "dot": case "ddot": case "check": case "overbrace": case "underbrace":
                    return new AccentAtom(ParseGroup(), name) { Limits = name is "overbrace" or "underbrace" ? true : null };
                case "displaystyle": return new StyleAtom(ParseList(t => t is "}" or "&" or "\\\\" or "\\end" or "\\right"), MathStyle.Display);
                case "textstyle": return new StyleAtom(ParseList(t => t is "}" or "&" or "\\\\" or "\\end" or "\\right"), MathStyle.Text);
                case "scriptstyle": return new StyleAtom(ParseList(t => t is "}" or "&" or "\\\\" or "\\end" or "\\right"), MathStyle.Script);
                case "color": case "textcolor":
                {
                    var c = RawGroup();
                    var body = name == "textcolor" ? ParseGroup() : ParseList(t => t is "}" or "&" or "\\\\" or "\\end" or "\\right");
                    return new ColorAtom(body, Color.TryParse(c, out var col) ? new SolidColorBrush(col) : Brushes.Gray);
                }
                case "limits": if (list.Count > 0) list[^1].Limits = true; return null;
                case "nolimits": if (list.Count > 0) list[^1].Limits = false; return null;
                case "not": { var next = ParseAtom(list); return next is SymAtom sa ? Sym(sa.Text + "̸", Kind.Rel) : next; }
                case "begin": return Environment(RawGroup());
                case "end": RawGroup(); return null;
                case "label": case "tag": case "nonumber": case "notag": if (name is "label" or "tag") RawGroup(); return null;
                case "phantom": { var b = ParseGroup(); return new PhantomAtom(b); }
                case "pmod": { var b = ParseGroup(); return new ListAtom([new SpaceAtom(1), Sym("(", Kind.Open), new FuncAtom("mod", false), new SpaceAtom(0.33), new ListAtom(b), Sym(")", Kind.Close)]); }
                case "bmod": case "mod": return new FuncAtom("mod", false) { Kind = Kind.Bin };
            }
            // Unknown: show the command name so nothing silently disappears.
            return new TextAtom(cmd, Fonts.Upright) { Kind = Kind.Ord };
        }

        Atom Environment(string env)
        {
            var star = env.TrimEnd('*');
            var colSpec = "";
            if (star is "array" or "alignedat") colSpec = RawGroup();
            var rows = new List<List<List<Atom>>>();
            var row = new List<List<Atom>>();
            while (_i < src.Length)
            {
                var cell = ParseList(t => t is "&" or "\\\\" or "\\end" or "\\cr");
                row.Add(cell);
                SkipSpace();
                if (_i >= src.Length) break;
                var save = _i;
                var t = PeekToken();
                if (t == "&") continue;
                if (t is "\\\\" or "\\cr") { OptionalArg(); rows.Add(row); row = []; continue; }
                if (t == "\\end") { RawGroup(); break; }
                _i = save + 1;
            }
            if (row.Count > 0 && !(row.Count == 1 && row[0].Count == 0)) rows.Add(row);
            var align = new string(colSpec.Where(ch => ch is 'l' or 'c' or 'r').ToArray());
            return star switch
            {
                "pmatrix" => new TableAtom(rows, "(", ")", "", false),
                "bmatrix" => new TableAtom(rows, "[", "]", "", false),
                "Bmatrix" => new TableAtom(rows, "{", "}", "", false),
                "vmatrix" => new TableAtom(rows, "|", "|", "", false),
                "Vmatrix" => new TableAtom(rows, "‖", "‖", "", false),
                "cases" => new TableAtom(rows, "{", ".", "ll", false),
                "rcases" => new TableAtom(rows, ".", "}", "ll", false),
                "aligned" or "align" or "eqnarray" or "split" or "gathered" or "gather" or "alignedat" =>
                    new TableAtom(rows, ".", ".", star is "gathered" or "gather" ? "c" : "aligned", true),
                "array" => new TableAtom(rows, ".", ".", align, false),
                _ => new TableAtom(rows, ".", ".", "", false),
            };
        }

        static string Unescape(string s) => s.Replace("\\ ", " ").Replace("\\%", "%").Replace("\\&", "&").Replace("\\_", "_").Replace("\\$", "$").Replace("{", "").Replace("}", "");

        static Atom MapLetters(string s, Func<char, string> map) =>
            new ListAtom(s.Where(c => !char.IsWhiteSpace(c)).Select(c => (Atom)new SymAtom { Text = char.IsLetter(c) ? map(c) : c.ToString(), Face = Fonts.Symbol }).ToList());
    }

    sealed class FuncAtom(string name, bool limits) : Atom
    {
        public override bool IsLargeOp => limits;
        public override Box Nucleus(Ctx ctx) => new TextBox(name, ctx.Font is { } f && f.Equals(Fonts.Bold) ? Fonts.Bold : Fonts.Upright, ctx.Size);
    }

    sealed class PhantomAtom(List<Atom> body) : Atom
    {
        public override Box Nucleus(Ctx ctx)
        {
            var b = LayoutList(body, ctx);
            return new SpaceBox(b.Width) { Ascent = b.Ascent, Descent = b.Descent };
        }
    }

    static string Script(char c) => c switch
    {
        'B' => "ℬ", 'E' => "ℰ", 'F' => "ℱ", 'H' => "ℋ", 'I' => "ℐ", 'L' => "ℒ", 'M' => "ℳ", 'R' => "ℛ",
        'e' => "ℯ", 'g' => "ℊ", 'o' => "ℴ",
        >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D49C + c - 'A'),
        >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D4B6 + c - 'a'),
        _ => c.ToString(),
    };

    static string DoubleStruck(char c) => c switch
    {
        'C' => "ℂ", 'H' => "ℍ", 'N' => "ℕ", 'P' => "ℙ", 'Q' => "ℚ", 'R' => "ℝ", 'Z' => "ℤ",
        >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D538 + c - 'A'),
        >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D552 + c - 'a'),
        >= '0' and <= '9' => char.ConvertFromUtf32(0x1D7D8 + c - '0'),
        _ => c.ToString(),
    };

    static string Fraktur(char c) => c switch
    {
        'C' => "ℭ", 'H' => "ℌ", 'I' => "ℑ", 'R' => "ℜ", 'Z' => "ℨ",
        >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D504 + c - 'A'),
        >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D51E + c - 'a'),
        _ => c.ToString(),
    };

    static readonly HashSet<string> Functions =
    [
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp", "lim", "limsup", "liminf", "max", "min", "sup", "inf", "det", "dim", "ker", "deg",
        "arg", "gcd", "hom", "Pr", "tr", "Tr", "sgn", "argmax", "argmin", "Re", "Im",
    ];

    static readonly Dictionary<string, (string Text, bool Limits)> LargeOps = new()
    {
        ["sum"] = ("∑", true), ["prod"] = ("∏", true), ["coprod"] = ("∐", true),
        ["int"] = ("∫", false), ["iint"] = ("∬", false), ["iiint"] = ("∭", false), ["oint"] = ("∮", false), ["oiint"] = ("∯", false),
        ["bigcup"] = ("⋃", true), ["bigcap"] = ("⋂", true), ["bigoplus"] = ("⨁", true), ["bigotimes"] = ("⨂", true),
        ["bigvee"] = ("⋁", true), ["bigwedge"] = ("⋀", true), ["bigsqcup"] = ("⨆", true),
    };

    static readonly Dictionary<string, (string Text, Kind Kind, bool Italic)> Symbols = BuildSymbols();

    static Dictionary<string, (string, Kind, bool)> BuildSymbols()
    {
        var d = new Dictionary<string, (string, Kind, bool)>();
        void Add(Kind k, bool italic, params (string Name, string Text)[] items) { foreach (var (n, t) in items) d[n] = (t, k, italic); }
        Add(Kind.Ord, true,
            ("alpha", "α"), ("beta", "β"), ("gamma", "γ"), ("delta", "δ"), ("epsilon", "ϵ"), ("varepsilon", "ε"), ("zeta", "ζ"),
            ("eta", "η"), ("theta", "θ"), ("vartheta", "ϑ"), ("iota", "ι"), ("kappa", "κ"), ("lambda", "λ"), ("mu", "μ"),
            ("nu", "ν"), ("xi", "ξ"), ("omicron", "ο"), ("pi", "π"), ("varpi", "ϖ"), ("rho", "ρ"), ("varrho", "ϱ"),
            ("sigma", "σ"), ("varsigma", "ς"), ("tau", "τ"), ("upsilon", "υ"), ("phi", "ϕ"), ("varphi", "φ"), ("chi", "χ"),
            ("psi", "ψ"), ("omega", "ω"), ("ell", "ℓ"), ("hbar", "ℏ"), ("imath", "ı"), ("jmath", "ȷ"));
        Add(Kind.Ord, false,
            ("Gamma", "Γ"), ("Delta", "Δ"), ("Theta", "Θ"), ("Lambda", "Λ"), ("Xi", "Ξ"), ("Pi", "Π"), ("Sigma", "Σ"),
            ("Upsilon", "Υ"), ("Phi", "Φ"), ("Psi", "Ψ"), ("Omega", "Ω"),
            ("infty", "∞"), ("partial", "∂"), ("nabla", "∇"), ("forall", "∀"), ("exists", "∃"), ("nexists", "∄"),
            ("emptyset", "∅"), ("varnothing", "∅"), ("aleph", "ℵ"), ("Re", "ℜ"), ("Im", "ℑ"), ("wp", "℘"),
            ("prime", "′"), ("angle", "∠"), ("triangle", "△"), ("square", "□"), ("Box", "□"), ("checkmark", "✓"),
            ("dots", "…"), ("ldots", "…"), ("cdots", "⋯"), ("vdots", "⋮"), ("ddots", "⋱"), ("dagger", "†"), ("ddagger", "‡"),
            ("neg", "¬"), ("lnot", "¬"), ("top", "⊤"), ("bot", "⊥"), ("degree", "°"), ("circ", "∘"), ("star", "⋆"),
            ("backslash", "∖"), ("clubsuit", "♣"), ("diamondsuit", "♢"), ("heartsuit", "♡"), ("spadesuit", "♠"),
            ("sharp", "♯"), ("flat", "♭"), ("natural", "♮"), ("surd", "√"), ("hslash", "ℏ"), ("mho", "℧"), ("Finv", "Ⅎ"));
        Add(Kind.Bin, false,
            ("pm", "±"), ("mp", "∓"), ("times", "×"), ("div", "÷"), ("cdot", "⋅"), ("ast", "∗"), ("bullet", "∙"),
            ("cup", "∪"), ("cap", "∩"), ("setminus", "∖"), ("wedge", "∧"), ("land", "∧"), ("vee", "∨"), ("lor", "∨"),
            ("oplus", "⊕"), ("ominus", "⊖"), ("otimes", "⊗"), ("oslash", "⊘"), ("odot", "⊙"), ("sqcup", "⊔"), ("sqcap", "⊓"),
            ("uplus", "⊎"), ("amalg", "⨿"), ("diamond", "⋄"), ("bigcirc", "◯"), ("wr", "≀"), ("lhd", "⊲"), ("rhd", "⊳"));
        Add(Kind.Rel, false,
            ("leq", "≤"), ("le", "≤"), ("geq", "≥"), ("ge", "≥"), ("neq", "≠"), ("ne", "≠"), ("approx", "≈"), ("equiv", "≡"),
            ("sim", "∼"), ("simeq", "≃"), ("cong", "≅"), ("propto", "∝"), ("ll", "≪"), ("gg", "≫"), ("doteq", "≐"),
            ("leqslant", "⩽"), ("geqslant", "⩾"), ("lesssim", "≲"), ("gtrsim", "≳"), ("prec", "≺"), ("succ", "≻"),
            ("preceq", "⪯"), ("succeq", "⪰"), ("in", "∈"), ("notin", "∉"), ("ni", "∋"), ("subset", "⊂"), ("supset", "⊃"),
            ("subseteq", "⊆"), ("supseteq", "⊇"), ("subsetneq", "⊊"), ("supsetneq", "⊋"), ("sqsubseteq", "⊑"), ("sqsupseteq", "⊒"),
            ("to", "→"), ("rightarrow", "→"), ("leftarrow", "←"), ("gets", "←"), ("leftrightarrow", "↔"), ("Rightarrow", "⇒"),
            ("Leftarrow", "⇐"), ("Leftrightarrow", "⇔"), ("implies", "⟹"), ("impliedby", "⟸"), ("iff", "⟺"), ("mapsto", "↦"),
            ("longrightarrow", "⟶"), ("longleftarrow", "⟵"), ("longmapsto", "⟼"), ("Longrightarrow", "⟹"), ("uparrow", "↑"),
            ("downarrow", "↓"), ("updownarrow", "↕"), ("Uparrow", "⇑"), ("Downarrow", "⇓"), ("nearrow", "↗"), ("searrow", "↘"),
            ("nwarrow", "↖"), ("swarrow", "↙"), ("hookrightarrow", "↪"), ("hookleftarrow", "↩"), ("rightleftharpoons", "⇌"),
            ("perp", "⊥"), ("parallel", "∥"), ("mid", "∣"), ("nmid", "∤"), ("vdash", "⊢"), ("dashv", "⊣"), ("models", "⊨"),
            ("asymp", "≍"), ("bowtie", "⋈"), ("coloneqq", "≔"), ("eqqcolon", "≕"), ("triangleq", "≜"), ("vartriangle", "△"),
            ("nleq", "≰"), ("ngeq", "≱"), ("nsim", "≁"), ("ncong", "≇"), ("nsubseteq", "⊈"), ("nsupseteq", "⊉"));
        Add(Kind.Open, false, ("langle", "⟨"), ("lceil", "⌈"), ("lfloor", "⌊"), ("lbrace", "{"), ("lbrack", "["), ("lvert", "|"), ("lVert", "‖"));
        Add(Kind.Close, false, ("rangle", "⟩"), ("rceil", "⌉"), ("rfloor", "⌋"), ("rbrace", "}"), ("rbrack", "]"), ("rvert", "|"), ("rVert", "‖"));
        Add(Kind.Ord, false, ("vert", "|"), ("Vert", "‖"));
        Add(Kind.Punct, false, ("colon", ":"));
        return d;
    }
}
