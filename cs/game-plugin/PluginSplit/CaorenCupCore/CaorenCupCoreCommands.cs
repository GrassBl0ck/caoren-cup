using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Core;

public sealed partial class CaorenCupCorePlugin
{
    private bool _allowPlayerNoclip;

    private void RegisterCoreCommands()
    {
        AddCommand("css_ccsource", "查看草台杯源码与许可", OnCommandSource);
        AddCommand("helpall", "查看所有指令入口", OnCommandHelp);
        AddCommand("modifications", "查看规则与效果目录", OnCommandModifications);
        AddCommand("mod", "查看规则与效果目录（简写）", OnCommandModifications);
        AddCommand("mods", "查看规则与效果目录（简写）", OnCommandModifications);
        AddCommand("css_modifications", "查看规则与效果目录", OnCommandModifications);
        AddCommand("css_mod", "查看规则与效果目录（简写）", OnCommandModifications);
        AddCommand("css_mods", "查看规则与效果目录（简写）", OnCommandModifications);
        AddCommand("status", "查看功能状态", OnCommandStatus);
        AddCommand("reset_plu", "重置", OnCommandReset);
        AddCommand("save_plu", "保存", OnCommandSave);
        AddCommand("rules", "显示当前服务器规则", OnCommandRules);
        AddCommand("hpcap", "设置模块血量全局上下限", OnCommandHpCap);
        AddCommand("css_hpcap", "设置模块血量全局上下限", OnCommandHpCap);
        AddCommand("info", "查看模块玩法说明", OnCommandInfo);
        AddCommand("info_cast", "向全服广播玩法说明", OnCommandInfoCast);
        AddCommand("css_noclip", "控制玩家 noclip", OnCommandNoclip);
        AddCommand("gamemode", "统一切换和控制游戏模式", OnGameModeCommand);
        AddCommand("gm", "统一切换和控制游戏模式（简写）", OnGameModeCommand);
        AddCommand("css_gm", "统一切换和控制游戏模式（菜单与聊天）", OnGameModeCommand);
        foreach (var mode in PluginHelpCatalog.ModeCommandIds)
            AddCommand($"css_{mode}", "查看或设置本模式指令", (player, info) => OnModeCommand(mode, player, info));
        AddCommand("ability", "查看异能指令", (player, info) => OnModeCommand("ability", player, info));
        AddCommand("css_cckey", "执行当前模式的客户端共享键位", OnClientModeKey);
        AddCommand("gamemode_cvar", "设置当前游戏模式 CVar", OnGameModeCvarCommand);
        AddCommand("ccrestore", "恢复指定回合的自动备份。用法：/ccrestore <回合数>", OnRestoreRoundCommand);
        AddCommand("css_ccrestore", "恢复指定回合的自动备份。用法：/ccrestore <回合数>", OnRestoreRoundCommand);
        AddCommandListener("noclip", OnNoclipCommand, HookMode.Pre);
        RegisterEventHandler<EventPlayerChat>(OnTeamChatForSpectators, HookMode.Post);
    }

    private static bool HasRoot(CCSPlayerController? player) =>
        player is null || AdminManager.PlayerHasPermissions(player, "@css/root");

    private static void Reply(CCSPlayerController? player, string message)
    {
        CaorenCupChat.Reply(player, message);
    }

    private static void ReportModeEdit(CCSPlayerController? player, GameModeResult result)
    {
        if (result.Completion is not { } completion)
        {
            if (!result.Success) Reply(player, result.Message);
            return;
        }
        var steamId = player?.SteamID;
        _ = completion.ContinueWith(done =>
        {
            if (done.Result.Success) return; // Core already announced the confirmed change.
            try
            {
                Server.NextWorldUpdate(() =>
                {
                    if (player is null || (player.IsValid && player.SteamID == steamId))
                        Reply(player, done.Result.Message);
                });
            }
            catch (Exception)
            {
                Console.Error.WriteLine(CaorenCupChat.FormatConsoleMessage(done.Result.Message));
            }
        }, TaskScheduler.Default);
    }

