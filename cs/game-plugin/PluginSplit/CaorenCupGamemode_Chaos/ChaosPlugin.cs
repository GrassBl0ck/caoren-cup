using System.Globalization;
using Microsoft.Extensions.Logging;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Commands;

namespace CaorenCup.Gamemodes.Chaos;

public sealed class ChaosPlugin : BasePlugin, ICaorenCupGameModeProvider, ICaorenCupGameModeOptionsProvider
{
    public override string ModuleName => "CaorenCup 规则轮盘";
    public override string ModuleVersion => "2.7.0";
    public readonly FakeConVar<int> Interval = new("css_chaos_interval","轮盘每组持续的正式回合数",1);
    public readonly FakeConVar<int> Budget = new("css_chaos_budget","每组影响力预算",7);
    public readonly FakeConVar<string> CountRange = new("css_chaos_count", "每组修改数量：最少-最多，或 auto", ChaosCountRange.Automatic);
    public GameModeDescriptor Descriptor => Mode;
    private static readonly GameModeDescriptor Mode = new("chaos", "规则轮盘", "CaorenCupGamemode_Chaos", [], null, GameModeDefaults.WarmupSeconds, [
        new("mp_freezetime", GameModeCvarType.Integer, "15", "15", "15", WebEditable: false, GameEditable: false),
        new("css_chaos_interval",GameModeCvarType.Integer,"1","1","30"),
        new("css_chaos_budget",GameModeCvarType.Integer,"7","1"),
        new("css_chaos_count", GameModeCvarType.Text, ChaosCountRange.Automatic, WebEditable: false) ]);
    private readonly RoundInventory _inventory = new();
    private int? _announceAfterTick;
    private readonly ChaosRevealHud _hud = new();
    private readonly ChaosReveal _reveal;
    private bool _newGroup;
    private ChaosVisualRound? _visuals;
    public ChaosPlugin()
    {
        _reveal = new(_hud, AnnounceDetails, LogHudError);
    }
    private static void LogHudError(string message) => Console.Error.WriteLine("[草台杯] 轮盘 HUD：" + message);
    private ChaosPool? _pool;
    private bool _live;
    private bool _warmingUp;
    private int _interval=1, _budget=7;
    private ChaosCountRange? _countRange;
    private readonly ChaosRotation _rotation=new();
    private readonly CompletedRounds _rounds=new();
    private readonly List<Action> _undo=[];
    private readonly HashSet<string> _previous=[];
    private IReadOnlyList<ChaosRule> _active=[];
    private string _notice="";
    private bool _announced;
    private bool _clockRunning;
    private readonly List<StageClock> _cycles=[];
    private HashSet<string> _tags=[];
    private string _map="";

