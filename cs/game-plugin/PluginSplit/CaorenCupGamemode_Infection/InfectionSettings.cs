using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Infection;

internal sealed record InfectionSettingAccess(Func<decimal> Read, Action<decimal> Write);

// Local providers own their CVar writes. Resolve and snapshot the entire set before the first
// write; include the write that throws in the rollback. Never overwrite a later owner's value.
internal sealed class InfectionSettings(Func<string, InfectionSettingAccess> bind)
{
    private sealed record Entry(string Name, InfectionSettingAccess Access, decimal Before, decimal Applied)
    {
        internal decimal OwnedValue { get; set; } = Applied;
    }
    private readonly List<Entry> _entries = [];

    internal static IReadOnlyList<GameModeCvarDefinition> Definitions { get; } = Array.AsReadOnly(new[]
    {
        Fixed("mp_ignore_round_win_conditions", "1"),
        Fixed("mp_give_player_c4", "0"),
        Fixed("mp_autoteambalance", "0"),
        Fixed("mp_limitteams", "0"),
        Fixed("mp_respawn_on_death_ct", "0"),
        Fixed("mp_respawn_on_death_t", "0"),
        Fixed("mp_randomspawn", "0"),
        Fixed("mp_friendlyfire", "0"),
        Fixed("mp_freezetime", "0"),
        Fixed("mp_roundtime", "5", GameModeCvarType.Decimal),
        Fixed("mp_roundtime_defuse", "5", GameModeCvarType.Decimal),
        Fixed("mp_buytime", "3600", GameModeCvarType.Decimal),
        Fixed("mp_buy_anywhere", "3"),
        Fixed("mp_halftime", "0"),
        Fixed("mp_maxrounds", "24"), // Native competitive needs a positive round limit to exit freeze.
        Fixed("mp_timelimit", "0", GameModeCvarType.Decimal),
        Fixed("inferno_damage", "20", GameModeCvarType.Decimal), // Native T Molotov: half the stock 40.
    });

    private static GameModeCvarDefinition Fixed(string name, string value,
        GameModeCvarType type = GameModeCvarType.Integer) => new(name, type, value, value, value,
        WebEditable: false, GameEditable: false);

    internal void Validate() => _ = Snapshot();

    internal void Verify()
    {
        foreach (var entry in Snapshot())
            if (entry.Before != entry.Applied)
                throw new InvalidOperationException($"生化首测设置 {entry.Name} 已变更，未开始回合。");
    }

    private Entry[] Snapshot() => Definitions.Select(definition =>
    {
        var access = bind(definition.Name);
        return new Entry(definition.Name, access, access.Read(),
            decimal.Parse(definition.DefaultValue, System.Globalization.CultureInfo.InvariantCulture));
    }).ToArray();

    internal void Apply()
    {
        if (_entries.Count != 0) throw new InvalidOperationException("上次生化模式的设置尚未完全恢复。");
        var entries = Snapshot();
        foreach (var entry in entries)
        {
            if (entry.Before == entry.Applied) continue;
            _entries.Add(entry);
            // Record a clamped or partial write immediately, never infer ownership on a later retry.
            try { entry.Access.Write(entry.Applied); }
            finally { entry.OwnedValue = entry.Access.Read(); }
            if (entry.OwnedValue != entry.Applied)
                throw new InvalidOperationException($"生化首测设置 {entry.Name} 未生效。");
        }
    }

    internal void Restore()
    {
        var errors = new List<Exception>();
        foreach (var entry in _entries.AsEnumerable().Reverse().ToArray())
        {
            try
            {
                var current = entry.Access.Read();
                if (current != entry.Before && current == entry.OwnedValue)
                {
                    entry.Access.Write(entry.Before);
                    if (entry.Access.Read() != entry.Before)
                        throw new InvalidOperationException($"未能恢复 {entry.Name}。");
                }
                _entries.Remove(entry);
            }
            catch (Exception ex) { errors.Add(ex); }
        }
        if (errors.Count != 0) throw new AggregateException("生化首测设置尚未完全恢复。", errors);
    }
}
