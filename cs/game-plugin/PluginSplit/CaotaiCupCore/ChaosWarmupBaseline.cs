using System.Globalization;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CaotaiCup.Features;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaotaiCup.Core;

// A plain CVar file can be applied incrementally. Anything with native CFG control flow,
// duplicate assignments or unrecognised commands is left entirely to the engine's normal exec.
internal sealed class ChaosWarmupBaseline
{
    internal sealed record Variable(ConVarType Type, Func<string> Read, Action<string> Write, bool Buffered = false);
    private sealed record Setting(Variable Variable, string Value);
    private sealed record Applied(Variable Variable, string Before, string After);
    private readonly List<Setting> _settings = [];
    private readonly List<Applied> _undo = [];
    private int _next;
    internal int Changed { get; private set; }

    internal static ChaosWarmupBaseline? Load()
    {
        var path = CommonTeamIntro.ConfigPath;
        if (!File.Exists(path)) return null;
        var lines = ShippedCommands(File.ReadAllLines(path));
        if (lines is null) return null;
        return Parse(lines, name => ManagedCvarScope.FindVariable(name) is { } cvar
            ? Bind(name, cvar.Type, () => cvar.ValueAsString, value => cvar.ValueAsString = value,
                CaotaiCupCorePlugin.ExecuteModeCommand)
            : null);
    }

    internal static Variable Bind(string name, ConVarType type, Func<string> read,
        Action<string> write, Action<string> execute)
    {
        if (type != ConVarType.Int32 || !name.Equals("bot_quota", StringComparison.OrdinalIgnoreCase))
            return new(type, read, write);
        // A guarded zero also enters the command buffer. Queue any rollback
        // after it, even if the mode is stopped before the next tick.
        return new(type, read, value => execute("bot_quota " +
            int.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)), Buffered: true);
    }

    internal static bool IsShippedFile(IEnumerable<string> lines) => ShippedCommands(lines) is not null;

    internal static string[]? ShippedCommands(IEnumerable<string> lines)
    {
        // Compare actual assignments, not whitespace or comments. Preserve custom native
        // cfg behavior even if a file only edits simple-looking (e.g. cheat-protected) CVars.
        using var file = typeof(ChaosWarmupBaseline).Assembly.GetManifestResourceStream("CaotaiCup.Core.DefaultCommon")!;
        using var reader = new StreamReader(file);
        static string[] Commands(IEnumerable<string> source) => source.Select(x => x.Trim())
            .Where(x => x.Length != 0 && !x.StartsWith("//", StringComparison.Ordinal)).ToArray();
        var expected = Commands(reader.ReadToEnd().Split('\n'));
        var actual = Commands(lines);
        var footer = new[] { "mp_backup_round_auto 1", "mp_backup_round_file caoren_backup", "mp_backup_restore_load_autopause 1" };
        bool Matches(string[] version) => version.SequenceEqual(actual)
            || (version.TakeLast(footer.Length).SequenceEqual(footer) && version.SkipLast(footer.Length).SequenceEqual(actual));
        // Both shipped generations also exist without the round-backup footer.
        // The paced path skips the later common writes. Include the same missing
        // intro and backup defaults that ReadConfig adds for older installations.
        if (Matches(expected) || Matches(expected.Where(line => !CommonTeamIntro.IsSetting(line.Split(' ')[0])).ToArray()))
            return expected;
        return null;
    }

    private static readonly Regex Assignment = new(@"^([a-zA-Z_][a-zA-Z_0-9]*)[ \t]+([-+.a-zA-Z_0-9]+)$", RegexOptions.CultureInvariant);

    internal static ChaosWarmupBaseline? Parse(IEnumerable<string> lines, Func<string, Variable?> lookup)
    {
        var plan = new ChaosWarmupBaseline();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var match = Assignment.Match(line);
            if (!match.Success) return null;
            string name = match.Groups[1].Value;
            string value = match.Groups[2].Value;
            if (!unique.Add(name) || lookup(name) is not { } variable || !Supported(variable.Type, value)) return null;
            plan._settings.Add(new(variable, value));
        }
        return plan;
    }

    private static bool Bool(string text, out bool result)
    {
        if (text == "1" || text == "0") { result = text == "1"; return true; }
        return bool.TryParse(text, out result);
    }

    private static bool Supported(ConVarType type, string value) => type switch
    {
        ConVarType.Bool => Bool(value, out _),
        ConVarType.Float32 => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n),
        ConVarType.Int32 => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        ConVarType.String => true,
        _ => false,
    };

    private static bool Equal(ConVarType type, string a, string b) => type switch
    {
        ConVarType.Bool => Bool(a, out var av) && Bool(b, out var bv) && av == bv,
        ConVarType.Float32 => float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var av) &&
            float.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var bv) && av == bv,
        ConVarType.Int32 => int.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var av) &&
            int.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bv) && av == bv,
        _ => a == b,
    };

    internal bool Advance()
    {
        int written = 0;
        while (_next < _settings.Count && written < 2)
        {
            var (variable, target) = _settings[_next++];
            string before = variable.Read();
            if (Equal(variable.Type, before, target)) continue;
            // Record before mutation so partial failure can still unwind subsequently.
            _undo.Add(new(variable, before, target));
            variable.Write(target);
            if (!variable.Buffered) _undo[^1] = new(variable, before, variable.Read());
            Changed++;
            written++;
        }
        return _next == _settings.Count;
    }

    internal void Rollback()
    {
        for (int i = _undo.Count - 1; i >= 0; i--)
        {
            var change = _undo[i];
            string actual = change.Variable.Read();
            if (Equal(change.Variable.Type, actual, change.After) ||
                (change.Variable.Buffered && Equal(change.Variable.Type, actual, change.Before)))
                change.Variable.Write(change.Before);
            _undo.RemoveAt(i);
        }
    }
}
