// -----------------------------------------------------------------------------
// Third-party notice
// -----------------------------------------------------------------------------
// This module contains code, logic, or implementation ideas adapted from:
//
//   fidarit/cs2-DoubleJump
//
// Original author:
//   fidarit
//
// License:
//   MIT License
//
// The original copyright and license notice are preserved according to the
// MIT License. CaorenCup sincerely thanks the original author for their work.
// -----------------------------------------------------------------------------
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Cvars;
using CaorenCup.Contracts;
using System;

namespace CaorenCup.Features
{
    // 用于记录每个玩家状态的内部类（替代原 UserInfo）
    internal class PlayerJumpState
    {
        public PlayerButtons PrevButtons { get; set; }
        public PlayerFlags PrevFlags { get; set; }
        public int JumpsCount { get; set; }
        // 保留玩家个人关闭二段跳的功能，可通过其他途径触发，默认开启
        public bool PersonalEnabled { get; set; } = true;
        public string Identity { get; set; } = "";
        public int Round { get; set; }
    }

    public class DoubleJumpFeature : ICaorenFeature
    {
        public string FeatureName => "DoubleJump";

        private CaorenCupPlugin _plugin = null!;
        private CaorenCupConfig _config = null!;
        private DoubleJumpSettings _settings => _config.DoubleJump;

        // 使用 Slot 数组代替 Dictionary 极大提升 OnTick 性能
        private readonly PlayerJumpState[] _playerStates = new PlayerJumpState[65];

        public void Init(CaorenCupPlugin plugin)
        {
            _plugin = plugin;

            // 初始化状态数组
            for (int i = 0; i < _playerStates.Length; i++)
            {
                _playerStates[i] = new PlayerJumpState();
            }

            // 注册 OnTick 监听
            _plugin.RegisterListener<Listeners.OnTick>(OnTick);
            // 注册玩家断开连接清理状态
            _plugin.RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);

            // 注册多端集成指令
            _plugin.AddCommand("css_dj", "设置二段跳：0 关闭，或 <t/ct/all> <跳跃次数> [向上推力] [true/false]", Command_DJ);
        }

        private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
        {
            var player = @event.Userid;
            if (player != null && player.IsValid)
            {
                _playerStates[player.Slot] = new PlayerJumpState();
            }
            return HookResult.Continue;
        }

        public void OnConfigParsed(CaorenCupConfig config)
        {
            _config = config;
        }

        public void OnUnload()
        {
            // 如果有 Timer 需要在这里清理，本模块无 Timer
        }

        public void SetEnabled(bool enabled)
        {
            _settings.Enabled = enabled;
            _plugin.SaveConfig();
        }

        public string GetHelpEntry()
        {
            return "css_dj (或/dj) - 配置二段跳模块";
        }

        public string GetStatusInfo()
        {
            if (!_settings.Enabled) return "DoubleJump: \x02已禁用\x01";
            if (!IsTeamTarget(_settings.Target)) return "DoubleJump: 未生效（目标无效）";
            return $"DoubleJump: \x04已开启\x01 (目标:{_settings.Target.ToUpper()}, 次数:{_settings.MaxJumps}, 力度:{_settings.Velocity})";
        }
        public string? GetPublicConfigInfo()
        {
            if (!_settings.Enabled || !IsTeamTarget(_settings.Target)) return null;
            string targetStr = _settings.Target == "all" ? "所有人" : (_settings.Target == "t" ? "T阵营" : "CT阵营");
            return $"二段跳已开启 ({targetStr})，最大支持 {_settings.MaxJumps} 段跳。";
        }

        public string GetFeatureDescription()
        {
            return "允许玩家在空中额外跳跃。以下设定仅管理员可用：\n" +
                   "/dj <t/ct/all> <跳跃次数> [向上推力] [上升期起跳：true/false]\n" +
                   "例如 /dj t 2 300 true；/dj 0 关闭。无效阵营不会改动设置。控制台指令为 css_dj。";
        }

        // ==================== 指令系统 ====================
        private void Command_DJ(CCSPlayerController? player, CommandInfo info)
        {
            string[] args = Enumerable.Range(1, Math.Max(0, info.ArgCount - 1)).Select(info.GetArg).ToArray();
            if (!TryParseCommand(args, out _, out _, out _, out _))
            {
                ShowCommandHelp(player);
                return;
            }
            if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
            {
                CaorenCupUtils.PrintToChat(player, "你没有权限使用此指令。");
                return;
            }
            _plugin.TakeOverTemporary("jump");
            ExecuteCommand(args, () => ShowCommandHelp(player), _plugin.SaveConfig, CaorenCupUtils.PrintToChatAll);
        }

        private void ShowCommandHelp(CCSPlayerController? player)
        {
            CaorenCupCommandHelp.Reply(player, "/dj");
            CaorenCupCommandHelp.ReplyLine(player, $"当前状态：{GetStatusInfo()}");
        }

