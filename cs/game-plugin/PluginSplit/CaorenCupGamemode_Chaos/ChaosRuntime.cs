using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin : ICaorenCupPlayerEffectsSource
{
    private ChaosDraft? _draft;
    private ChaosSettings _settings = new();
    private ChaosContext? _context;
    private ChaosRoundModule[] _modules = [];
    private readonly Dictionary<uint, int> _usedJumps = [];
    private readonly RouletteHud _battleHud = new();
    private double _nextModuleHud;
    private float _nextFallback;
    private DrawConditions? _beforeGroup;
    private int Game => _draft?.Current?.Number ?? 0;
    private bool NoShop => Game is 1 or 12 or 17 or 23 or 26 or 28 or 32 or 33 or 36 or 42;
    private bool Settled => _festival?.Settled == true || _modules.Any(m => m.Settled);

    private DrawConditions Conditions(int round, bool showcase = false)
    {
        var players = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV && p.TeamNum is 2 or 3).ToArray();
        bool bomb = Utilities.FindAllEntitiesByDesignerName<CBombTarget>("func_bomb_target").Any();
        bool shop = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("func_buyzone").Any() && NumericCvar.Read("mp_buytime") > 0;
        bool space = _settings.Space ?? (_mapData.Navigation.Length != 0 || _mapData.Spawns.Length != 0);
        var features = FeatureService();
        bool head = features?.Invoke("head", new Dictionary<string, decimal> { ["scale"] = 1.5m }, true) != null;
        return new(bomb, space, shop, NumericCvar.Read("mp_friendlyfire") > 0 &&
            players.Count(p => p.TeamNum == 2) >= 2 && players.Count(p => p.TeamNum == 3) >= 2, CanSwap(round, players, showcase),
            _mapData.Spawns.Length != 0, _mapData.Navigation.Length != 0,
            CaorenCupNativeEngine.Available, CaorenCupPlayerEffectsAccess.ConsumerAvailable && features != null,
            head, _inventory.Available("restrict"));
    }

    internal static ChaosRule Card(ChaosRules.Modifier modifier) => new()
    {
        Id = modifier.Id, Name = modifier.Name, Impact = modifier.Impact, Family = modifier.Id,
        Category = modifier.Category, Description = modifier.Description, Summary = modifier.Hint, Enabled = true
    };

    internal static ChaosRule Card(ChaosRules.Game game) => new()
    {
        Id = game.Id, Name = game.Name, Family = "完整玩法", Category = "规则", Enabled = true,
        Impact = 0, Summary = game.Hint, Description = game.CarnivalSeconds is { } seconds
            ? $"狂欢 {seconds} 秒，归位后爆破。{game.Description}"
            : game.DurationSeconds is { } duration && !game.Description.StartsWith($"{duration}秒", StringComparison.Ordinal)
                ? $"限时 {duration} 秒。{game.Description}" : game.Description
    };

    private void Install(ChaosSelection pick, bool swap, bool repeated)
    {
        var rules = ChaosRules.Current;
        var game = pick.Number;
        var modifiers = pick.Items.ToHashSet(StringComparer.Ordinal);
        var context = _context = new(pick, _inventory, _undo, FeatureService(), _manual);
        _active = [Card(pick.Game), .. pick.Items.Select(id => Card(rules.Modifiers.Single(m => m.Id == id)))];
        if (game <= 16) StartFestival(game, swap, repeated, modifiers, context);
        _modules = Modules(pick, context, modifiers);
        context.Carnival = _festival?.IsCarnival == true;
        var previousBan = _inventory.FestivalBan;
        _inventory.FestivalBan = (player, def) => previousBan?.Invoke(player, def) == true ||
            _modules.Any(m => m.Ban(player, (ushort)def));
        foreach (var module in _modules) module.Prepare();
        CaorenCupPlayerEffectsAccess.BeginRound(this);
        _visuals = ChaosVisualRound.Begin(_active, revealed: !_newGroup);
    }

    internal static ChaosRoundModule[] Modules(ChaosSelection pick, ChaosContext context, IReadOnlySet<string> modifiers)
    {
        var game = pick.Number;
        var modules = new List<ChaosRoundModule>();
        if (pick.Game.Win is "kills" or "points" && game > 16) modules.Add(new ArenaRound(game, context));
        if (game is 18 or 26 or 30 or 31 or 32 or 39) modules.Add(new MovementRound(game, context));
        else if (game > 16 && pick.Game.Win == "bomb") modules.Add(new BombRound(game, context));
        if (modifiers.Count != 0) modules.Add(new ModifierRound(game, context, modifiers));
        return modules.ToArray();
    }

    private void StartModules()
    {
        if (_context is not { Started: false } context) return;
        context.Start();
        var rules = Utilities.GetGameRules();
        var limit = (int)NumericCvar.Read("mp_maxrounds");
        if (NumericCvar.Read("mp_halftime") > 0 && limit > 0 && rules != null)
        {
            int overtime = NumericCvar.Read("mp_overtime_enable") > 0 ? (int)NumericCvar.Read("mp_overtime_maxrounds") : 0;
            context.Swapped = ChaosAwards.SideChanged(rules.TotalRoundsPlayed, limit, overtime);
        }
        context.Evidence.Carnival = context.Carnival;
        context.Evidence.Start(Utilities.GetPlayers());
        foreach (var module in _modules) module.Start();
    }

    private void TickModules()
    {
        if (_context is not { } context || !context.Advance()) return;
        context.Carnival = _festival?.IsCarnival == true;
        if (_festival?.Recalling == true) { UpdateBattleHud(context); return; }
        if (context.Playing && !Settled) context.Evidence.Sample(context.Time, context.Carnival);
        foreach (var module in _modules)
        {
            if (!ReferenceEquals(_context, context)) return;
            if (Settled && !module.Settled) continue;
            module.Tick();
        }
        if (!ReferenceEquals(_context, context)) return;
        if (Settled) context.Playing = false;
        context.Projectiles.Tick();
        UpdateBattleHud(context);
    }

    private bool InspectRules(CCSPlayerController player, bool held)
    {
        if (held && (_context?.Playing != true || _reveal.Visible || Settled || !player.PawnIsAlive)) return false;
        return _battleHud.Inspect(player, held);
    }

    private void UpdateBattleHud(ChaosContext context)
    {
        if (Settled) { _battleHud.Close(); return; }
        float now = Server.CurrentTime;
        if (!_announced || _reveal.Visible || now < _nextModuleHud || _active.Count == 0) return;
        _nextModuleHud = now + .15;
        bool fallbackDue = now >= _nextFallback;
        if (fallbackDue) _nextFallback = now + .45f;
        var guide = CaorenCupFirstRoundGuideAccess.TryGet();
        _battleHud.Open(_active);
        foreach (var p in Utilities.GetPlayers())
        {
            if (!p.IsValid || p.IsBot || p.IsHLTV || p.SteamID == 0) continue;
            bool reading = ChaosRevealHud.HideFor(guide?.ViewFor(p.SteamID));
            bool native = _nativeHud.Contains(p.EntityHandle.Raw);
            if (reading || native) _battleHud.Forget(p);
            if (reading) continue;
            var frame = new RouletteFrame();
            bool personal = p.PawnIsAlive && p.TeamNum is 2 or 3;
            if (context.Playing)
            {
                _festival?.Present(p, frame, personal);
                foreach (var module in _modules)
                    if (personal || module is ArenaRound) module.Present(p, frame);
            }
            else frame.Phase = "准备阶段";
            if (!personal) frame.HidePersonal();
            if (!native && _battleHud.Paint(p, frame)) continue;
            if (_festival == null && context.Playing && fallbackDue)
                p.PrintToCenter(string.Join(" · ", new[] { frame.Phase, frame.Left, frame.Right, frame.Alert(0) }
                    .Where(s => s.Length > 0)));
        }
    }

    private void FinishModules(int winner)
    {
        if (_context is not { } context) return;
        context.Playing = false;
        SubmitChaos(context, winner);
    }

    private void CloseModules()
    {
        CaorenCupPlayerEffectsAccess.Withdraw(this);
        var old = _context;
        _context = null;
        _beforeGroup = null;
        _battleHud.Close();
        _nextModuleHud = 0;
        _nextFallback = 0;
        _usedJumps.Clear();
        if (old != null)
        {
            old.Playing = false;
            _undo.Add(old.Projectiles.Clear);
        }
        foreach (var module in _modules) _undo.Add(module.Dispose);
        _modules = [];
        _inventory.FestivalBan = null;
        UndoAll(_undo);
    }

    private void Relay(GameEvent ev)
    {
        if (_context == null || Settled) return;
        try
        {
            if (_context.Playing && _festival?.Recalling != true)
            {
                _context.Evidence.Time = _context.Time;
                _context.Evidence.Action(ev);
                if (ev is EventPlayerSpawn { Userid: { IsValid: true } joined } && !_context.Carnival)
                    _context.Honor.Reinforcement(joined.TeamNum, joined.SteamID.ToString());
            }
            foreach (var module in _modules) module.Event(ev);
            if (!CanCredit || _context == null) return;
            switch (ev)
            {
                case EventBombPlanted plant: _context.Honor.Objective("plant", plant.Userid); break;
                case EventBombDefused defuse: _context.Honor.Objective("defuse", defuse.Userid); break;
                case EventBombExploded: _context.Honor.Objective("explode", null); break;
            }
        }
        catch (Exception error) { AbortGroup(error); }
    }

    private void Bind<T>() where T : GameEvent =>
        RegisterEventHandler<T>((ev, _) => { Relay(ev); return HookResult.Continue; }, HookMode.Pre);

    private void RegisterModules()
    {
        Bind<EventWeaponFire>();
        Bind<EventPlayerHurt>();
        Bind<EventPlayerJump>();
        Bind<EventGrenadeThrown>();
        Bind<EventBulletImpact>();
        Bind<EventDecoyStarted>();
        Bind<EventSmokegrenadeDetonate>();
        Bind<EventHegrenadeDetonate>();
        Bind<EventInfernoStartburn>();
        Bind<EventInfernoExpire>();
        Bind<EventBombPlanted>();
        Bind<EventBombBegindefuse>();
        Bind<EventBombAbortdefuse>();
        Bind<EventBombDefused>();
        Bind<EventBombExploded>();
        Bind<EventItemPurchase>();
        Bind<EventItemPickup>();
        Bind<EventPlayerFootstep>();
        RegisterListener<Listeners.OnEntityCreated>(entity =>
        {
            foreach (var module in _modules) module.Created(entity);
        });
        RegisterListener<Listeners.CheckTransmit>(list =>
        {
            foreach (var module in _modules) module.Transmit(list);
        });
        AddCommand("css_chaosnext", "查看、指定、取消、重复、重抽或临时禁用下一组轮盘", NextCommand);
    }

    public CaorenCupPlayerEffects? GetEffects(CCSPlayerController player)
    {
        if (_context == null || !player.IsValid || !player.PawnIsAlive) return null;
        CaorenCupPlayerEffects? result = null;
        foreach (var module in _modules)
        {
            if (module.Effects(player) is not { } effect) continue;
            result = result == null ? effect : result with
            {
                ExtraJumps = Math.Max(result.ExtraJumps, effect.ExtraJumps),
                SwitchSpeedPercent = result.SwitchSpeedPercent * effect.SwitchSpeedPercent / 100,
                FireSpeedPercent = result.FireSpeedPercent * effect.FireSpeedPercent / 100,
                MovePenaltyMultiplier = Math.Min(result.MovePenaltyMultiplier, effect.MovePenaltyMultiplier),
                RecoilMultiplier = Math.Min(result.RecoilMultiplier, effect.RecoilMultiplier),
                AirPenaltyMultiplier = Math.Min(result.AirPenaltyMultiplier, effect.AirPenaltyMultiplier),
                NoSpread = result.NoSpread || effect.NoSpread,
                FireScale = result.FireScale * effect.FireScale
            };
        }
        return result == null ? null : result with
        {
            Identity = ParticipantId(player), Round = _journal.Current.Attempt,
            ExtraJumpsUsed = _usedJumps.GetValueOrDefault(player.PlayerPawn.Raw)
        };
    }

    public void ReportExtraJumpsUsed(CCSPlayerController player, int used)
    {
        if (_context != null) _usedJumps[player.PlayerPawn.Raw] = used;
    }

    public void ApplyTagging(CCSPlayerController player, Func<float, float> adjust)
    {
        if (player.PlayerPawn.Value is { IsValid: true } pawn)
            CaorenCupPlayerMovement.SetMultiplier(pawn, adjust(pawn.VelocityModifier));
    }
}
