using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Chaos;

// One owner per effect. A grant is identified by a serial-bearing entity handle, not its item name.
// Only explicit loadout bans discard carried items. Ordinary grants remain tracked loans.
internal sealed class RoundInventory
{
    private readonly Dictionary<string,State> _states=[];
    private readonly Dictionary<uint,(int Primary,int Secondary)> _locked=[];
    private readonly HashSet<uint> _blockedThisTick = [];
    internal readonly HashSet<uint> Frozen = [];
    private float _nextLoadoutCheck;
    private readonly Dictionary<(uint Life,string Type),float> _waiting=[];
    private readonly Dictionary<uint,(float Original,float Applied)> _sizes=[];
    private bool _canRestrict;
    private bool _installed;
    private bool _roundActive;
    private int _roundGeneration;
    internal sealed class LoanReturns(Action<uint, int> release)
    {
        private readonly Dictionary<uint, int> pending = [];
        private bool settling;

        // RoundEnd runs inside CS2's kill / win callbacks. Reclaim only the
        // original serial after the reset, not whatever now uses its index.
        public void BeginSettlement() => settling = true;
        public void Return(uint raw, int units = 0)
        {
            if (settling) pending[raw] = units;
            else release(raw, units);
        }
        public void Flush()
        {
            settling = false;
            foreach (var (raw, units) in pending) release(raw, units);
            pending.Clear();
        }
    }
    public readonly LoanReturns Loans;
    public RoundInventory()
    {
        Loans = new((raw, units) =>
        {
            if (units > 0) ReleaseGrenade(raw, units);
            else RetireWeapon(raw);
        });
    }

    // Never retain a native wrapper across ticks. A carried item may have
    // changed owner, been destroyed, or had its index recycled in the interim.
    internal readonly record struct PendingWeapon(uint Pawn, int After)
    {
        public bool CanRemove(uint currentOwner, uint currentItem, uint trackedItem) =>
            currentOwner == Pawn && currentItem == trackedItem;
    }
    private readonly Dictionary<uint, PendingWeapon> pendingWeapons = [];
    private float _nextCheck, _budgetAt;
    private int _smokes, _fires;
    private readonly Dictionary<(uint Life,string Type),uint> _projectiles=[];
    private static string? ProjectileType(string name) => name switch {
        "hegrenade_projectile"=>"weapon_hegrenade", "smokegrenade_projectile"=>"weapon_smokegrenade",
        "flashbang_projectile"=>"weapon_flashbang", "decoy_projectile"=>"weapon_decoy",
        "molotov_projectile" or "incgrenade_projectile"=>"weapon_molotov", _=>null };
    private static string Canonical(string type)=>type=="weapon_incgrenade"?"weapon_molotov":type;
    private static int CountEntities(string name)=>Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(name).Count();
    private static int FireCount()=>CountEntities("inferno")+CountEntities("molotov_projectile")+CountEntities("incgrenade_projectile");
    private void Spawned(CEntityInstance entity) {
        if(!_roundActive || !entity.IsValid || ProjectileType(entity.DesignerName) is not {} type)return;
        bool banned=_states.TryGetValue("restrict",out var restrict) && (restrict.Value is 1 or 2 || restrict.Value==3 && type!="weapon_decoy");
        bool unlimited=_states.TryGetValue("refund",out var s) && s.Value==100;
        if(!banned && !unlimited && Frozen.Count == 0)return;
        uint id=entity.EntityHandle.Raw;int gen=_roundGeneration;
        Server.NextFrame(()=>{
            if(!_roundActive || gen!=_roundGeneration || new CHandle<CBaseCSGrenadeProjectile>(id).Value is not {IsValid:true} obj)return;
            if (obj.Thrower.Value?.Controller.Value is { } owner && Frozen.Contains(owner.EntityHandle.Raw))
            {
                obj.Remove();
                return;
            }
            if(banned && _states.GetValueOrDefault("restrict")==restrict){obj.Remove();return;}
            if(!unlimited || _states.GetValueOrDefault("refund")!=s)return;
            if(obj.Thrower.Value is not {IsValid:true} pawn)return;
            var key=(pawn.EntityHandle.Raw,type);
            bool duplicate=_projectiles.TryGetValue(key,out var old) && new CHandle<CBaseEntity>(old).Value is {IsValid:true};
            bool over=type=="weapon_smokegrenade" && CountEntities("smokegrenade_projectile")>4 || type=="weapon_molotov" && FireCount()>4;
            if(duplicate || over) {obj.Remove();return;}
            _projectiles[key]=id;
        });
    }
    private sealed class State(string kind,int value) {
        public string Kind=>kind;
        public int Value=>value;
        public readonly HashSet<uint> Issued=[];
        public readonly Dictionary<uint, float> ThrownDecoys = [];
        public readonly HashSet<uint> Items=[];
        public readonly Dictionary<uint,(string Type,int Units)> Grenades=[];
        public readonly Dictionary<uint,(int Armor,bool Helmet)> Armor=[];
        public readonly string Weapon=new[]{"weapon_ssg08","weapon_nova","weapon_m249"}[Random.Shared.Next(3)];
    }
    private static readonly HashSet<int> Firearms=[1,2,3,4,7,8,9,10,11,13,14,16,17,19,23,24,25,26,27,28,29,30,31,32,33,34,35,36,38,39,40,60,61,63,64];
    private static readonly HashSet<int> Pistols=[1,2,3,4,30,32,36,61,63,64];

