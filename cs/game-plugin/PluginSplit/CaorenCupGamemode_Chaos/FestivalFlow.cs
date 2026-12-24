using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Chaos;

internal enum ShopStage { Draw, Read, Buy, Closed }

internal sealed class RoundShop
{
    internal const int ReadSeconds = 5, FreezeBuySeconds = 15, PlayBuySeconds = 30;
    private float? revealed, opened;
    public bool Disabled { get; private set; }
    public void Begin(bool disabled, bool drawing, float now)
    {
        Disabled = disabled;
        revealed = drawing ? null : now - ReadSeconds;
        opened = null;
    }
    public void Reveal(float now) => revealed ??= now;
    public void Open(float now) => opened ??= now;
    public float? Deadline => revealed + ReadSeconds + (Disabled ? 0 : FreezeBuySeconds);
    public ShopStage Stage(float now)
    {
        if (opened is { } start) return !Disabled && now < start + PlayBuySeconds ? ShopStage.Buy : ShopStage.Closed;
        if (revealed is not { } pin) return ShopStage.Draw;
        if (now < pin + ReadSeconds) return ShopStage.Read;
        return Disabled ? ShopStage.Closed : ShopStage.Buy;
    }
    public int Remaining(float now)
    {
        if (Stage(now) is ShopStage.Closed or ShopStage.Draw) return 0;
        float end = opened is { } start ? start + PlayBuySeconds : Deadline.GetValueOrDefault();
        if (Stage(now) == ShopStage.Read) end = revealed.GetValueOrDefault() + ReadSeconds;
        return Math.Max(0, (int)Math.Ceiling(end - now));
    }
}

public sealed partial class ChaosPlugin
{
    private readonly RoundShop _shop = new();
    private bool _shopping, _inPlay;
    private float _nextPrompt;
    private ShopStage? _lastStage;
    private (bool T, bool CT)? _buyFlags;
    private readonly HashSet<uint> _briefed = [];

    private void RegisterShop()
    {
        _inventory.BlockPurchase = PurchaseBlocked;
        foreach (var command in new[] { "buy", "buymenu", "autobuy", "rebuy", "buyammo1", "buyammo2", "sellback" })
            AddCommandListener(command, (p, _) =>
            {
                if (p == null || !PurchaseBlocked(p)) return HookResult.Continue;
                ChaosChat.Reply(p, ShopHint(p));
                return HookResult.Handled;
            });
        RegisterEventHandler<EventItemPurchase>((e, _) =>
        {
            if (!_inPlay || _festival is not { } festival ||
                e.Userid is not { IsValid: true } player) return HookResult.Continue;
            var controller = player.EntityHandle.Raw;
            var life = player.PlayerPawn.Raw;
            var purchase = e.Weapon;
            festival.Purchased(player, purchase);
            Server.NextFrame(() =>
            {
                if (ReferenceEquals(festival, _festival) && new CHandle<CCSPlayerController>(controller).Value is
                    { IsValid: true, PawnIsAlive: true } buyer && buyer.PlayerPawn.Raw == life)
                    festival.Purchased(buyer, purchase);
            });
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerTeam>((e, _) =>
        {
            if (_live && e.Userid is { IsValid: true } p && e.Team != e.Oldteam)
            {
                _briefed.Remove(p.EntityHandle.Raw);
                _festival?.Leave(p, _retired);
                _context?.Honor.Leave(p.SteamID.ToString(), p.PlayerPawn.Raw);
                foreach (var module in _modules) module.Leave(p);
                _usedJumps.Remove(p.PlayerPawn.Raw);
            }
            return HookResult.Continue;
        }, HookMode.Pre);
    }

    private bool AllRoundShop => _inPlay && !_shop.Disabled && _active.Any(rule => rule.Id == "E03");
    private bool PurchaseBlocked(CCSPlayerController player) => _shopping &&
        (!AllRoundShop && _shop.Stage(Server.CurrentTime) != ShopStage.Buy || _festival?.Tiny(player) == true);

    private string ShopHint(CCSPlayerController p)
    {
        var now = Server.CurrentTime;
        var stage = AllRoundShop ? ShopStage.Buy : _shop.Stage(now);
        if (stage == ShopStage.Draw) return "抽卡中，揭晓后阅读规则";
        if (_shop.Disabled) return _inventory.DecoyOnly ? "禁买 · 仅诱饵弹，投出自动补给" :
            _festival?.Id == 1 ? "禁买 · 自动发放鸟狙和刀" : "禁买 · 按玩法发放装备";
        if (_festival?.Tiny(p) == true) return "小人 · 仅刀，不能购买 · 50 HP";
        if (AllRoundShop) return "流动商店 · 本回合随时随地购买";
        if (stage == ShopStage.Closed) return "本回合购买已结束";
        var zone = _festival?.Id == 7 ? "全图" : "购买区";
        if (stage == ShopStage.Read) return $"阅读 {_shop.Remaining(now)} 秒后可购买";
        var role = _festival?.Id == 5 ? "正常体型 · " : "";
        var extra = _inventory.PurchaseRestriction;
        if (extra.Length > 0) role += extra + " · ";
        return $"{role}{zone}购买 {_shop.Remaining(now)} 秒" + (_inPlay ? "" : " · 开打后另有 30 秒");
    }

    private void BeginShop()
    {
        _briefed.Clear();
        _inPlay = false;
        _shopping = true;
        _lastStage = null;
        _nextPrompt = 0;
        _shop.Begin(_inventory.DecoyOnly || NoShop, _newGroup, Server.CurrentTime);
        GateShop(_newGroup || _shop.Disabled);
    }

    private void GateShop(bool block)
    {
        if (block == _buyFlags.HasValue) return;
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not { } rules) { _buyFlags = null; return; }
        if (block)
        {
            _buyFlags = (rules.TCantBuy, rules.CTCantBuy);
            rules.TCantBuy = rules.CTCantBuy = true;
        }
        else if (_buyFlags is { } before)
        {
            if (rules.TCantBuy) rules.TCantBuy = before.T;
            if (rules.CTCantBuy) rules.CTCantBuy = before.CT;
            _buyFlags = null;
        }
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
    }

    private void EndShop()
    {
        _shopping = _inPlay = false;
        _briefed.Clear();
        GateShop(false);
    }

    private void FreezeDeadline(float deadline, bool extendOnly = false)
    {
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not { FreezePeriod: true } rules) return;
        if (extendOnly && rules.RoundStartTime >= deadline) return;
        rules.RoundStartTime = deadline;
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
    }