    public override void Load(bool hotReload)
    {
        RegisterEventHandler<EventPlayerDisconnect>((e, _) => {
            if (_warmingUp || _live)
                Logger.LogInformation("Chaos disconnect: phase={Phase}, round={Round}, reason={Reason}",
                    _warmingUp ? "warmup" : "live", _rotation.LastRound, e.Reason);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerSpawn>((e, _) => { _visuals?.Spawn(e.Userid); return HookResult.Continue; });
        _inventory.Init(this);
        CaorenCupGameModeRegistry.Register(this);
        RegisterEventHandler<EventRoundPrestart>((_,_) => { BeginRound(); return HookResult.Continue; },HookMode.Pre);
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            BeginRound();
            if (_live)
            {
                _inventory.FreezeOrSpawn();
                _announceAfterTick = Server.TickCount + 1;
            }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundFreezeEnd>((_, _) =>
        {
            if (_announceAfterTick.HasValue) Announce(freezeEnded: true);
            _reveal.EndFreeze();
            _clockRunning = _live;
            foreach (var clock in _cycles) clock.Start();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((e,_) => {
            _announceAfterTick = null;
            _reveal.EndFreeze();
            if (_live)
            {
                _rotation.RoundEnded();
                if (e.Winner is 2 or 3) _rounds.Scored();
            }
            EndVisuals();
            _clockRunning=false; _inventory.EndRound(); return HookResult.Continue;
        });
        RegisterListener<Listeners.OnTick>(() =>
        {
            if (_announceAfterTick is { } tick && Server.TickCount >= tick) Announce();
            if (_live) _reveal.Tick(Server.CurrentTime);
            TickCycles();
        });
        RegisterListener<Listeners.OnMapEnd>(StopEffects);
        AddCommand("css_chaosinfo","查看当前规则轮盘效果",Info);
    }

    public override void Unload(bool hotReload)
    {
        try { StopEffects(); } finally { _inventory.Shutdown(); CaorenCupGameModeRegistry.Unregister(this); }
    }

    GameModeResult ICaorenCupGameModeOptionsProvider.ParseOptions(IReadOnlyList<string> args,
        out IReadOnlyDictionary<string, string> options) => ParseOptions(args, out options);

    internal static GameModeResult ParseOptions(IReadOnlyList<string> args, out IReadOnlyDictionary<string, string> options)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        options = values;
        if (args.Count != 2) return GameModeResult.Fail("参数格式错误，请用 /chaos 查看用法。");
        if (args[0].Equals("interval", StringComparison.OrdinalIgnoreCase))
            values["css_chaos_interval"] = args[1];
        else
        {
            if (!ChaosCountRange.TryParse(args[1], out _))
                return GameModeResult.Fail("BUFF 数写作 最低-最高（例如 2-5），或填 auto。");
            values["css_chaos_budget"] = args[0];
            values["css_chaos_count"] = args[1].ToLowerInvariant();
        }
        return GameModeCvarValidator.Validate(Mode, values, webSource: false);
    }

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        try {
            var pool=ChaosPool.Read(Path.Combine(ModuleDirectory,"chaos-pool.json"));
            _map=request.MapName ?? Server.MapName;
            _budget=Requested("css_chaos_budget",Budget.Value); _interval=Requested("css_chaos_interval",1);
            int Requested(string key,int fallback) => request.Overrides.TryGetValue(key,out var value)
                ? int.Parse(value,CultureInfo.InvariantCulture) : fallback;
            if (_budget < 1 || _interval is <1 or >30) return GameModeResult.Fail("预算须为正整数，周期须在 1–30 回合内。");
            var countText = request.Overrides.GetValueOrDefault("css_chaos_count", ChaosCountRange.Automatic);
            if (!ChaosCountRange.TryParse(countText, out _countRange))
                return GameModeResult.Fail("修改数量须写作 最少-最多（例如 2-5），或设为 auto 按预算抽取。");
            _pool=pool;
            return GameModeResult.Ok("轮盘池和参数已载入。");
        } catch(Exception e) { return GameModeResult.Fail($"规则轮盘无法启动：{e.Message}"); }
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
        if (Draw([], requireFollowingGroup: true) is not null)
            return GameModeResult.Ok("轮盘池和依赖检查通过。");
        var count = _countRange is { } range ? $"{range.Minimum}-{range.Maximum}" : "auto";
        return GameModeResult.Fail($"当前地图和能力无法组成两组不重复的轮盘修改（总影响力 {_budget}，数量 {count}）。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        _warmingUp = false;
        _live=true;
        Logger.LogInformation("Chaos live started");
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("规则轮盘正式开始。");
    }
    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        StopEffects();
        return GameModeResult.Ok("本模式的修改已撤销。");
    }

    private void RefreshTags()
    {
        _tags=_pool!.MapTags.GetValueOrDefault(_map,[]).ToHashSet(StringComparer.Ordinal);
        if(Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("func_buyzone").Any() &&
           NumericCvar.Read("mp_buytime")>0) {
            _tags.Add("shop");
            if(NumericCvar.Read("mp_free_armor")==0) _tags.Add("buyArmor");
            if(NumericCvar.Read("mp_buy_allow_grenades")>0) _tags.UnionWith(["grenades","smoke","he","fire"]);
            if(NumericCvar.Read("mp_weapons_allow_zeus")!=0) _tags.Add("taser");
        }
        if(NumericCvar.Read("mp_friendlyfire")>0) _tags.Add("friendlyDamage");
        if(Utilities.GetPlayers().Count(p=>p.IsValid && p.TeamNum==2)>=2 || Utilities.GetPlayers().Count(p=>p.IsValid && p.TeamNum==3)>=2) _tags.Add("revivePossible");
        if (Utilities.FindAllEntitiesByDesignerName<CBombTarget>("func_bomb_target").Any()) _tags.Add("bomb");
    }
    private IReadOnlyList<ChaosRule>? Draw(HashSet<string> previous, bool requireFollowingGroup=false)
    {
        if (_pool==null) return null;
        RefreshTags();
        var potential=_tags.Concat(_pool.Rules.Where(r=>r.Enabled).SelectMany(r=>r.Supplies)).ToHashSet();
        var valid=_pool.Rules.Where(r=>r.Enabled && r.Requires.All(potential.Contains)
            && (r.Cycle.Length>0 || r.Effects.Any(e=>e.Kind!="cvar" || e.Values.Any(kv=>NumericCvar.Read(kv.Key)!=kv.Value)))
            && r.Effects.Concat(r.Cycle.SelectMany(s=>s.Effects.Concat(s.OnElapsed))).All(e => Available(r.Id, e))).Select(r=>r.Id).ToHashSet();
        return _pool.Draw(_budget,previous,r=>valid.Contains(r.Id),Random.Shared,_tags,requireFollowingGroup,_countRange);
    }
    private static Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>? FeatureService()
    {
        var owner=CaorenCupModuleRegistry.Snapshot().FirstOrDefault(m=>m.Key=="DoubleJumpFeature")?.Owner as IServiceProvider;
        return owner?.GetService(typeof(Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>))
            as Func<string,IReadOnlyDictionary<string,decimal>,bool,Action?>;
    }
    private bool Available(string ruleId, ChaosEffect effect)
    {
        if (effect.Kind is "plant" or "firearea")
            return EnvironmentCvars(effect).All(pair => NumericCvar.Available(pair.Key, pair.Value));
        if (_inventory.Handles(effect.Kind)) return _inventory.Available(effect.Kind);
        if (effect.Kind == "cvar")
            return effect.Values.All(pair => NumericCvar.Available(pair.Key, pair.Value));
        return FeatureService()?.Invoke(effect.ServiceKey(ruleId), effect.Values, true) != null;
    }

    private void BeginRound()
    {
        if (!_live) return;
        var rules=Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        if (rules==null || rules.WarmupPeriod) return;
        var round=_rounds.Start(rules.TotalRoundsPlayed+1);
        if (!_rotation.NewRound(round,_interval,out bool replace)) return;
        EndVisuals();
        _reveal.FinishWithoutHud();
        _newGroup = false;
        _inventory.NewRound();
        _announced=false;
        _clockRunning=false;
        if (!replace) {
            try {
                foreach(var clock in _cycles) clock.Reset();
                _visuals = ChaosVisualRound.Begin(_active, revealed: true);
            }
            catch(Exception ex){ AbortGroup(ex); }
            return;
        }
        try {
            ClearGroup();
            var chosen=Draw(_previous);
            if (chosen==null) { _previous.Clear(); _notice=$"无法抽出符合 {_budget} 点影响力及数量设置的修改，本周期使用基础规则。"; return; }
            foreach(var rule in chosen) {
                ApplyEffects(rule.Id, rule.Effects, _undo);
                if(rule.Cycle.Length==0) continue;
                var clock=new StageClock(this,rule);
                _cycles.Add(clock); _undo.Add(clock.Release); clock.Reset();
            }
            _newGroup = true;
            _active=chosen; _previous.Clear(); _previous.UnionWith(chosen.Select(x=>x.Id));
            _visuals = ChaosVisualRound.Begin(_active, revealed: false);
            _notice=$"本组持续 {_interval} 回合，影响力 {chosen.Sum(r=>r.Impact)}/{_budget}，共 {chosen.Count} 项："+string.Join(" ＋ ",chosen.Select(x=>x.Name));
        } catch(Exception e) {
            _notice=$"本组未生效：{e.Message}";
            try { ClearGroup(); _previous.Clear(); }
            catch (Exception cleanup) { _live=false; _notice+="；撤销未完成，已暂停轮换："+cleanup.Message; }
            Console.Error.WriteLine("[草台杯] "+_notice);
        }
    }
    private static Dictionary<string,decimal> EnvironmentCvars(ChaosEffect e) => e.Kind=="plant" ?
        new(){["mp_plant_c4_anywhere"]=1,["mp_c4timer"]=e.Values["fuse"]} :
        new(){["inferno_max_range"]=NumericCvar.Read("inferno_max_range")*e.Values["range"],
              ["inferno_max_range_ct"]=NumericCvar.Read("inferno_max_range_ct")*e.Values["range"],
              ["inferno_damage"]=NumericCvar.Read("inferno_damage")*e.Values["damage"]};
    private void ApplyEffects(string ruleId, IEnumerable<ChaosEffect> effects, List<Action> undo)
    {
        foreach (var effect in effects) {
            if(_inventory.Handles(effect.Kind)) undo.Add(_inventory.Apply(effect.Kind,(int)effect.Values["value"]));
            else if(effect.Kind is "cvar" or "plant" or "firearea") {
                var entries=effect.Kind=="cvar"?effect.Values:EnvironmentCvars(effect);
                foreach(var pair in entries) undo.Add(NumericCvar.Set(pair.Key,pair.Value));
            } else {
                var action=FeatureService()?.Invoke(effect.ServiceKey(ruleId), effect.Values, false)
                    ?? throw new InvalidOperationException("能力未就绪："+effect.Kind);
                undo.Add(action);
            }
        }
    }
    private sealed class StageClock(ChaosPlugin host,ChaosRule rule)
    {
        private readonly List<Action> undo=[];
        private int stage;
        private float next;
        public void Reset() { Release(); stage=0; host.ApplyEffects(rule.Id, rule.Cycle[0].Effects, undo); }
        public void Start()
        {
            next=Server.CurrentTime+rule.Cycle[stage].Seconds;
            host._visuals?.Stage(rule, stage, next);
        }
        private bool warned;
        public void Tick() {
            if(Server.CurrentTime<next) {
                if(!warned && Server.CurrentTime>=next-1) {
                    warned=true; ChaosChat.Global(rule.Name+"：1 秒后"+ChaosVisualRound.Warning(rule, stage));
                }
                return;
            }
            host.ApplyEffects(rule.Id, rule.Cycle[stage].OnElapsed, undo);
            Release(); stage=(stage+1)%rule.Cycle.Length; host.ApplyEffects(rule.Id, rule.Cycle[stage].Effects, undo);
            ChaosChat.Global(rule.Name+"："+rule.Cycle[stage].Label); Start();
        }
        public void Release() { warned=false; UndoAll(undo); }
    }
    private void AbortGroup(Exception ex) {
        _clockRunning=false; _notice="本组已停用："+ex.Message;
        try { ClearGroup(); } catch(Exception clean) { _live=false; _notice+="；撤销失败："+clean.Message; }
        ChaosChat.Global(_notice);
    }
    private void TickCycles()
    {
        if(!_clockRunning || !_live || _cycles.Count==0) return;
        try { foreach(var clock in _cycles) clock.Tick(); } catch(Exception ex){ AbortGroup(ex); }
    }
    private void Announce(bool freezeEnded = false)
    {
        if (!freezeEnded && CaorenCupFirstRoundGuideAccess.TryGet()?.HoldsRoundPresentation("chaos") == true) return;
        _announceAfterTick = null;
        if (!_live || _announced || _rotation.LastRound<1) return;
        _announced=true;
        if (_active.Count == 0) { ChaosChat.Global("规则轮盘｜"+_notice); return; }
        if (!_newGroup || _pool == null) return;
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        var now = Server.CurrentTime;
        var freeze = !freezeEnded && rules is { FreezePeriod: true }
            ? Math.Max(0f, rules.RoundStartTime - now)
            : 0f;
        _reveal.Start(_active, _pool.Rules, now, freeze, Random.Shared);
    }
    private void AnnounceDetails(IReadOnlyList<ChaosRule> group)
    {
        ChaosChat.Global("规则轮盘｜"+_notice);
        _visuals?.Reveal();
        foreach (var r in group) ChaosChat.Global(r.Name+"："+r.Description);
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
        EndVisuals();
        _reveal.Cancel();
        UndoAll(_undo);
        _active=[]; _cycles.Clear(); _clockRunning=false;
    }
    private void StopEffects()
    {
        _reveal.Cancel();
        try { _hud.Remove(); } catch (Exception ex) { LogHudError(ex.Message); }
        _warmingUp = false;
        _announceAfterTick = null;
        _newGroup=false;
        _live=false; _inventory.EndRound(); ClearGroup(); _rotation.Reset(); _rounds.Reset(); _previous.Clear(); _notice=""; _announced=false;
    }
    private void Info(CCSPlayerController? p,CommandInfo info)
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
    private int _observed, _current;
    private bool _scored;
    public void Scored() { if(_current>0)_scored=true; }
    public int Start(int observed) {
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
    private bool _ended;
    public void RoundEnded() => _ended = true;
    public bool NewRound(int number,int interval,out bool replace)
    {
        replace=false;
        if (number<1 || interval<1) return false;
        // After a real, unscored round_end, restart the retained group's clocks once.
        // A duplicate prestart/start without an intervening end is still a no-op.
        if (number==LastRound && !_ended) return false;
        _ended=false;
        if (number==LastRound) return true;
        if(LastRound==0 || number<_first) _first=number;
        int next=(number-_first)/interval;
        replace=next!=_block || number<LastRound;
        _block=next; LastRound=number; return true;
    }
    public void Reset() { _block=-1; LastRound=0; _ended=false; }
}
