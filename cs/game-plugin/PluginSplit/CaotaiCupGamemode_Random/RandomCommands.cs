using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaotaiCup.Gamemodes.Random;

public sealed partial class CaotaiCupRandomPlugin
{
    private void Award(CCSPlayerController? player, RandomPerformanceEvent kind, string eventId)
    {
        if (!Participant(player)) return;
        TrackIdentity(player!);
        _match.AwardPerformance(Id(player!), kind, eventId);
    }

    public GameModeResult SetLock(CCSPlayerController player, string key, long revision) => PlayerAction(player,
        () => _match.SetLock(Id(player), key, revision, BuyWindow(player)));

    public GameModeResult Debug(CCSPlayerController administrator, RandomDebugRequest request)
    {
        if (!OnlineHuman(administrator) || !AdminManager.PlayerHasPermissions(administrator, "@css/root"))
            return GameModeResult.Fail("需要root管理员权限。");
        return ApplyDebug(request);
    }

    private GameModeResult ApplyDebug(RandomDebugRequest request)
    {
        if (!IsRunning || !_match.RoundOpen) return GameModeResult.Fail("请在随机乱斗回合中操作。");
        request = request with { Operation = request.Operation.ToLowerInvariant() };
        if (request.TargetKey == "@all")
        {
            if (request.ExpectedRevision != _match.Round) return GameModeResult.Fail("回合已更新，请重新选择。");
            if (request.Operation == "disable")
            {
                var ban = _match.ScheduleCardBan(request.BuffKey);
                if (ban.Success) AnnounceIntervention(ban.Message);
                return ban;
            }
            var recipients = Utilities.GetPlayers().Where(p => Participant(p) &&
                p.Connected == PlayerConnectedState.Connected).OrderBy(p => p.IsBot).ThenBy(p => p.Slot).ToArray();
            foreach (var p in recipients) TrackIdentity(p);
            var distribution = _match.Distribute(request, recipients.Select(Id).ToArray(), out var changed);
            if (!distribution.Success) return distribution;
            AnnounceIntervention(distribution.Message);
            if (request.Operation == "give")
                RefreshDebugTargets(request, recipients.Where(p => changed.Contains(Id(p))));
            return distribution;
        }

        var target = Utilities.GetPlayers().FirstOrDefault(player => Participant(player) && Id(player) == request.TargetKey &&
            player.Connected == PlayerConnectedState.Connected);
        if (target is null) return GameModeResult.Fail("目标已离线或离开参赛队伍，请重新选择。");
        TrackIdentity(target);
        if (request.Operation == "trigger") return RunManualTest(target, request);
        var result = _match.DebugChange(request, request.Operation == "reset" && !request.TeamScope &&
            HasEngineUsage(target, request.BuffKey));
        if (!result.Success) return result;
        bool team = request.TeamScope || RandomCatalog.Find(request.BuffKey)?.Scope == "团队";
        var scope = team ? (target.TeamNum == 2 ? "T 全队" : "CT 全队") : target.PlayerName;
        AnnounceIntervention($"{scope}：{result.Message}立即生效。");
        if (request.Operation != "coupons")
            RefreshDebugTargets(request, team
                ? Utilities.GetPlayers().Where(p => Participant(p) && p.TeamNum == target.TeamNum)
                : [target]);
        return result;
    }

    private void AnnounceIntervention(string text)
    {
        _book.MarkIntervention();
        MatchJournal.Adjust("random", text);
        EntertainmentNotice.Global(text);
    }

    private bool HasEngineUsage(CCSPlayerController player, string key)
    {
        string id = Id(player);
        var raw = player.PlayerPawn.Raw;
        float now = Server.CurrentTime;
        bool Matches(string card) => (key.Length == 0 || key == card) && _match.Level(id, card) > 0;
        return Matches(ReferenceBuffs.Respawn) && _referenceRespawnCooldown.GetValueOrDefault(id) > now ||
            Matches(ReferenceBuffs.Rocket) && _rocketFuel.GetValueOrDefault(id) is { Remaining: < 1.5f } ||
            Matches(ReferenceBuffs.StableArmor) && _shields.TryGetValue(id, out var entry) &&
                entry.Shield.Remaining < RandomReferenceRules.ShieldCapacity(entry.Level) ||
            Matches(RandomCatalog.PistolMaster) && _pistolReady.GetValueOrDefault(id) > now ||
            Matches(RandomCatalog.KnifeAccel) && _knifeBoost.TryGetValue(raw, out var knife) && knife.Until > now ||
            Matches(ReferenceBuffs.TimedGrenade) && _referenceGrenadeDue.ContainsKey(raw) ||
            Matches("smoke_regen") && _passives.TryGetValue(id, out var state) && state.NextSmokeHeal > now ||
            Matches("time_resist") && _combatSeconds.GetValueOrDefault(id) > 0;
    }

