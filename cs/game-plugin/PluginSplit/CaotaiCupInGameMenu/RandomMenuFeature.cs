using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaotaiCup.Features.InGameMenu;

public sealed partial class CaotaiCupInGameMenuPlugin
{
    private const int RandomCollectionSlots = 100;
    private enum RandomMenuPage { Offers, Owned, Overview, Detail }
    private sealed class RandomMenuState
    {
        public RandomMenuPage Page;
        public RandomMenuPage DetailFrom;
        public int DescriptionPage;
        public int VisibleOwned = -1;
        public int Group;
        public RandomBuffView[] Collection = [];
        public readonly int[] OfferPageIndices = new int[3];
        public string DetailKey = "";
        public long? SaleConfirmationRevision;
        public RandomPlayerView? Displayed;
        public (int Round, GameModeResult Result)? TradeFeedback;
        public string Signature = "";
        public string LastTrade = "";
        public double LastTradeAt;
    }
    private readonly Dictionary<string, RandomMenuState> _randomMenus = new();
    private double _nextRandomMenuRefresh;
    private static bool RandomMenuAvailable => CaotaiCupRandomAccess.TryGet()?.IsRunning == true;

    private void RegisterRandomMenu()
    {
        AddCommand("css_randombuffs", "打开随机乱斗强化菜单", OnRandomMenuCommand);
        RegisterEventHandler<EventRoundStart>(OnRandomMenuRoundStart);
        RegisterEventHandler<EventRoundFreezeEnd>(OnRandomMenuFreezeEnd);
        RegisterEventHandler<EventPlayerDeath>(OnRandomMenuPlayerDeath);
    }

    private HookResult OnRandomMenuRoundStart(EventRoundStart ev, GameEventInfo info)
    {
        // 等随机乱斗处理完本回合的发券和抽牌，避免依赖两个插件的事件顺序。
        if (_enabled && RandomMenuAvailable)
            Server.NextFrame(() => OpenRoundRandomMenus());
        return HookResult.Continue;
    }

    private void OpenRoundRandomMenus(CCSPlayerController? justAcknowledged = null)
    {
        if (!_enabled || CaotaiCupRandomAccess.TryGet() is not { IsRunning: true } api) return;
        if (DraftOnHold) { _resumeDraft = true; return; }
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        if (rules is not { WarmupPeriod: false, FreezePeriod: true }) return;

        var round = rules.TotalRoundsPlayed + 1;
        var players = justAcknowledged is null ? VoteHumans() : [justAcknowledged];
        foreach (var player in players)
        {
            var sid = player.SteamID.ToString();
            if (round == 1 && FirstRoundGuidePending(player)) continue;
            if (IsVoteDraftAwaitingInput(sid) || _votePages.ContainsKey(sid) || _navigator.HasSession(sid)) continue;
            if (api.GetView(player) is not { CanSkip: true } view || view.Round != round) continue;

            if (!_personalViews.ContainsKey(sid)) OpenPersonalMenu(player);
            _randomMenus.Remove(sid);
            OpenRandomMenu(player);
        }
    }

    private HookResult OnRandomMenuFreezeEnd(EventRoundFreezeEnd ev, GameEventInfo info)
    {
        foreach (var player in VoteHumans())
        {
            if (_personalViews.TryGetValue(player.SteamID.ToString(), out var view) && view == PersonalView.Random)
                ClosePersonalMenu(player);
        }
        return HookResult.Continue;
    }