    public void Init(BasePlugin plugin) {
        try { VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(CanAcquire,HookMode.Pre); _canRestrict=true; }
        catch(Exception ex){Console.Error.WriteLine("[草台杯] 轮盘无法限制买/捡物："+ex.Message);}
        _installed=true;
        plugin.RegisterEventHandler<EventPlayerSpawn>((e,_)=>{
            if(e.Userid is {IsValid:true} p){var raw=p.EntityHandle.Raw; var gen=_roundGeneration;
                Server.NextFrame(()=>{if(gen==_roundGeneration && _roundActive && new CHandle<CCSPlayerController>(raw).Value is {} live) Issue(live);});}
            return HookResult.Continue;
        });
        plugin.RegisterListener<Listeners.OnEntitySpawned>(Spawned);
        plugin.RegisterEventHandler<EventItemPurchase>((ev,_)=>{
            if(_states.TryGetValue("vest",out var state) && ev.Userid?.PlayerPawn.Value is {} pawn &&
                state.Armor.TryGetValue(pawn.EntityHandle.Raw,out var old)){
                string item=ev.Weapon.Replace("item_","");
                if(item is "assaultsuit" or "vesthelm") state.Armor.Remove(pawn.EntityHandle.Raw);
                if(item is "kevlar" or "vest") state.Armor[pawn.EntityHandle.Raw]=(100,old.Helmet);
            }
            return HookResult.Continue;
        },HookMode.Post);
        plugin.RegisterEventHandler<EventGrenadeThrown>(Thrown);
        plugin.RegisterListener<Listeners.OnTick>(Tick);
        plugin.RegisterListener<Listeners.OnMapEnd>(pendingWeapons.Clear);
    }
    public void Shutdown(){
        _installed=false;
        Loans.Flush();
        FinishRetirements(force: true);
        foreach(var s in _states.Values.ToArray()) Release(s);
        if(_canRestrict){VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(CanAcquire,HookMode.Pre);_canRestrict=false;}
    }
    public bool Handles(string k)=>k is "restrict" or "belt" or "weapon" or "vest" or "refund" or "size";
    public bool Available(string k)=>_installed && (k!="restrict" || _canRestrict);
    public Action Apply(string kind,int value) {
        if(!Available(kind) || _states.ContainsKey(kind))throw new InvalidOperationException("装备规则不可同时生效："+kind);
        var state=new State(kind,value);
        _states.Add(kind,state);
        return ()=>Release(state);
    }
    public void NewRound() {
        _roundActive=true; _roundGeneration++; _waiting.Clear(); _projectiles.Clear();
        _nextLoadoutCheck = 0;
        foreach(var s in _states.Values)s.Issued.Clear();
    }
    public void FreezeOrSpawn() {
        if(!_roundActive || _states.Count==0)return;
        foreach(var p in Utilities.GetPlayers())Issue(p);
    }
    // During a carnival the pawn and item handles change, but the original kit is the same loan.
    internal Action<CCSPlayerPawn>? CaptureLoans(CCSPlayerPawn original)
    {
        if (_states.Count==0) return null;
        var transfers=new List<Action<CCSPlayerPawn>>();
        foreach(var state in _states.Values)
        {
            if (state.Armor.TryGetValue(original.EntityHandle.Raw,out var armor))
                transfers.Add(pawn=>state.Armor[pawn.EntityHandle.Raw]=armor);
            foreach(var weapon in Weapons(original))
            {
                string name=weapon.DesignerName;
                uint old=weapon.EntityHandle.Raw;
                bool borrowed=state.Items.Contains(old);
                bool grenade=state.Grenades.TryGetValue(old,out var loan);
                if (!borrowed && !grenade) continue;
                transfers.Add(pawn=>{
                    var replacement=Weapons(pawn).FirstOrDefault(w=>w.DesignerName==name);
                    if (replacement==null) return;
                    if (borrowed) state.Items.Add(replacement.EntityHandle.Raw);
                    if (grenade) state.Grenades[replacement.EntityHandle.Raw]=loan;
                });
            }
        }
        return pawn=>{foreach(var transfer in transfers) transfer(pawn);};
    }
    public void EndRound()
    {
        _roundActive=false; _roundGeneration++; _waiting.Clear();
        if (_states.GetValueOrDefault("restrict") is { Value: 3 } decoys)
        {
            foreach (var (id, loan) in decoys.Grenades) Loans.Return(id, loan.Units);
            decoys.Grenades.Clear();
            decoys.ThrownDecoys.Clear();
        }
        Frozen.Clear();
        ReconcileLocks([]);
    }
    private static IEnumerable<CBasePlayerWeapon> Weapons(CCSPlayerPawn p) =>
        p.WeaponServices?.MyWeapons.Select(h=>h.Value).OfType<CBasePlayerWeapon>().Where(w=>w.IsValid) ?? [];
    private static bool Give(State s,CCSPlayerController p,CCSPlayerPawn pawn,string weapon){
        if(CaorenCupGrenadeSupply.Types.Contains(weapon)){
            var before=Weapons(pawn).FirstOrDefault(w=>w.DesignerName==weapon);
            // A kit promises access, not a second copy. Never tag a normally owned grenade as ours.
            uint? beforeId=before?.EntityHandle.Raw;
            var stock=CaorenCupGrenadeSupply.Inventory(pawn).GetValueOrDefault(weapon);
            if(before!=null && stock<=0)return false;
            if(before!=null && s.Kind!="refund")return true;
            if (!CaorenCupGrenadeSupply.TryGive(p,weapon)) return false;
            var item=Weapons(pawn).FirstOrDefault(w=>w.DesignerName==weapon);
            if(item==null)return false;
            var id=item.EntityHandle.Raw;
            if(beforeId==id && CaorenCupGrenadeSupply.Inventory(pawn).GetValueOrDefault(weapon)<=stock)return false;
            s.Grenades[id]=(weapon,s.Grenades.GetValueOrDefault(id).Units+1);
        }else{
            if(Weapons(pawn).Any(w=>w.DesignerName==weapon))return true;
            var ptr=p.GiveNamedItem(weapon);if(ptr==0)return false;
            var given=new CBasePlayerWeapon(ptr);if(given.IsValid)s.Items.Add(given.EntityHandle.Raw);
        }
        return true;
    }
    private static void ReleaseSelection(CCSPlayerPawn pawn, uint removed)
    {
        if (pawn.WeaponServices is not { } services) return;
        if (services.ActiveWeapon.Raw == removed)
        {
            // A native detach can leave m_hActiveWeapon set to the retired
            // serial through the entire next round, even with a valid knife.
            var replacement = Weapons(pawn).FirstOrDefault(w =>
                w.EntityHandle.Raw != removed && w.OwnerEntity.Raw == pawn.EntityHandle.Raw &&
                (w.DesignerName.StartsWith("weapon_knife") || w.DesignerName == "weapon_bayonet"));
            services.ActiveWeapon.Raw = replacement?.EntityHandle.Raw ?? uint.MaxValue;
            NotifySelection(services, "m_hActiveWeapon");
        }
        if (services.LastWeapon.Raw == removed)
        {
            services.LastWeapon.Raw = uint.MaxValue;
            NotifySelection(services, "m_hLastWeapon");
        }
        var cs = services.As<CCSPlayer_WeaponServices>();
        if (cs.SavedWeapon.Raw == removed)
        {
            cs.SavedWeapon.Raw = uint.MaxValue;
            NotifySelection(services, "m_hSavedWeapon");
        }
    }

