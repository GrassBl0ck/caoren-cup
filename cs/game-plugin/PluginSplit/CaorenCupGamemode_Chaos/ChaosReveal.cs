using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CaorenCup.GamePlugin.Tests")]

namespace CaorenCup.Gamemodes.Chaos;

internal sealed record RevealCard(string Title, string Summary, string Category)
{
    internal static readonly string[] Categories = ["移动", "生命", "投掷", "射击", "装备", "情报", "规则"];
    private static readonly Regex Quantity = new(@"[\d%％×]|[零一二两三四五六七八九十百千半]+(?:点(?:伤害|生命|护甲)?|秒|倍|段跳|次|单位|回合)", RegexOptions.CultureInvariant);
    private static string Clean(string value) => Quantity.IsMatch(value) ? "" : value.Trim();

    public static RevealCard From(ChaosRule rule)
    {
        var category = Categories.Contains(rule.Category) ? rule.Category : "规则";
        var name = Clean(string.IsNullOrWhiteSpace(rule.HudTitle) ? rule.Name : rule.HudTitle);
        var summary = Clean(rule.Summary ?? "");
        return new(name.Length == 0 ? category + "修改" : name,
            summary.Length != 0 ? summary : category == "规则" ? "本回合的玩法改变。" : "本回合的" + category + "规则改变。", category);
    }
}

internal sealed class RevealDraw
{
    public const int CardCount = 16, FirstStop = 8, SecondStop = 11;
    public RevealCard[] Strip { get; }
    public RevealCard[] Results { get; }
    public RevealDraw(IReadOnlyList<ChaosRule> selected, IReadOnlyList<ChaosRule> pool, Random random)
    {
        Results = selected.Select(RevealCard.From).ToArray();
        var choices = pool.Where(x => x.Enabled).Select(RevealCard.From).Distinct().ToArray();
        if (choices.Length == 0) choices = Results;
        Strip = new RevealCard[CardCount];
        for (int i = 0; i < Strip.Length; i++)
        {
            if (i == FirstStop) { Strip[i] = Results[0]; continue; }
            if (i == SecondStop && Results.Length == 2) { Strip[i] = Results[1]; continue; }
            var candidates = choices.Where(c => (i == 0 || c != Strip[i - 1])
                && (i != FirstStop - 1 || c != Results[0])
                && (i != SecondStop - 1 || Results.Length != 2 || c != Results[1])).ToArray();
            Strip[i] = candidates.Length == 0 ? choices[random.Next(choices.Length)] : candidates[random.Next(candidates.Length)];
        }
    }
}

internal interface IRevealSurface
{
    bool Prepare(RevealDraw draw, bool compact);
    bool AdvancePreparation(float now);
    void Show(bool compact);
    void StartFirst();
    void PinFirst();
    void StartSecond();
    void ShowResults();
    void Hide();
    void Cue();
}

// The server selects and applies the real group before this purely presentational sequence starts.
// A freeze can end earlier than the configured duration. All paths share one detail-announcement latch.
internal sealed class ChaosReveal(IRevealSurface surface, Action<IReadOnlyList<ChaosRule>> announce, Action<string> log)
{
    internal const float FirstAt = 2.45f, SecondStart = 2.9f, SecondAt = 3.95f;
    private static readonly float[] Ticks = [.27f, .55f, .92f, 1.44f, 2.04f, 3.16f, 3.58f];
    private IReadOnlyList<ChaosRule>? _group;
    private float _start, _finish, _hide, _freezeEnd;
    private bool _preparing, _compact;
    private int _phase, _cue;
    private bool _detailed;
    public bool Waiting => _group != null && !_detailed;

    public void Start(IReadOnlyList<ChaosRule> group, IReadOnlyList<ChaosRule> pool, float now, float freeze, Random random)
    {
        Cancel();
        if (group.Count == 0) return;
        _group = group;
        _detailed = false;
        _start = now;
        _phase = _cue = 0;
        try
        {
            _finish = group.Count == 1 ? FirstAt : SecondAt;
            _freezeEnd = now + freeze;
            _compact = group.Count > 2 || freeze < _finish + .45f;
            if (freeze <= .18f || !surface.Prepare(new(group, pool, random), _compact)) { EndFreeze(); return; }
            _preparing = true;
            AdvancePreparation(now);
        }
        catch (Exception ex) { Fallback(ex); }
    }

    private void AdvancePreparation(float now)
    {
        if (now >= _freezeEnd) { EndFreeze(); return; }
        if (!surface.AdvancePreparation(now)) return;
        _preparing = false;
        _start = now;
        _compact |= _freezeEnd - now < _finish + .45f;
        surface.Show(_compact);
        if (_compact)
        {
            _phase = 4;
            _finish = 0;
            surface.ShowResults();
        }
        _hide = Math.Min(_freezeEnd - now, _finish + (_group!.Count > 2 ? 2.6f : 1.65f));
    }

    public void Tick(float now)
    {
        if (_group == null) return;
        var elapsed = now - _start;
        try
        {
            if (_preparing) { AdvancePreparation(now); return; }
            if (elapsed >= _hide) { EndFreeze(); return; }
            if (_phase == 4) { if (elapsed >= _finish + .20f) Details(); return; }
            if (elapsed >= _finish)
            {
                _phase = 4;
                surface.ShowResults();
                surface.Cue();
                return;
            }
            if (_phase == 0 && elapsed >= .12f) { surface.StartFirst(); _phase = 1; }
            if (_phase == 1 && elapsed >= FirstAt) { surface.PinFirst(); surface.Cue(); _phase = 2; }
            if (_phase == 2 && elapsed >= SecondStart) { surface.StartSecond(); _phase = 3; }
            if (_cue < Ticks.Length && elapsed >= Ticks[_cue])
            {
                while (_cue < Ticks.Length && elapsed >= Ticks[_cue]) _cue++;
                surface.Cue();
            }
        }
        catch (Exception ex) { Fallback(ex); }
    }

    private void Details()
    {
        if (_group == null || _detailed) return;
        _detailed = true;
        announce(_group);
    }

    public void EndFreeze()
    {
        if (_group == null) return;
        try { Details(); } catch (Exception ex) { log(ex.Message); } finally { Cancel(); }
    }
    public void Cancel()
    {
        if (_group == null) return;
        _group = null;
        _preparing = false;
        try { surface.Hide(); } catch (Exception ex) { log(ex.Message); }
    }
    private void Fallback(Exception ex) { log(ex.Message); EndFreeze(); }
}

