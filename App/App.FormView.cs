using System.Globalization;
using Spectre.Console;
using static Calterm.Theme;

namespace Calterm;

/// <summary>Drawing the event form.</summary>
sealed partial class App
{
    static string Length(TimeSpan t)
        => string.Join(" ", new[] { (t.Days, "d"), (t.Hours, "h"), (t.Minutes, "min") }.Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {p.Item2}"));

    /// <summary>What calterm understood from a field, and whether it can be saved.</summary>
    (string Text, bool Ok) Hint(Form f, F field)
    {
        if (f.WhyLocked(field) is { Length: > 0 } why) return (why, true);
        switch (field)
        {
            case F.Date:
                if (Parse.Dates(f[F.Date], sel) is not { } d) return ("not a date", false);
                return (d.From == d.To ? d.From.ToString("ddd d MMM yyyy") : $"{d.From:ddd d MMM} – {d.To:ddd d MMM yyyy}", true);
            case F.Time:
                if (Parse.Time(f[F.Time]) is not { } t) return ("not a time", false);
                if (t.AllDay) return ("no set time", true);
                if (When(f) is not { } w) return Parse.Dates(f[F.Date], sel) == null ? ("", true) : ("add an end time", false);
                return ($"{Time(w.Start)} – {Time(w.End)}" + (w.End.Date == w.Start.Date.AddDays(1) ? ", ends next day" : ""), true);
            case F.Calendar: return (f.Account.Email, true);
            case F.Guests when f[F.Guests].Trim() != "":
                var (emails, bad) = Parse.Guests(f[F.Guests]);
                return bad != null ? ("not an email yet", false) : (emails.Count == 1 ? "1 guest" : $"{emails.Count} guests", true);
            case F.Video when f.Video && !f.IsLocked(F.Video): return ($"adds a {f.Account.Provider.VideoCalls} link", true);
        }
        return ("", true);
    }

    void FormView(Buf b)
    {
        var f = form!;
        var arrows = IsChoice(f.Field) || f.Field is F.Date or F.Time ? "change" : "cursor";
        Chrome(b, f.Old == null ? "New event" : f.All ? "Edit all events" : "Edit event",
            ("↓↑", "field"), ("←→", arrows), Sep, ("enter", "save"), Sep, ("esc", "cancel"));
        var gap = b.H >= 26 ? 2 : 1;
        for (var i = 0; i < FieldNames.Length; i++) FieldRow(b, 3 + (gap - 1) + i * gap, f, (F)i);
        var (note, color) = FormNote(f);
        b.Put(3, b.H - 3, Cut(note, b.W - 5), color);
    }

    static (string Text, Color Color) FormNote(Form f)
    {
        if (f.Saving) return ("Saving…", Acc);
        if (f.Leaving) return ("Press esc again to discard your changes.", Org);
        if (f.Error != "") return (f.Error, Org);
        return (f.Field switch
        {
            F.Date => "Type fri, 24 dec or 24 to 26 dec. ←→ moves it a day.",
            F.Time => "Type 13-14:30, 1pm or all day. ←→ moves it 30 min.",
            F.Length => "←→ makes it longer or shorter.",
            _ => "",
        }, Dim);
    }

    /// <summary>A field's name, value and hint.</summary>
    void FieldRow(Buf b, int y, Form f, F field)
    {
        const int x = 17;
        var on = field == f.Field;
        var color = f.IsLocked(field) ? Faint : IsChoice(field) ? Acc : Fg;
        if (on) b.Fill(1, y, b.W - 2, 1, Sel);
        b.Put(3, y, FieldNames[(int)field], on ? Fg : Dim, bold: on);

        var (hint, ok) = Hint(f, field);
        var room = b.W - x - 3;
        var hintW = hint == "" ? 0 : Math.Min(Buf.Cells(hint), room / 2);
        var valueW = room - (hintW == 0 ? 0 : hintW + 3);
        int used;
        if (IsChoice(field))
        {
            var dot = field == F.Calendar ? 2 : 0;
            if (dot > 0) b.Put(x, y, "●", Dot(f.Cal.Color));
            var value = ChoiceText(f, field, valueW);
            b.Put(x + dot, y, value, color, bold: on);
            used = dot + Buf.Cells(value);
        }
        else if (on) used = TextInput(b, x, y, valueW, f, field);
        else
        {
            var text = Cut(f.IsLocked(field) ? string.Join(" ", Wrap(f[field], 200).Take(1)) : f[field], valueW);
            b.Put(x, y, text, color);
            used = Buf.Cells(text);
        }
        if (on && (IsChoice(field) || field is F.Date or F.Time))
        {
            b.Put(x - 2, y, "‹", Dim);
            b.Put(x + used + 1, y, "›", Dim);
        }
        var hintX = Math.Min(x + Math.Max(used, 24) + 3, b.W - 2 - hintW);
        b.Put(hintX, y, Cut(hint, hintW), !ok ? Org : field is F.Date or F.Time && !f.IsLocked(field) ? Grn : Faint);
    }

    string ChoiceText(Form f, F field, int width) => field switch
    {
        F.Calendar => Cut(f.Cal.Name, width - 4),
        F.Length => When(f) is not { } w ? "–" : w.End > w.Start ? Length(w.End - w.Start) : "0 min",
        F.Video => f.Video ? "on" : "off",
        _ when f.Old == null => Repeats[f.Repeat],
        _ => f.Old.SeriesId == "" ? "never" : f.All ? "repeating" : "repeating, this event only",
    };

    /// <summary>Draws the text being typed, scrolled so that the cursor stays in view. Returns its width.</summary>
    static int TextInput(Buf b, int x, int y, int width, Form f, F field)
    {
        var text = f[field];
        var from = 0;
        while (Buf.Cells(text[from..f.Cursor]) > width - 2) from = After(text, from);
        var used = 0;
        foreach (var at in StringInfo.ParseCombiningCharacters(text).Where(at => at >= from))
        {
            var ch = text[at..After(text, at)];
            if (used + Buf.Cells(ch) >= width) break;
            if (at == f.Cursor) b.Put(x + used, y, ch, Ink, Acc, true);
            else b.Put(x + used, y, ch, Fg);
            used += Buf.Cells(ch);
        }
        if (f.Picked && used > 0) b.Put(x, y, Cut(text, width), Ink, Acc, true);
        else if (f.Cursor == text.Length) b.Put(x + used, y, " ", Ink, Acc);
        return used;
    }
}
