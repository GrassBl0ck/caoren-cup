using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaorenCup.Gamemodes.Chaos;

// Both /ca and /chaosnext submit the same operation. Only the draft is editable;
// the installed group is never torn down by an administrator action.
internal static class ChaosAdministration
{
    private static ChaosRules Rules => ChaosRules.Current;

    internal static string? Refusal(bool authorized, bool live, long revision, long current)
    {
        if (!authorized) return "需要管理员权限。";
        if (!live) return "当前没有进行中的规则轮盘回合。";
        if (revision != current) return "回合或待执行安排已变化，请刷新后重试。";
        return null;
    }

    private static string Name(string id) =>
        Rules.Games.FirstOrDefault(g => g.Id == id)?.Name ?? Rules.Modifiers.Single(m => m.Id == id).Name;

    internal static string Describe(ChaosSelection pick) =>
        string.Join("＋", new[] { pick.Game.Name }.Concat(pick.Items.Select(Name)));

    internal static int Target(ChaosDraft draft, int round) => round + (draft.SwapNext ? 2 : 1);

    internal static string Plan(ChaosDraft draft, int round, OpeningRound[] opening)
    {
        string prefix = draft.SwapNext ? $"第 {round + 1} 回合交换身份；" : "";
        int next = Target(draft, round);
        string plan;
        if (next <= opening.Length)
        {
            var item = opening[next - 1];
            string game = item.Festival > 0 ? Name($"F{item.Festival:00}") : "开局指定";
            plan = string.Join("＋", new[] { game }.Concat(item.Rules.Select(Name)));
        }
        else if (draft.Pending is { } pending) plan = "指定：" + Describe(pending);
        else if (draft.Redraw) plan = "重新随机";
        else if (!draft.SwapNext && draft.RoundsLeft > 0 && draft.Current is { } current &&
                 draft.Allowed(current.Game.Id) && current.Items.All(draft.Allowed))
            plan = "继续当前组";
        else plan = "随机抽取";
        return $"{prefix}第 {next} 回合{plan}";
    }

    internal static GameModeResult Change(ChaosDraft draft, int round, int openingLength,
        DrawConditions env, string operation, string[] args)
    {
        int next = Target(draft, round);
        if (next <= openingLength) return GameModeResult.Fail($"第 {next} 回合已有开局安排，不能覆盖。");
        string prefix = draft.SwapNext ? "下一回合先交换身份，" : "";
        string when = $"{prefix}第 {next} 回合";
        string code = operation.ToUpperInvariant();
        switch (code)
        {
            case "CANCEL" when args.Length == 0:
                if (draft.Pending == null && !draft.Redraw) return GameModeResult.Fail("没有待取消的安排。");
                draft.Cancel();
                return GameModeResult.Ok($"{when}已取消指定或重抽，恢复正常轮换。");
            case "REROLL" when args.Length == 0:
                if (!draft.RequestRedraw(env)) return GameModeResult.Fail("已安排重新随机，或当前没有可抽取的玩法。");
                return GameModeResult.Ok($"{when}重新随机抽取玩法和小修改。");
            case "BAN" when args.Length == 1:
                if (!draft.Disable(args[0], env))
                    return GameModeResult.Fail("编号未启用、禁用后无可用玩法，或与待执行的指定冲突。");
                return GameModeResult.Ok($"{when}起禁用「{Name(args[0])}」，本场结束后恢复。");
            case "REPEAT" when args.Length == 0 && draft.Current is { } current:
                code = current.Game.Id;
                args = current.Items;
                break;
            case "MODS":
                if (args.Length == 0 && draft.Pending == null)
                    return GameModeResult.Fail("请先指定玩法或选择至少一条小修改。");
                code = draft.Pending?.Game.Id ?? draft.ChooseGame(env, args)?.Id ?? "";
                break;
            default:
                if (code.Length != 3 || !code.StartsWith('F'))
                    return GameModeResult.Fail("用法：/chaosnext F32 H01 H05、mods H01、repeat、cancel、reroll 或 ban F32。");
                break;
        }
        if (draft.Pending is { } pending && pending.Game.Id == code &&
            pending.Items.Length == args.Length && args.All(pending.Items.Contains) && args.Distinct().Count() == args.Length)
            return GameModeResult.Fail("下一组已经是该安排。");
        if (!draft.Schedule(code, args, env))
            return GameModeResult.Fail("不在启用池、条件不足或搭配不合法，原安排未变。");
        return GameModeResult.Ok($"{when}指定「{Describe(draft.Pending!)}」。");
    }
}