    // Weapon services is a networked component. Dirtying the pawn's pointer
    // does not replicate a new handle inside the existing component.
    private static void NotifySelection(CPlayer_WeaponServices services, string field)
    {
        string owner = field == "m_hSavedWeapon" ? "CCSPlayer_WeaponServices" : "CPlayer_WeaponServices";
        if (!Schema.IsSchemaFieldNetworked(owner, field)) return;
        NativeAPI.SchemaNetworkStateChanged(services.__m_pChainEntity.Handle,
            (uint)Schema.GetSchemaOffset(owner, field), uint.MaxValue, uint.MaxValue);
    }

    // Never remove by entity index or delete an item out of a different inventory.
    // The pawn owns the detach. Re-resolve the serial after that native call.
    internal void RetireWeapon(uint raw, uint? expectedOwner = null)
    {
        var handle = new CHandle<CBasePlayerWeapon>(raw);
        if (handle.Value is not { IsValid: true } item || item.EntityHandle.Raw != raw ||
            item.DesignerName == "weapon_c4") return;
        if (expectedOwner.HasValue && item.OwnerEntity.Raw != expectedOwner.Value) return;
        if (item.OwnerEntity.Value is { IsValid: true, DesignerName: "player" } owner)
        {
            var pawn = owner.As<CCSPlayerPawn>();
            if (pawn.WeaponServices is not { } services || !services.MyWeapons.Any(h => h.Raw == raw)) return;
            bool selected = services.ActiveWeapon.Raw == raw;
            ReleaseSelection(pawn, raw);
            // A handle and its target must not disappear in the same snapshot.
            // Give the selection change its own snapshots before native detach.
            if (_installed && (selected || pendingWeapons.ContainsKey(raw)))
            {
                pendingWeapons.TryAdd(raw, new(pawn.EntityHandle.Raw, Server.TickCount + 4));
                return;
            }
            pawn.RemovePlayerItem(item);
            ReleaseSelection(pawn, raw);
        }
        if (handle.Value is { IsValid: true } detached && !detached.OwnerEntity.IsValid)
            detached.Remove();
    }

