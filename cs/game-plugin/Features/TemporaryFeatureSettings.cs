namespace CaorenCup.Features;

public partial class WeaponSpeedFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (_settings.Enabled) return null;
        if (probe) return () => {};
        var previous = _settings;
        _settings = new WeaponSpeedRuntimeSettings { SwitchSpeedPercent=(float)v["switch"], FireSpeedPercent=(float)v["fire"] };
        try { SetEnabled(true); } catch { _settings=previous; throw; }
        return () => { try { SetEnabled(false); } finally { _settings=previous; } };
    }
}

public partial class AccuracyFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (_settings.Enabled) return null;
        if (probe) return () => {};
        var previous = _settings;
        _settings = new AccRuntimeSettings { MovePenaltyMultiplier=(float)v["movement"], RecoilMultiplier=(float)v["recoil"] };
        try { SetEnabled(true); } catch { _settings=previous; throw; }
        return () => { try { SetEnabled(false); } finally { _settings=previous; } };
    }
}

public partial class LhImmFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (_settings.Enabled) return null;
        if (probe) return () => {};
        var previous = _settings;
        _settings = new LhImmRuntimeSettings { ImmuneTime=(float)v["seconds"], ExtraSpeedPercent=(float)v["boost"] };
        try { SetEnabled(true); } catch { _settings=previous; throw; }
        return () => { try { SetEnabled(false); } finally { _settings=previous; } };
    }
}
