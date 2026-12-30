using CounterStrikeSharp.API.Modules.Utils;
using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    internal static RenderMode_t CloakMode(string name, bool world = false) =>
        world || name is "weapon_molotov" or "weapon_incgrenade" ? RenderMode_t.kRenderNone : RenderMode_t.kRenderTransAlpha;

    private readonly Queue<CDynamicProp> _retired = [];
    private void Retire(bool all)
    {
        while (_retired.TryDequeue(out var prop))
        {
            if (prop.IsValid) prop.Remove();
            if (!all) break;
        }
    }
    private sealed partial class Festival
    {
        private sealed class Wardrobe(CCSPlayerPawn pawn)
        {
            public uint Body = pawn.EntityHandle.Raw;
            public CDynamicProp? Ally;
            public readonly Dictionary<uint, Appearance> Faded = [];
            public readonly HashSet<uint> Equipped = [];
            public readonly List<uint> Released = [];
            public double Walking, Started;
            public int Paid;
            public bool Active, Warned;
        }
        private sealed record Appearance(Color Original, RenderMode_t Mode)
        {
            public int Applied = -1;
            public RenderMode_t AppliedMode;
        }
        private readonly Dictionary<uint, Wardrobe> outfits = [];
        private CCSPlayerController[] viewers = [];
        private int viewerTick = -1;
        private static void SetBody(CBaseModelEntity pawn, Color tint, RenderMode_t mode)
        {
            pawn.RenderMode = mode;
            pawn.Render = tint;
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_nRenderMode");
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
        }
        private static void RestorePart(uint key, Appearance prior)
        {
            if (new CHandle<CBaseModelEntity>(key).Value is { IsValid: true } model &&
                model.Render.ToArgb() == prior.Applied && model.RenderMode == prior.AppliedMode)
                SetBody(model, prior.Original, prior.Mode);
        }

        // Keep authoritative pawns, weapons and glove definitions in every normal
        // snapshot. Only the synthetic teammate silhouette is recipient-specific.
        private static void RestoreBody(Wardrobe w)
        {
            w.Equipped.Clear();
            foreach (var (key, prior) in w.Faded) RestorePart(key, prior);
            w.Faded.Clear();
        }

        private static void FadePart(CBaseModelEntity model, Wardrobe w, Color tint, bool world = false)
        {
            uint key = model.EntityHandle.Raw;
            w.Equipped.Add(key);
            if (!w.Faded.TryGetValue(key, out var prior))
                w.Faded[key] = prior = new(model.Render, model.RenderMode);
            var mode = CloakMode(model.DesignerName, world);
            if (mode == RenderMode_t.kRenderNone) tint = Color.FromArgb(0, tint);
            if (tint.ToArgb() == prior.Applied && model.Render.ToArgb() == prior.Applied &&
                model.RenderMode == mode) return;
            SetBody(model, tint, mode);
            prior.AppliedMode = mode;
            prior.Applied = tint.ToArgb();
        }

        // Reconcile all owners before tinting any new acquisition. Otherwise
        // iteration order could save the old owner's hidden tint as the baseline.
        private void RestoreTransfers()
        {
            foreach (var outfit in outfits.Values)
            {
                if (!outfit.Active) continue;
                foreach (var (raw, prior) in outfit.Faded)
                {
                    if (raw == outfit.Body) continue;
                    var entity = new CHandle<CBaseModelEntity>(raw).Value;
                    if (entity is { IsValid: true } &&
                        (!entity.DesignerName.StartsWith("weapon_", StringComparison.Ordinal) ||
                         entity.OwnerEntity.Raw == outfit.Body)) continue;
                    RestorePart(raw, prior);
                    outfit.Released.Add(raw);
                }
                foreach (var raw in outfit.Released) outfit.Faded.Remove(raw);
                outfit.Released.Clear();
            }
        }
        private static void FadeBody(CCSPlayerPawn pawn, Wardrobe w, double elapsed)
        {
            int step = Math.Min(8, (int)(elapsed * 16));
            var tint = Color.FromArgb(255 - step * 21, 255 - step * 7, 255 - step * 10, 255);
            w.Equipped.Clear();
            FadePart(pawn, w, tint, world: true);
            if (pawn.WeaponServices is { } weapons)
                foreach (var h in weapons.MyWeapons)
                    if (h.Value is { IsValid: true } weapon && weapon.OwnerEntity.Raw == w.Body)
                        FadePart(weapon, w, tint, world: true);
            foreach (var h in pawn.MyWearables)
                if (h.Value is { IsValid: true } wear) FadePart(wear, w, tint, world: true);

            // Arms can be attached to a viewmodel, not directly to the pawn.
            // Walk only that branch. Never change an inventory definition to
            // remove a cosmetic; the weapon and hands need the same alpha.
            for (var child = pawn.CBodyComponent?.SceneNode?.Child; child != null; child = child.NextSibling)
            {
                if (child.Owner is not { IsValid: true } part) continue;
                bool view = part.DesignerName is "predicted_viewmodel" or "viewmodel" or "viewmodel_arms";
                if (!view && part.DesignerName is not ("econ_wearable" or "wearable_item")) continue;
                FadePart(part.As<CBaseModelEntity>(), w, tint, world: !view);
                if (!view) continue;
                for (var attachment = child.Child; attachment != null; attachment = attachment.NextSibling)
                {
                    if (attachment.Owner is not { IsValid: true } model ||
                        model.DesignerName is not ("viewmodel_arms" or "viewmodel" or "econ_wearable" or "wearable_item"))
                        continue;
                    FadePart(model.As<CBaseModelEntity>(), w, tint);
                }
            }

            foreach (var (key, prior) in w.Faded)
            {
                if (w.Equipped.Contains(key)) continue;
                RestorePart(key, prior);
                w.Released.Add(key);
            }
            foreach (var key in w.Released) w.Faded.Remove(key);
            w.Released.Clear();
        }
        private static void Paint(CDynamicProp prop, int alpha)
        {
            if (!prop.IsValid || prop.Render.A == alpha && prop.RenderMode == RenderMode_t.kRenderTransAlpha) return;
            prop.RenderMode = RenderMode_t.kRenderTransAlpha;
            prop.Render = Color.FromArgb(alpha, 255, 255, 255);
            Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_nRenderMode");
            Utilities.SetStateChanged(prop, "CBaseModelEntity", "m_clrRender");
        }
        private void PrepareOutfits()
        {
            if (Server.TickCount % 3 != 0) return;
            foreach (var p in Players().Where(p => p.PawnIsAlive))
            {
                var pawn = p.PlayerPawn.Value!;
                if (!outfits.TryGetValue(p.EntityHandle.Raw, out var w)) outfits[p.EntityHandle.Raw] = w = new(pawn);
                if (w.Body != pawn.EntityHandle.Raw)
                {
                    RestoreBody(w);
                    w.Active = false;
                    w.Walking = 0;
                    w.Body = pawn.EntityHandle.Raw;
                    if (w.Ally is { IsValid: true } ally)
                    {
                        Paint(ally, 0);
                        ally.AcceptInput("FollowEntity", pawn, ally, "!activator");
                    }
                }
                if (w.Ally is { IsValid: true }) continue;
                var model = pawn.CBodyComponent!.SceneNode!.GetSkeletonInstance().ModelState.ModelName;
                var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
                if (prop == null) return;
                w.Ally = prop;
                using var args = new CEntityKeyValues();
                args.SetString("model", model);
                args.SetInt("solid", 0);
                args.SetUInt("spawnflags", 256);
                prop.DispatchSpawn(args);
                prop.Collision.SolidType = SolidType_t.SOLID_NONE;
                prop.Collision.EnablePhysics = 0;
                prop.TakesDamage = false;
                Paint(prop, 0);
                prop.AcceptInput("FollowEntity", pawn, prop, "!activator");
                break;
            }
        }
        private void Reveal(CCSPlayerController p, Motion m)
        {
            if (!outfits.TryGetValue(p.EntityHandle.Raw, out var w)) return;
            if (!w.Active) { w.Walking = 0; return; }
            m.Until = Now + 6;
            w.Walking = 0;
            w.Active = false;
            RestoreBody(w);
            if (p.PawnIsAlive) Notice(p, "已现形 · 冷却 6 秒");
            if (p.PawnIsAlive) Stroke(Position(p) + Vector3.UnitZ * 8, Position(p) + Vector3.UnitZ * 60, Color.DodgerBlue, 4, Now + 1.5);
            if (w.Ally != null) Paint(w.Ally, 0);
        }
        // CS2 can clear IsWalking while airborne. Keep checking walk intent;
        // zoom and crouch alone must never count as holding walk for a jump.
        private static bool QuietWalk(CCSPlayerController player, CCSPlayerPawn pawn) =>
            pawn.IsWalking || (player.Buttons & PlayerButtons.Speed) != 0;

        public bool MuteMovement(CCSPlayerController p) =>
            p.PawnIsAlive && p.PlayerPawn.Value is { } pawn && QuietWalk(p, pawn) &&
            outfits.TryGetValue(p.EntityHandle.Raw, out var w) && w.Active && w.Body == pawn.EntityHandle.Raw;

        private void Cloak(CCSPlayerController p, Motion m, double now, bool moving, ulong buttons)
        {
            if (!outfits.TryGetValue(p.EntityHandle.Raw, out var w) || w.Body != p.PlayerPawn.Raw) return;
            var pawn = p.PlayerPawn.Value!;
            bool walking = QuietWalk(p, pawn);
            bool jumping = (p.Buttons & PlayerButtons.Jump) != 0;
            bool running = moving && (buttons & 4) == 0;
            if (now < m.Until || CarnivalRules.BreaksCloak(walking, jumping, running,
                    RedAttack(pawn, p.Buttons) || (p.Buttons & PlayerButtons.Attack) != 0, pawn.IsDefusing))
            {
                Reveal(p, m);
                return;
            }
            var wallet = p.InGameMoneyServices!;
            if (!w.Active)
            {
                if (live && wallet.Account < 500) { w.Walking = 0; return; }
                if (!walking || !moving || jumping || pawn.AbsVelocity.Length2D() < 5 || Math.Abs(pawn.AbsVelocity.Z) > 80) { w.Walking = 0; return; }
                if (w.Walking == 0) w.Walking = now;
                if (now - w.Walking < 2) return;
                w.Started = now;
                w.Active = true;
                w.Paid = 0;
                w.Warned = false;
            }
            var elapsed = now - w.Started;
            int required = live ? CarnivalRules.RentalUnits(elapsed) : 0;
            int cost = (required - w.Paid) * 50;
            if (wallet.Account < cost) { Reveal(p, m); return; }
            if (cost > 0)
            {
                wallet.Account -= cost;
                w.Paid = required;
                Credits.Evidence.Add(p, "cloakCost", cost);
                Utilities.SetStateChanged(p, "CCSPlayerController", "m_pInGameMoneyServices");
            }
            if (elapsed >= 8) { Reveal(p, m); return; }
            if (!w.Warned && elapsed >= 6)
            {
                w.Warned = true;
                Notice(p, "隐身将在 2 秒内结束", 1);
            }
            if (walking && pawn.MovementServices?.As<CCSPlayer_MovementServices>() is { } movement)
            {
                // Renew for only a tick so revealing never leaves a long silence timer.
                movement.StepSoundTime = Math.Max(movement.StepSoundTime, 32);
                movement.MadeFootstepNoise = false;
            }
            FadeBody(pawn, w, elapsed);
            if (w.Ally != null) Paint(w.Ally, 255);
            var spotted = pawn.EntitySpottedState;
            if (spotted.Spotted || spotted.SpottedByMask.ContainsAnyExcept(0u))
            {
                spotted.Spotted = false;
                spotted.SpottedByMask.Clear();
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_entitySpottedState");
            }
        }
        public void Send(CCheckTransmitInfo info, CCSPlayerController observer)
        {
            if (viewerTick != Server.TickCount) { viewers = Players(); viewerTick = Server.TickCount; }
            var mask = info.TransmitEntities;
            bool always = !info.TransmitAlways.Equals(default(CFixedBitVecBase));
            foreach (var p in viewers)
            {
                if (!p.IsValid || !outfits.TryGetValue(p.EntityHandle.Raw, out var w)) continue;
                bool active = w.Active && p.PawnIsAlive && w.Body == p.PlayerPawn.Raw;
                bool ally = active && p.Slot != observer.Slot &&
                    !CarnivalRules.HideFrom(active, p.TeamNum, observer.TeamNum);
                if (!ally && w.Ally is { IsValid: true } prop)
                {
                    mask.Remove(prop.Index);
                    if (always) info.TransmitAlways.Remove(prop.Index);
                }
            }
        }
        public void Leave(CCSPlayerController p, Queue<CDynamicProp> queue)
        {
            var key = p.EntityHandle.Raw;
            if (p.PlayerPawn.Value is { IsValid: true } pawn)
            {
                if (motion.TryGetValue(key, out var state) &&
                    (state.Punished || state.Controlled || state.Frozen || state.Casting || recall))
                    Lock(pawn, false);
                if (id == 5) ResetSize(pawn.EntityHandle.Raw);
                if (id is 5 or 12 && pawn.VelocityModifier is 1.2f or 1.6f)
                    CaotaiCup.Contracts.CaotaiCupPlayerMovement.SetMultiplier(pawn, 1);
                if (lives.TryGetValue(key, out var life) && life.Protect > 0) pawn.TakesDamage = true;
                supplied.Remove(pawn.EntityHandle.Raw);
                placed.Remove(pawn.EntityHandle.Raw);
            }
            foreach (var board in boards.Where(b => b.Owner == key).ToArray())
            {
                board.Remove();
                boards.Remove(board);
            }
            RemoveIce(key);
            if (outfits.Remove(key, out var outfit)) RetireOutfit(outfit, queue);
            if (motion.Remove(key, out var departing))
            {
                ClearPreview(departing);
                ClearTicket(departing);
            }
            scopedDot.Remove(key);
            lives.Remove(key);
            shown.Remove(key);
            sentPhase.Remove(key);
            feedback.Remove(key);
            signals.Remove(key);
            themes.Remove(key);
            allowances.Remove(key);
            originalArmor.Remove(key);
        }
        private static void RetireOutfit(Wardrobe w, Queue<CDynamicProp> queue)
        {
            RestoreBody(w);
            if (w.Ally is { IsValid: true } ally) { Paint(ally, 0); queue.Enqueue(ally); }
        }
        public void RetireOutfits(Queue<CDynamicProp> queue)
        {
            foreach (var w in outfits.Values) RetireOutfit(w, queue);
            outfits.Clear();
        }
    }
}
