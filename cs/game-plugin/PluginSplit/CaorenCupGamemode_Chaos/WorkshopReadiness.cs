using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    // Resource loading happens on the client. A valid layout handle on the
    // server is not an acknowledgement from a player who joined via console.
    private readonly HashSet<uint> _nativeHud = [];
    private readonly HashSet<uint> _resourceNotices = [];

    private void RegisterHudFallback()
    {
        AddCommand("css_chaoshud", "切换原生轮盘提示", (player, _) =>
        {
            if (player == null) return;
            uint key = player.EntityHandle.Raw;
            if (_nativeHud.Add(key))
                ChaosChat.Reply(player, "已开启原生提示。下次进服前请完全退出 CS2，等 Steam 更新工坊资源。");
            else ChaosChat.Reply(player, "已关闭额外原生提示。");
        });
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _nativeHud.Clear();
            _resourceNotices.Clear();
        });
    }

    private void CheckHud(CCSPlayerController p)
    {
        if (_festival == null || !_resourceNotices.Add(p.EntityHandle.Raw)) return;
        ChaosChat.Reply(p, "开打后应看到顶部阶段和倒计时。看不到请发 /chaoshud 开启原生提示；退出 CS2 后等 Steam 更新完再进服。");
    }
}
