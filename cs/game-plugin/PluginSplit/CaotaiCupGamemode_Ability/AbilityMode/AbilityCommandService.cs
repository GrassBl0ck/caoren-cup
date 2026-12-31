using System.Net;

namespace Caoren.AbilityMode;

public interface IMoneyAccount
{
    int Balance { get; }
    bool TryDebit(int amount);
    bool TryCredit(int amount);
}

public sealed record ChargePurchaseContext(
    bool IsValidMatch,
    bool IsSeatBound,
    bool IsAlive,
    bool IsBuyTime,
    bool IsInBuyZone);

public sealed record AbilityUseContext(
    bool IsValidMatch,
    bool IsFormalPhase,
    bool IsSeatBound,
    bool IsAlive,
    bool ProfessionConditionsValid);

public sealed record AbilityCommandResult(bool Ok, string Code, string Message, int ConsumedCharge = 0)
{
    public static AbilityCommandResult Success(int consumed = 0) => new(true, "OK", "成功。", consumed);
    public static AbilityCommandResult Fail(string code, string message) => new(false, code, message);
}

public sealed record AbilityEffectResult(bool Ok, string Code, string Message, bool EmptyCast = false)
{
    public static AbilityEffectResult Succeeded(bool emptyCast = false) => new(true, "OK", "技能效果已创建。", emptyCast);
    public static AbilityEffectResult Failed(string code, string message) => new(false, code, message);
}

public interface IAbilityEffectHandler
{
    AbilityEffectResult TryCreateEffect(AbilitySeatState seat, int currentCharge);
}

public sealed class AbilityCommandService
{
    private readonly ChargeService _charges;
    private readonly IReadOnlyDictionary<string, IAbilityEffectHandler> _handlers;

    public AbilityCommandService(
        ChargeService charges,
        IReadOnlyDictionary<string, IAbilityEffectHandler>? handlers = null)
    {
        _charges = charges;
        _handlers = handlers ?? new Dictionary<string, IAbilityEffectHandler>(StringComparer.Ordinal);
    }

    internal static AbilityCommandResult? ChargePurchaseBlock(
        AbilitySeatState seat, ChargePurchaseContext context, int balance)
    {
        if (!context.IsValidMatch) return AbilityCommandResult.Fail("INVALID_MATCH", "当前不是有效异能比赛。");
        if (!context.IsSeatBound || !seat.IsConnected) return AbilityCommandResult.Fail("SEAT_NOT_BOUND", "玩家未绑定合法比赛席位。");
        if (!context.IsAlive) return AbilityCommandResult.Fail("PLAYER_DEAD", "存活时才能购买充能。");
        if (!context.IsBuyTime) return AbilityCommandResult.Fail("OUTSIDE_BUY_TIME", "当前不在正常购买时间。");
        if (!context.IsInBuyZone) return AbilityCommandResult.Fail("OUTSIDE_BUY_ZONE", "玩家不在购买区。");
        if (seat.ChargePurchasedThisRound) return AbilityCommandResult.Fail("ALREADY_PURCHASED", "本回合已经购买过充能。");
        if (seat.Charge >= seat.Definition.ChargeCap) return AbilityCommandResult.Fail("CHARGE_FULL", "充能已经达到上限。");
        int price = seat.NextChargePrice;
        if (balance < price) return AbilityCommandResult.Fail("INSUFFICIENT_MONEY", $"余额不足，本次购买需要 ${price}。");
        return null;
    }

    public AbilityCommandResult BuyCharge(
        AbilitySeatState seat,
        ChargePurchaseContext context,
        IMoneyAccount money,
        Action persistImmediately)
    {
        if (ChargePurchaseBlock(seat, context, money.Balance) is { } blocked) return blocked;
        int price = seat.NextChargePrice;
        if (!money.TryDebit(price)) return AbilityCommandResult.Fail("DEBIT_FAILED", "扣款失败，未增加充能。");

        var previousCharge = seat.Charge;
        try
        {
            if (_charges.Add(seat, 1, ChargeReason.Purchase) != 1)
                throw new InvalidOperationException("购买后未能增加 1 点充能。");
            seat.MarkChargePurchased();
            SeatEconomyLedger.WriteBalance(seat, money.Balance);
            persistImmediately();
            return new(true, "OK", $"充能 +1，花费 ${price}，下次购买需要 ${seat.NextChargePrice}。");
        }
        catch
        {
            _charges.Restore(seat, previousCharge);
            seat.UndoChargePurchase();
            var refunded = money.TryCredit(price);
            SeatEconomyLedger.WriteBalance(seat, money.Balance);
            return refunded
                ? AbilityCommandResult.Fail("PURCHASE_ROLLED_BACK", "购买失败，扣款和充能已经回滚。")
                : AbilityCommandResult.Fail("PURCHASE_CONSISTENCY_ERROR", "购买失败且退款未确认，需要管理员检查经济状态。");
        }
    }