public sealed partial class ChaosPlugin : IChaosAdminSource
{
    private long _adminRevision;
    private bool AdminRunning => _live && _draft != null && _rotation.LastRound > 0 &&
        CaorenCupCoreAccess.TryGet()?.GameModes.State is { ModeId: "chaos", Lifecycle: GameModeLifecycleState.Live };

    bool IChaosAdminSource.IsRunning => AdminRunning;

    private static bool CanManage(CCSPlayerController player) =>
        player is { IsValid: true, IsBot: false, IsHLTV: false } && AdminManager.PlayerHasPermissions(player, "@css/root");

    ChaosAdminView? IChaosAdminSource.GetChaosAdminView(CCSPlayerController admin)
    {
        if (!CanManage(admin) || !AdminRunning || _draft is not { } draft) return null;
        int round = _rotation.LastRound;
        bool revealing = _reveal.Waiting || _newGroup && !_announced;
        string current = revealing ? "正在揭晓" : _active.Count == 0 ? "暂无有效组" : string.Join("＋", _active.Select(item => item.Name));
        var rules = ChaosRules.Current;
        return new(_adminRevision, round, current, ChaosAdministration.Plan(draft, round, _opening),
            draft.Pending?.Game.Id, draft.Pending?.Items.ToArray() ?? [], rules.MaxModifiers,
            rules.Games.Where(game => draft.Allowed(game.Id)).Select(game =>
                new ChaosAdminEntry(game.Id, game.Name, game.Hint, [.. game.Allow])).ToArray(),
            rules.Modifiers.Where(mod => draft.Allowed(mod.Id)).Select(mod =>
                new ChaosAdminEntry(mod.Id, mod.Name, $"{mod.Category} · {mod.Impact} 分 · {mod.Hint}")).ToArray());
    }

    GameModeResult IChaosAdminSource.ManageChaos(CCSPlayerController admin, long revision, string operation, string[] arguments) =>
        Manage(admin, CanManage(admin), revision, operation, arguments);

    private void NextCommand(CCSPlayerController? p, CommandInfo cmd)
    {
        string code = cmd.ArgCount > 1 ? cmd.GetArg(1) : "next";
        string[] ids = Enumerable.Range(2, Math.Max(cmd.ArgCount - 2, 0)).Select(i => cmd.GetArg(i).ToUpperInvariant()).ToArray();
        var result = Manage(p, p == null || CanManage(p), _adminRevision, code, ids);
        if (!result.Success || result.Message.Length > 0) ChaosChat.Reply(p, result.Message);
    }

    private GameModeResult Manage(CCSPlayerController? admin, bool authorized, long revision, string operation, string[] arguments)
    {
        var refusal = ChaosAdministration.Refusal(authorized, AdminRunning, revision, _adminRevision);
        if (refusal != null) return GameModeResult.Fail(refusal);
        var draft = _draft!;
        int round = _rotation.LastRound;
        if (arguments.Length == 0 && operation.Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            ShowCurrent(admin);
            return GameModeResult.Ok("");
        }
        if (arguments.Length == 0 && operation.Equals("next", StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Ok(ChaosAdministration.Plan(draft, round, _opening));

        // Current rules can temporarily close the shop or force friendly fire.
        // Evaluate the next group against the ordinary settings, with current team sizes.
        var env = Conditions(ChaosAdministration.Target(draft, round));
        if (_beforeGroup is { } before)
        {
            var players = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV).ToArray();
            env = env with { Shop = before.Shop, FriendlyFire = before.FriendlyFire &&
                players.Count(p => p.TeamNum == 2) >= 2 && players.Count(p => p.TeamNum == 3) >= 2 };
        }
        var result = ChaosAdministration.Change(draft, round, _opening.Length, env, operation, arguments);
        if (!result.Success) return result;
        _adminRevision++;
        _book.MarkCustom();
        MatchJournal.Adjust("chaos", result.Message);
        EntertainmentNotice.Global(result.Message);
        return GameModeResult.Ok("");
    }
}
