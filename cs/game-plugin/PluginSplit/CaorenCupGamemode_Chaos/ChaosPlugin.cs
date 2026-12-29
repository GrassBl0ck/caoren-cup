using Microsoft.Extensions.Logging;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin : BasePlugin, ICaorenCupGameModeProvider, ICaorenCupGameModeOptionsProvider, IWarmupParticipant
{
    public override string ModuleName => "Caotai Cup 规则轮盘";
    public override string ModuleVersion => "2.10.0";
    public GameModeDescriptor Descriptor => Mode;
    private static readonly GameModeDescriptor Mode = new("chaos", "规则轮盘", "CaorenCupGamemode_Chaos", [], null, GameModeDefaults.WarmupSeconds, [
        new("mp_freezetime", GameModeCvarType.Integer, "15", "15", "15", WebEditable: false, GameEditable: false),
        new("css_chaos_interval", GameModeCvarType.Integer, "1", "1", "5"),
        new("css_chaos_weights", GameModeCvarType.Text, "15.25.35.20.5"),
        new("css_chaos_recent", GameModeCvarType.Boolean, "1"),
        new("css_chaos_games", GameModeCvarType.Text, "all"),
        new("css_chaos_mods", GameModeCvarType.Text, "all")
    ], ConfigFileName: "default_chaos.cfg");
    private readonly RoundInventory _inventory = new();
    private int? _announceAfterTick;
    private readonly ChaosRevealHud _hud = new();
    private readonly ChaosReveal _reveal;
    private bool _newGroup, _swapReveal;
    private ChaosVisualRound? _visuals;
    public ChaosPlugin()
    {
        _reveal = new(_hud, AnnounceDetails, LogHudError);
    }
    private static void LogHudError(string message) => Console.Error.WriteLine("[草台杯] 轮盘 HUD：" + message);
    private ChaosPool? _pool;
    private OpeningRound[] _opening = [];
    private readonly List<Action> _showcaseUndo = [];
    private readonly RoundJournal _journal = new();
    private readonly Dictionary<(uint Pawn, nint Info), RoundEventId> _hits = [];
    private readonly HashSet<uint> _dead = [];
    private long _eventSequence;
    private bool CanCredit => _live && _clockRunning && _context is { Playing: true } && !Settled && (_festival?.Scoring ?? true);
    private static string ParticipantId(CCSPlayerController player) =>
        player.IsBot ? $"bot:{player.EntityHandle.Raw}" : player.SteamID.ToString();

    private void ClearCombatEvents()
    {
        _hits.Clear();
        _dead.Clear();
    }

    private bool _live;
    private bool _warmingUp;
    private int _interval = 1;
    private IReadOnlyDictionary<string,string>? _historyRules;
    private readonly ChaosRotation _rotation=new();
    private readonly CompletedRounds _rounds=new();
    private readonly List<Action> _undo=[];
    private IReadOnlyList<ChaosRule> _active=[];
    private string _notice="";
    private bool _announced;
    private bool _clockRunning;
    private readonly HashSet<string> _manual = [];
    private void ManualEffect(string kind)
    {
        if (!_live || _active.Count == 0) return;
        _manual.Add(kind);
        // M11 applies collision-checked scales directly, outside the normal
        // temporary feature service. Return its pawns before /fv takes a snapshot.
        if (kind == "bodycycle")
            foreach (var modifier in _modules.OfType<ModifierRound>())
                modifier.ReleaseBodyCycle();
        _book.MarkIntervention();
    }

    public override void Load(bool hotReload)
    {
        PrepareForMatch();
        RegisterEventHandler<EventPlayerDisconnect>((e, _) => {
            if (e.Userid is { IsValid: true } leaving)
            {
                _briefed.Remove(leaving.EntityHandle.Raw);
                _battleHud.Forget(leaving);
                _nativeHud.Remove(leaving.EntityHandle.Raw);
                _resourceNotices.Remove(leaving.EntityHandle.Raw);
                _festival?.Leave(leaving, _retired);
                _context?.Honor.Leave(leaving.SteamID.ToString(), leaving.PlayerPawn.Raw);
                if (_context?.Evidence.Row(leaving) is { } row)
                {
                    row.JoinedAtStart = false;
                    row.Alive = false;
                }
                _usedJumps.Remove(leaving.PlayerPawn.Raw);
                foreach (var module in _modules) module.Leave(leaving);
            }
            if (_warmingUp || _live)
                Logger.LogInformation("Chaos disconnect: phase={Phase}, round={Round}, reason={Reason}",
                    _warmingUp ? "warmup" : "live", _rotation.LastRound, e.Reason);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerSpawn>((e, _) =>
        {
            if (e.Userid is { IsValid: true } player)
            {
                _dead.Remove(player.EntityHandle.Raw);
                _usedJumps.Remove(player.PlayerPawn.Raw);
            }
            Relay(e);
            _visuals?.Spawn(e.Userid);
            return HookResult.Continue;
        });
        _inventory.Init(this);
        RegisterShop();
        RegisterCarnival();
        RegisterModules();
        PrepareMap();
        CaorenCupGameModeRegistry.Register(this);
        RegisterEventHandler<EventRoundPrestart>((_,_) => { BeginRound(); return HookResult.Continue; },HookMode.Pre);
        RegisterEventHandler<EventRoundStart>((ev, _) =>
        {
            using var frame = new FrameSample("spawn");
            BeginRound();
            if (_live && _rotation.TryOpenShop())
            {
                // RoundStart is after the engine payout and before shopping.
                // A carnival respawn or recall must not refill the wallet.
                foreach (var player in Utilities.GetPlayers())
                {
                    if (!player.IsValid || player.TeamNum is not (2 or 3) || player.IsHLTV ||
                        player.InGameMoneyServices is not { } wallet || wallet.Account == 16000) continue;
                    wallet.Account = 16000;
                    Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
                }
                _inventory.Loans.Flush();
                BeginShop();
                _inventory.FreezeOrSpawn();
                Relay(ev);
                try { _festival?.OpenBuy(!_newGroup); }
                catch (Exception error) { AbortGroup(error); }
                _announceAfterTick = Server.TickCount + 1;
            }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundFreezeEnd>((_, _) =>
        {
            using var frame = new FrameSample("unfreeze");
            if (!_live || !_rotation.TryStartPlay()) return HookResult.Continue;
            if (_announceAfterTick.HasValue) Announce(freezeEnded: true);
            if (_reveal.Waiting)
                _reveal.FinishWithoutHud();
            _reveal.EndFreeze();
            if (_shopping)
            {
                _inPlay = true;
                _shop.Open(Server.CurrentTime);
                if (_festival != null && !_shop.Disabled)
                    _festival.PurchaseEnds = AllRoundShop ? float.MaxValue : Server.CurrentTime + RoundShop.PlayBuySeconds;
                GateShop(_shop.Disabled);
            }
            _clockRunning = _live;
            try { _festival?.Start(); StartModules(); }
            catch (Exception ex) { AbortGroup(ex); }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((e,_) => {
            using var frame = new FrameSample("end");
            if (!_live || !_rotation.Open) return HookResult.Continue;
            EndShop();
            _announceAfterTick = null;
            _reveal.EndFreeze();
            _rotation.RoundEnded();
            _inventory.Loans.BeginSettlement();
            bool scored = CompletedRounds.Counts(e.Winner, e.Reason, Settled);
            if (scored) FinishModules(e.Winner);
            try { CloseModules(); EndFestival(); }
            catch (Exception error) { AbortGroup(error); }
            ClearCombatEvents();
            _journal.End();
            if (scored) _rounds.Scored();
            EndVisuals();
            _clockRunning=false; _inventory.EndRound(); return HookResult.Continue;
        });
        RegisterListener<Listeners.OnTick>(() =>
        {
            if (!_live && _retired.Count == 0) return;
            using var frame = new FrameSample("tick");
            if (_announceAfterTick is { } tick && Server.TickCount >= tick) Announce();
            if (_live) _reveal.Tick(Server.CurrentTime);
            ShopTick();
            if (Server.TickCount%2==0) Retire(false);
            try { _festival?.Tick(); TickModules(); _festival?.Display(Decoration, _nativeHud, _battleHud.Visible); }
            catch(Exception ex) { EndFestival(); AbortGroup(ex); }
        });
        RegisterEventHandler<EventCsWinPanelMatch>((_, _) =>
        {
            // The native restart must not draw another group during the scoreboard.
            if (_live) StopEffects();
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnMapEnd>(StopEffects);
        AddCommand("css_chaosinfo","查看当前规则轮盘效果",Info);
    }

    public override void Unload(bool hotReload)
    {
        _prepareStop.Cancel();
        try { StopEffects(); } finally { _inventory.Shutdown(); CaorenCupGameModeRegistry.Unregister(this); }
    }

    GameModeResult ICaorenCupGameModeOptionsProvider.ParseOptions(IReadOnlyList<string> args,
        out IReadOnlyDictionary<string, string> options) => ParseOptions(args, out options);

    internal static GameModeResult ParseOptions(IReadOnlyList<string> args, out IReadOnlyDictionary<string, string> options)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        options = values;
        if (args.Count != 2) return GameModeResult.Fail("用法：/chaos interval <1–5> 或 /chaos preset <预设名>。");
        var option = args[0].ToLowerInvariant();
        if (option == "preset" && ChaosRules.Current.Presets.TryGetValue(args[1], out var weights))
            values["css_chaos_weights"] = string.Join(".", weights);
        else if (option is "interval" or "weights" or "recent" or "games" or "mods")
            values["css_chaos_" + option] = args[1];
        else return GameModeResult.Fail("可设置 interval、preset、weights、recent、games、mods。");
        try
        {
            ChaosOptions.Parse(new(), values);
            return GameModeCvarValidator.Validate(Mode, values, webSource: false);
        }
        catch (InvalidDataException error) { return GameModeResult.Fail(error.Message); }
    }

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        using var frame = new FrameSample("validate");
        try
        {
            var options = ChaosOptions.Parse(ChaosSettings.Read(ModuleDirectory), request.Overrides);
            _interval = options.Interval;
            _settings = options.Settings;
            var existing = ChaosRules.Current.SupportedEffects(ReadCatalog());
            var enabled = existing.Rules.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
            var requested = _settings.Modifiers ?? ChaosRules.Current.Modifiers.Select(m => m.Id).ToArray();
            _settings = _settings with { Modifiers = requested.Where(enabled.Contains).ToArray() };
            _draft = new(_settings, Random.Shared);
            _pool = new ChaosPool
            {
                Schema = 1, MapTags = existing.MapTags,
                Rules = [.. ChaosRules.Current.Games.Where(g => _draft.Allowed(g.Id)).Select(Card),
                    .. ChaosRules.Current.Modifiers.Where(m => _draft.Allowed(m.Id)).Select(Card)]
            };
            if (!CaorenCupNativeEngine.Available && OperatingSystem.IsLinux())
            {
                try { CaorenCupNativeEngine.Initialize(Path.Combine(ModuleDirectory, "..", "CaorenCupGamemode_Random")); }
                catch (Exception error) { Logger.LogWarning(error, "轮盘原生接口不可用，将排除依赖项。"); }
            }
            _historyRules = new Dictionary<string,string>
            {
                ["轮换设置"] = new ChaosOptions(_settings, _interval).Summary(),
                ["开局玩法池"] = string.Join("、", _pool.Rules.Where(r => r.Id.StartsWith('F')).Select(r=>r.Id)),
                ["开局修改池"] = string.Join("、", _pool.Rules.Where(r => !r.Id.StartsWith('F')).Select(r=>r.Id))
            };
            return GameModeResult.Ok("轮盘规则已加载。");
        }
        catch (Exception error) { return GameModeResult.Fail($"规则轮盘无法启动：{error.Message}"); }
    }

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        StopEffects();
        _warmingUp = true;
        Logger.LogInformation("Chaos warmup started; no reveal HUD");
        return GameModeResult.Ok("轮盘准备中。");
    }

    public GameModeResult VerifyWarmup(GameModeRuntimeContext context)
    {
        using var frame = new FrameSample("verify");
        return _draft != null && _draft.CanStart(Conditions(1))
            ? GameModeResult.Ok("轮盘池与当前地图可用。")
            : GameModeResult.Fail("当前地图、人数和已加载的组件无法运行启用池中的完整玩法。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        using var frame = new FrameSample("live");
        try
        {
            var players = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV).ToArray();
            _draft = new(_settings, Random.Shared);
            _opening = OpeningRound.Take(ModuleDirectory, _pool!,
                players.Count(p => p.TeamNum == 2) >= 2 && players.Count(p => p.TeamNum == 3) >= 2,
                (item, round, showcase) => ResolveOpening(item, Conditions(round, showcase)) != null);
        }
        catch (InvalidOperationException ex) { return GameModeResult.Fail(ex.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return GameModeResult.Fail("开局安排未消费：" + error.Message);
        }
        if (_opening.Length == OpeningRound.ShowcaseRounds)
        {
            _interval = 1;
            _showcaseUndo.Add(NumericCvar.Set("mp_match_can_clinch", 0));
            _showcaseUndo.Add(NumericCvar.Set("mp_winlimit", 0));
            _showcaseUndo.Add(NumericCvar.Set("mp_halftime", 0));
            _showcaseUndo.Add(NumericCvar.Set("mp_overtime_enable", 0));
            _showcaseUndo.Add(NumericCvar.Set("mp_maxrounds", OpeningRound.ShowcaseRounds));
        }
        _showcaseUndo.Add(NumericCvar.Set("mp_buytime", RoundShop.PlayBuySeconds));
        _warmingUp = false;
        _journal.Start(CaorenCupCoreAccess.TryGet()?.GameModes.State.MatchId);
        _awards = new();
        _book.Start("chaos");
        _live=true;
        var options = new ChaosOptions(_settings, _interval);
        if (options.Custom || _opening.Length > 0)
        {
            _book.MarkCustom();
            EntertainmentNotice.Global($"本场规则轮盘使用自定义设置：{options.Summary()}。");
        }
        if (_opening.Length == OpeningRound.ShowcaseRounds)
            EntertainmentNotice.Global("全体验场：16 套玩法，共 17 回合。注意脚底连打两回合，交换大小。");
        else if (_opening.Length > 0)
            EntertainmentNotice.Global($"本场前 {_opening.Length} 个正式回合按指定顺序进行，此后恢复随机抽签。");
        Logger.LogInformation("Chaos live started");
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("规则轮盘正式开始。");
    }
    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        StopEffects();
        return GameModeResult.Ok("本模式的修改已撤销。");
    }

    private ChaosSelection? ResolveOpening(OpeningRound opening, DrawConditions env)
    {
        if (_draft == null) return null;
        if (opening.Festival > 0) return _draft.Exact($"F{opening.Festival:00}", opening.Rules, env);
        // Old short openings contained only modifiers. Add one compatible full game.
        return ChaosRules.Current.Games.Where(g => g.Rounds == 1).Select(g => _draft.Exact(g.Id, opening.Rules, env)).FirstOrDefault(s => s != null);
    }

    private static Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>? FeatureService()
    {
        var owner=CaorenCupModuleRegistry.Snapshot().FirstOrDefault(m=>m.Key=="DoubleJumpFeature")?.Owner as IServiceProvider;
        return owner?.GetService(typeof(Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>))
            as Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>;
    }
    private void BeginRound()
    {
        using var frame = new FrameSample("round");
        if (!_live) return;
        var rules=Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        if (rules==null || rules.WarmupPeriod) return;
        var round=_rounds.Start(rules.TotalRoundsPlayed+1, _opening.Length == OpeningRound.ShowcaseRounds);
        if (_opening.Length == OpeningRound.ShowcaseRounds && round == OpeningRound.ShowcaseRounds &&
            rules.TotalRoundsPlayed + 1 < round && _rotation.LastRound != round)
        {
            // A drawn timed round consumes its slot but not necessarily a native
            // round. Let the final bomb round still close the one-off showcase.
            _showcaseUndo.Add(NumericCvar.Set("mp_maxrounds", rules.TotalRoundsPlayed + 1));
        }
        bool repeated = round == _rotation.LastRound && _draft?.Current != null;
        if (!_rotation.NewRound(round, _interval, out _)) return;
        _adminRevision++;
        ClearCombatEvents();
        _journal.Begin(round);
        _inventory.NewRound();
        _announced = false;
        _nextModuleHud = 0;
        try
        {
            ClearGroup();
            var draft = _draft ?? throw new InvalidOperationException("未初始化轮盘。");
            var env = Conditions(round);
            _beforeGroup = env;
            var opening = round <= _opening.Length ? _opening[round - 1] : null;
            bool swap = !repeated && draft.SwapNext;
            var selected = repeated ? draft.Current :
                swap ? draft.Current : opening != null ? ResolveOpening(opening, env) : draft.Next(env);
            if (selected == null && draft.Pending != null && opening == null)
            {
                draft.Cancel();
                selected = draft.Next(env);
                EntertainmentNotice.Global(selected == null ? "指定组因条件变化失效，当前无可用玩法。"
                    : ReferenceEquals(selected, draft.Current) ? "指定组因条件变化失效，本回合继续当前组。"
                    : "指定组因条件变化失效，本回合已重新抽取。");
            }
            if (selected == null) throw new InvalidOperationException("当前条件下没有合法的完整玩法。");
            _swapReveal = swap;
            _newGroup = !ReferenceEquals(selected, draft.Current) || swap;
            if (_newGroup) _manual.Clear();
            Install(selected, swap, repeated);
            if (!repeated) draft.Commit(selected, opening == null ? _interval : 1, env);
            int span = selected.Number == 5 ? 2 : opening != null ? 1 : _interval;
            _notice = $"{selected.Label} · {selected.Total} 分 · " +
                (swap ? "第二回合交换身份" : $"本组 {span} 回合") + "：" + string.Join(" ＋ ", _active.Select(x => x.Name));
        }
        catch (Exception error) { AbortGroup(error); }
    }

    private void AbortGroup(Exception ex) {
        _clockRunning=false; _notice="本组已停用："+ex.Message;
        try { ClearGroup(); } catch(Exception clean) { _live=false; _notice+="；撤销失败："+clean.Message; }
        ChaosChat.Global(_notice);
    }
    private void Announce(bool freezeEnded = false)
    {
        using var frame = new FrameSample("reveal");
        if (!freezeEnded && CaorenCupFirstRoundGuideAccess.TryGet()?.HoldsRoundPresentation("chaos") == true) return;
        _announceAfterTick = null;
        if (!_live || _announced || _rotation.LastRound<1) return;
        _announced=true;
        if (_active.Count == 0)
        {
            _shop.Reveal(Server.CurrentTime);
            ChaosChat.Global("规则轮盘｜"+_notice);
            return;
        }
        if (!_newGroup || _pool == null) return;
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        var now = Server.CurrentTime;
        var freeze = !freezeEnded && rules is { FreezePeriod: true }
            ? Math.Max(0f, rules.RoundStartTime - now)
            : 0f;
        _reveal.Start(_active, _pool.Rules, now, freeze, Random.Shared, _swapReveal);
    }
    private void AnnounceDetails(IReadOnlyList<ChaosRule> group)
    {
        if (!_shopping || !ReferenceEquals(group, _active)) return;
        _shop.Reveal(Server.CurrentTime);
        if (!_inPlay && _shop.Deadline is { } deadline) FreezeDeadline(deadline);
        _festival?.Revealed();
        ChaosChat.Global("规则轮盘｜"+_notice);
        _visuals?.Reveal();
        foreach (var r in group) ChaosChat.Global(r.Name+"："+r.Description);
        if (!_inPlay && _draft?.Current is { } current)
        {
            foreach (var player in Utilities.GetPlayers().Where(p => p.IsValid && !p.IsBot && p.TeamNum is 2 or 3))
            {
                if (!GuideTips.Remember(player, "chaos", current.Game.Id)) continue;
                string goal = current.Game.Win switch
                {
                    "points" => "限时团队积分", "kills" => "限时团队击杀",
                    "freeze" => "全冻即败，到时比未冻结人数", _ => "T 安包，CT 阻止或拆包"
                };
                var keys = RandomSkillKeyDirectory.Read(player.SteamID);
                string action = current.Number switch
                {
                    14 => $"投出诱饵弹，生效后按 {keys.Label(1)} 传送。",
                    15 => $"{keys.Label(1)} 预览或放置，{keys.Label(2)} 切换，{keys.Label(3)} 取消。",
                    29 => $"{keys.Label(1)}、{keys.Label(2)}、{keys.Label(3)} 作答，不答不罚。",
                    40 => "按住检视暂停扫描。",
                    27 => "跳跃悬停，蹲下俯冲。",
                    _ => current.Game.Hint
                };
                ChaosChat.Reply(player, $"{current.Game.Name} · {goal}。{action}");
            }
        }
    }
    internal static void UndoAll(List<Action> undo)
    {
        List<Exception>? errors=null;
        for(int i=undo.Count-1;i>=0;i--) {
            try { undo[i](); undo.RemoveAt(i); }
            catch(Exception e) { (errors??=[]).Add(e); }
        }
        if(errors!=null) throw new AggregateException("部分效果尚未撤销，可重试停止。",errors);
    }
    private void EndVisuals()
    {
        _visuals?.Close();
        _visuals = null;
    }

    private void ClearGroup()
    {
        try { CloseModules(); }
        finally
        {
            try { EndFestival(); }
            finally { EndVisuals(); }
        }
        _reveal.Cancel();
        _active=[]; _clockRunning=false;
    }
    private void StopEffects()
    {
        using var frame = new FrameSample("stop");
        EndShop();
        _reveal.Cancel();
        try { _hud.Remove(); } catch (Exception ex) { LogHudError(ex.Message); }
        _warmingUp = false;
        _announceAfterTick = null;
        _newGroup=false;
        _roles.Clear();
        _manual.Clear();
        _opening = [];
        _draft?.Reset();
        ClearGroup(); UndoAll(_showcaseUndo); Retire(true);
        ClearCombatEvents();
        _journal.Stop();
        _book.Stop();
        _live=false; _inventory.EndRound(); _inventory.Loans.Flush(); _rotation.Reset(); _rounds.Reset(); _notice=""; _announced=false;
    }
    private void Info(CCSPlayerController? p,CommandInfo info) => ShowCurrent(p);

    private void ShowCurrent(CCSPlayerController? p)
    {
        if (_live && (_reveal.Waiting || (_newGroup && !_announced))) { ChaosChat.Reply(p,"规则轮盘正在揭晓，停定后将公布详细词条。"); return; }
        ChaosChat.Reply(p,_live?$"规则轮盘第 {_rotation.LastRound} 回合｜"+_notice:"规则轮盘未在进行。");
        foreach(var r in _active) ChaosChat.Reply(p,r.Name+"："+r.Description);
    }
}

// Some dedicated hosts do not advance m_totalRoundsPlayed for bot-only rounds.
// Consume a scored round_end only once, at the next non-warmup start, not at round freeze end.
public sealed class CompletedRounds
{
    internal static bool Counts(int winner,int reason,bool settled) =>
        winner is 2 or 3 || settled && winner==1 && reason==(int)CounterStrikeSharp.API.Modules.Entities.Constants.RoundEndReason.RoundDraw;
    private int _observed, _current;
    private bool _scored;
    public void Scored() { if(_current>0)_scored=true; }
    public int Start(int observed, bool showcase = false) {
        // The itinerary follows actual round_end events, not a score counter
        // that can be corrected at the next native bomb round.
        if (showcase)
        {
            if (_current == 0) _current = 1;
            else if (_scored) _current++;
            _scored = false;
            return _current;
        }
        if(_current==0 || observed<_observed) _current=Math.Max(1,observed);
        else if(_scored) _current=Math.Max(_current+1,observed);
        else _current=Math.Max(_current,observed);
        _observed=observed; _scored=false; return _current;
    }
    public void Reset(){_observed=_current=0;_scored=false;}
}

public sealed class ChaosRotation
{
    public int LastRound { get; private set; }
    private int _block=-1;
    private int _first;
    private enum Phase { Closed, Prepared, Shopping, Playing }
    private Phase _phase;
    internal bool Open => _phase != Phase.Closed;

    internal bool TryOpenShop()
    {
        if (_phase != Phase.Prepared) return false;
        _phase = Phase.Shopping;
        return true;
    }

    internal bool TryStartPlay()
    {
        if (_phase != Phase.Shopping) return false;
        _phase = Phase.Playing;
        return true;
    }

    public void RoundEnded() => _phase = Phase.Closed;
    public bool NewRound(int number,int interval,out bool replace)
    {
        replace=false;
        if (number<1 || interval<1) return false;
        // After a real, unscored round_end, restart the retained group's clocks once.
        // A duplicate prestart/start without an intervening end is still a no-op.
        if (number == LastRound && Open) return false;
        _phase = Phase.Prepared;
        if (number==LastRound) return true;
        if(LastRound==0 || number<_first) _first=number;
        int next=(number-_first)/interval;
        replace=next!=_block || number<LastRound;
        _block=next; LastRound=number; return true;
    }
    public void Reset() { _block=-1; LastRound=0; _phase = Phase.Closed; }
}
