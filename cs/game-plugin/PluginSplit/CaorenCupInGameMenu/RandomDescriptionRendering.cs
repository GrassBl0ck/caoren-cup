using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public readonly record struct RandomTextRun(string Text, bool Number);
public sealed record RandomDescriptionPage(IReadOnlyList<IReadOnlyList<RandomTextRun>> Lines)
{
    public string Plain => string.Join("\n", Lines.Select(line => string.Concat(line.Select(run => run.Text))));
}

public static partial class RandomDescriptionRendering
{
    // A named weapon identifier, score/format notation, and a numeric value are not interchangeable.
    [GeneratedRegex(@"SSG[ ]+08|(?<![A-Za-z0-9])\d+v\d+(?![A-Za-z0-9])|(?<![A-Za-z0-9])(?<number>[+−-]?\d+(?:[.．]\d+)?(?:/\d+)?(?:[%％])?)(?<unit>单位(?:[/／]秒)?|秒|点|次|层|颗|发|张|券|倍|度)?(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StyledTokens();

    internal const int SlotsPerLine = 8;

    private static IEnumerable<(string Text, string Number)> Atoms(string paragraph)
    {
        var position = 0;
        foreach (Match match in StyledTokens().Matches(paragraph))
        {
            foreach (var plain in Elements(paragraph[position..match.Index])) yield return (plain, "");
            yield return (match.Value, match.Groups["number"].Value);
            position = match.Index + match.Length;
        }
        foreach (var plain in Elements(paragraph[position..])) yield return (plain, "");
    }

    private static IEnumerable<string> Elements(string text)
    {
        var units = StringInfo.GetTextElementEnumerator(text);
        while (units.MoveNext()) yield return units.GetTextElement();
    }

    public static IReadOnlyList<RandomDescriptionPage> Pages(string description, bool colorNumbers, int columns, int rows)
    {
        var lines = new List<IReadOnlyList<RandomTextRun>>();
        var current = new List<RandomTextRun>();
        var width = 0;
        foreach (var paragraph in description.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            foreach (var (text, number) in Atoms(paragraph))
            {
                var parts = colorNumbers && number.Length > 0
                    ? new[] { new RandomTextRun(number, true), new RandomTextRun(text[number.Length..], false) }
                    : [new RandomTextRun(text, false)];
                var nextWidth = new StringInfo(text).LengthInTextElements;
                var runsNeeded = parts.Count(part => part.Text.Length > 0);
                if (current.Count > 0 && (width + nextWidth > columns ||
                    (current.Count + runsNeeded > SlotsPerLine && runsNeeded > 1 ||
                     current.Count == SlotsPerLine && current[^1].Number != parts[0].Number)))
                    Flush();
                foreach (var part in parts)
                {
                    if (part.Text.Length == 0) continue;
                    if (current.Count > 0 && current[^1].Number == part.Number)
                        current[^1] = current[^1] with { Text = current[^1].Text + part.Text };
                    else current.Add(part);
                }
                width += nextWidth;
            }
            Flush();
        }
        return lines.Chunk(rows).Select(chunk => new RandomDescriptionPage(chunk)).ToArray();

        void Flush()
        {
            lines.Add(current.ToArray());
            current.Clear();
            width = 0;
        }
    }

    internal static RandomDescriptionPage Preview(IReadOnlyList<RandomDescriptionPage> pages)
    {
        if (pages.Count <= 1) return pages[0];
        var lines = pages[0].Lines.ToArray();
        var last = lines[^1].ToList();
        if (last.Count > 0 && !last[^1].Number)
            last[^1] = last[^1] with { Text = last[^1].Text + "…" };
        else if (last.Count < SlotsPerLine) last.Add(new("…", false));
        lines[^1] = last;
        return new(lines);
    }

    internal static void Paint(HudPaint paint, IMenuHudSurface surface, CCSPlayerController player,
        string prefix, string quality, RandomDescriptionPage contents, int rows)
    {
        paint.Style(surface, player, prefix, "grade", "RbTextGrade" + quality);
        for (var row = 0; row < rows; row++)
        {
            var line = contents.Lines.ElementAtOrDefault(row);
            paint.Style(surface, player, $"{prefix}_{row}", "visibility", line is null || line.Count == 0 ? "Hidden" : "");
            if (line is null || line.Count == 0) continue;
            for (var slot = 0; slot < SlotsPerLine; slot++)
            {
                var run = slot < line.Count ? line[slot] : new RandomTextRun("", false);
                var id = $"{prefix}_{row}_{slot}";
                paint.Text(surface, player, id, run.Text);
                paint.Style(surface, player, id, "numeric", run.Number ? "RbNumeric" : "");
            }
        }
    }

    internal static string ChatText(string description, string quality)
    {
        var grade = quality switch { "C" => '\x04', "B" => '\x0B', "A" => '\x0E', "S" => '\x10', _ => '\x01' };
        return StyledTokens().Replace(description, match => match.Groups["number"].Success
            ? $"{grade}{match.Groups["number"].Value}\x01{match.Groups["unit"].Value}" : match.Value);
    }
}
