using System.Text.RegularExpressions;
using CaotaiCup.Contracts;

namespace CaotaiCup.Core;

// One session per running activity, not per selection or round. Only replay simple
// values from declared CVars; never turn arbitrary console output into commands.
internal sealed class ModeCvarLayers(Action<string> execute)
{
    // On cup servers this belongs to the server, never to a reversible game mode.
    internal bool KeepCheatsEnabled { get; init; } =
        Environment.GetEnvironmentVariable("CAOREN_KEEP_SV_CHEATS") == "1";

    private bool ServerOwns(string name) =>
        KeepCheatsEnabled && name.Equals("sv_cheats", StringComparison.OrdinalIgnoreCase);

    private const string Common = "default_common.cfg";
    private static readonly Regex FileName = new(@"\Adefault_[a-z0-9_]+\.cfg\z");
    private static readonly Regex Name = new(@"\A[a-zA-Z_][a-zA-Z_0-9]*\z");
    private static readonly Regex Value = new(@"\A[-+.a-zA-Z_0-9%]+\z");
    private readonly Dictionary<string, string> _configured = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _restore = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _mapChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _mode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pendingRestore = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyDictionary<string, string> ModePreset => _mode;
    private int _generation;
    private (int Generation, bool Enabled)? _roundVoice;
    private string? _modeFile;
    internal Func<string, string[]>? Load { get; set; }
    internal Func<string, string?> Read { get; set; } = _ => null;
    internal Action<Action>? AfterCommands { get; set; }
    internal Action<string> Warn { get; set; } = _ => { };

    internal static string[] ReadConfig(string directory, string file)
    {
        string path = Path.Combine(directory, file);
        if (!File.Exists(path)) return ReadShipped(file);
        var lines = File.ReadAllLines(path);
        if (file is not (Common or "default_rush.cfg" or "default_chaos.cfg")) return lines;

        // Old installations keep their own CFGs. Fill only missing baseline keys;
        // never replace an explicit host setting or edit a server file.
        var keys = lines.Select(line => line.Split("//", 2)[0].Trim().Split(' ', '\t')[0])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = ReadShipped(file).Where(line =>
        {
            var key = line.Trim().Split(' ', '\t')[0];
            if (key.Length == 0 || key.StartsWith("//", StringComparison.Ordinal) || keys.Contains(key)) return false;
            return file switch
            {
                "default_rush.cfg" => key is "game_type" or "game_mode",
                "default_chaos.cfg" => key is "mp_endmatch_votenextmap" or "mp_match_end_restart",
                _ => true
            };
        });
        return [.. lines, .. missing];
    }

    private static string[] ReadShipped(string file)
    {
        string resource = file == Common ? "CaotaiCup.Core.DefaultCommon" : $"CaotaiCup.Core.{file}";
        using var stream = typeof(ModeCvarLayers).Assembly.GetManifestResourceStream(resource)
            ?? throw new FileNotFoundException($"缺少模式配置 {file}。", file);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n');
    }

    internal void Begin(string? modeFile, bool commonApplied = false)
    {
        if (modeFile is not null && !FileName.IsMatch(modeFile))
            throw new InvalidDataException("模式 CFG 文件名无效。");
        ApplyFiles(modeFile, commonApplied);
        CheckVoiceAndCheats();
    }

    private sealed record Preset(string File, bool Native, List<(string Key, string Text)> Assignments);

    private void ApplyFiles(string? modeFile, bool commonApplied)
    {
        // Validate both layers before replacing the active preset or queuing common settings.
        var common = ReadPreset(Common);
        var mode = modeFile is null ? null : ReadPreset(modeFile);
        _generation++;
        _modeFile = modeFile;
        _mode.Clear();
        ApplyFile(common, !commonApplied);
        if (mode is not null) ApplyFile(mode, true, !commonApplied && common.Native);
    }

    private Preset ReadPreset(string file)
    {
        var lines = Load?.Invoke(file);
        if (lines is null) return new(file, true, []);

        bool native = false;
        var assignments = new List<(string Key, string Text)>();
        foreach (var line in lines)
        {
            var parts = line.Split("//", 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts.Length != 2 || !Name.IsMatch(parts[0]) || !Value.IsMatch(parts[1].Trim('"'))
                || parts[0] is "exec" or "alias" or "echo")
            {
                native = true;
                continue;
            }
            string value = parts[1].Trim('"');
            if (ServerOwns(parts[0]) && !GameModeCvarValidator.MatchesAppliedValue(value, "1"))
                throw new InvalidDataException($"{file}: sv_cheats is fixed by the server.");
            assignments.Add((parts[0], value));
        }

        return new(file, native, assignments);
    }