    public AbilityCommandResult UseUltimate(
        AbilitySeatState seat,
        AbilityUseContext context,
        Action persistImmediately)
    {
        if (!context.IsValidMatch) return AbilityCommandResult.Fail("INVALID_MATCH", "当前不是有效异能比赛。");
        if (!context.IsFormalPhase) return AbilityCommandResult.Fail("INVALID_PHASE", "当前比赛阶段不能使用主动技能。");
        if (!context.IsSeatBound) return AbilityCommandResult.Fail("SEAT_NOT_BOUND", "玩家未绑定合法比赛席位。");
        if (!context.IsAlive) return AbilityCommandResult.Fail("PLAYER_DEAD", "存活时才能使用主动技能。");
        if (seat.AbilityUsedThisRound) return AbilityCommandResult.Fail("ALREADY_USED", "本回合已经成功使用过主动技能。");
        if (!_handlers.TryGetValue(seat.AbilityId, out var handler))
            return AbilityCommandResult.Fail("NO_ACTIVE_HANDLER", "当前职业没有已启用的主动处理器。");

        var required = seat.Definition.ReleaseModel switch
        {
            AbilityReleaseModel.A => seat.Definition.ChargeCap,
            AbilityReleaseModel.B => seat.Definition.FixedCost,
            AbilityReleaseModel.C => seat.Definition.MinimumCharge,
            _ => int.MaxValue,
        };
        if (required <= 0 || seat.Charge < required)
            return AbilityCommandResult.Fail("INSUFFICIENT_CHARGE", "当前充能不足。");
        if (!context.ProfessionConditionsValid)
            return AbilityCommandResult.Fail("PROFESSION_CONDITION_FAILED", "职业专属条件不满足。");

        var effect = handler.TryCreateEffect(seat, seat.Charge);
        if (!effect.Ok) return AbilityCommandResult.Fail(effect.Code, effect.Message);
        if (effect.EmptyCast && !seat.Definition.AllowsEmptyCast)
            return AbilityCommandResult.Fail("EMPTY_CAST_NOT_ALLOWED", "当前职业不允许空放主动技能。");

        var consumed = seat.Definition.ReleaseModel switch
        {
            AbilityReleaseModel.A => seat.Charge,
            AbilityReleaseModel.B => seat.Definition.FixedCost,
            AbilityReleaseModel.C => seat.Charge,
            _ => 0,
        };
        if (!_charges.TrySpend(seat, consumed))
            return AbilityCommandResult.Fail("CHARGE_COMMIT_FAILED", "技能效果已创建，但充能提交失败，需要管理员检查状态。");
        seat.MarkAbilityUsed();
        try
        {
            persistImmediately();
        }
        catch
        {
            return AbilityCommandResult.Fail("PERSISTENCE_FAILED", "技能已生效，但运行时立即保存失败，将继续重试。");
        }
        return AbilityCommandResult.Success(consumed);
    }
}

public sealed record AbilityHudSnapshot(
    string RoleName,
    string ChargeLabel,
    string ChargeBar,
    string ActiveStatus,
    string CooldownLabel,
    string Prompt,
    string ExtraDetails,
    string CModelPreview,
    bool IsReady,
    bool IsUsed,
    bool HasActiveHandler);

public sealed class AbilityHudService
{
    private readonly Dictionary<string, HudPrompt> _prompts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenSeats = new(StringComparer.Ordinal);
    public bool IsRunning { get; private set; }

    public void Start() => IsRunning = true;
    public void Stop()
    {
        IsRunning = false;
        _prompts.Clear();
        _hiddenSeats.Clear();
    }

    public bool IsVisible(string seatId) => IsRunning && !_hiddenSeats.Contains(seatId);

    public bool ToggleVisibility(string seatId)
    {
        if (!_hiddenSeats.Add(seatId)) _hiddenSeats.Remove(seatId);
        return !_hiddenSeats.Contains(seatId);
    }

    public void ResetVisibility(string seatId) => _hiddenSeats.Remove(seatId);

    public void SetPrompt(string seatId, string text, DateTimeOffset now, TimeSpan? duration = null) =>
        _prompts[seatId] = new(text, now + (duration ?? TimeSpan.FromSeconds(2)));