    private void FinishRetirements(bool force = false)
    {
        if (pendingWeapons.Count == 0) return;
        foreach (var (raw, pending) in pendingWeapons.ToArray())
        {
            if (!force && Server.TickCount < pending.After) continue;
            pendingWeapons.Remove(raw);
            if (new CHandle<CBasePlayerWeapon>(raw).Value is not { IsValid: true } weapon ||
                !pending.CanRemove(weapon.OwnerEntity.Raw, weapon.EntityHandle.Raw, raw)) continue;
            RetireWeapon(raw, pending.Pawn);
        }
    }

    private void ReleaseGrenade(uint id,int units) {
        if(units<=0 || new CHandle<CBasePlayerWeapon>(id).Value is not {IsValid:true} gun)return;
        if(gun.OwnerEntity.Value is {IsValid:true,DesignerName:"player"} owner){
            var pawn=owner.As<CCSPlayerPawn>(); var services=pawn.WeaponServices;
            var index=gun.As<CCSWeaponBase>().VData?.PrimaryAmmoType;
            if(services!=null && index is {} i && i<services.Ammo.Length && services.Ammo[i]>units){
                services.Ammo[i]-=(ushort)units;
                Utilities.SetStateChanged(pawn,"CBasePlayerPawn","m_pWeaponServices");return;
            }
        }
        RetireWeapon(id);
    }
    private static void ArmorChanged(CCSPlayerPawn p) {
        Utilities.SetStateChanged(p,"CCSPlayerPawn","m_ArmorValue");
        Utilities.SetStateChanged(p,"CBasePlayerPawn","m_pItemServices");
    }
    private void Issue(CCSPlayerController p){
        if(!p.IsValid || !p.PawnIsAlive || p.TeamNum is not (2 or 3) || p.PlayerPawn.Value is not {IsValid:true} pawn)return;
        if (_states.TryGetValue("restrict", out var restriction))
            EnforceLoadout(restriction, p, pawn);
        foreach(var s in _states.Values){
            if(s.Kind=="size" && !_sizes.ContainsKey(pawn.EntityHandle.Raw) && pawn.CBodyComponent?.SceneNode is {} node){
                float original=node.GetSkeletonInstance().Scale;
                float wanted=original*s.Value/100f;
                if(CaorenCupBodyScale.TryApplyTemporary(pawn,s,wanted))
                    _sizes.Add(pawn.EntityHandle.Raw,(original,wanted));
            }
            if(!s.Issued.Add(p.EntityHandle.Raw))continue;
            if(s.Kind=="belt"){Give(s,p,pawn,"weapon_smokegrenade");Give(s,p,pawn,"weapon_hegrenade");}
            else if(s.Kind=="weapon")Give(s,p,pawn,s.Weapon);
            else if(s.Kind=="vest" && pawn.ItemServices?.As<CCSPlayer_ItemServices>() is {} items){
                s.Armor.TryAdd(pawn.EntityHandle.Raw,(pawn.ArmorValue,items.HasHelmet));
                pawn.ArmorValue=Math.Max(100,pawn.ArmorValue);items.HasHelmet=true;ArmorChanged(pawn);
            }
        }
    }
    private void Release(State s){
        if(!_states.ContainsKey(s.Kind))return;
        foreach(var (id,loan) in s.Grenades) Loans.Return(id, loan.Units);
        foreach (var id in s.Items) Loans.Return(id);
        foreach(var (id,v) in s.Armor){
            if(new CHandle<CCSPlayerPawn>(id).Value is not {IsValid:true,Health:>0} p || p.ItemServices?.As<CCSPlayer_ItemServices>() is not {} items)continue;
            if(p.ArmorValue<=100)p.ArmorValue=Math.Max(0,v.Armor-(100-p.ArmorValue));
            if(!v.Helmet)items.HasHelmet=false;
            ArmorChanged(p);
        }
        if(s.Kind=="size") {
            foreach(var (id,snap) in _sizes)
                CaorenCupBodyScale.ReleaseTemporary(id,s,snap.Original,snap.Applied);
            _sizes.Clear();
        }
        if(s.Kind=="refund"){_waiting.Clear();_projectiles.Clear();}
        _states.Remove(s.Kind);
        if(s.Kind is "restrict" or "refund") ReconcileLocks([]);
    }
    internal static bool Banned(int mode,int def) => mode switch {
        1 => def is >=43 and <=48,
        2 => (def is >=43 and <=48) || Firearms.Contains(def) && !Pistols.Contains(def),
        // Decoy, bomb, defuse/rescue kits. Block knives (including skins), guns,
        // armor, health shots and newly introduced weapon definitions by default.
        3 => def is not (47 or 49 or 55 or 56),
        _ => false
    };
    internal Func<CCSPlayerController,int,bool>? FestivalBan;
    internal Func<CCSPlayerController, bool>? BlockPurchase;
    internal bool DecoyOnly => _states.GetValueOrDefault("restrict")?.Value == 3;
    internal string PurchaseRestriction => _states.GetValueOrDefault("restrict")?.Value switch
    {
        1 => "本轮禁用投掷物",
        2 => "本轮限手枪和刀",
        3 => "仅诱饵弹，投出自动补给",
        _ => ""
    };