    private void ApplyFile(Preset preset, bool apply, bool afterNative = false)
    {
        var (file, native, assignments) = preset;
        foreach (var (key, text) in assignments)
        {
            if (file != Common)
            {
                _mode[key] = text;
                // An earlier stop in this same tick may not have drained yet.
                if (!ServerOwns(key) && !_restore.ContainsKey(key))
                {
                    var before = _configured.GetValueOrDefault(key) ?? _pendingRestore.GetValueOrDefault(key) ?? Read(key);
                    before ??= key switch { "game_type" => "0", "game_mode" => "1", _ => null };
                    if (before is not null && Value.IsMatch(before)) _restore[key] = before;
                }
            }
            _configured[key] = text;
        }

        if (!apply) return;
        // Keep aliases and nested execs intact. Plain assignments go on the command
        // buffer in order, so a late exec cannot overwrite the provider's writes.
        if (native || afterNative)
        {
            execute($"exec grass/{file}");
            return;
        }
        foreach (var (key, text) in assignments) execute($"{key} {text}");
    }

    internal string DefaultFor(GameModeCvarDefinition definition)
    {
        if (!_mode.TryGetValue(definition.Name, out var configured)) return definition.DefaultValue;
        if (GameModeCvarValidator.TryValidateValue(definition, configured, out var error)) return configured;
        throw new InvalidDataException($"{_modeFile}：{definition.Name} {error}");
    }

    internal void Track(string name, string value)
    {
        if (Name.IsMatch(name) && !name.StartsWith("css_", StringComparison.OrdinalIgnoreCase))
            _configured[name] = value;
    }

    // CS2 resets full alltalk between round_prestart and round_start, including
    // warmup end and mp_restartgame. Preserve the effective value (also manual
    // overrides), not the file default. Never touch the mode-specific voice gate.
    internal void CaptureRoundVoice()
    {
        _roundVoice = null;
        if (!_configured.ContainsKey("sv_full_alltalk")) return;
        var value = Read("sv_full_alltalk");
        if (GameModeCvarValidator.MatchesAppliedValue(value, "1")) _roundVoice = (_generation, true);
        else if (GameModeCvarValidator.MatchesAppliedValue(value, "0")) _roundVoice = (_generation, false);
    }

    internal void RestoreRoundVoice()
    {
        var snapshot = _roundVoice;
        _roundVoice = null;
        if (snapshot is not { } voice || voice.Generation != _generation) return;
        string expected = voice.Enabled ? "1" : "0";
        if (!GameModeCvarValidator.MatchesAppliedValue(Read("sv_full_alltalk"), expected))
            execute($"sv_full_alltalk {expected}");
    }

    internal void CaptureMapEnd()
    {
        _generation++;
        _mapChanges.Clear();
        foreach (var (key, expected) in _configured)
        {
            if (ServerOwns(key)) continue;
            var actual = Read(key);
            if (actual is not null && Value.IsMatch(actual) && !GameModeCvarValidator.MatchesAppliedValue(actual, expected))
                _mapChanges[key] = actual;
        }
    }

    internal void Reapply()
    {
        ApplyFiles(_modeFile, commonApplied: false);
    }

    internal void FinishMapChange()
    {
        foreach (var (key, value) in _mapChanges) execute($"{key} {value}");
        CheckVoiceAndCheats();
    }

    private void CheckVoiceAndCheats()
    {
        int generation = _generation;
        AfterCommands?.Invoke(() =>
        {
            if (generation != _generation) return;
            _pendingRestore.Clear();
            foreach (string name in new[] { "sv_cheats", "sv_voiceenable", "sv_alltalk", "sv_full_alltalk",
                         "sv_deadtalk", "sv_talk_enemy_living", "sv_talk_enemy_dead", "sv_auto_full_alltalk_during_warmup_half_end" })
            {
                var expected = _mapChanges.GetValueOrDefault(name) ?? _configured.GetValueOrDefault(name);
                if (expected is null) continue;
                var actual = Read(name);
                if (!GameModeCvarValidator.MatchesAppliedValue(actual, expected))
                    Warn($"{_modeFile ?? Common}：{name} 应为 {expected}，实际为 {actual ?? "不可读取"}。");
            }
        });
    }

    internal void End()
    {
        _generation++;
        foreach (var (key, value) in _restore)
        {
            execute($"{key} {value}");
            _pendingRestore[key] = value;
        }
        _configured.Clear();
        _restore.Clear();
        _mapChanges.Clear();
        _mode.Clear();
        _modeFile = null;
    }
}
