using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

public partial class MoneyFeature
{
    private Dictionary<uint,(int Last,int Unspent)>? _bonus;
    internal void BeginLedger(){_bonus=[];_plugin.RegisterListener<Listeners.OnTick>(ObserveMoney);}
    internal static int Unspent(int last,int current,int rest) => Math.Max(0,Math.Min(current,rest-Math.Max(0,last-current)));
    private void ObserveMoney()
    {
        if(_bonus==null || _bonus.Count==0)return;
        foreach(var id in _bonus.Keys.ToArray()){
            if(new CHandle<CCSPlayerController>(id).Value?.InGameMoneyServices is not {} money){_bonus.Remove(id);continue;}
            var b=_bonus[id];int rest=Unspent(b.Last,money.Account,b.Unspent);
            if(rest==0)_bonus.Remove(id);else _bonus[id]=(money.Account,rest);
        }
    }
    private void TrackBonus(CCSPlayerController p,int current,int added)
    {
        uint id=p.EntityHandle.Raw;
        var b=_bonus!.GetValueOrDefault(id);
        _bonus![id]=(current+added,Unspent(b.Last,current,b.Unspent)+added);
    }
    internal void EndLedger(){
        _plugin.RemoveListener<Listeners.OnTick>(ObserveMoney);
        ObserveMoney();
        foreach(var (id,b) in _bonus!){
            if(new CHandle<CCSPlayerController>(id).Value is not {IsValid:true} p || p.InGameMoneyServices is not {} m)continue;
            m.Account=Math.Max(0,m.Account-b.Unspent); Utilities.SetStateChanged(p,"CCSPlayerController","m_pInGameMoneyServices");
        }
        _bonus=null;
    }
}

public partial class OneHpFeature
{
    private int _lifeEpoch;
    private HashSet<uint>? _temporaryKit;
    private readonly Dictionary<uint,(int Armor,bool Helmet)> _kitArmor=[];
    internal void BeginKit(){_lifeEpoch++;_temporaryKit=[];}
    private void GiveTemporaryKit(CCSPlayerController p,CCSPlayerPawn pawn)
    {
        if(pawn.ItemServices?.As<CCSPlayer_ItemServices>() is {} armor){
            _kitArmor[pawn.EntityHandle.Raw]=(pawn.ArmorValue,armor.HasHelmet);
            pawn.ArmorValue=Math.Max(pawn.ArmorValue,100);armor.HasHelmet=true;
            Utilities.SetStateChanged(pawn,"CCSPlayerPawn","m_ArmorValue");
        }
        bool t=p.TeamNum==2;
        var items=pawn.WeaponServices?.MyWeapons.Select(h=>h.Value).OfType<CBasePlayerWeapon>().Where(x=>x.IsValid)
            .Select(x=>x.DesignerName).ToHashSet()??[];
        var nade=Random.Shared.GetItems(new[]{"weapon_smokegrenade","weapon_flashbang","weapon_hegrenade",t?"weapon_molotov":"weapon_incgrenade"},1)[0];
        foreach(var item in new[]{t?"weapon_ak47":"weapon_m4a1_silencer",t?"weapon_glock":"weapon_usp_silencer",nade}){
            if(items.Contains(item))continue;
            if(CaorenCupGrenadeSupply.Types.Contains(item)){
                if(!CaorenCupGrenadeSupply.TryGive(p,item))continue;
                var newItem=pawn.WeaponServices?.MyWeapons.Select(h=>h.Value).FirstOrDefault(w=>w?.DesignerName==item);
                if(newItem!=null)_temporaryKit!.Add(newItem.EntityHandle.Raw);
            }else{
                var handle=p.GiveNamedItem(item);if(handle!=0)_temporaryKit!.Add(new CBasePlayerWeapon(handle).EntityHandle.Raw);
            }
        }
    }
    internal void EndKit(){
        _lifeEpoch++;
        foreach(var id in _temporaryKit!){
            if(new CHandle<CBasePlayerWeapon>(id).Value is not {IsValid:true} w)continue;
            if(w.OwnerEntity.Value is {IsValid:true,DesignerName:"player"} owner)owner.As<CCSPlayerPawn>().RemovePlayerItem(w);
            if(w.IsValid)w.Remove();
        }
        foreach(var (id,a) in _kitArmor){
            if(new CHandle<CCSPlayerPawn>(id).Value is not {IsValid:true,Health:>0} p || p.ItemServices?.As<CCSPlayer_ItemServices>() is not {} items)continue;
            if(p.ArmorValue<=100)p.ArmorValue=Math.Max(0,a.Armor-(100-p.ArmorValue));
            if(!a.Helmet)items.HasHelmet=false;
            Utilities.SetStateChanged(p,"CCSPlayerPawn","m_ArmorValue");
        }
        _kitArmor.Clear();_temporaryKit=null;
    }
}