    private void OnCommandSource(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return;
        CaorenCupChat.PrintHelpToChat(player, "CS 自研服务端 · AGPL-3.0-only");
        CaorenCupChat.PrintHelpToChat(player, "对应源码与许可 https://caorencup.icu/source#cs");
        CaorenCupChat.PrintHelpToChat(player, "GitHub https://github.com/GrassBl0ck/caoren-cup");
    }

    private void OnCommandHelp(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return;
        CaorenCupChat.PrintHelpToChat(player, "=== 草台杯 总指令菜单 ===");
        CaorenCupChat.PrintHelpToChat(player, "用 / 开头隐藏指令原文，改用英文句点 . 则保留在当前聊天频道。");
        CaorenCupChat.PrintHelpToChat(player, "/mod（/mods、/modifications）：规则与效果指令目录");
        CaorenCupChat.PrintHelpToChat(player, "/gm（/gamemode）：比赛模式帮助；模式操作仅限管理员");
        CaorenCupChat.PrintHelpToChat(player, "/cchp（.hp）：查询本回合造成的伤害");
        CaorenCupChat.PrintHelpToChat(player, "/ccmenu（/cm）：打开玩家菜单");
        CaorenCupChat.PrintHelpToChat(player, "/ccvote（/cv）：打开投票；/ccvote A 投给 A 项");
        CaorenCupChat.PrintHelpToChat(player, "/status [模块名]：查看模块状态；不填列出已加载的模块");
        CaorenCupChat.PrintHelpToChat(player, "/save_plu：保存配置");
        CaorenCupChat.PrintHelpToChat(player, "/reset_plu：一键重置");
        CaorenCupChat.PrintHelpToChat(player, "提示：部分配置指令支持用 - 保持数值不变，具体见该指令的用法。");
        CaorenCupChat.PrintHelpToChat(player, "/ccsource：查看源码、开源许可和 GitHub 仓库");
        CaorenCupChat.PrintHelpToChat(player, "/rules：查看草台杯当前服务器规则");
        CaorenCupChat.PrintHelpToChat(player, "/info <模块名>：查看功能用法；模块名见 /status");
        CaorenCupChat.PrintHelpToChat(player, "/info_cast <模块名>：向全服广播玩法说明（管理员）");
        CaorenCupChat.PrintHelpToChat(player, "=== 杂项 ===");
        CaorenCupChat.PrintHelpToChat(player, "绑定 Steam：在草台杯客户端点「绑定此账号」");
        CaorenCupChat.PrintHelpToChat(player, "/ccstate : 查看网页指挥台连接状态");
        CaorenCupChat.PrintHelpToChat(player, "/ccsnapshot : 手动推送一次网页比赛快照");
        if (HasRoot(player))
        {
            CaorenCupChat.PrintHelpToChat(player, "/ccmenu_admin（/ca）：打开管理员菜单");
            CaorenCupChat.PrintHelpToChat(player, "/ps <音效>：向全服播放音效；/caudio status 查询音频状态");
            CaorenCupChat.PrintHelpToChat(player, "/notice <范围> <内容> : 向玩家发送醒目提示（管理员）");
            CaorenCupChat.PrintHelpToChat(player, "/lobbyreminder 0|1|2 : 关闭提醒、软提醒或绑定候场（管理员）");
        }
    }

    private void OnCommandModifications(CCSPlayerController? player, CommandInfo info)
    {
        foreach (var line in PluginHelpCatalog.Render(CaorenCupModuleRegistry.Snapshot()))
            CaorenCupCommandHelp.ReplyLine(player, line);
    }

