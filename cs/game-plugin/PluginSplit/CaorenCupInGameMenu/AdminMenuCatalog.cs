using System;
using System.Collections.Generic;
using System.Linq;
using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

/// <summary>宿主动作抽象:菜单内容只依赖此接口,便于单元测试。</summary>
public interface IMenuHostActions
{
    /// <summary>以指定玩家身份执行服务器命令(如 css_gm duel status),权限与输出按该玩家处理。</summary>
    void ExecAsPlayer(string steamId, string command);

    /// <summary>再次核对操作人的权限，再作为全服公告发布正文。</summary>
    void Broadcast(string steamId, string message);

    /// <summary>发起聊天接力输入:提示玩家在聊天框输入一句话,捕获后回调(参数为输入文本)。</summary>
    void BeginChatRelay(string steamId, string prompt, Action<string> onText);

    /// <summary>向玩家发送私聊提示。</summary>
    void Chat(string steamId, string message);
}

/// <summary>管理员菜单的静态页面定义。</summary>
public sealed class AdminMenuCatalog
{
    private readonly IMenuHostActions _host;
    private readonly MenuNavigator _navigator;

    public AdminMenuCatalog(IMenuHostActions host, MenuNavigator navigator)
    {
        _host = host;
        _navigator = navigator;
    }

    public void RegisterAll()
    {
        RegisterRoot();
        RegisterGlobalPage();
        RegisterDuelPages();
        RegisterGamemodePages();
        RegisterAbilityPages();
    }