        private static bool TryParseCommand(IReadOnlyList<string> args, out string target, out int jumps,
            out float velocity, out bool allowInstant)
        {
            target = args.Count == 0 ? "" : args[0].ToLowerInvariant();
            jumps = 0;
            velocity = 300.0f;
            allowInstant = false;
            if (target == "0") return args.Count == 1;
            return IsTeamTarget(target) && args.Count is >= 2 and <= 4 && int.TryParse(args[1], out jumps)
                && (args.Count < 3 || (float.TryParse(args[2], out velocity) && float.IsFinite(velocity)))
                && (args.Count < 4 || bool.TryParse(args[3], out allowInstant));
        }

        internal void ExecuteCommand(IReadOnlyList<string> args, Action showHelp,
            Action saveConfig, Action<string> broadcast)
        {
            if (!TryParseCommand(args, out string target, out int jumps, out float velocity, out bool allowInstant))
            {
                showHelp();
                return;
            }
            if (target == "0")
            {
                _settings.Enabled = false;
                saveConfig();
                broadcast("DoubleJump: \x02已禁用\x01");
                return;
            }

            _settings.Enabled = true;
            _settings.Target = target;
            _settings.MaxJumps = jumps;
            _settings.Velocity = velocity;
            _settings.AllowInstantJump = allowInstant;

            saveConfig();
            broadcast($"DoubleJump: \x04已更新\x01! 目标:\x04{target.ToUpper()}\x01 次数:\x04{jumps}\x01 力度:\x04{velocity}\x01");
        }

        private static bool IsTeamTarget(string? target) => target is "all" or "t" or "ct";

        // ==================== 核心逻辑 ====================
        private void OnTick()
            => _plugin.MeasurePerformance("DoubleJump.OnTick", OnTickCore);

        private void OnTickCore()
        {
            if (!_settings.Enabled && !CaorenCupPlugin.MayHavePersonalEffects) return;
            foreach (var player in Utilities.GetPlayers())
            {
                // 校验玩家有效性 (替代 PlayerControllerEx.IsValid)
                if (player == null || !player.IsValid || player.IsHLTV || !player.PawnIsAlive)
                    continue;

                var personal = CaorenCupPlayerEffectsAccess.Get(player);
                if (personal is not null)
                {
                    if (personal.ExtraJumps == 0) continue;
                    var impulse = ConVar<float>.Find("sv_jump_impulse");
                    if (impulse is null) continue;
                    ProcessPlayerJump(player, personal.ExtraJumps + 1,
                        impulse.Value, true, personal);
                    continue;
                }
                if (!_settings.Enabled || !IsTeamTarget(_settings.Target) || _settings.MaxJumps <= 1 || player.IsBot) continue;

                // 校验目标队伍
                var team = player.TeamNum; // 1=Spec, 2=T, 3=CT
                if (_settings.Target == "t" && team != 2) continue;
                if (_settings.Target == "ct" && team != 3) continue;

                ProcessPlayerJump(player, _settings.MaxJumps, _settings.Velocity, _settings.AllowInstantJump, null);
            }
        }

        private void ProcessPlayerJump(CCSPlayerController player, int maxJumps, float impulse,
            bool allowInstant, CaorenCupPlayerEffects? personal)
        {
            var playerPawn = player.PlayerPawn.Value;
            if (playerPawn == null) return;

            var state = _playerStates[player.Slot];
            if (!state.PersonalEnabled) return;

            var currentFlags = (PlayerFlags)playerPawn.Flags;
            var currentButtons = player.Buttons;

            if (personal is not null)
            {
                if (state.Identity != personal.Identity || state.Round != personal.Round)
                {
                    state.PrevFlags = currentFlags;
                    state.PrevButtons = currentButtons;
                    state.Identity = personal.Identity;
                    state.Round = personal.Round;
                }
                // 次数由玩法保管，换槽位与重连继续沿用。
                state.JumpsCount = 1 + personal.ExtraJumpsUsed;
            }

            var wasGrounded = (state.PrevFlags & PlayerFlags.FL_ONGROUND) != 0;
            var isGrounded = (currentFlags & PlayerFlags.FL_ONGROUND) != 0;

            var jumpWasPressed = (state.PrevButtons & PlayerButtons.Jump) != 0;
            var jumpIsPressed = (currentButtons & PlayerButtons.Jump) != 0;

            // 地面状态重置跳跃次数
            if (isGrounded)
                state.JumpsCount = 0;
            else if (state.JumpsCount < 1)
                state.JumpsCount = 1; // 走到边缘掉下去算作第1次跳跃

            // 触发二段跳条件判定
            if (!jumpWasPressed && jumpIsPressed &&
                !wasGrounded && !isGrounded &&
                state.JumpsCount < maxJumps)
            {
                // 判断是否允许上升期跳跃，或者当前 Z 轴速度小于 0（正在下落）
                if (allowInstant || playerPawn.AbsVelocity.Z < 0)
                {
                    state.JumpsCount++;
                    // 施加推力 (替代 PlayerPawnEx.ForceJump)
                    playerPawn.AbsVelocity.Z = impulse;
                }
            }

            if (personal is not null)
                CaorenCupPlayerEffectsAccess.TryGet()?.ReportExtraJumpsUsed(player, Math.Max(0, state.JumpsCount - 1));

            state.PrevFlags = currentFlags;
            state.PrevButtons = currentButtons;
        }
    }
}