    public AbilityHudSnapshot BuildSnapshot(
        AbilitySeatState seat,
        DateTimeOffset now,
        bool hasActiveHandler,
        Func<int, string>? cModelPreview = null,
        string? roleDetailsHtml = null)
    {
        var cap = seat.Definition.ChargeCap;
        var filled = cap == 0 ? 0 : Math.Clamp((int)Math.Floor(seat.Charge * 10d / cap), 0, 10);
        var bar = new string('█', filled) + new string('░', 10 - filled);
        var required = seat.Definition.ReleaseModel switch
        {
            AbilityReleaseModel.A => cap,
            AbilityReleaseModel.B => seat.Definition.FixedCost,
            AbilityReleaseModel.C => seat.Definition.MinimumCharge,
            _ => cap,
        };
        var isReady = hasActiveHandler && !seat.AbilityUsedThisRound && seat.Charge >= required;
        var status = !hasActiveHandler ? "主动技能未启用"
            : seat.AbilityUsedThisRound ? "本回合已使用"
            : isReady ? "主动技能可用"
            : "主动技能充能中";
        var preview = seat.Definition.ReleaseModel == AbilityReleaseModel.C && cModelPreview is not null
            ? cModelPreview(seat.Charge)
            : string.Empty;
        var durationParts = new List<string>();
        // A past timestamp can mean ready, or still be needed by the role's expiry logic.
        foreach (var (name, timestamp) in seat.RecoverableUntil)
        {
            var remaining = timestamp - now;
            if (remaining > TimeSpan.Zero)
                durationParts.Add($"{TimerName(name)}剩余 {remaining.TotalSeconds:0.0} 秒");
        }
        var cooldown = durationParts.Count == 0
            ? "技能计时/CD：无"
            : $"技能计时/CD：{string.Join("、", durationParts)}";
        var prompt = string.Empty;
        if (_prompts.TryGetValue(seat.SeatId, out var current))
        {
            if (current.ExpiresAt > now) prompt = current.Text;
            else _prompts.Remove(seat.SeatId);
        }
        var extra = string.IsNullOrWhiteSpace(roleDetailsHtml)
            ? string.Empty
            : WebUtility.HtmlDecode(roleDetailsHtml.Replace("<br>", " · ", StringComparison.OrdinalIgnoreCase));
        return new(
            seat.Definition.Name,
            $"{seat.Charge}/{cap}",
            bar,
            status,
            cooldown,
            prompt,
            extra,
            preview,
            isReady,
            seat.AbilityUsedThisRound,
            hasActiveHandler);
    }

    // Display names are separate from the keys persisted for reconnects and rewinds.
    private static string TimerName(string key) => key switch
    {
        AssassinRoleHandler.ActiveStateKey => "完全隐身",
        AssassinRoleHandler.StillReady => "隐身准备",
        AssassinRoleHandler.Revealed => "被动隐身冷却",
        SnowGolemRoleHandler.UltimateStateKey => "射击伤害生效",
        UtilitySpecialistRoleHandler.ActiveKey => "道具返还",
        UtilitySpecialistRoleHandler.FlashPenaltyKey => "闪光干扰",
        AbilityRewindRules.ProtectionKey => "回溯保护",
        _ => key
    };

    public string Render(
        AbilitySeatState seat,
        DateTimeOffset now,
        bool hasActiveHandler,
        Func<int, string>? cModelPreview = null,
        string? roleDetailsHtml = null)
    {
        var view = BuildSnapshot(seat, now, hasActiveHandler, cModelPreview, roleDetailsHtml);
        var details = string.IsNullOrWhiteSpace(view.ExtraDetails) ? string.Empty : $"<br>{WebUtility.HtmlEncode(view.ExtraDetails)}";
        var prompt = WebUtility.HtmlEncode(view.Prompt);
        var preview = string.IsNullOrWhiteSpace(view.CModelPreview) ? string.Empty : $"｜{WebUtility.HtmlEncode(view.CModelPreview)}";
        return $"异能：{WebUtility.HtmlEncode(view.RoleName)}<br>充能：[{view.ChargeBar}] {view.ChargeLabel}{preview}<br>主动技能：{WebUtility.HtmlEncode(view.ActiveStatus)}<br>{WebUtility.HtmlEncode(view.CooldownLabel)}<br>{prompt}{details}";
    }

    private sealed record HudPrompt(string Text, DateTimeOffset ExpiresAt);
}
public sealed class MovementModifierService
{
    private readonly Dictionary<string, Dictionary<string, double>> _sources = new(StringComparer.Ordinal);

    public void Set(string seatId, string source, double multiplier)
    {
        if (!double.IsFinite(multiplier) || multiplier <= 0)
            throw new ArgumentOutOfRangeException(nameof(multiplier), "移动倍率必须为有限正数。");
        if (!_sources.TryGetValue(seatId, out var values))
            _sources[seatId] = values = new Dictionary<string, double>(StringComparer.Ordinal);
        values[source] = multiplier;
    }

    public bool Remove(string seatId, string source) =>
        _sources.TryGetValue(seatId, out var values) && values.Remove(source);

    public double GetCombined(string seatId) => _sources.TryGetValue(seatId, out var values)
        ? values.Values.Aggregate(1d, (current, value) => current * value)
        : 1d;

    public void ClearSeat(string seatId) => _sources.Remove(seatId);
    public void ClearAll() => _sources.Clear();
}