    private void ShopTick()
    {
        if (!_shopping) return;
        float now = Server.CurrentTime;
        var stage = AllRoundShop ? ShopStage.Buy : _shop.Stage(now);
        if (stage == _lastStage && now < _nextPrompt) return;
        _nextPrompt = now + .5f;
        if (stage == ShopStage.Draw)
        {
            // A guide timeout must not eat the spin, reading or shopping window.
            _lastStage = stage;
            FreezeDeadline(now + 2, extendOnly: true);
            return;
        }
        if (_lastStage != stage)
        {
            GateShop(stage != ShopStage.Buy);
            _lastStage = stage;
        }
        foreach (var p in Utilities.GetPlayers())
        {
            if (!p.IsValid || p.IsBot || p.IsHLTV || p.TeamNum is not (2 or 3)) continue;
            if (_inPlay && stage == ShopStage.Buy && !_briefed.Contains(p.EntityHandle.Raw))
                p.PrintToCenter(ShopHint(p));
            if (_briefed.Add(p.EntityHandle.Raw))
            {
                CheckHud(p);
                if (_inPlay || !_newGroup)
                    foreach (var card in _active) ChaosChat.Reply(p, card.Name + "：" + card.Description);
                ChaosChat.Reply(p, ShopHint(p));
                if (_inPlay && _festival != null) ChaosChat.Reply(p, _festival.PhaseText(!_festival.Tiny(p)));
            }
            if (!_inPlay && _active.Count > 0)
            {
                var detail = stage == ShopStage.Read ? string.Join(" · ", _active.Select(c =>
                    string.IsNullOrWhiteSpace(c.Summary) ? c.Name : c.Summary)) :
                    string.Join(" ＋ ", _active.Select(c => c.Name));
                p.PrintToCenterHtml($"<font color='#ffdf84'>{ShopHint(p)}</font><br>{System.Net.WebUtility.HtmlEncode(detail)}");
            }
        }
    }
}