    private void OnCommandStatus(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return;
        if (info.ArgCount > 1)
        {
            var module = CaorenCupModuleRegistry.Find(info.GetArg(1));
            if (module is null) CaorenCupChat.PrintHelpToChat(player, "未找到该模块；用 /status 查看已加载模块。");
            else
            {
                CaorenCupChat.PrintHelpToChat(player, $"=== {module.FeatureName} 详细状态 ===");
                CaorenCupChat.PrintHelpToChat(player, module.Status());
            }
            return;
        }

        CaorenCupChat.PrintHelpToChat(player, "=== 功能开关与现状｜/status <模块名> 看详情 ===");
        CaorenCupChat.PrintHelpToChat(player, Config.HpCap.Enabled
            ? $"HpCap: {ChatColors.Green}启用{ChatColors.Default} | 范围:{Config.HpCap.Min}-{Config.HpCap.Max}"
            : $"HpCap: {ChatColors.Red}已禁用{ChatColors.Default}");
        foreach (var module in CaorenCupModuleRegistry.Snapshot())
            CaorenCupChat.PrintHelpToChat(player, module.Status().Split('|')[0]);
    }

    private void OnCommandInfo(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return;
        if (info.ArgCount < 2)
        {
            CaorenCupChat.PrintHelpToChat(player, "用法：/info <模块名> 看用法；/status 查模块名与状态。");
            return;
        }

        var module = CaorenCupModuleRegistry.Find(info.GetArg(1));
        if (module is null) { CaorenCupChat.PrintHelpToChat(player, "未找到该模块；用 /status 查看已加载模块。"); return; }
        CaorenCupChat.PrintHelpToChat(player, $"=== {module.FeatureName} 用法 ===");
        CaorenCupChat.PrintHelpToChat(player, CaorenCupChat.StripChatColors(module.Help()));
        CaorenCupChat.PrintHelpToChat(player, module.Description());
    }