    private void RefreshDebugTargets(RandomDebugRequest request, IEnumerable<CCSPlayerController> affected)
    {
        if (request.BuffKey == RandomCatalog.BlindMonk || request.Operation == "clear") RefreshListeners();
        SyncVisualReservations();
        var card = RandomCatalog.Find(request.BuffKey);
        foreach (var target in affected)
        {
            if (!request.TeamScope && card?.Scope != "团队")
            {
                if (request.Operation == "reset") ResetPassiveUsage(target, request.BuffKey);
                if (request.Operation == "remove" && request.BuffKey != ReferenceBuffs.Respawn)
                    ResetReferenceUsage(target, request.BuffKey);
                if (request.Operation == "clear") ClearReferenceLife(target, newLife: false);
            }
            ApplyPawnAttributes(target);
            if (request.Operation is "give" or "set") GiveRoundSupplies(target, request.BuffKey);
            if (card?.Active == true || request.Operation == "clear") AnnounceSkillBindings(target);
        }
    }

    private void DebugCommand(CCSPlayerController? administrator, CommandInfo command)
    {
        if (administrator is not null && (!OnlineHuman(administrator) || !AdminManager.PlayerHasPermissions(administrator, "@css/root")))
        { CaotaiCupChat.Reply(administrator, "需要root管理员权限。"); return; }
        if (command.ArgCount < 2 || command.GetArg(1) == "help")
        {
            CaotaiCupChat.Reply(administrator, "/rbdebug list | give/set <玩家> <卡牌> [等级] | remove/reset <玩家> [卡牌] | clear <玩家> [team]");
            CaotaiCupChat.Reply(administrator, "/rbdebug coupons <玩家> <增减券数>；全员发放和紧急禁牌请用 /ccmenu_admin。");
            CaotaiCupChat.Reply(administrator, "/rbdebug trigger <玩家> <卡牌>：试放主动技能、执行被动效果或准备实测。");
            CaotaiCupChat.Reply(administrator, "玩家可用@me（自己）、完整名字、SteamID、bot会话标识或#用户编号，卡牌可用编号、名称或内部键。team明确影响全队。");
            return;
        }
        if (command.GetArg(1) == "list")
        {
            foreach (var player in Utilities.GetPlayers().Where(Participant))
                CaotaiCupChat.Reply(administrator, $"#{player.UserId} {player.PlayerName} [{Id(player)}]");
            return;
        }
        if (command.ArgCount < 3) { CaotaiCupChat.Reply(administrator, "请指定目标玩家。"); return; }
        var selector = command.GetArg(2);
        var targets = selector == "@me" && administrator is not null && Participant(administrator)
            ? [administrator]
            : Utilities.GetPlayers().Where(Participant).Where(player => Id(player) == selector ||
                player.PlayerName == selector || selector == $"#{player.UserId}").ToArray();
        if (targets.Length != 1) { CaotaiCupChat.Reply(administrator, "目标不存在或名字重复，请用 /rbdebug list 查询标识。"); return; }
        if (command.GetArg(1) == "inspect")
        {
            var target = targets[0];
            var view = _match.AdminSnapshot([Identity(target)]).Players.FirstOrDefault(player => player.SteamId == Id(target));
            var pawn = target.PlayerPawn.Value;
            CaotaiCupChat.Reply(administrator, $"{target.PlayerName} · 强化券{view?.Coupons ?? 0} · 生命{pawn?.Health}/{pawn?.MaxHealth} · 护甲{pawn?.ArmorValue}");
            CaotaiCupChat.Reply(administrator, string.Join("、", view?.Owned.Select(card => $"{card.Name}{card.Level}级") ?? []));
            return;
        }
        if (command.GetArg(1).Equals("coupons", StringComparison.OrdinalIgnoreCase))
        {
            if (command.ArgCount != 4 || !int.TryParse(command.GetArg(3), out var delta))
            {
                CaotaiCupChat.Reply(administrator, "/rbdebug coupons <玩家> <增减券数>");
                return;
            }
            CaotaiCupChat.Reply(administrator, ApplyDebug(new("coupons", Id(targets[0]), "", delta)).Message);
            return;
        }
        var argument = command.ArgCount > 3 ? command.GetArg(3) : "";
        var card = RandomCatalog.Find(argument);
        if (argument.Length > 0 && argument != "team" && card is null)
        { CaotaiCupChat.Reply(administrator, "未找到该卡牌。"); return; }
        var level = 1;
        if (command.ArgCount > 4 && !int.TryParse(command.GetArg(4), out level))
        { CaotaiCupChat.Reply(administrator, "等级必须是整数。"); return; }
        var operation = command.GetArg(1);
        if (string.Equals(operation, "trigger", StringComparison.OrdinalIgnoreCase) &&
            (card is null || command.ArgCount != 4))
        { CaotaiCupChat.Reply(administrator, "/rbdebug trigger <玩家> <卡牌>"); return; }
        var request = new RandomDebugRequest(operation, Id(targets[0]), card?.Key ?? "", level,
            TeamScope: argument == "team");
        CaotaiCupChat.Reply(administrator, ApplyDebug(request).Message);
    }

