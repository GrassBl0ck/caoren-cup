namespace Caoren.AbilityMode;

/// <summary>Owns only the values written by Istaru; an external or mode change is never restored over.</summary>
public sealed class IstaruRoundTimeLease(Func<string, float?> read, Action<string, float> write)
{
    public const string RoundTime = "mp_roundtime_defuse";
    public const string BombTime = "mp_c4timer";
    private readonly Dictionary<string, (float Original, float Applied)> _owned = new(StringComparer.Ordinal);

    public bool TryApply(bool isCounterTerrorist)
    {
        var setting = AbilityRewindRules.RoundClock(isCounterTerrorist);
        var desired = new[] { (RoundTime, setting.RoundSeconds / 60f), (BombTime, (float)setting.C4Seconds) };
        var prepared = new List<(string Name, float Previous, float Desired, float Original)>();
        var changed = new List<(string Name, float Previous, float Desired, float Original)>();
        try
        {
            foreach (var (name, value) in desired)
            {
                if (read(name) is not { } previous || !float.IsFinite(previous)) return false;
                var original = _owned.TryGetValue(name, out var prior) && previous == prior.Applied ? prior.Original : previous;
                prepared.Add((name, previous, value, original));
            }
            foreach (var entry in prepared)
            {
                changed.Add(entry);
                if (entry.Previous == entry.Desired) continue;
                write(entry.Name, entry.Desired);
                if (read(entry.Name) != entry.Desired) throw new InvalidOperationException($"无法写入 {entry.Name}。");
            }
        }
        catch
        {
            foreach (var entry in changed.AsEnumerable().Reverse())
            {
                try
                {
                    if (entry.Previous != entry.Desired && read(entry.Name) == entry.Desired)
                    {
                        write(entry.Name, entry.Previous);
                        if (read(entry.Name) == entry.Desired)
                            _owned[entry.Name] = (entry.Original, entry.Desired);
                    }
                }
                catch
                {
                    // Preserve ownership so the ordinary stop/unload path can retry restoration.
                    _owned[entry.Name] = (entry.Original, entry.Desired);
                }
            }
            return false;
        }
        foreach (var entry in prepared) _owned[entry.Name] = (entry.Original, entry.Desired);
        return true;
    }

    public bool Release()
    {
        foreach (var (name, value) in _owned.ToArray())
        {
            try
            {
                var current = read(name);
                if (!current.HasValue) continue;
                if (current == value.Applied && current != value.Original)
                {
                    write(name, value.Original);
                    if (read(name) != value.Original) continue;
                }
                _owned.Remove(name);
            }
            catch { /* Keep the record for a later cleanup attempt. */ }
        }
        return _owned.Count == 0;
    }
}
