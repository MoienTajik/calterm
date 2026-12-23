using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Calterm;

/// <summary>A cell grid that views draw into; Spectre.Console turns it into styled terminal output.</summary>
// ponytail: an emoji joined with ZWJ (family, profession) is counted as 2 cells. Terminals that
// don't join them draw it wider and shift that row. No fix short of asking the terminal.
sealed class Buf : IRenderable
{
    public readonly int W, H;
    // Ch is one grapheme; "" marks the right half of a 2-cell glyph
    readonly (string Ch, Color Fg, Color? Bg, bool Bold)[,] _c;

    public Buf(int w, int h)
    {
        W = w; H = h;
        _c = new (string, Color, Color?, bool)[h, w];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) _c[y, x] = (" ", Theme.Fg, null, false);
    }

    /// <summary>Splits text into graphemes with their terminal width (1 or 2).</summary>
    public static IEnumerable<(string Text, int Width)> Glyphs(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            var g = e.GetTextElement();
            var first = g.EnumerateRunes().First();
            if (Rune.IsControl(first)) { yield return (" ", 1); continue; }
            var w = Math.Clamp(first.ToString().GetCellWidth(), 1, 2);
            // drop the emoji variation selector: with it, terminals disagree on the width
            yield return (g.Replace("\uFE0F", ""), w);
        }
    }

    public static int Cells(string text) => Glyphs(text).Sum(g => g.Width);

    public static string Cut(string text, int cells)
    {
        if (cells <= 0) return "";
        if (Cells(text) <= cells) return text;
        var sb = new StringBuilder();
        var used = 0;
        foreach (var (g, w) in Glyphs(text))
        {
            if (used + w > cells - 1) break;
            sb.Append(g); used += w;
        }
        return sb.Append('…').ToString();
    }

    public static string Pad(string text, int cells) => text + new string(' ', Math.Max(0, cells - Cells(text)));

    void Set(int x, int y, string ch, Color fg, Color? bg, bool bold)
    {
        if (_c[y, x].Ch == "" && x > 0) _c[y, x - 1].Ch = " ";            // overwriting the right half
        if (x + 1 < W && _c[y, x + 1].Ch == "") _c[y, x + 1].Ch = " ";   // overwriting the left half
        _c[y, x] = (ch, fg, bg ?? _c[y, x].Bg, bold);
    }

    public void Put(int x, int y, string text, Color? fg = null, Color? bg = null, bool bold = false)
    {
        if (y < 0 || y >= H) return;
        foreach (var (g, w) in Glyphs(text))
        {
            if (x >= 0 && x + w <= W)
            {
                Set(x, y, g, fg ?? Theme.Fg, bg, bold);
                if (w == 2) { Set(x + 1, y, " ", fg ?? Theme.Fg, bg, bold); _c[y, x + 1].Ch = ""; }
            }
            x += w;
        }
    }

    public void Fill(int x, int y, int w, int h, Color bg)
    {
        for (var yy = Math.Max(0, y); yy < Math.Min(H, y + h); yy++)
            for (var xx = Math.Max(0, x); xx < Math.Min(W, x + w); xx++)
                _c[yy, xx].Bg = bg;
    }

    public Color? BgAt(int x, int y) => x >= 0 && x < W && y >= 0 && y < H ? _c[y, x].Bg : null;
    public void HR(int x, int y, int w) => Put(x, y, new string('─', Math.Max(0, w)), Theme.Line);
    public void VR(int x, int y, int h) { for (var i = 0; i < h; i++) Put(x, y + i, "│", Theme.Line); }

    public string Row(int y) => string.Concat(Enumerable.Range(0, W).Select(x => _c[y, x].Ch)).TrimEnd();

    public Measurement Measure(RenderOptions options, int maxWidth) => new(W, W);

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        for (var y = 0; y < H; y++)
        {
            var x = 0;
            while (x < W)
            {
                var (_, fg, bg, bold) = _c[y, x];
                var start = x;
                while (x < W && _c[y, x].Fg.Equals(fg) && Nullable.Equals(_c[y, x].Bg, bg) && _c[y, x].Bold == bold) x++;
                var text = string.Concat(Enumerable.Range(start, x - start).Select(i => _c[y, i].Ch));
                yield return new Segment(text, new Style(fg, bg ?? Theme.Paper, bold ? Decoration.Bold : Decoration.None));
            }
            if (y < H - 1) yield return Segment.LineBreak;
        }
    }
}