    private void OnRandomMenuCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null || !IsHuman(player) || !_enabled) return;
        if (!RandomMenuAvailable) { Chat(player.SteamID.ToString(), "随机乱斗当前未运行。"); return; }
        if (DraftOnHold) { Chat(player.SteamID.ToString(), "新手指引结束后会自动打开商店。"); return; }
        if (IsVoteDraftAwaitingInput(player.SteamID.ToString())) { Chat(player.SteamID.ToString(), "请先完成或取消投票草稿。"); return; }
        if (_personalViews.GetValueOrDefault(player.SteamID.ToString()) == PersonalView.Random)
        { ClosePersonalMenu(player); return; }
        OpenPersonalMenu(player);
        OpenRandomMenu(player);
    }

    private void OpenRandomMenu(CCSPlayerController player)
    {
        if (!RandomMenuAvailable) { Chat(player.SteamID.ToString(), "随机乱斗当前未运行。"); return; }
        if (DraftOnHold) { Chat(player.SteamID.ToString(), "新手指引结束后会自动打开商店。"); return; }
        var sid = player.SteamID.ToString();
        if (!_personalViews.ContainsKey(sid)) return;
        if (!_randomMenus.ContainsKey(sid)) _randomMenus[sid] = new RandomMenuState();
        if (CaotaiCupRandomAccess.TryGet()?.GetView(player) is { CanUpgradeBase: false, PendingActiveCard: null })
            _randomMenus[sid].Page = RandomMenuPage.Owned;
        SetPersonalView(player, PersonalView.Random);
    }

    private bool HandleRandomClick(CCSPlayerController player, string id)
    {
        if (!id.StartsWith("random_", StringComparison.Ordinal)) return false;
        var sid = player.SteamID.ToString();
        var api = CaotaiCupRandomAccess.TryGet();
        if (api?.IsRunning != true) { ClosePersonalMenu(player); return true; }
        if (!_randomMenus.TryGetValue(sid, out var menu) || menu.Displayed is not { } shown) return true;
        // A double-click may arrive after repaint, when this button already points at a different card.
        if (id.StartsWith("random_buy_", StringComparison.Ordinal) || id is "random_undo_latest" or "random_reroll" or "random_exchange")
        {
            if (id == menu.LastTrade && VoteNow - menu.LastTradeAt is >= 0 and < .2) return true;
            menu.LastTrade = id;
            menu.LastTradeAt = VoteNow;
        }
        else menu.LastTrade = "";
        if (id is not ("random_reroll" or "random_exchange")) menu.TradeFeedback = null;
        if (id != "random_skill") menu.SaleConfirmationRevision = null;
        if (shown.PendingActiveCard is { } candidate)
        {
            const string prefix = "random_discard_";
            if (id.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(id.AsSpan(prefix.Length), out var discard)
                && discard is >= 1 and <= 4)
            {
                var key = discard == 4 ? candidate.Key : shown.ActiveBindings.FirstOrDefault(item => item.Slot == discard)?.Card.Key;
                if (key is not null)
                {
                    var result = api.ResolveActiveChoice(player, key, shown.Revision);
                    if (key != candidate.Key)
                    {
                        if (FinishRandomPurchase(player, sid, api, menu, shown, candidate, result))
                            return true;
                    }
                    else Chat(sid, result.Message);
                }
            }
            RenderRandomMenu(player);
            return true;
        }
        switch (id)
        {
            case "random_pin":
                if (menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Owned)
                    ToggleCombatPin(player, menu.DetailKey);
                break;
            case "random_group_0" or "random_group_1" or "random_group_2" or "random_group_3":
                if (menu.Page == RandomMenuPage.Owned) menu.Group = id[^1] - '0';
                break;
            case "random_directed":
                menu.Group = 0;
                if (menu.Page == RandomMenuPage.Offers && shown.DirectedOffers.Count > 0)
                    menu.Page = RandomMenuPage.Owned;
                break;
            case "random_upgrade":
                if (menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Owned &&
                    shown.DirectedOffers.FirstOrDefault(card => card.Key == menu.DetailKey) is { } upgrade)
                {
                    var result = api.DirectedUpgrade(player, upgrade.Key, shown.Revision);
                    FinishRandomPurchase(player, sid, api, menu, shown, upgrade, result);
                }
                break;
            case "random_undo_latest":
            case "random_undo":
                var undoKey = id == "random_undo_latest" && menu.Page == RandomMenuPage.Offers
                    ? shown.Undoable.LastOrDefault()
                    : menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Owned ? menu.DetailKey : null;
                if (undoKey != null && shown.Undoable.Contains(undoKey))
                {
                    var result = api.UndoPurchase(player, undoKey, shown.Revision);
                    if (result.Success) Tip(player, "undo", "撤销按实付结算，购卡领的券要归还。手动刷新结果和费用保留，跳过后不再选牌。");
                    Chat(sid, result.Message);
                    if (result.Success)
                    {
                        menu.Page = RandomMenuPage.Offers;
                        if (api.GetView(player) is { } after) ResetChangedOfferPages(menu, shown, after);
                    }
                }
                break;
            case "random_slot_1":
            case "random_slot_2":
            case "random_slot_3":
                if (shown.CanReorder && menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Owned &&
                    shown.ActiveBindings.FirstOrDefault(entry => entry.Card.Key == menu.DetailKey) is { } binding)
                {
                    int target = id[^1] - '0';
                    if (target != binding.Slot) Chat(sid, api.SwapSlots(player, binding.Slot, target, shown.Revision).Message);
                }
                break;
            case "random_skip":
                if (menu.Page == RandomMenuPage.Offers && shown.CanSkip)
                {
                    var skipped = api.SkipDraft(player, shown.Revision);
                    Chat(sid, skipped.Message);
                    if (skipped.Success) { ClosePersonalMenu(player); return true; }
                }
                break;
            case "random_offers": if (shown.CanUpgradeBase) menu.Page = RandomMenuPage.Offers; break;
            case "random_owned":
                menu.Page = RandomMenuPage.Owned;
                _personalSurface.SetInputCapture(player, true);
                break;
            case "random_overview": menu.Page = RandomMenuPage.Overview; break;
            case "random_prev":
                if (menu.Page == RandomMenuPage.Detail) menu.DescriptionPage = Math.Max(0, menu.DescriptionPage - 1);
                break;
            case "random_next":
                if (menu.Page == RandomMenuPage.Detail) menu.DescriptionPage++;
                break;
            case "random_reroll":
                if (menu.Page == RandomMenuPage.Offers)
                {
                    var result = api.Reroll(player, shown.Revision);
                    if (result.Success) Tip(player, "reroll", "刷新按钮显示下次费用。已锁定的卡会保留。");
                    if (result.Success && api.GetView(player) is { } after)
                        ResetChangedOfferPages(menu, shown, after);
                    menu.TradeFeedback = (shown.Round, result);
                    Chat(sid, result.Message);
                }
                break;
            case "random_exchange":
                if (menu.Page == RandomMenuPage.Offers)
                {
                    var result = api.Exchange(player, shown.Revision);
                    menu.TradeFeedback = (shown.Round, result);
                    Chat(sid, result.Message);
                }
                break;
            case "random_unlock":
                Chat(sid, api.SetLock(player, "", shown.Revision).Message);
                break;
            case "random_skill":
                if (menu.Page != RandomMenuPage.Detail) break;
                if (CurrentSaleQuote(menu, shown) is not { } delta)
                {
                    Chat(sid, api.Activate(player, menu.DetailKey, shown.Revision).Message);
                    break;
                }
                if (delta < 0 && shown.Coupons < -delta)
                    Chat(sid, $"退这张牌需归还 {-delta} 张强化券，目前有 {shown.Coupons} 张。");
                else if (menu.SaleConfirmationRevision == shown.Revision)
                {
                    menu.SaleConfirmationRevision = null;
                    var result = api.Sell(player, menu.DetailKey, shown.Revision);
                    Chat(sid, result.Message);
                    if (result.Success)
                    {
                        if (api.GetView(player) is { } after) ResetChangedOfferPages(menu, shown, after);
                        menu.Page = RandomMenuPage.Owned;
                    }
                }
                else
                    menu.SaleConfirmationRevision = shown.Revision;
                break;
            default:
                if (id.StartsWith("random_base_", StringComparison.Ordinal) &&
                    Enum.TryParse<RandomBaseStat>(id.AsSpan("random_base_".Length), out var stat) && Enum.IsDefined(stat))
                {
                    if (menu.Page == RandomMenuPage.Offers && shown.CanUpgradeBase)
                        Chat(sid, api.UpgradeBase(player, stat, shown.Revision).Message);
                    break;
                }
                if (id.StartsWith("random_owned_item_", StringComparison.Ordinal) &&
                    int.TryParse(id.AsSpan("random_owned_item_".Length), out var item))
                {
                    if (menu.Page == RandomMenuPage.Owned && item >= 0 && item < menu.Collection.Length)
                    {
                        menu.DetailKey = menu.Collection[item].Key;
                        menu.DetailFrom = menu.Page;
                        menu.Page = RandomMenuPage.Detail;
                        menu.DescriptionPage = 0;
                    }
                    break;
                }
                var nextPage = id.StartsWith("random_offer_next_", StringComparison.Ordinal);
                if (nextPage || id.StartsWith("random_offer_prev_", StringComparison.Ordinal))
                {
                    if (menu.Page == RandomMenuPage.Offers &&
                        int.TryParse(id.AsSpan("random_offer_next_".Length), out var pageSlot) &&
                        pageSlot >= 0 && pageSlot < Math.Min(shown.Offers.Count, menu.OfferPageIndices.Length))
                        menu.OfferPageIndices[pageSlot] += nextPage ? 1 : -1;
                    break;
                }
                if (id.StartsWith("random_lock_", StringComparison.Ordinal))
                {
                    if (menu.Page == RandomMenuPage.Offers && int.TryParse(id.AsSpan("random_lock_".Length), out var lockSlot) &&
                        lockSlot >= 0 && lockSlot < shown.Offers.Count)
                    {
                        var key = shown.Offers[lockSlot].Key;
                        Chat(sid, api.SetLock(player, shown.LockedKey == key ? "" : key, shown.Revision).Message);
                    }
                    break;
                }
                var buying = id.StartsWith("random_buy_", StringComparison.Ordinal);
                var viewing = id.StartsWith("random_detail_", StringComparison.Ordinal);
                if (!buying && !viewing) return true;
                var prefix = buying ? "random_buy_" : "random_detail_";
                if (!int.TryParse(id.AsSpan(prefix.Length), out var slot) || slot is < 0 or >= 3) return true;
                if (menu.Page != RandomMenuPage.Offers || slot >= shown.Offers.Count) return true;
                var card = shown.Offers[slot];
                if (buying)
                {
                    // 整张卡面是交易入口；由API重新验证实时阶段/余额，失败保留界面并显示真实原因。
                    var result = api.Purchase(player, card.Key, shown.Revision);
                    if (result.Pending) break;
                    if (FinishRandomPurchase(player, sid, api, menu, shown, card, result))
                        return true;
                }
                else
                {
                    menu.DetailKey = card.Key; menu.DetailFrom = menu.Page;
                    menu.Page = RandomMenuPage.Detail; menu.DescriptionPage = 0;
                }
                break;
        }
        RenderRandomMenu(player);
        return true;
    }

    private static long? CurrentSaleQuote(RandomMenuState menu, RandomPlayerView view) =>
        menu.DetailFrom == RandomMenuPage.Owned && view.CanSellBuffs
            ? view.Owned.FirstOrDefault(card => card.Key == menu.DetailKey)?.SaleCouponDelta : null;

    private bool FinishRandomPurchase(CCSPlayerController player, string sid, ICaotaiCupRandomApi api,
        RandomMenuState menu, RandomPlayerView shown, RandomBuffView card, GameModeResult result)
    {
        var after = result.Success ? api.GetView(player) : null;
        if (after is not null) ResetChangedOfferPages(menu, shown, after);
        return RandomMenuPresentation.FinishPurchase(result, card, message => Chat(sid, message),
            () => ClosePersonalMenu(player), closeAfterPurchase: false,
            mode: _preferences.Get(sid).RandomDescription);
    }

    private static void ResetChangedOfferPages(RandomMenuState menu, RandomPlayerView shown, RandomPlayerView after)
    {
        for (var index = 0; index < menu.OfferPageIndices.Length; index++)
            if (shown.Offers.ElementAtOrDefault(index)?.Key != after.Offers.ElementAtOrDefault(index)?.Key)
                menu.OfferPageIndices[index] = 0;
    }

    private bool HandleRandomBack(CCSPlayerController player)
    {
        if (!_randomMenus.TryGetValue(player.SteamID.ToString(), out var menu) || menu.Page == RandomMenuPage.Offers) return false;
        if (menu.Page == RandomMenuPage.Owned && menu.Displayed?.CanUpgradeBase != true) return false;
        menu.Page = menu.Page switch
        {
            RandomMenuPage.Detail => menu.DetailFrom,
            RandomMenuPage.Overview => RandomMenuPage.Owned,
            _ => RandomMenuPage.Offers
        };
        menu.DescriptionPage = 0;
        menu.SaleConfirmationRevision = null;
        RenderRandomMenu(player); return true;
    }

    private void RenderRandomMenu(CCSPlayerController player, bool onlyIfChanged = false)
    {
        var sid = player.SteamID.ToString(); var api = CaotaiCupRandomAccess.TryGet();
        if (api?.IsRunning != true) { ClosePersonalMenu(player); return; }
        if (!_randomMenus.TryGetValue(sid, out var menu)) return;
        var data = api.GetView(player);
        if (data is null) { ClosePersonalMenu(player); return; }
        if (!onlyIfChanged) ShowShopTip(player, menu, data);
        var descriptionMode = _preferences.Get(sid).RandomDescription;
        var colorNumbers = descriptionMode != RandomDescriptionMode.Simple;
        var overviewStats = menu.Page == RandomMenuPage.Overview ? api.GetOverviewStats(player) : null;
        var cash = player.InGameMoneyServices?.Account ?? 0;
        var rules = Utilities.GetGameRules();
        var seconds = rules is { FreezePeriod: true } ? (int)Math.Ceiling(Math.Max(0, rules.RoundStartTime - Server.CurrentTime)) : 0;
        var signature = RandomMenuWarmup.Signature(data, descriptionMode, overviewStats) + $":{cash}:{seconds}";
        if (onlyIfChanged && menu.Signature == signature) return;
        menu.Displayed = data; menu.Signature = signature;
        var replacing = data.PendingActiveCard is not null;
        var floating = !replacing && menu.Page == RandomMenuPage.Offers;
        _personalSurface.SetClass(player, "dialog", "WideMenu", !replacing && menu.Page is RandomMenuPage.Offers or RandomMenuPage.Owned);
        _personalSurface.SetClass(player, "dialog", "RbFloatingOffers", floating);
        _personalSurface.SetClass(player, "dialog", "RbFloatingOwned", !replacing && menu.Page == RandomMenuPage.Owned);
        _personalSurface.SetClass(player, "dialog", "RbControlsV2", floating);
        _personalSurface.SetClass(player, "dialog", "RbReplacing", replacing);
        _personalSurface.SetClass(player, "dialog", "CompactDetail", !replacing && menu.Page == RandomMenuPage.Detail);
        void Text(string key, string value) => _personalSurface.SetVariable(player, key, value);
        void Hide(string panel, bool hide) => _personalSurface.SetClass(player, panel, "Hidden", hide);
        void Selected(string panel, bool selected) => _personalSurface.SetClass(player, panel, "CaorenTabSelected", selected);
        Hide("random_groups", replacing || menu.Page != RandomMenuPage.Owned);
        Hide("random_pin_host", true);
        Hide("random_offers_host", !data.CanUpgradeBase);
        Hide("random_replacement_panel", !replacing);
        Hide("random_build_actions", true);
        Hide("random_slot_actions", true);
        Hide("random_upgrade_preview", true);
        Hide("random_skip_host", !floating || !data.CanSkip);
        _personalSurface.SetClass(player, "random_collection_nav", "RbDraftCanSkip", floating && data.CanSkip);
        if (data.PendingActiveCard is { } incoming)
        {
            RenderPlayerNavigation(player);
            foreach (var binding in data.ActiveBindings)
            {
                Text("random_discard_title" + binding.Slot, RandomMenuPresentation.CardTitle(binding.Card));
                PaintDiscard(binding.Slot, binding.Card);
                var quote = data.Owned.FirstOrDefault(card => card.Key == binding.Card.Key)?.SaleCouponDelta;
                Text("random_discard_key" + binding.Slot, quote == null ? "团队牌不可替换" :
                    $"{data.SkillKeys.Label(binding.Slot)} · 返 {quote} 券");
            }
            Text("random_discard_title4", RandomMenuPresentation.CardTitle(incoming));
            PaintDiscard(4, incoming);
            void PaintDiscard(int index, RandomBuffView card)
            {
                var description = card.Description(descriptionMode);
                Text("random_discard_description" + index, description);
                var page = RandomDescriptionRendering.Preview(RandomDescriptionRendering.Pages(description, colorNumbers, 15, 5));
                RandomDescriptionRendering.Paint(PersonalPaint(player), _personalSurface, player, "rb_discard_text" + index,
                    card.Quality, page, 5);
            }
            return;
        }
        var shop = api.GetShopInfo(player, menu.Page == RandomMenuPage.Detail ? menu.DetailKey : "", data.Revision);
        Text("random_balance", data.Coupons.ToString());
        Text("random_wallet", data.CanUpgradeBase
            ? $"＄{cash}   ·   可购 {data.PurchasesRemaining}/{shop?.PurchaseLimit ?? 2}   ·   {seconds} 秒"
            : $"＄{cash}   ·   交易已结束");
        var tradeFeedback = floating && menu.TradeFeedback is { } notice && notice.Round == data.Round
            ? notice.Result : null;
        Text("random_status", tradeFeedback?.Message ?? data.Status);
        Hide("random_status_hint", false);
        _personalSurface.SetClass(player, "random_status_hint", "RbTradeFeedback", tradeFeedback is not null);
        _personalSurface.SetClass(player, "random_status_hint", "RbTradeRejected", tradeFeedback is { Success: false });
        Selected("random_offers", menu.Page == RandomMenuPage.Offers || menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Offers);
        Selected("random_owned", menu.Page == RandomMenuPage.Owned || menu.Page == RandomMenuPage.Detail && menu.DetailFrom == RandomMenuPage.Owned);
        Selected("random_overview", menu.Page == RandomMenuPage.Overview);
        RenderPlayerNavigation(player);
        Hide("random_list", menu.Page != RandomMenuPage.Offers);
        Hide("random_owned_grid", menu.Page != RandomMenuPage.Owned);
        Hide("random_overview_panel", menu.Page != RandomMenuPage.Overview);
        Hide("random_detail_panel", menu.Page != RandomMenuPage.Detail);
        Hide("random_reroll", !floating);
        Hide("random_reroll_unavailable", true);
        _personalSurface.SetClass(player, "random_reroll", "RbTradeMuted", !data.CanReroll);
        Text("random_reroll_cost", data.RerollCost.ToString());
        Text("random_exchange_cost", data.ExchangesUsed >= data.ExchangeLimit ? "本轮已兑完" :
            $"${data.ExchangeCost} → 1 · {data.ExchangesUsed}/{data.ExchangeLimit}");
        var lastKey = data.Undoable.LastOrDefault();
        var last = data.Owned.FirstOrDefault(card => card.Key == lastKey);
        Text("random_undo_name", last?.Name ?? "暂无可撤销购买");
        _personalSurface.SetClass(player, "random_undo_latest", "RbTradeMuted", last == null);
        Text("random_directed_state", shop?.DirectedInterval == 0 ? "本局关闭" : !data.DirectedRound ? $"每 {shop?.DirectedInterval ?? 4} 回合开放" :
            data.DirectedUsed ? "本轮已使用" : data.DirectedOffers.Count == 0 ? "暂无可升级" : "可用 1/1");
        _personalSurface.SetClass(player, "random_directed", "RbTradeMuted", data.DirectedOffers.Count == 0);
        Hide("random_exchange", !floating);
        Hide("random_exchange_unavailable", true);
        _personalSurface.SetClass(player, "random_exchange", "RbTradeMuted", !data.CanExchange);
        Hide("random_footer", menu.Page != RandomMenuPage.Offers);
        // Hide the obsolete control on clients that still have an older Workshop layout.
        Hide("random_toggle", true);
        Hide("random_empty", true);
        Hide("random_lock_bar", menu.Page != RandomMenuPage.Offers || !data.CanLock);
        Hide("random_unlock_host", !data.CanUpgradeBase || menu.Page == RandomMenuPage.Owned || data.LockedKey.Length == 0);
        Hide("random_skill_host", true);
        Hide("random_secondary_actions", menu.Page == RandomMenuPage.Owned || data.LockedKey.Length == 0);
        _personalSurface.SetClass(player, "random_secondary_actions", "RbUnlockInline",
            menu.Page == RandomMenuPage.Offers && data.Offers.Any(card => card.Key == data.LockedKey));
        Hide("random_prev", true); Hide("random_next", true);
        Text("random_page", "");

        if (menu.Page == RandomMenuPage.Offers)
        {
            var rows = data.Offers;
            Hide("random_empty", rows.Count > 0);
            Text("random_empty", "当前没有可购买的 BUFF。");
            foreach (var stat in Enum.GetValues<RandomBaseStat>())
            {
                var change = shop?.Upgrades.FirstOrDefault(item => item.Stat == stat);
                var price = change?.Cost ?? data.BaseLevels.Level(stat) + 1;
                Text("random_base_preview_" + stat, change == null ? "提升一级" : RandomMenuPresentation.BasePreview(change));
                Text("random_base_level_" + stat, $"等级 {price - 1}");
                Text("random_base_cost_" + stat, price.ToString());
                _personalSurface.SetClass(player, "random_base_" + stat, "RbBaseUnavailable",
                    !data.CanUpgradeBase || data.Coupons < price);
            }
            var showOfferActions = false;
            for (var i = 0; i < 3; i++)
            {
                var card = i < rows.Count ? rows[i] : null;
                Hide("random_buy_" + i, card is null);
                Hide("random_buy_" + i + "_host", card is null);
                Hide("random_offer_actions_" + i, card is null);
                if (card is null) continue;
                Text("random_card_name" + i, RandomMenuPresentation.CardTitle(card));
                Text("random_card_category" + i, card.CategoryLabel);
                PaintRandomCardArt(player, "random_offer_art_" + i, card);
                var canBuy = data.CanPurchase && data.Coupons >= card.Cost
                    && (long)data.Coupons - card.Cost <= int.MaxValue;
                var locked = data.LockedKey == card.Key;
                var showLock = data.CanLock || locked;
                Hide("random_lock_" + i + "_host", !showLock);
                _personalSurface.SetClass(player, "random_lock_" + i, "RbLocked", locked);
                var lockLabel = "锁定 · " + card.Name;
                if (locked)
                {
                    lockLabel = "已锁定";
                    if (canBuy) lockLabel += " · 可购买";
                    else if (data.CanLock && data.Coupons < card.Cost) lockLabel += $" · 还差 {card.Cost - data.Coupons} 券";
                }
                Text("random_lock_label" + i, lockLabel);
                _personalSurface.SetClass(player, "random_lock_" + i, "RbAffordableLock", locked && canBuy);
                var description = RandomMenuPresentation.OfferDescription(card, data.Owned, descriptionMode);
                Text("random_card_description" + i, description);
                {
                    var pages = RandomMenuWarmup.OfferPages(description, descriptionMode);
                    var page = menu.OfferPageIndices[i] = Math.Clamp(menu.OfferPageIndices[i], 0, pages.Count - 1);
                    var multiPage = pages.Count > 1;
                    Text("random_offer_description" + i, pages[page].Plain);
                    RandomDescriptionRendering.Paint(PersonalPaint(player), _personalSurface, player, "rb_offer_text" + i,
                        card.Quality, pages[page], 7);
                    Text("random_offer_page_label" + i, $"{page + 1}/{pages.Count}");
                    Hide("random_offer_page_" + i, !multiPage);
                    Hide("random_offer_prev_" + i, !multiPage);
                    Hide("random_offer_next_" + i, !multiPage);
                    _personalSurface.SetClass(player, "random_offer_prev_" + i, "RbPageEnd", page == 0);
                    _personalSurface.SetClass(player, "random_offer_next_" + i, "RbPageEnd", page == pages.Count - 1);
                    showOfferActions |= showLock || multiPage;
                }
                var action = canBuy ? RandomMenuPresentation.SelectAction(card.Cost) :
                    data.Coupons < card.Cost ? "强化券不足" : "当前不可购买";
                Text("random_card_action" + i, action);
                Text("random_offer_price" + i, RandomMenuPresentation.PriceLabel(card.Cost));
                Text("random_card_hint" + i, $"{card.CategoryLabel} · {card.Scope} · {action}");
                // The new layout pages its visible text below the card. Keep legacy scrolling intact.
                var button = "random_buy_" + i;
                var face = "random_face_" + i;
                _personalSurface.SetClass(player, button, "RbMotionOn", canBuy);
                _personalSurface.SetClass(player, button, "RbOfferMotion", true);
                // The public Workshop layout still paints the button itself.
                foreach (var panel in new[] { button, face })
                {
                    _personalSurface.SetClass(player, panel, "RandomCardUnavailable", !canBuy);
                    foreach (var quality in RandomMenuPresentation.QualityCodes)
                        _personalSurface.SetClass(player, panel, "RandomQuality" + quality, card.Quality == quality);
                }
            }
            Hide("random_lock_bar", !showOfferActions);
        }
        else if (menu.Page == RandomMenuPage.Owned)
        {
            menu.Collection = RandomMenuPresentation.Collection(data, menu.Group);
            var count = Math.Min(RandomCollectionSlots, menu.Collection.Length);
            for (int group = 0; group <= 3; group++) Selected("random_group_" + group, menu.Group == group);
            var paint = PersonalPaint(player);
            Text("random_empty", menu.Group == 0 ? "还没有获得强化。" : "还没有这类强化。");
            Hide("random_empty", count != 0);
            for (var i = 0; i < Math.Max(count, menu.VisibleOwned < 0 ? RandomCollectionSlots : menu.VisibleOwned); i++)
            {
                var panel = "random_owned_item_" + i;
                if (menu.VisibleOwned < 0 || (i >= count) != (i >= menu.VisibleOwned)) Hide(panel, i >= count);
                if (i >= count) continue;
                var card = menu.Collection[i];
                paint.Text(_personalSurface, player, "random_owned_name" + i, RandomMenuPresentation.CardTitle(card));
                var description = card.Description(descriptionMode);
                paint.Text(_personalSurface, player, "random_owned_desc" + i, description);
                var preview = RandomMenuWarmup.OwnedPreview(description, descriptionMode);
                RandomDescriptionRendering.Paint(paint, _personalSurface, player, "rb_owned_text" + i,
                    card.Quality, preview, 4);
                var directed = data.DirectedOffers.FirstOrDefault(offer => offer.Key == card.Key);
                var action = directed != null ? $"定向升级 · {directed.Cost} 券" :
                    data.Undoable.Contains(card.Key) ? "可撤销" : card.CategoryLabel;
                var groupName = RandomMenuPresentation.Group(card) switch { 1 => "主动", 2 => "被动", _ => "团队" };
                if (directed == null && !data.Undoable.Contains(card.Key))
                    action = !card.Active && IsCombatPinned(player, card.Key) ? groupName + " · 已固定" : groupName;
                paint.Style(_personalSurface, player, panel, "directed", directed == null ? "" : "CanUpgrade");
                paint.Text(_personalSurface, player, "random_owned_category" + i, action);
                PaintRandomCardArt(player, "random_owned_art_" + i, card);
                paint.Style(_personalSurface, player, panel, "tier", "RandomQuality" + card.Quality);
            }
            menu.VisibleOwned = count;
        }
        else if (menu.Page == RandomMenuPage.Overview)
        {
            Text("random_stat_health", overviewStats?.MaxHealth.ToString() ?? "—");
            Text("random_stat_speed", overviewStats is { } s ? $"{s.KnifeSpeed:F0}单位/秒" : "—");
            Text("random_stat_damage", overviewStats is { } d ? $"{d.DamageMultiplier:F2}x" : "—");
            Text("random_stat_body", overviewStats is { } b ? $"{b.BodyScale * 100:F0}%" : "—");
            Text("random_stat_reduction", overviewStats is { } r ? $"{r.DamageReduction * 100:F0}%" : "—");
            Text("random_stat_grenade_total", overviewStats?.Grenades.Total.ToString() ?? "—");
            Text("random_stat_grenade_smoke", overviewStats?.Grenades.Smoke.ToString() ?? "—");
            Text("random_stat_grenade_fire", overviewStats?.Grenades.Fire.ToString() ?? "—");
            Text("random_stat_grenade_he", overviewStats?.Grenades.HighExplosive.ToString() ?? "—");
            Text("random_stat_grenade_flash", overviewStats?.Grenades.Flash.ToString() ?? "—");
            Text("random_stat_grenade_decoy", overviewStats?.Grenades.Decoy.ToString() ?? "—");
            var qualities = RandomMenuPresentation.CountQualities(data.Owned);
            var categories = RandomMenuPresentation.CountCategories(data.Owned);
            Text("random_total", $"已拥有 {data.Owned.DistinctBy(buff => buff.Key).Count()} 种 BUFF · 同名升级只计一种");
            for (var i = 0; i < RandomMenuPresentation.QualityCodes.Length; i++)
            {
                var code = RandomMenuPresentation.QualityCodes[i];
                Text("random_quality" + i, $"{code} · {RandomMenuPresentation.QualityName(code)}");
                Text("random_quality_count" + i, qualities[code].ToString());
            }
            for (var i = 0; i < RandomMenuPresentation.Categories.Count; i++)
            {
                var category = RandomMenuPresentation.Categories[i];
                Text("random_category" + i, category);
                Text("random_category_count" + i, categories[category].ToString());
            }
        }
        else
        {
            var rows = menu.DetailFrom == RandomMenuPage.Offers ? data.Offers : data.Owned;
            var card = rows.FirstOrDefault(buff => buff.Key == menu.DetailKey);
            if (card is null) { menu.Page = menu.DetailFrom; RenderRandomMenu(player); return; }
            Text("random_detail_title", RandomMenuPresentation.CardTitle(card));
            foreach (var quality in RandomMenuPresentation.QualityCodes)
                _personalSurface.SetClass(player, "random_detail_panel", "RandomQuality" + quality, card.Quality == quality);
            var invested = menu.DetailFrom == RandomMenuPage.Owned && shop?.Invested is { } paid ? $" · 累计投入 {paid} 券" : "";
            Text("random_detail_category", card.CategoryLabel + invested);
            PaintRandomCardArt(player, "random_detail_art", card);
            var skill = data.Skills.FirstOrDefault(skill => skill.Key == card.Key);
            var binding = data.ActiveBindings.FirstOrDefault(entry => entry.Card.Key == card.Key);
            if (menu.DetailFrom == RandomMenuPage.Owned)
            {
                var upgrade = data.DirectedOffers.FirstOrDefault(offer => offer.Key == card.Key);
                if (!card.Active)
                {
                    Hide("random_pin_host", false);
                    Text("random_pin_label", IsCombatPinned(player, card.Key) ? "取消固定" : "固定到 HUD");
                }
                var canUndo = data.Undoable.Contains(card.Key);
                Hide("random_build_actions", card.Active && !canUndo && upgrade == null);
                Hide("random_undo_host", !canUndo);
                Hide("random_upgrade_host", upgrade == null);
                if (upgrade != null)
                {
                    Text("random_upgrade_label", $"定向升级 · {upgrade.Cost} 券");
                }
                if ((upgrade ?? shop?.NextLevel) is { } nextLevel)
                {
                    var comparison = RandomDescriptionRendering.Comparison(card, nextLevel);
                    Hide("random_upgrade_preview", comparison.Length == 0);
                    var preview = RandomDescriptionRendering.Pages(comparison, true, 36, 4);
                    RandomDescriptionRendering.Paint(PersonalPaint(player), _personalSurface, player, "random_upgrade_preview",
                        card.Quality, preview[0], 4);
                }
                if (data.CanReorder && binding != null)
                {
                    Hide("random_slot_actions", false);
                    for (int slot = 1; slot <= 3; slot++)
                    {
                        var label = data.SkillKeys.Label(slot);
                        Text("random_slot_label" + slot, slot == binding.Slot ? $"当前 · {label}" : $"换至 {label}");
                    }
                }
            }
            var keyHint = binding is null ? "" : $"[{data.SkillKeys.Label(binding.Slot)}] ";
            // Reuse the detail action slot: selling is available only while active skills cannot be cast.
            var saleDelta = CurrentSaleQuote(menu, data);
            var showAction = skill is not null && !data.CanReorder || saleDelta is not null;
            Hide("random_skill_host", !showAction);
            Hide("random_secondary_actions", !showAction && data.LockedKey.Length == 0);
            Text("random_skill_label", saleDelta is { } quote
                ? RandomMenuPresentation.SaleLabel(quote, data.Coupons >= -quote, menu.SaleConfirmationRevision == data.Revision)
                : skill is null ? "" : keyHint + (skill.Available ? "发动 · " + skill.Name : skill.Status));
            var pages = RandomDescriptionRendering.Pages(card.Description(descriptionMode), colorNumbers, 36, 7);
            menu.DescriptionPage = Math.Clamp(menu.DescriptionPage, 0, pages.Count - 1);
            Text("random_detail_description", pages[menu.DescriptionPage].Plain);
            RandomDescriptionRendering.Paint(PersonalPaint(player), _personalSurface, player, "rb_detail_text",
                card.Quality, pages[menu.DescriptionPage], 7);
            Text("random_page", $"{RandomMenuPresentation.DescriptionName(descriptionMode)} · {menu.DescriptionPage + 1}/{pages.Count} 页");
            Hide("random_prev", menu.DescriptionPage == 0); Hide("random_next", menu.DescriptionPage >= pages.Count - 1);
        }
    }

    private void PaintRandomCardArt(CCSPlayerController player, string prefix, RandomBuffView card)
    {
        var paint = PersonalPaint(player);
        bool owned = prefix.StartsWith("random_owned_art_", StringComparison.Ordinal);
        paint.Glyph(_personalSurface, player, prefix + "_primary",
            owned ? card.Key : RandomMenuPresentation.CategoryIcon(card.Category), owned ? card.Quality : "");
        paint.Glyph(_personalSurface, player, prefix + "_scope", RandomMenuPresentation.ScopeIcon(card.Scope), "");
        var secondary = RandomMenuPresentation.CategoryIcon(card.SecondaryCategory);
        paint.Glyph(_personalSurface, player, prefix + "_secondary", secondary, "");
        paint.Style(_personalSurface, player, prefix + "_secondary", "category_visibility",
            secondary.Length == 0 ? "" : "RbHasSecondary");
    }

    private void RefreshRandomMenus()
    {
        if (VoteNow < _nextRandomMenuRefresh) return;
        _nextRandomMenuRefresh = VoteNow + 1;
        if (_personalViews.Count == 0 && _voteReturnViews.Count == 0) return;
        var available = RandomMenuAvailable;
        foreach (var player in VoteHumans())
        {
            var sid = player.SteamID.ToString();
            if (_voteReturnViews.ContainsKey(sid))
                _voteSurface.SetClass(player, "player_random_open", "Hidden", !available);
            if (!_personalViews.TryGetValue(sid, out var view)) continue;
            _personalSurface.SetClass(player, "player_random_open", "Hidden", !available);
            if (view == PersonalView.Home) RenderPersonalHome(player);
            if (view != PersonalView.Random) continue;
            if (available) RenderRandomMenu(player, onlyIfChanged: true);
            else
            {
                _randomMenus.Remove(sid);
                SetPersonalView(player, PersonalView.Home);
            }
        }
    }

    private HookResult OnRandomMenuPlayerDeath(EventPlayerDeath ev, GameEventInfo info)
    {
        if (ev.Userid is { IsValid: true } player && _personalViews.GetValueOrDefault(player.SteamID.ToString()) == PersonalView.Random)
            ClosePersonalMenu(player);
        return HookResult.Continue;
    }
}