    public void RegisterBroadcastPage()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "root",
            Title = "CaorenCup · 管理员",
            StaticStatus = "影响范围：全服",
            Items =
            {
                new InGameMenuItem
                {
                    Title = "输入广播内容",
                    IsVisible = isRoot => isRoot,
                    OnClick = (sid, isRoot) =>
                    {
                        if (isRoot)
                            _host.BeginChatRelay(sid, "下一条聊天将作为全服广播。输入正文并发送，或输入 cancel 取消。",
                                message => _host.Broadcast(sid, message));
                        return false;
                    },
                },
            },
        });
    }

    private void RegisterRoot()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "root",
            Title = "草人杯 · 管理员菜单",
            StaticStatus = "点击功能块进入;底部按钮翻页/返回/关闭",
            Items =
            {
                NavItem("全局管理", "global"),
                NavItem("单挑控制", "duel"),
                NavItem("Gamemode 模式", "gamemode"),
            },
        });
    }

    private void RegisterGlobalPage()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "global",
            Title = "全局管理",
            ParentId = "root",
            StaticStatus = "娱乐插件全局命令(/helpall 核心)",
            Items =
            {
                PlayerCmdItem("查看全局状态", "css_status"),
                PlayerCmdItem("保存配置", "css_save_plu"),
                new InGameMenuItem
                {
                    Title = "一键重置(全部模块)",
                    ConfirmText = "确认把全部娱乐模块恢复默认配置并保存?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "css_reset_plu"); return true; },
                },
                PlayerCmdItem("查看服务器规则", "css_rules"),
                PlayerCmdItem("noclip 开启", "css_noclip 1"),
                PlayerCmdItem("noclip 关闭", "css_noclip 0"),
                PlayerCmdItem("指挥台连接状态", "css_ccstate"),
                PlayerCmdItem("推送网页比赛快照", "css_ccsnapshot"),
                new InGameMenuItem
                {
                    Title = "广播玩法说明",
                    OnClick = (sid, _) =>
                    {
                        _host.BeginChatRelay(sid, "请在聊天框输入要广播的模块名(如 bq、eco),输入 cancel 取消",
                            text => _host.ExecAsPlayer(sid, $"css_info_cast {text}"));
                        return false;
                    },
                },
            },
        });
    }

    private void RegisterDuelPages()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "duel",
            Title = "单挑控制",
            ParentId = "root",
            StaticStatus = "单挑配置与查询；开始和停止请前往模式控制",
            Items =
            {
                PlayerCmdItem("查看单挑状态", "css_gm duel status"),
                NavItem("前往模式控制（开始/停止）", "gamemode"),
                PlayerCmdItem("暂停单挑", "css_gm duel pause"),
                PlayerCmdItem("恢复单挑", "css_gm duel resume"),
                new InGameMenuItem
                {
                    Title = "重置单挑配置",
                    ConfirmText = "确认把单挑回合/时间/道具恢复默认配置?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "css_gm duel reset"); return true; },
                },
                NavItem("道具模式", "duel_nades"),
                NavItem("回合时长", "duel_time"),
                PlayerCmdItem("查看单挑地图列表", "css_gm duel maps"),
            },
        });

        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "duel_nades",
            Title = "单挑 · 道具模式",
            ParentId = "duel",
            StaticStatus = "css_gm duel nades <模式>",
            Items =
            {
                PlayerCmdItem("无道具", "css_gm duel nades none"),
                PlayerCmdItem("随机道具 x1", "css_gm duel nades random1"),
                PlayerCmdItem("随机道具 x2", "css_gm duel nades random2"),
                PlayerCmdItem("随机道具 x3", "css_gm duel nades random3"),
                PlayerCmdItem("全道具", "css_gm duel nades full"),
            },
        });

        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "duel_time",
            Title = "单挑 · 回合时长",
            ParentId = "duel",
            StaticStatus = "css_gm duel time <分钟>",
            Items =
            {
                PlayerCmdItem("15 秒", "css_gm duel time 0.25"),
                PlayerCmdItem("1 分钟", "css_gm duel time 1"),
                PlayerCmdItem("2 分钟", "css_gm duel time 2"),
                PlayerCmdItem("3 分钟", "css_gm duel time 3"),
                PlayerCmdItem("5 分钟", "css_gm duel time 5"),
            },
        });
    }

    private void RegisterGamemodePages()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "gamemode",
            Title = "Gamemode 模式",
            ParentId = "root",
            StaticStatus = "统一模式切换、Warmup 和正式开局命令",
            Items =
            {
                PlayerCmdItem("查看当前模式状态", "gamemode status"),
                new InGameMenuItem
                {
                    Title = "Competitive",
                    ConfirmText = "确认选择 Competitive 并开始 Warmup?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "gamemode competitive"); _host.ExecAsPlayer(sid, "gamemode start"); return true; },
                },
                new InGameMenuItem
                {
                    Title = "RUSH",
                    ConfirmText = "确认切换到 RUSH 并开始 Warmup?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "gamemode rush"); _host.ExecAsPlayer(sid, "gamemode start"); return true; },
                },
                new InGameMenuItem
                {
                    Title = "Duel（单挑）",
                    ConfirmText = "选择单挑模式？选好后在模式控制中开始热身。",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "gamemode duel"); return true; },
                },
                new InGameMenuItem
                {
                    Title = "Ability（异能）",
                    ConfirmText = "确认切换到异能模式并开始 Warmup?（需先为玩家分配职业）",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "gamemode ability"); _host.ExecAsPlayer(sid, "gamemode start"); return true; },
                },
                NavItem("异能职业分配", "ability"),
                PlayerCmdItem("开始当前模式 Warmup", "gamemode start"),
                PlayerCmdItem("管理员暂停 /pause (/p) · 自有比赛运行时", "css_pause"),
                PlayerCmdItem("管理员恢复 /unpause (/up) · 自有比赛运行时", "css_unpause"),
                new InGameMenuItem
                {
                    Title = "停止当前模式",
                    ConfirmText = "确认停止当前模式并恢复 CVar?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "gamemode stop"); return true; },
                },
                new InGameMenuItem
                {
                    Title = "恢复指定回合备份",
                    ConfirmText = "将通过聊天输入要恢复的回合数；输入 cancel 可取消。确认继续?",
                    OnClick = (sid, _) =>
                    {
                        _host.BeginChatRelay(sid, "请输入要恢复的回合数（1-999），输入 cancel 取消。", text =>
                        {
                            _host.ExecAsPlayer(sid, $"ccrestore {text}");
                        });
                        return true;
                    },
                },
            },
        });
    }

    private const string AbilityPlayersPageId = "ability_players";

    private void RegisterAbilityPages()
    {
        _navigator.RegisterPage(new InGameMenuPage
        {
            Id = "ability",
            Title = "异能职业分配",
            ParentId = "gamemode",
            StatusProvider = _ =>
            {
                var ability = CaorenCupAbilityAccess.TryGet();
                return ability is null ? "CaorenCupGamemode_Ability 未加载" : ability.StatusText;
            },
            Items =
            {
                new InGameMenuItem
                {
                    Title = "为在线玩家分配职业",
                    OnClick = (sid, _) =>
                    {
                        OpenAbilityPlayersPage();
                        return _navigator.Open(sid, AbilityPlayersPageId);
                    },
                },
                PlayerCmdItem("查看当前分配", "css_ability_roles"),
                PlayerCmdItem("查看模式状态", "gamemode status"),
                new InGameMenuItem
                {
                    Title = "清空全部分配",
                    ConfirmText = "确认清空所有玩家的异能职业分配?",
                    OnClick = (sid, _) => { _host.ExecAsPlayer(sid, "css_ability_roles_clear"); return true; },
                },
            },
        });
    }

    private void OpenAbilityPlayersPage()
    {
        var players = CaorenCupAbilityAccess.TryGet()?.OnlinePlayers ?? Array.Empty<CaorenCupAbilitySeatInfo>();
        var page = new InGameMenuPage
        {
            Id = AbilityPlayersPageId,
            Title = "选择玩家",
            ParentId = "ability",
            StaticStatus = players.Count == 0 ? "当前没有可分配的在线玩家" : "点击玩家后选择异能职业",
        };
        foreach (var player in players)
        {
            var steamId = player.SteamId;
            var playerName = player.PlayerName;
            page.Items.Add(new InGameMenuItem
            {
                Title = string.IsNullOrEmpty(player.AbilityId)
                    ? playerName
                    : $"{playerName} ({player.AbilityId})",
                OnClick = (sid, _) =>
                {
                    OpenAbilityRolePage(steamId, playerName);
                    return _navigator.Open(sid, $"ability_role:{steamId}");
                },
            });
        }

        _navigator.RegisterDynamicPage(page);
    }

    private void OpenAbilityRolePage(string steamId, string playerName)
    {
        var ability = CaorenCupAbilityAccess.TryGet();
        var roles = (ability?.Roles ?? Array.Empty<CaorenCupAbilityRoleInfo>())
            .Where(role => role.Enabled)
            .ToList();
        var page = new InGameMenuPage
        {
            Id = $"ability_role:{steamId}",
            Title = $"职业 · {playerName}",
            ParentId = AbilityPlayersPageId,
            StaticStatus = roles.Count == 0 ? "没有已放行的职业，请检查 ability-roles.json" : "选择该玩家的异能职业",
        };
        foreach (var role in roles)
        {
            var abilityId = role.AbilityId;
            page.Items.Add(new InGameMenuItem
            {
                Title = role.DisplayName,
                OnClick = (sid, _) =>
                {
                    _host.ExecAsPlayer(sid, $"css_ability_role {steamId} {abilityId}");
                    return _navigator.Open(sid, AbilityPlayersPageId);
                },
            });
        }

        page.Items.Add(new InGameMenuItem
        {
            Title = "清除该玩家职业",
            ConfirmText = $"确认清除 {playerName} 的异能职业?",
            OnClick = (sid, _) =>
            {
                _host.ExecAsPlayer(sid, $"css_ability_role_clear {steamId}");
                return _navigator.Open(sid, AbilityPlayersPageId);
            },
        });

        _navigator.RegisterDynamicPage(page);
    }

    private InGameMenuItem NavItem(string title, string targetPageId) => new()
    {
        Title = title,
        OnClick = (sid, _) => _navigator.Open(sid, targetPageId),
    };

    private InGameMenuItem PlayerCmdItem(string title, string command) => new()
    {
        Title = title,
        OnClick = (sid, _) =>
        {
            _host.ExecAsPlayer(sid, command);
            return false;
        },
    };
}
