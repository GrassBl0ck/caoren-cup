using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CaorenCup.FunCommands;

namespace CaorenCup.Features;

public partial class KbFeature
{
    private float _hitCooldown = .05f;
    internal void Cooldown(float seconds) => _hitCooldown=seconds;
}
public partial class BleedFeature
{
    internal void ApplyOnce(int amount)
    {
        var before=_settings;
        try {
            _settings=new(){Enabled=true,Amount=amount,TargetTeam="all"};
            foreach(var p in Utilities.GetPlayers())
                if(p.IsValid && p.PawnIsAlive && p.TeamNum is 2 or 3) ApplyChange(p);
        } finally { _settings=before; }
    }
}
public sealed partial class FriendsVineFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v,bool probe)
    {
        if(probe) return ()=>{};
        var cycle=new FriendsVineCycle((float)v["min"],(float)v["max"],(double)v["seconds"]);
        var previous = _runtime;
        previous.RestorePawns();
        _runtime = new FriendsVineRuntime();
        _runtime.Start(2,cycle,Server.EngineTime); _runtime.Start(3,cycle,Server.EngineTime);
        return () => { try { _runtime.StopAll(); } finally { _runtime = previous; } };
    }
}
public sealed partial class HeadSizeFeature
{
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v,bool probe)
    {
        if (!CanEnable()) return null;
        if (probe) return () => { };
        var previous = _runtime;
        _runtime = new HeadSizeRuntime();
        void Restore()
        {
            var reset = ResetAll();
            _runtime = previous;
            if (!reset.Success) throw new InvalidOperationException(reset.Error);
            if (previous.Mode == HeadSizeMode.Off) return;
            EnableNativeGate();
            OnTick();
        }
        try
        {
            var players = ReadPlayers(false, out var error);
            if (error != null) throw new InvalidOperationException(error);
            ApplyHeadRound(_runtime, players, (float)v["scale"]);
            EnableNativeGate();
        }
        catch
        {
            Restore();
            throw;
        }
        return Restore;
    }

    internal static void ApplyHeadRound(HeadSizeRuntime runtime, IReadOnlyList<HeadSizePlayer> players, float scale)
    {
        foreach (var team in new[] { "t", "ct" })
        {
            var command = new HeadSizeCommand(HeadSizeMode.Manual, Target: team, Scale: scale);
            var result = runtime.Execute(command, players);
            if (!result.Success)
                throw new InvalidOperationException(result.Update.Error ?? string.Join(" ", result.Messages));
        }
    }
}
public partial class ArmorFeature
{
    private Dictionary<uint,(int Original,int Written)>? _leasedArmor;
    internal Action? Temporary(IReadOnlyDictionary<string,decimal> v,bool probe)
    {
        if(probe) return ()=>{};
        var previous=_settings;
        _settings=new(){Enabled=true,Target="all",Value=(int)v["amount"]};
        _leasedArmor=[];
        return ()=>{
            foreach(var (id,change) in _leasedArmor)
            {
                if(new CHandle<CCSPlayerPawn>(id).Value is not {IsValid:true,Health:>0} pawn || pawn.ArmorValue>change.Written) continue;
                // Preserve wear: if 10 of our 150 points were used, a normal 100-point vest now has 90.
                pawn.ArmorValue=Math.Clamp(change.Original-(change.Written-pawn.ArmorValue),0,change.Original);
                Utilities.SetStateChanged(pawn,"CCSPlayerPawn","m_ArmorValue");
            }
            _leasedArmor=null; _settings=previous;
        };
    }
}
