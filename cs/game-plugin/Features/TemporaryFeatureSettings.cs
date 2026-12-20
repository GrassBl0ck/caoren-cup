namespace CaorenCup.Features;

public partial class WeaponSpeedFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (probe) return () => {};
        var previous = _settings;
        if (previous.Enabled)
        {
            SetEnabled(false);
            previous.Enabled = true;
        }
        _settings = new WeaponSpeedRuntimeSettings { SwitchSpeedPercent=(float)v["switch"], FireSpeedPercent=(float)v["fire"] };
        try { SetEnabled(true); } catch { _settings=previous; throw; }
        return () => { try { SetEnabled(false); } finally { _settings=previous; } };
    }
}

public partial class AccuracyFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (probe) return () => {};
        var previous = _settings;
        if (previous.Enabled)
        {
            SetEnabled(false);
            previous.Enabled = true;
        }
        _settings = new AccRuntimeSettings { MovePenaltyMultiplier=(float)v["movement"], RecoilMultiplier=(float)v["recoil"] };
        try { SetEnabled(true); } catch { _settings=previous; throw; }
        return () => { try { SetEnabled(false); } finally { _settings=previous; } };
    }
}

public partial class LhImmFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v, bool probe)
    {
        if (probe) return () => {};
        var previous = _settings;
        if (previous.Enabled)
        {
            SetEnabled(false);
            previous.Enabled = true;
        }
        _settings = new LhImmRuntimeSettings { ImmuneTime=(float)v["seconds"], ExtraSpeedPercent=(float)v["boost"] };
        void Restore()
        {
            _settings = previous;
            if (previous.Enabled) EnsureTickTimer();
        }
        try { SetEnabled(true); EnsureTickTimer(); } catch { Restore(); throw; }
        return () => { try { SetEnabled(false); } finally { Restore(); } };
    }
}
