using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;

namespace CaorenCup.Gamemodes.Chaos;

// One instance per actual round. No entity wrappers survive Dispose.
internal abstract class ChaosRoundModule : IDisposable
{
    internal virtual bool Settled => false;
    internal virtual void Prepare() { }
    internal virtual void Start() { }
    internal virtual void Tick() { }
    internal virtual void Event(GameEvent ev) { }
    internal virtual void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info) { }
    internal virtual void Damaged(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult? result) { }
    internal virtual void Leave(CCSPlayerController player) { }
    internal virtual void Transmit(CCheckTransmitInfoList list) { }
    internal virtual void Skill(CCSPlayerController player, int slot) { }
    internal virtual bool MuteMovement(CCSPlayerController player, bool landing) => false;
    internal virtual bool Ban(CCSPlayerController player, ushort def) => false;
    internal virtual CaorenCupPlayerEffects? Effects(CCSPlayerController player) => null;
    internal virtual void Created(CEntityInstance entity) { }
    internal virtual void Present(CCSPlayerController player, RouletteFrame frame) => frame.Left = Hud(player);
    internal virtual string Hud(CCSPlayerController player) => "";
    public virtual void Dispose() { }
}