    private void SkillCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is null || !Participant(player)) return;
        var view = GetView(player);
        if (view is null) { CaotaiCupChat.Reply(player, "随机乱斗未运行。"); return; }
        var card = command.ArgCount > 1 ? RandomCatalog.Find(command.GetArg(1)) : null;
        if (card is null) { CaotaiCupChat.Reply(player, "/rbskill <卡牌编号、名称或内部键>"); return; }
        CaotaiCupChat.Reply(player, Activate(player, card.Key, view.Revision).Message);
    }

    private static bool IsDraftFreeze(CCSGameRules? rules) =>
        rules is { WarmupPeriod: false, FreezePeriod: true };

    private void AnnounceSkillBindings(CCSPlayerController player)
    {
        if (!Human(player) || GetView(player) is not { } view) return;
        var bindings = Enumerable.Range(1, 3).Select(slot =>
            $"[{view.SkillKeys.Label(slot)}] {view.ActiveBindings.FirstOrDefault(binding => binding.Slot == slot)?.Card.Name ?? "空槽"}");
        CaotaiCupChat.PrintToChat(player, string.Join(" · ", bindings) + "。绑键指引：/rbkeys。");
    }

    private void CastSlotCommand(CCSPlayerController? player, CommandInfo command)
    {
        // Existing direct binds and old aliases still use the same slot commands.
        if (!IsRunning || player is null || !Participant(player) || command.ArgCount != 2 ||
            !int.TryParse(command.GetArg(1), out var slot) || slot is < 1 or > 3 ||
            GetView(player) is not { } view) return;
        var binding = view.ActiveBindings.FirstOrDefault(item => item.Slot == slot);
        if (binding != null) CaotaiCupChat.Reply(player, Activate(player, binding.Card.Key, view.Revision).Message);
    }

    private static void SkillBindingGuide(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true }) return;
        if (command.ArgCount != 4)
        {
            var layout = RandomSkillKeyDirectory.Read(player.SteamID);
            CaotaiCupChat.Reply(player, string.Join(" · ", Enumerable.Range(1, 3).Select(slot =>
                $"主动强化 {slot}：{layout.Label(slot)}")));
            CaotaiCupChat.Reply(player, "在草台杯客户端「账户中心 → 游戏键位」分别选键，下次从客户端启动游戏生效。");
            CaotaiCupChat.Reply(player, "只显示槽位时，键位尚未同步。也可以用编号发动，例如 /rbcast 2 发动第 2 个技能。");
            return;
        }
        var keys = Enumerable.Range(1, 3).Select(command.GetArg).ToArray();
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3 ||
            keys.Any(key => key.Length is < 1 or > 24 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
        {
            CaotaiCupChat.Reply(player, "请输入三个不同的键名，例如 Z、F、MOUSE4。");
            return;
        }
        player.PrintToConsole("[草台杯] 以下命令会替换原绑定，请先用 bind 键名确认三个键都空闲。");
        for (var i = 0; i < keys.Length; i++)
            player.PrintToConsole($"bind \"{keys[i]}\" \"css_rbcast {i + 1}\"");
        CaotaiCupChat.Reply(player, "已在控制台显示三个独立键位的示例，尚未改变原绑定。");
    }
}
