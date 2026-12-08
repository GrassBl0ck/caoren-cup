import { CSGearSlot, CSPlayerPawn, CSWeaponBase, Instance } from "cs_script/point_script";

Instance.OnScriptInput("CaorenInfectionSelectRifle", ({ caller: pawn, activator: rifle }) => {
    if (!(pawn instanceof CSPlayerPawn) || !pawn.IsValid() || !pawn.IsAlive() ||
        pawn.GetTeamNumber() !== 3 || !(rifle instanceof CSWeaponBase) ||
        !rifle.IsValid() || rifle.GetOwner() !== pawn ||
        pawn.FindWeaponBySlot(CSGearSlot.RIFLE) !== rifle ||
        typeof pawn.SwitchToWeapon !== "function") return;
    const controller = pawn.GetPlayerController();
    const active = pawn.GetActiveWeapon();
    if (!controller?.IsConnected() || controller.GetPlayerPawn() !== pawn || !active || active === rifle) return;
    pawn.SwitchToWeapon(rifle);
});
