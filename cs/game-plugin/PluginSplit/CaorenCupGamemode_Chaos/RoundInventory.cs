using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Chaos;

// One owner per effect. A grant is identified by a serial-bearing entity handle, not its item name.
// Never strip a loadout or delete an item which the player owned before the grant.
internal sealed class RoundInventory
{
    private readonly Dictionary<string,State> _states=[];
    private readonly Dictionary<uint,(int Primary,int Secondary)> _locked=[];
    private readonly Dictionary<(uint Life,string Type),float> _waiting=[];
    private readonly Dictionary<uint,(int User,float Original,float Sent,float At)> _sizes=[];
    private readonly Action<Exception> _onFailure;
    public RoundInventory(Action<Exception> onFailure) => _onFailure=onFailure;
    private string? _resizeCommand;
    private bool _canRestrict;
    private bool _installed;
    private bool _roundActive;
    private int _roundGeneration;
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
        bool banned=_states.TryGetValue("restrict",out var restrict) && (restrict.Value==1 || restrict.Value==3 && type!="weapon_decoy");
        bool unlimited=_states.TryGetValue("refund",out var s) && s.Value==100;
        if(!banned && !unlimited)return;
        uint id=entity.EntityHandle.Raw;int gen=_roundGeneration;
        Server.NextFrame(()=>{
            if(!_roundActive || gen!=_roundGeneration || new CHandle<CBaseCSGrenadeProjectile>(id).Value is not {IsValid:true} obj)return;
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
        var settings=Path.Combine(Server.GameDirectory,"csgo/addons/counterstrikesharp/configs/plugins/CS2-SimpleAdmin_FunCommands/CS2-SimpleAdmin_FunCommands.json");
        if(File.Exists(settings)) {
            try {
                using var config=System.Text.Json.JsonDocument.Parse(File.ReadAllText(settings),new System.Text.Json.JsonDocumentOptions {
                    CommentHandling=System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas=true });
                _resizeCommand=config.RootElement.GetProperty("ResizeCommands").EnumerateArray().Select(x=>x.GetString())
                    .FirstOrDefault(x=>x is "css_size" or "css_resize");
            } catch(Exception ex) { Console.WriteLine("[草台杯] 未启用 SimpleAdmin 体型接入："+ex.Message); }
        }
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
    }
    public void Shutdown(){
        _installed=false;
        foreach(var s in _states.Values.ToArray()) Release(s);
        if(_canRestrict){VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(CanAcquire,HookMode.Pre);_canRestrict=false;}
    }
    public bool Handles(string k)=>k is "restrict" or "belt" or "weapon" or "vest" or "refund" or "size";
    public bool Available(string k)=>_installed && (k!="restrict" || _canRestrict) && (k!="size" || _resizeCommand!=null &&
        AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="CS2-SimpleAdmin_FunCommands"));
    public Action Apply(string kind,int value) {
        if(!Available(kind) || _states.ContainsKey(kind))throw new InvalidOperationException("装备规则不可同时生效："+kind);
        var state=new State(kind,value);_states.Add(kind,state);
        return ()=>Release(state);
    }
    public void NewRound() {
        _roundActive=true; _roundGeneration++; _waiting.Clear(); _projectiles.Clear();
        foreach(var s in _states.Values)s.Issued.Clear();
    }
    public void FreezeOrSpawn() {
        if(!_roundActive || _states.Count==0)return;
        foreach(var p in Utilities.GetPlayers())Issue(p);
    }
    public void EndRound(){ _roundActive=false; _roundGeneration++; _waiting.Clear(); }
    private static IEnumerable<CBasePlayerWeapon> Weapons(CCSPlayerPawn p) =>
        p.WeaponServices?.MyWeapons.Select(h=>h.Value).OfType<CBasePlayerWeapon>().Where(w=>w.IsValid) ?? [];
    private static bool Give(State s,CCSPlayerController p,CCSPlayerPawn pawn,string weapon){
        if(CaorenCupGrenadeSupply.Types.Contains(weapon)){
            var before=Weapons(pawn).FirstOrDefault(w=>w.DesignerName==weapon);
            // A kit promises access, not a second copy. Never tag a normally owned grenade as ours.
            if(before!=null && s.Kind!="refund")return true;
            uint? beforeId=before?.EntityHandle.Raw;
            var stock=CaorenCupGrenadeSupply.Inventory(pawn).GetValueOrDefault(weapon);
            if(before!=null && stock<=0)return false;
            CaorenCupGrenadeSupply.TryGive(p,weapon);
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
    private static void ReleaseGrenade(uint id,int units) {
        if(units<=0 || new CHandle<CBasePlayerWeapon>(id).Value is not {IsValid:true} gun)return;
        if(gun.OwnerEntity.Value is {IsValid:true,DesignerName:"player"} owner){
            var pawn=owner.As<CCSPlayerPawn>(); var services=pawn.WeaponServices;
            var index=gun.As<CCSWeaponBase>().VData?.PrimaryAmmoType;
            if(services!=null && index is {} i && i<services.Ammo.Length && services.Ammo[i]>units){
                services.Ammo[i]-=(ushort)units;
                Utilities.SetStateChanged(pawn,"CBasePlayerPawn","m_pWeaponServices");return;
            }
            pawn.RemovePlayerItem(gun);
        }
        if(gun.IsValid)gun.Remove();
    }
    private static void ArmorChanged(CCSPlayerPawn p) {
        Utilities.SetStateChanged(p,"CCSPlayerPawn","m_ArmorValue");
        Utilities.SetStateChanged(p,"CBasePlayerPawn","m_pItemServices");
    }
    private void Issue(CCSPlayerController p){
        if(!p.IsValid || !p.PawnIsAlive || p.TeamNum is not (2 or 3) || p.PlayerPawn.Value is not {IsValid:true} pawn)return;
        foreach(var s in _states.Values){
            if(s.Kind=="size" && p.UserId is int user && !_sizes.ContainsKey(pawn.EntityHandle.Raw) && pawn.CBodyComponent?.SceneNode!=null){
                float original=pawn.CBodyComponent.SceneNode.GetSkeletonInstance().Scale;
                float wanted=original*s.Value/100f;
                _sizes.Add(pawn.EntityHandle.Raw,(user,original,wanted,Server.CurrentTime));
                Resize(user,wanted);
            }
            if(!s.Issued.Add(p.EntityHandle.Raw))continue;
            if(s.Kind=="belt"){Give(s,p,pawn,"weapon_smokegrenade");Give(s,p,pawn,"weapon_hegrenade");}
            else if(s.Kind=="weapon")Give(s,p,pawn,s.Weapon);
            else if(s.Kind=="restrict" && s.Value==2)Give(s,p,pawn,"weapon_p250");
            else if(s.Kind=="vest" && pawn.ItemServices?.As<CCSPlayer_ItemServices>() is {} items){
                s.Armor.TryAdd(pawn.EntityHandle.Raw,(pawn.ArmorValue,items.HasHelmet));
                pawn.ArmorValue=Math.Max(100,pawn.ArmorValue);items.HasHelmet=true;ArmorChanged(pawn);
            }
        }
    }
    private void Resize(int user,float scale) => Server.ExecuteCommand(
        FormattableString.Invariant($"{_resizeCommand} #{user} {scale:R}"));
    private void Release(State s){
        if(!_states.ContainsKey(s.Kind))return;
        foreach(var (id,loan) in s.Grenades)ReleaseGrenade(id,loan.Units);
        foreach(var id in s.Items) {
            if(new CHandle<CBasePlayerWeapon>(id).Value is not {IsValid:true} item)continue;
            if(item.OwnerEntity.Value is {IsValid:true,DesignerName:"player"} owner)owner.As<CCSPlayerPawn>().RemovePlayerItem(item);
            if(item.IsValid)item.Remove();
        }
        foreach(var (id,v) in s.Armor){
            if(new CHandle<CCSPlayerPawn>(id).Value is not {IsValid:true,Health:>0} p || p.ItemServices?.As<CCSPlayer_ItemServices>() is not {} items)continue;
            if(p.ArmorValue<=100)p.ArmorValue=Math.Max(0,v.Armor-(100-p.ArmorValue));
            if(!v.Helmet)items.HasHelmet=false;
            ArmorChanged(p);
        }
        if(s.Kind=="size") {
            foreach(var (id,snap) in _sizes) {
                if(new CHandle<CCSPlayerPawn>(id).Value is {} pawn && pawn.IsValid &&
                   pawn.Controller.Value?.As<CCSPlayerController>()?.UserId==snap.User &&
                   pawn.CBodyComponent?.SceneNode is {} node && Math.Abs(node.GetSkeletonInstance().Scale-snap.Sent)<.005f)
                    Resize(snap.User,snap.Original);
            }
            _sizes.Clear();
        }
        if(s.Kind=="refund"){_waiting.Clear();_projectiles.Clear();}
        _states.Remove(s.Kind);
        if(s.Kind is "restrict" or "refund") ReconcileLocks([]);
    }
    internal static bool Banned(int mode,int def) => mode switch {
        1 => def is >=43 and <=48,
        2 => Firearms.Contains(def) && !Pistols.Contains(def),
        3 => Firearms.Contains(def) || (def is >=43 and <=48 && def!=47) || def is 42 or 59 || def is >=500 and <600,
        _ => false
    };
    private HookResult CanAcquire(DynamicHook hook) {
        if(!_states.TryGetValue("restrict",out var s))return HookResult.Continue;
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
        // Spend loaned units first. A later purchased unit in the same stack is not ours.
        foreach(var state in _states.Values) {
            var spent=state.Grenades.FirstOrDefault(entry => entry.Value.Type==type &&
                new CHandle<CBasePlayerWeapon>(entry.Key).Value?.OwnerEntity.Raw==p.PlayerPawn.Raw);
            if(spent.Value.Units>1)state.Grenades[spent.Key]=(type,spent.Value.Units-1);
            else if(spent.Value.Units==1)state.Grenades.Remove(spent.Key);
        }
        if(!_states.TryGetValue("refund",out var s) || Random.Shared.Next(100)>=s.Value)return HookResult.Continue;
        // Longer than the normal lifetime; also check actual smoke/fire entities before replenishing.
        var delay=s.Value==100 ? type switch {
            "weapon_smokegrenade"=>22f,"weapon_incgrenade" or "weapon_molotov"=>8f,"weapon_decoy"=>16f,_=>2f
        } : 0.25f;
        _waiting[(p.PlayerPawn.Raw,type)]=Server.CurrentTime+delay;
        return HookResult.Continue;
    }
    private void Tick(){
        if(!_installed || !_roundActive || (_states.Count==0 && _locked.Count==0))return;
        if(_sizes.Count>0 && Server.TickCount%32==0){
            foreach(var (id,snapshot) in _sizes)
                if(Server.CurrentTime-snapshot.At>.5f && new CHandle<CCSPlayerPawn>(id).Value is {IsValid:true,Health:>0} sized &&
                   sized.CBodyComponent?.SceneNode is {} node && Math.Abs(node.GetSkeletonInstance().Scale-snapshot.Sent)>.005f){
                    _onFailure(new InvalidOperationException("SimpleAdmin 未应用预定体型，本组已撤销。")); return;
                }
        }
        // While weapons are forbidden check held items on EVERY game tick, including newly granted items.
        _states.TryGetValue("restrict",out var restriction);
        _states.TryGetValue("refund",out var refund);
        bool unlimited=refund?.Value==100;
        if(restriction==null && !unlimited && _locked.Count==0 && _waiting.Count==0)return;
        var blocked=new HashSet<uint>();
        if(restriction!=null || unlimited){
            if(unlimited && Server.CurrentTime>=_budgetAt){
                _smokes=CountEntities("smokegrenade_projectile");_fires=FireCount();_budgetAt=Server.CurrentTime+.15f;
            }
            foreach(var pl in Utilities.GetPlayers()){
                if(!pl.IsValid || !pl.PawnIsAlive || pl.PlayerPawn.Value is not {IsValid:true} pawn)continue;
                foreach(var w in Weapons(pawn)){
                    int def=w.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex;
                    if(!Banned(restriction?.Value??0,def) && !(unlimited && (def==45 && _smokes>=4 || def is 46 or 48 && _fires>=4 || _waiting.ContainsKey((pawn.EntityHandle.Raw,w.DesignerName)))))continue;
                    uint id=w.EntityHandle.Raw;blocked.Add(id);
                    _locked.TryAdd(id,(w.NextPrimaryAttackTick,w.NextSecondaryAttackTick));
                    if(w.NextPrimaryAttackTick!=int.MaxValue || w.NextSecondaryAttackTick!=int.MaxValue){
                        w.NextPrimaryAttackTick=int.MaxValue;w.NextSecondaryAttackTick=int.MaxValue;
                        Notify(w);
                    }
                }
            }
        }
        ReconcileLocks(blocked);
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