    private static int Definition(CBasePlayerWeapon weapon) =>
        weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex;

    private void EnforceLoadout(State rule, CCSPlayerController player, CCSPlayerPawn pawn)
    {
        if (pawn.WeaponServices is not { } services) return;
        foreach (var weapon in Weapons(pawn).ToArray())
        {
            if (!weapon.IsValid || weapon.OwnerEntity.Raw != pawn.EntityHandle.Raw ||
                weapon.DesignerName == "weapon_c4" || !Banned(rule.Value, Definition(weapon))) continue;
            if (CaorenCupGrenadeSupply.Types.Contains(weapon.DesignerName) &&
                weapon.As<CCSWeaponBase>().VData?.PrimaryAmmoType is { } slot && slot < services.Ammo.Length)
                services.Ammo[slot] = 0;
            RetireWeapon(weapon.EntityHandle.Raw, pawn.EntityHandle.Raw);
        }
        if (rule.Value == 2 && !Weapons(pawn).Any(w => Pistols.Contains(Definition(w))))
            Give(rule, player, pawn, "weapon_p250");
        if (rule.Value != 3) return;
        if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } items && (pawn.ArmorValue > 0 || items.HasHelmet))
        {
            pawn.ArmorValue = 0;
            items.HasHelmet = false;
            ArmorChanged(pawn);
        }

        // With no knife to holster to, the spent grenade can stay in redraw
        // forever. Finish that transition on the owned entity after release.
        uint life = pawn.EntityHandle.Raw;
        var decoy = Weapons(pawn).FirstOrDefault(w => w.DesignerName == "weapon_decoy");
        bool replenish = rule.ThrownDecoys.TryGetValue(life, out float thrown);
        if (decoy != null)
        {
            var grenade = decoy.As<CBaseCSGrenade>();
            if (grenade.PinPulled || grenade.ThrowTime > 0) return;
            if (grenade.OwnerEntity.Raw != life || grenade.VData?.PrimaryAmmoType is not { } slot ||
                slot >= services.Ammo.Length) return;
            // Refill before CS2 switches a bomb carrier to C4 and discards the
            // empty decoy. Leave the actual throw animation alone until it ends.
            if (services.Ammo[slot] == 0)
            {
                services.Ammo[slot] = 1;
                Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
            }
            if (replenish && Server.CurrentTime - thrown < .2f) return;
            // Clear the pending holster before the engine automatically switches
            // to a carried C4. Do not shorten the throw animation or allow spam.
            if (grenade.Redraw && services.ActiveWeapon.Raw == decoy.EntityHandle.Raw)
            {
                if (grenade.ThrowAnimating)
                {
                    int ready = Server.TickCount + (int)Math.Ceiling(.55f / Server.TickInterval);
                    grenade.NextPrimaryAttackTick = grenade.NextSecondaryAttackTick = ready;
                    Notify(grenade);
                }
                grenade.Redraw = false;
                grenade.IsHeldByPlayer = true;
                Utilities.SetStateChanged(grenade, "CBaseCSGrenade", "m_bRedraw");
                Utilities.SetStateChanged(grenade, "CBaseCSGrenade", "m_bIsHeldByPlayer");
            }
        }
        if (decoy == null)
        {
            if (!CaorenCupGrenadeSupply.TryGive(player, "weapon_decoy")) return;
            decoy = Weapons(pawn).FirstOrDefault(w => w.DesignerName == "weapon_decoy");
            if (decoy == null) return;
        }
        rule.Grenades[decoy.EntityHandle.Raw] = ("weapon_decoy", 1);
        var active = services.ActiveWeapon.Value;
        // Native auto-holster selected C4 between 1.25 and 2 s in the
        // two-throw regression. Ammo and the first redraw alone were insufficient.
        bool grenadeHeld = services.ActiveWeapon.Raw == decoy.EntityHandle.Raw &&
            decoy.As<CBaseCSGrenade>().IsHeldByPlayer;
        bool c4 = active?.DesignerName == "weapon_c4";
        bool arming = c4 && (active!.As<CC4>().StartedArming ||
            (player.Buttons & PlayerButtons.Attack) != 0);
        var action = DecoyReturn(replenish, Server.CurrentTime - thrown, grenadeHeld, c4, arming);
        if (action == ReturnState.Done) rule.ThrownDecoys.Remove(life);
        if (active == null || action == ReturnState.Equip)
        {
            if (player.IsBot)
            {
                services.ActiveWeapon.Raw = decoy.EntityHandle.Raw;
                var selected = decoy.As<CBaseCSGrenade>();
                selected.IsHeldByPlayer = true;
                Utilities.SetStateChanged(selected, "CBaseCSGrenade", "m_bIsHeldByPlayer");
                NotifySelection(services, "m_hActiveWeapon");
            }
            else
            {
                // A client command is only a request. Keep checking at the
                // loadout cadence until the switch is observed or expires.
                player.ExecuteClientCommand("slot9");
            }
        }
    }
    internal enum ReturnState { Done, Pending, Equip }
    internal static ReturnState DecoyReturn(bool thrown, float age, bool held, bool c4, bool arming)
    {
        if (!thrown || age > 2.5f || arming) return ReturnState.Done;
        if (c4) return ReturnState.Equip;
        // The first held value can be from the release animation itself.
        return held && age >= 1.8f ? ReturnState.Done : ReturnState.Pending;
    }

    internal static bool IsFirearm(int def)=>Firearms.Contains(def);
    private HookResult CanAcquire(DynamicHook hook) {
        if (_roundActive && BlockPurchase != null &&
            hook.GetParam<AcquireMethod>(2) is AcquireMethod.Buy or AcquireMethod.BuyWithCtrl &&
            hook.GetParam<CCSPlayer_ItemServices>(0).Pawn.Value?.Controller.Value is { } buyer &&
            BlockPurchase(buyer.As<CCSPlayerController>()))
        {
            hook.SetReturn(AcquireResult.NotAllowedByMode);
            return HookResult.Handled;
        }
        if (FestivalBan!=null && hook.GetParam<CCSPlayer_ItemServices>(0).Pawn.Value?.Controller.Value is {} owner &&
            FestivalBan(owner.As<CCSPlayerController>(),hook.GetParam<CEconItemView>(1).ItemDefinitionIndex))
        {
            hook.SetReturn(AcquireResult.NotAllowedByMode);
            return HookResult.Handled;
        }
        if(!_roundActive || !_states.TryGetValue("restrict",out var s))return HookResult.Continue;
        int def=hook.GetParam<CEconItemView>(1).ItemDefinitionIndex;
        if(!Banned(s.Value,def))return HookResult.Continue;
        hook.SetReturn(AcquireResult.NotAllowedByMode);return HookResult.Handled;
    }
    private static string? Grenade(string name){
        var full=name.StartsWith("weapon_",StringComparison.Ordinal)?name:"weapon_"+name;
        return CaorenCupGrenadeSupply.Types.Contains(full)?full:null;
    }
    private HookResult Thrown(EventGrenadeThrown e,GameEventInfo _){
        if(!_roundActive || e.Userid is not {IsValid:true,PawnIsAlive:true} p || Grenade(e.Weapon) is not {} type)return HookResult.Continue;
        if (type == "weapon_decoy" && _states.GetValueOrDefault("restrict") is { Value: 3 } decoys)
        {
            decoys.ThrownDecoys[p.PlayerPawn.Raw] = Server.CurrentTime;
            _nextLoadoutCheck = Server.CurrentTime;
            return HookResult.Continue;
        }
        // Spend loaned units first. A later purchased unit in the same stack is not ours.
        foreach(var state in _states.Values) {
            var spent=state.Grenades.FirstOrDefault(entry => entry.Value.Type==type &&
                new CHandle<CBasePlayerWeapon>(entry.Key).Value?.OwnerEntity.Raw==p.PlayerPawn.Raw);
            if(spent.Value.Units>1)state.Grenades[spent.Key]=(type,spent.Value.Units-1);
            else if(spent.Value.Units==1)state.Grenades.Remove(spent.Key);
        }
        if(!_states.TryGetValue("refund",out var s) || Random.Shared.Next(100)>=s.Value)return HookResult.Continue;
        // Longer than the normal lifetime; also check actual smoke/fire entities before replenishing.
        var delay = s.Value == 100 ? ModifierRules.ReturnDelay(type) : .25f;
        _waiting[(p.PlayerPawn.Raw,type)]=Server.CurrentTime+delay;
        return HookResult.Continue;
    }
    private void Tick(){
        FinishRetirements();
        if(!_installed || !_roundActive || (_states.Count==0 && _locked.Count==0 && Frozen.Count==0))return;
        // While weapons are forbidden check held items on EVERY game tick, including newly granted items.
        _states.TryGetValue("restrict",out var restriction);
        _states.TryGetValue("refund",out var refund);
        bool unlimited=refund?.Value==100;
        if(restriction==null && !unlimited && _locked.Count==0 && _waiting.Count==0 && Frozen.Count==0)return;
        var blocked = _blockedThisTick;
        blocked.Clear();
        if(restriction!=null || unlimited || Frozen.Count!=0){
            bool supply = restriction != null && Server.CurrentTime >= _nextLoadoutCheck;
            if (supply) _nextLoadoutCheck = Server.CurrentTime + .2f;
            if(unlimited && Server.CurrentTime>=_budgetAt){
                _smokes=CountEntities("smokegrenade_projectile");_fires=FireCount();_budgetAt=Server.CurrentTime+.15f;
            }
            foreach(var pl in Utilities.GetPlayers()){
                if(!pl.IsValid || !pl.PawnIsAlive || pl.PlayerPawn.Value is not {IsValid:true} pawn)continue;
                if (supply && pl.TeamNum is 2 or 3) EnforceLoadout(restriction!, pl, pawn);
                bool frozen = Frozen.Contains(pl.EntityHandle.Raw);
                int mode = restriction?.Value ?? 0;
                if (pawn.WeaponServices is not { } weapons) continue;
                foreach (var handle in weapons.MyWeapons) {
                    if (handle.Value is not { IsValid: true } w) continue;
                    int def = Definition(w);
                    if(!frozen && !Banned(mode,def) && !(unlimited && (def==45 && _smokes>=4 || def is 46 or 48 && _fires>=4 || _waiting.ContainsKey((pawn.EntityHandle.Raw,w.DesignerName)))))continue;
                    uint id=w.EntityHandle.Raw;blocked.Add(id);
                    _locked.TryAdd(id,(w.NextPrimaryAttackTick,w.NextSecondaryAttackTick));
                    if(w.NextPrimaryAttackTick!=int.MaxValue || w.NextSecondaryAttackTick!=int.MaxValue){
                        w.NextPrimaryAttackTick=int.MaxValue;w.NextSecondaryAttackTick=int.MaxValue;
                        Notify(w);
                    }
                }
            }
        }
        // Every blocked handle was just added to _locked. Only snapshot when a lock must be restored.
        if (_locked.Count != blocked.Count) ReconcileLocks(blocked);
        if(refund==null || _waiting.Count==0 || Server.CurrentTime<_nextCheck)return;
        _nextCheck=Server.CurrentTime+.2f;
        foreach(var (key,ready) in _waiting.ToArray()){
            if(ready>Server.CurrentTime)continue;
            if(refund.Value==100 && _projectiles.TryGetValue((key.Life,Canonical(key.Type)),out var projectile) &&
                new CHandle<CBaseEntity>(projectile).Value is {IsValid:true}) continue;
            var pawn=new CHandle<CCSPlayerPawn>(key.Life).Value;
            if(pawn is {IsValid:true,Health:>0} && pawn.Controller.Value?.As<CCSPlayerController>() is {IsValid:true} p)
                if(!Give(refund,p,pawn,key.Type))continue;
            _waiting.Remove(key);
        }
    }
    private static void Notify(CBasePlayerWeapon w){
        Utilities.SetStateChanged(w,"CBasePlayerWeapon","m_nNextPrimaryAttackTick");
        Utilities.SetStateChanged(w,"CBasePlayerWeapon","m_nNextSecondaryAttackTick");
    }
    private void ReconcileLocks(HashSet<uint> keep){
        foreach(var (id,v) in _locked.ToArray()){
            if(keep.Contains(id))continue;
            if(new CHandle<CBasePlayerWeapon>(id).Value is {IsValid:true} w){
                if(w.NextPrimaryAttackTick==int.MaxValue)w.NextPrimaryAttackTick=v.Primary;
                if(w.NextSecondaryAttackTick==int.MaxValue)w.NextSecondaryAttackTick=v.Secondary;
                Notify(w);
            }
            _locked.Remove(id);
        }
    }
}
