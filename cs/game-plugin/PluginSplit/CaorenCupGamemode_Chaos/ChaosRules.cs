using System.Text.Json;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class ChaosRules
{
    public sealed record Game(string Id, string Name, string Description, string Win, int Rounds,
        string[] Allow, string[] Built, string Protect, string? Contribution, int? DurationSeconds, int? CarnivalSeconds, string Hint);
    public sealed record Modifier(string Id, string Name, string Description, string Category, int Impact, string Hint);
    public required string Version { get; init; }
    public required int[] Interval { get; init; }
    public required Game[] Games { get; init; }
    public required Modifier[] Modifiers { get; init; }
    public required int MaxModifiers { get; init; }
    public required int MaxMovement { get; init; }
    public required string[] Movement { get; init; }
    public required Dictionary<string, string[]> Requires { get; init; }
    public required Dictionary<string, string[]> Prerequisites { get; init; }
    public required string[][] Exclusive { get; init; }
    public required Dictionary<string, string[][]> GameExclusive { get; init; }
    public required int[][] Bands { get; init; }
    public required Dictionary<string, int[]> Presets { get; init; }

    private readonly Dictionary<string, Modifier> _byId = new(StringComparer.Ordinal);
    public string Fingerprint { get; private set; } = "";
    public static ChaosRules Current { get; } = Load();

    private static ChaosRules Load()
    {
        using var stream = typeof(ChaosRules).Assembly.GetManifestResourceStream("CaorenCup.Chaos.Rules")
            ?? throw new InvalidDataException("缺少轮盘规则表。");
        var rules = JsonSerializer.Deserialize<ChaosRules>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("轮盘规则为空。");
        stream.Position = 0;
        rules.Fingerprint = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        rules.Validate();
        return rules;
    }

    private void Validate()
    {
        if (Version != "2.9.0" || Interval is not [1, 5] || MaxModifiers != 3 || MaxMovement != 2 ||
            Bands.Length != 5 || Bands.Any(band => band.Length != 2 || band[0] < 0 || band[0] > band[1]) ||
            !Requires.ContainsKey("space") || !Requires.ContainsKey("shop") || !Requires.ContainsKey("friendlyFire"))
            throw new InvalidDataException("轮盘版本、档位或条件无效。");
        foreach (var item in Modifiers)
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name) ||
                string.IsNullOrWhiteSpace(item.Description) || item.Impact is < 1 or > 5 || !_byId.TryAdd(item.Id, item))
                throw new InvalidDataException($"小修改无效或重复：{item.Id}");

        var games = Games.Select(g => g.Id).ToHashSet();
        if (games.Count != Games.Length || GameExclusive.Keys.Any(id => !games.Contains(id)))
            throw new InvalidDataException("完整玩法重复或互斥表引用无效。");

        void Check(string[] ids)
        {
            if (ids.Distinct().Count() != ids.Length || ids.Any(id => !_byId.ContainsKey(id)))
                throw new InvalidDataException($"修改引用无效或重复：{string.Join(',', ids)}");
        }

        foreach (var game in Games)
        {
            if (string.IsNullOrWhiteSpace(game.Name) || string.IsNullOrWhiteSpace(game.Description) ||
                game.Win is not ("points" or "kills" or "freeze" or "bomb") || game.Rounds < 1)
                throw new InvalidDataException($"玩法无效：{game.Id}");
            Check([.. game.Allow, .. game.Built]);
        }
        Check(Movement);
        foreach (var group in Requires.Values) Check(group);
        foreach (var (id, required) in Prerequisites) Check([id, .. required]);
        foreach (var group in Exclusive.Concat(GameExclusive.Values.SelectMany(groups => groups))) Check(group);
        if (Presets.Values.Any(weights => weights.Length != Bands.Length || weights.Any(w => w < 0) || weights.Sum() != 100))
            throw new InvalidDataException("轮盘预设概率无效。");
    }

    // Old installations can still contain removed modifiers in their local effect files.
    public ChaosPool SupportedEffects(ChaosPool pool) => new()
    {
        Schema = pool.Schema, Limits = pool.Limits, MapTags = pool.MapTags,
        Rules = pool.Rules.Where(rule => _byId.ContainsKey(rule.Id)).ToArray()
    };

    public int Band(Game game, IReadOnlyList<string> ids, bool space, bool shop, bool friendlyFire)
    {
        if (ids.Count > MaxModifiers || ids.Distinct().Count() != ids.Count) return -1;
        int impact = 0, moves = 0;
        foreach (var id in ids)
        {
            if (!game.Allow.Contains(id) || !space && Requires["space"].Contains(id) ||
                !shop && Requires["shop"].Contains(id) || !friendlyFire && Requires["friendlyFire"].Contains(id))
                return -1;
            if (Prerequisites.TryGetValue(id, out var required) && !required.All(ids.Contains)) return -1;
            if (Movement.Contains(id) && ++moves > MaxMovement) return -1;
            impact += _byId[id].Impact;
        }
        bool Conflict(string[] family) => family.Count(ids.Contains) > 1;
        if (ids.Count > 1 && (Exclusive.Any(Conflict) ||
            GameExclusive.TryGetValue(game.Id, out var conflicts) && conflicts.Any(Conflict))) return -1;
        return Array.FindIndex(Bands, band => impact >= band[0] && impact <= band[1]);
    }
}
