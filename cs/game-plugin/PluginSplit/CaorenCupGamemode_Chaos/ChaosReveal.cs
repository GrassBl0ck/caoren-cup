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
    public const int CardCount = 25, Stop = 22;
    public const int Tracks = 2;
    public RevealCard[][] Strips { get; }
    public RevealCard[] Results { get; }
    public int BatchCount => (Results.Length + Tracks - 1) / Tracks;

    public RevealDraw(IReadOnlyList<ChaosRule> selected, IReadOnlyList<ChaosRule> pool, Random random)
    {
        Results = selected.Select(RevealCard.From).ToArray();
        var choices = pool.Where(x => x.Enabled).Select(RevealCard.From).Distinct().ToArray();
        if (choices.Length == 0) choices = Results;
        Strips = new RevealCard[Math.Min(Tracks, Results.Length)][];
        for (int lane = 0; lane < Strips.Length; lane++)
        {
            var strip = Strips[lane] = new RevealCard[CardCount];
            for (int i = 0; i < strip.Length; i++)
            {
                var candidates = choices.Where(c => i == 0 || c != strip[i - 1]).ToArray();
                strip[i] = candidates.Length == 0 ? choices[random.Next(choices.Length)] : candidates[random.Next(candidates.Length)];
            }
        }
    }

    public ReadOnlySpan<RevealCard> Batch(int index)
    {
        int start = index * Tracks;
        return Results.AsSpan(start, Math.Min(Tracks, Results.Length - start));
    }
}

internal interface IRevealSurface
{
    bool Prepare(RevealDraw draw);
    bool AdvancePreparation(float now);
    void Show(bool compact);
    void RefreshAudience(float now);
    void LoadBatch(int batch);
    void Spin(bool fast);
    void PinBatch();
    void Hide();
    void Cue();
}

// Game rules are already applied; this sequence plays each real result exactly once.
internal sealed class ChaosReveal(IRevealSurface surface, Action<IReadOnlyList<ChaosRule>> announce, Action<string> log)
{
    internal const float NormalSpin = 3.0f, FastSpin = 1.5f;
    private const float LeadIn = .25f, BatchHold = .60f, FinalHold = 1.35f;
    internal const int CardsPassedPerSpin = RevealDraw.CardCount - 5;
    private const int MotionSegments = 20, CardPitch = 228, WindowWidth = 1104;
    internal static IReadOnlyList<float> CueFractions { get; } = CalculateCueFractions();

    private enum Phase { Preparing, Ready, Spinning, Holding }
    private IReadOnlyList<ChaosRule>? _group;
    private RevealDraw? _draw;
    private Phase _phase;
    private float _nextPhase, _spinStart, _spinDuration, _freezeEnd;
    private bool _combat, _detailed;
    private int _batch, _cue;
    public bool Waiting => _group != null && !_detailed;

    public void Start(IReadOnlyList<ChaosRule> group, IReadOnlyList<ChaosRule> pool, float now, float freeze, Random random)
    {
        Cancel();
        if (group.Count == 0) return;
        _group = group;
        _detailed = false;
        _batch = _cue = 0;
        _combat = freeze <= 0;
        _freezeEnd = now + freeze;
        _phase = Phase.Preparing;
        try
        {
            _draw = new(group, pool, random);
            if (!surface.Prepare(_draw)) FinishWithoutHud();
        }
        catch (Exception ex) { Fallback(ex); }
    }

    private static int DistanceAtKeyframe(int step)
    {
        float remaining = (MotionSegments - step) / (float)MotionSegments;
        return (int)MathF.Round(CardsPassedPerSpin * CardPitch * (1 - remaining * remaining));
    }

    private static float[] CalculateCueFractions()
    {
        const float firstEdge = 3 * CardPitch - WindowWidth / 2f;
        var fractions = new float[CardsPassedPerSpin];
        int nextKeyframe = 1;
        for (int card = 0; card < fractions.Length; card++)
        {
            float distance = firstEdge + card * CardPitch;
            while (DistanceAtKeyframe(nextKeyframe) < distance) nextKeyframe++;
            int start = DistanceAtKeyframe(nextKeyframe - 1), end = DistanceAtKeyframe(nextKeyframe);
            // Use the same linear intervals as the Panorama position keyframes.
            fractions[card] = (nextKeyframe - 1 + (distance - start) / (end - start)) / MotionSegments;
        }
        return fractions;
    }

    private void LoadBatch(float now)
    {
        surface.LoadBatch(_batch);
        _nextPhase = now + LeadIn;
        _phase = Phase.Ready;
    }

    public void Tick(float now)
    {
        if (_group == null) return;
        try
        {
            if (!_combat && now >= _freezeEnd) EndFreeze();
            if (_group == null) return;
            if (_phase == Phase.Preparing)
            {
                if (!surface.AdvancePreparation(now)) return;
                LoadBatch(now);
                surface.Show(_combat);
                return;
            }

            surface.RefreshAudience(now);
            if (_phase == Phase.Spinning)
            {
                float progress = (now - _spinStart) / _spinDuration;
                while (_cue < CueFractions.Count && progress >= CueFractions[_cue])
                {
                    _cue++;
                    surface.Cue(); // The two synchronized tracks share one audible cadence.
                }
            }
            if (now < _nextPhase) return;

            switch (_phase)
            {
                case Phase.Ready:
                    int remaining = _draw!.BatchCount - _batch;
                    bool fast = _combat || _freezeEnd - now < remaining * (NormalSpin + BatchHold + LeadIn);
                    _spinStart = now;
                    _spinDuration = fast ? FastSpin : NormalSpin;
                    _nextPhase = now + _spinDuration;
                    _cue = 0;
                    _phase = Phase.Spinning;
                    surface.Spin(fast);
                    break;
                case Phase.Spinning:
                    surface.PinBatch();
                    _phase = Phase.Holding;
                    if (_batch + 1 == _draw!.BatchCount)
                    {
                        _nextPhase = now + FinalHold;
                        Details();
                    }
                    else _nextPhase = now + BatchHold;
                    break;
                case Phase.Holding:
                    if (++_batch == _draw!.BatchCount) Cancel();
                    else LoadBatch(now);
                    break;
            }
        }
        catch (Exception ex) { Fallback(ex); }
    }

    public void EndFreeze()
    {
        if (_group == null || _combat) return;
        _combat = true;
        // Preserve the current animation duration so switching to the small HUD never restarts it.
        try
        {
            if (_phase != Phase.Preparing) surface.Show(compact: true);
        }
        catch (Exception ex) { Fallback(ex); }
    }

    private void Details()
    {
        if (_group == null || _detailed) return;
        _detailed = true;
        announce(_group);
    }

    public void FinishWithoutHud()
    {
        try { Details(); } catch (Exception ex) { log(ex.Message); } finally { Cancel(); }
    }

    public void Cancel()
    {
        if (_group == null) return;
        _group = null;
        _draw = null;
        try { surface.Hide(); } catch (Exception ex) { log(ex.Message); }
    }

    private void Fallback(Exception ex) { log(ex.Message); FinishWithoutHud(); }
}