    private void OnCommandInfoCast(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player)) { Reply(player, "你没有权限执行全服广播。"); return; }
        if (info.ArgCount < 2) { if (player is not null) Reply(player, "用法: /info_cast <模块名>"); return; }
        var module = CaorenCupModuleRegistry.Find(info.GetArg(1));
        if (module is null) { if (player is not null) Reply(player, "未找到该模块。"); return; }
        CaorenCupChat.PrintToChatAll($" \x10========== [草台杯] {module.FeatureName} 玩法介绍 ==========\x01");
        foreach (string line in module.Description().Split('\n'))
            CaorenCupChat.PrintToChatAll(line);
        CaorenCupChat.PrintToChatAll(" \x10==================================================\x01");
    }

    private void OnCommandRules(CCSPlayerController? player, CommandInfo info)
    {
        var rules = CaorenCupModuleRegistry.CurrentRules(Config.HpCap);
        if (rules.Count == 0)
        {
            Reply(player, " [草台杯] 当前服务器运行默认竞技规则，未开启特殊修改。");
            return;
        }
        Reply(player, " \x10========== [草台杯] 当前特殊规则 ==========\x01");
        foreach (string? rule in rules)
            Reply(player, $" {ChatColors.Green}>{ChatColors.Default} {rule}");
        Reply(player, " \x10===========================================\x01");
    }

    [ConsoleCommand("css_reset_plu", "重置")]
    public void OnConsoleReset(CCSPlayerController? player, CommandInfo info)
    {
        if (!ResetCommandPolicy.Run(player is null, HasRoot(player), () => PerformReset(player))) { Reply(player, "无权操作。"); return; }
    }

    private void OnCommandReset(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null && !ResetCommandPolicy.Run(false, HasRoot(player), () => PerformReset(player)))
            Reply(player, "无权操作。");
    }

    private void PerformReset(CCSPlayerController? player) => ResetFeatures(forWarmup: false, requester: player);

    private void ResetFeaturesForWarmup() => ResetFeatures(forWarmup: true);

    private void ResetFeatures(bool forWarmup, CCSPlayerController? requester = null)
    {
        // ResetAll uses the raw console. Drain this owner's tracked settings
        // through the guarded mode command first; other owners remain unchanged.
        try
        {
            WaitingModeSession.ResetManaged(ManagedCvars, GameModes.RunningWaitingMode, ExecuteModeCommand);
        }
        catch (Exception ex) when (!forWarmup)
        {
            // The failed owner is still tracked. Never fall through to raw ResetAll.
            CaorenCupChat.PrintToConsole($"等人模式尚未恢复，重置已中止：{ex.Message}");
            if (requester is not null) Reply(requester, "等人模式尚未恢复，重置未完成。请稍后重试。");
            return;
        }
        ManagedCvars.ResetAll();
        var failed = new List<string>();
        BatchResetSaves(() =>
        {
            foreach (var module in CaorenCupModuleRegistry.Snapshot())
            {
                try
                {
                    module.Reset?.Invoke();
                }
                catch (Exception ex)
                {
                    failed.Add(module.FeatureName);
                    CaorenCupChat.PrintToConsole($"模块 {module.Key} 重置暂未完成：{ex.Message}");
                }
            }
            Config.HpCap.Enabled = false;
            SaveConfig();
        });
        if (forWarmup && failed.Count > 0)
            throw new InvalidOperationException($"模式准备失败，模块尚未恢复：{string.Join("、", failed)}。");
        CaorenCupChat.PrintToChatAll(failed.Count == 0
            ? "所有功能已重置为竞技状态。"
            : $"已执行功能重置，但以下模块尚未完整恢复：{string.Join("、", failed)}。请管理员检查日志。");
    }

    private void OnCommandHpCap(CCSPlayerController? player, CommandInfo info)
    {
        var args = Enumerable.Range(1, info.ArgCount - 1).Select(info.GetArg).ToArray();
        if (!TryParseHpCap(args, out var enabled, out var min, out var max))
        {
            CaorenCupCommandHelp.Reply(player, "/hpcap");
            return;
        }
        if (!HasRoot(player)) { Reply(player, "无权操作。"); return; }

        Config.HpCap.Enabled = enabled;
        if (!enabled)
        {
            SaveConfig();
            CaorenCupChat.PrintToChatAll($" {ChatColors.Red}全局血量保护已禁用。{ChatColors.Default}");
            return;
        }
        Config.HpCap.Min = min;
        Config.HpCap.Max = max;
        SaveConfig();
        CaorenCupChat.PrintToChatAll($" {ChatColors.Green}全局血量保护已启用：{ChatColors.Default}模块回血最高到 {ChatColors.Green}{max}{ChatColors.Default} HP，模块扣血最低到 {ChatColors.Green}{min}{ChatColors.Default} HP。");
    }

    internal static bool TryParseHpCap(IReadOnlyList<string> args, out bool enabled, out int min, out int max)
    {
        enabled = false;
        min = max = 0;
        if (args.Count == 1) return args[0].ToLowerInvariant() is "0" or "off" or "disable";
        if (args.Count != 2 || !int.TryParse(args[0], out min) || !int.TryParse(args[1], out max) ||
            min < 0 || max < 1 || max < min) return false;
        enabled = true;
        return true;
    }

    private void OnCommandSave(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player)) { Reply(player, "无权操作。"); return; }
        SaveConfig();
        Reply(player, "配置已强制保存到插件目录。");
    }

    private HookResult OnNoclipCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return HookResult.Continue;
        if (_allowPlayerNoclip)
        {
            if (player.IsValid) MiniGameMovementAccess.CloseForMovementChange(player.Slot);
            return HookResult.Continue;
        }
        // Closing the entry must never prevent a player who is already flying from exiting.
        var pawn = player.PlayerPawn.Value;
        if (pawn is { IsValid: true } && (pawn.MoveType == MoveType_t.MOVETYPE_NOCLIP || pawn.ActualMoveType == MoveType_t.MOVETYPE_NOCLIP))
            return HookResult.Continue;
        Reply(player, "服务器已禁用 noclip，避免误触飞行。");
        Console.WriteLine($"[草台杯] Blocked noclip from player {player.PlayerName} (slot {player.Slot}).");
        return HookResult.Handled;
    }

    private void OnCommandNoclip(CCSPlayerController? player, CommandInfo info)
    {
        var argument = info.ArgCount < 2 ? string.Empty : info.GetArg(1).Trim().ToLowerInvariant();
        // Core owns the canonical command. Keep policy tokens and delegate player targets.
        if (argument is not ("" or "1" or "on" or "true" or "enable" or "0" or "off" or "false" or "disable" or "status")
            && TargetedNoclipCommand.TryInvoke(player, info)) return;
        if (!HasRoot(player)) { Reply(player, "你没有权限修改 noclip 开关。"); return; }
        if (info.ArgCount < 2) { ReplyNoclipStatus(player); return; }
        switch (argument)
        {
            case "1": case "on": case "true": case "enable":
                _allowPlayerNoclip = true;
                ReplyNoclipChanged(player);
                break;
            case "0": case "off": case "false": case "disable":
                _allowPlayerNoclip = false;
                var (restored, failed) = RestoreNoclipPlayers();
                CaorenCupChat.PrintToChatAll(failed == 0
                    ? $"玩家 noclip 已禁止，已将 {restored} 名飞行中的玩家恢复正常移动。"
                    : $"玩家 noclip 已禁止，已恢复 {restored} 名玩家；另有 {failed} 名玩家恢复失败，请管理员检查日志。");
                break;
            case "status": ReplyNoclipStatus(player); break;
            default: Reply(player, "[草台杯] 用法：/noclip <1允许/0禁止/status>"); break;
        }
    }

    private static (int Restored, int Failed) RestoreNoclipPlayers()
    {
        int restored = 0, failed = 0;
        foreach (var controller in Utilities.GetPlayers())
        {
            if (controller is null || !controller.IsValid || !controller.PawnIsAlive) continue;
            var pawn = controller.PlayerPawn.Value;
            if (pawn is not { IsValid: true } || (pawn.MoveType != MoveType_t.MOVETYPE_NOCLIP && pawn.ActualMoveType != MoveType_t.MOVETYPE_NOCLIP)) continue;
            try
            {
                // Both movement fields must agree, otherwise the engine may leave the pawn flying.
                pawn.MoveType = MoveType_t.MOVETYPE_WALK;
                pawn.ActualMoveType = MoveType_t.MOVETYPE_WALK;
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
                restored++;
            }
            catch (Exception ex)
            {
                failed++;
                CaorenCupChat.PrintToConsole($"恢复玩家 noclip 失败（slot {controller.Slot}）：{ex.Message}");
            }
        }
        return (restored, failed);
    }

    private void ReplyNoclipChanged(CCSPlayerController? player)
    {
        string message = $"[草台杯] 玩家 noclip 已设置为：{(_allowPlayerNoclip ? "允许" : "禁止")}。";
        CaorenCupChat.PrintToChatAll(message);
    }

    private void ReplyNoclipStatus(CCSPlayerController? player) =>
        Reply(player, $"[草台杯] 当前玩家 noclip：{(_allowPlayerNoclip ? "允许" : "禁止")}。用法：/noclip <1允许/0禁止/status>");

    private HookResult OnTeamChatForSpectators(EventPlayerChat @event, GameEventInfo info)
    {
        if (!@event.Teamonly) return HookResult.Continue;
        var speaker = Utilities.GetPlayerFromUserid(@event.Userid);
        if (speaker is null || !speaker.IsValid || speaker.IsBot ||
            speaker.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist))
            return HookResult.Continue;
        string message = new string((@event.Text ?? string.Empty).Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (message.Length == 0 || message[0] is '.' or '!' or '/')
            return HookResult.Continue;
        string name = new string(speaker.PlayerName.Where(ch => !char.IsControl(ch)).ToArray());
        string side = speaker.Team == CsTeam.Terrorist ? "T" : "CT";
        foreach (var spectator in Utilities.GetPlayers())
        {
            if (spectator is null || !spectator.IsValid || spectator.IsBot || spectator.IsHLTV ||
                spectator.Team != CsTeam.Spectator) continue;
            CaorenCupChat.PrintToGroup([spectator], $"[队伍 {side}] {name}: {message}");
        }
        return HookResult.Continue;
    }

    private void OnRestoreRoundCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            Reply(player, "只有管理员可以恢复正式比赛回合。");
            return;
        }

        if (info.ArgCount != 2 || !int.TryParse(info.GetArg(1), out var round) || round is < 1 or > 999)
        {
            Reply(player, "用法：/ccrestore <回合数>，回合数必须是 1 到 999 的整数。");
            return;
        }

        var result = ApplyMatchAdminAction(new(MatchAdminAction.RestoreRound, Round: round));
        if (!result.Success) Reply(player, result.Message);
    }

    private void OnGameModeCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount < 2)
        {
            CaorenCupCommandHelp.ReplyLine(player, ReadMatchStatus());
            foreach (var line in PluginHelpCatalog.RenderGameModes(GameModes.AvailableModes))
                CaorenCupCommandHelp.ReplyLine(player, line);
            return;
        }

        string action = PluginHelpCatalog.ResolveMode(info.GetArg(1));
        var args = Enumerable.Range(2, info.ArgCount - 2).Select(info.GetArg).ToArray();
        var provider = args.Length > 0
            ? CaorenCupGameModeRegistry.Find(action) as ICaorenCupLocalGameModeProvider : null;

        // Only the exact help form is public; all other mode actions still require root.
        var publicHelp = provider?.Descriptor.Available == true && args.Length == 1 &&
            string.Equals(args[0].Trim(), "help", StringComparison.OrdinalIgnoreCase);
        if (!publicHelp && !HasRoot(player))
        {
            Reply(player, "你没有权限控制游戏模式。");
            return;
        }

        if (args.Length > 0)
        {
            if (provider?.Descriptor.Available == true)
                provider.HandleCommand(args, GameModes.State, message => Reply(player, message));
            else Reply(player, "参数格式错误或模式不可用，请使用 /gm 查看帮助。");
            return;
        }

        var before = GameModes.State.Revision;
        GameModeResult result = action switch
        {
            "status" => GameModeResult.Ok(ReadMatchStatus()),
            "start" => ApplyMatchAdminAction(new(MatchAdminAction.Start)),
            "stop" => ApplyMatchAdminAction(new(MatchAdminAction.Stop)),
            _ => ApplyMatchAdminAction(new(MatchAdminAction.SelectMode, ModeId: action)),
        };
        if (!result.Success || action == "status" ||
            (action == "stop" && (result.Pending || before == GameModes.State.Revision ||
                (GameModes.State.ModeId is null && GameModes.RunningWaitingMode is null))))
            Reply(player, result.Message);
    }

    private void OnModeCommand(string modeId, CCSPlayerController? player, CommandInfo info)
    {
        var provider = CaorenCupGameModeRegistry.Find(modeId);
        if (provider is null || !provider.Descriptor.Available)
        {
            Reply(player, "模式未加载或当前不可用，请用 /gm 查看可用模式。");
            return;
        }

        var args = Enumerable.Range(1, info.ArgCount - 1).Select(info.GetArg).ToArray();
        var local = provider as ICaorenCupLocalGameModeProvider;
        if (args.Length == 0 || (args.Length == 1 && args[0].Equals("help", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var line in PluginHelpCatalog.RenderModeCommands(provider.Descriptor))
                CaorenCupCommandHelp.ReplyLine(player, line);
            local?.HandleCommand(["help"], GameModes.State, line => CaorenCupCommandHelp.ReplyLine(player, line));
            return;
        }
        if (modeId is "random" or "chaos" && args[0].Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            var reset = ResetModeSettings(GameModes, modeId, args.Length, HasRoot(player));
            ReportModeEdit(player, reset);
            return;
        }
        if (!HasRoot(player))
        {
            Reply(player, "你没有权限修改模式设置。");
            return;
        }
        if (args[0].Equals("start", StringComparison.OrdinalIgnoreCase))
        {
            var start = StartNamedMode(modeId, args.Length);
            if (!start.Success) Reply(player, start.Message);
            return;
        }
        if (local is not null)
        {
            local.HandleCommand(args, GameModes.State, line => CaorenCupCommandHelp.ReplyLine(player, line));
            return;
        }

        if (GameModes is not GameModeRuntime runtime) return;
        IReadOnlyDictionary<string, string> options;
        if (provider is ICaorenCupGameModeOptionsProvider parser)
        {
            var parsed = parser.ParseOptions(args, out options);
            if (!parsed.Success) { Reply(player, parsed.Message); return; }
        }
        else if (args.Length == 2)
            options = new Dictionary<string, string> { [args[0]] = args[1] };
        else
        {
            Reply(player, $"参数格式错误，请输入 /{modeId} 查看用法。");
            return;
        }
        var result = runtime.SetOverrides(modeId, options, webSource: false);
        ReportModeEdit(player, result);
    }

    internal static GameModeResult ResetModeSettings(ICaorenCupGameModeRuntime runtime, string modeId,
        int argumentCount, bool hasRoot)
    {
        if (!hasRoot) return GameModeResult.Fail("你没有权限修改模式设置。");
        if (argumentCount != 1) return GameModeResult.Fail($"用法：/{modeId} reset");
        return runtime is ISharedEntertainmentSettings shared ? shared.ResetEntertainment(modeId)
            : GameModeResult.Fail("当前模式不支持恢复服主配置。");
    }

    internal GameModeResult StartNamedMode(string modeId, int argumentCount)
    {
        if (argumentCount != 1) return GameModeResult.Fail($"用法：/{modeId} start");
        if (CaorenCupGameModeRegistry.Find(modeId) is ICaorenCupWaitingModeProvider)
            return GameModeResult.Fail($"等人模式用 /gm {modeId} 直接进入，无需开赛。");
        if (CaorenCupMatchAdministration.Hosted is not null || CaorenCupMatchAuthority.IsOwnedOutsideCore)
            return GameModeResult.Fail("其他模式正在控制比赛，暂不能开赛。");
        if (GameModes.State.ModeId != modeId) return GameModeResult.Fail($"请先用 /gm {modeId} 选择该模式。");
        return ApplyMatchAdminAction(new(MatchAdminAction.Start));
    }

    private void OnClientModeKey(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not { IsValid: true, IsBot: false, IsHLTV: false }) return;
        var mode = CaorenCupMatchAdministration.GetActiveGameModeId(GameModes);
        var command = GameModeKeyRouting.Resolve(mode, Enumerable.Range(1, Math.Clamp(info.ArgCount - 1, 0, 12)).Select(info.GetArg));
        if (command is not null) player.ExecuteClientCommandFromServer(command);
    }

    private void OnGameModeCvarCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            Reply(player, "你没有权限修改游戏模式 CVar。");
            return;
        }
        if (info.ArgCount < 3)
        {
            Reply(player, "/gamemode_cvar <cvar> <value>");
            return;
        }

        string name = info.GetArg(1).Trim();
        string value = info.GetArg(2).Trim();
        var result = GameModes.SetOverride(name, value, webSource: false);
        ReportModeEdit(player, result);
    }

}
