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
    public const int CardCount = 25, FirstStop = 22, SecondStop = 17;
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
    internal const float LeadIn = .40f, FirstSpin = 4.35f, BetweenSpins = .50f, SecondSpin = 3.40f;
    private const float ChatDelay = .20f, MinimumHold = .45f;
    // Both stops have the same alignment. Tick on alternate edges during the rush,
    // then on each edge during braking without sending an audio burst.
    private static readonly float[] CueFractions = [.0267f, .0560f, .0811f, .1098f, .1451f, .1897f, .2471f, .3234f, .4307f, .5047f, .6050f, .7724f];
    private IReadOnlyList<ChaosRule>? _group;
    private float _nextPhase, _spinStart, _freezeEnd, _detailsAt, _hideAt;
    private bool _preparing, _compact;
    private int _phase, _cue;
    private bool _detailed;
    public bool Waiting => _group != null && !_detailed;

    private float FullDuration => LeadIn + FirstSpin + (_group!.Count == 2 ? BetweenSpins + SecondSpin : 0f);

    public void Start(IReadOnlyList<ChaosRule> group, IReadOnlyList<ChaosRule> pool, float now, float freeze, Random random)
    {
        Cancel();
        if (group.Count == 0) return;
        _group = group;
        _detailed = false;
        _phase = _cue = 0;
        try
        {
            _freezeEnd = now + freeze;
            _compact = group.Count > 2 || freeze < FullDuration + MinimumHold;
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
        _compact |= _freezeEnd - now < FullDuration + MinimumHold;
        surface.Show(_compact);
        if (_compact) Settle(now, cue: false);
        else _nextPhase = now + LeadIn;
    }

    private void Settle(float now, bool cue)
    {
        _phase = 4;
        surface.ShowResults();
        if (cue) surface.Cue();
        _detailsAt = now + ChatDelay;
        _hideAt = Math.Min(_freezeEnd, now + (_group!.Count > 2 ? 2.6f : 1.65f));
    }

    public void Tick(float now)
    {
        if (_group == null) return;
        try
        {
            if (now >= _freezeEnd) { EndFreeze(); return; }
            if (_preparing) { AdvancePreparation(now); return; }
            if (_phase == 4)
            {
                if (now >= _hideAt) EndFreeze();
                else if (now >= _detailsAt) Details();
                return;
            }
            if (now < _nextPhase)
            {
                if (_phase is 1 or 3)
                {
                    float progress = (now - _spinStart) / (_phase == 1 ? FirstSpin : SecondSpin);
                    if (_cue < CueFractions.Length && progress >= CueFractions[_cue])
                    {
                        while (_cue < CueFractions.Length && progress >= CueFractions[_cue]) _cue++;
                        surface.Cue();
                    }
                }
                return;
            }
            // Start each duration when its command is sent, not at a deadline inherited
            // from preparation. A late server tick must never fast-forward a client spin.
            switch (_phase)
            {
                case 0:
                    surface.StartFirst();
                    _spinStart = now; _nextPhase = now + FirstSpin; _cue = 0; _phase = 1;
                    break;
                case 1 when _group.Count == 2:
                    surface.PinFirst(); surface.Cue();
                    _nextPhase = now + BetweenSpins; _phase = 2;
                    break;
                case 2:
                    surface.StartSecond();
                    _spinStart = now; _nextPhase = now + SecondSpin; _cue = 0; _phase = 3;
                    break;
                default:
                    Settle(now, cue: true);
                    break;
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

