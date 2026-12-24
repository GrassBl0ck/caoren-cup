using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin : IServiceProvider
{
    object? IServiceProvider.GetService(Type type) =>
        type == typeof(Func<CCSPlayerController, bool, bool>) ? (Func<CCSPlayerController, bool, bool>)InspectRules :
        type == typeof(Action<string>) ? (Action<string>)ManualEffect :
        type == typeof(Func<ulong, int, int>) ? (Func<ulong, int, int>)Decoration :
        type == typeof(Func<bool>) ? (Func<bool>)(() => _festival?.IsCarnival == true) : null;

    private readonly Dictionary<ulong, bool> _roles = [];
    private static ulong Key(CCSPlayerController p) => p.IsBot || p.SteamID == 0 ? p.EntityHandle.Raw : p.SteamID;

    private static bool CanSwap(int round, CCSPlayerController[] players, bool showcase)
    {
        if (players.Count(p => p.TeamNum == 2) < 2 || players.Count(p => p.TeamNum == 3) < 2) return false;
        // The one-off 17-round itinerary disables halftime and early victory.
        if (showcase) return round < OpeningRound.ShowcaseRounds;
        var limit = (int)NumericCvar.Read("mp_maxrounds");
        if (limit > 0 && (round >= limit || round == limit / 2 && NumericCvar.Read("mp_halftime") != 0)) return false;
        var win = (int)NumericCvar.Read("mp_winlimit");
        if (win == 0 && limit > 0 && NumericCvar.Read("mp_match_can_clinch") != 0) win = limit / 2 + 1;
        return win == 0 || Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager").All(t => t.Score < win - 1);
    }

    private void Assign(CCSPlayerController[] players, bool swap)
    {
        if (swap)
        {
            foreach (var key in _roles.Keys.ToArray()) _roles[key] = !_roles[key];
            return;
        }
        _roles.Clear();
        int total = players.Length / 2;
        var t = players.Where(p => p.TeamNum == 2).ToArray();
        int count = CarnivalRules.SmallT(t.Length, players.Length - t.Length, Random.Shared);
        foreach (var side in players.GroupBy(p => p.TeamNum))
        {
            int n = side.Key == 2 ? count : total - count;
            foreach (var p in side.OrderBy(_ => Random.Shared.Next())) _roles[Key(p)] = n-- > 0;
        }
    }
    private sealed partial class Festival
    {
        public bool IsCarnival => !Timed(id) && !live;
        private readonly Dictionary<uint, float> scales = [];
        private readonly Dictionary<uint, float> eyes = [];
        private void AdjustEye(CCSPlayerPawn pawn)
        {
            uint key = pawn.EntityHandle.Raw;
            if (!scales.ContainsKey(key)) return;
            eyes.TryAdd(key, pawn.ViewOffset.Z);
            float desired = (pawn.Flags & 2) != 0 ? 23 : 32;
            if (Math.Abs(pawn.ViewOffset.Z - desired) < .1f) return;
            pawn.ViewOffset.Z = desired;
            NotifyEye(pawn);
        }
        private static void NotifyEye(CCSPlayerPawn pawn)
        {
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_vecViewOffset",
                CounterStrikeSharp.API.Modules.Memory.Schema.GetSchemaOffset("CNetworkViewOffsetVector", "m_vecZ"));
        }
        public bool Tiny(CCSPlayerController p)
        {
            if (id != 5) return false;
            if (roles.TryGetValue(Key(p), out bool small)) return small;
            var team = Players().Where(q => q.TeamNum == p.TeamNum && roles.ContainsKey(Key(q))).ToArray();
            return roles[Key(p)] = team.Count(q => roles[Key(q)]) * 2 < team.Length;
        }
        private void Size(CCSPlayerController p)
        {
            if (!Tiny(p)) return;
            var pawn = p.PlayerPawn.Value!;
            if (!scales.ContainsKey(pawn.EntityHandle.Raw))
            {
                float original = pawn.CBodyComponent!.SceneNode!.GetSkeletonInstance().Scale;
                if (CaorenCupBodyScale.TryApplyTemporary(pawn, this, .5f)) scales[pawn.EntityHandle.Raw] = original;
            }
            AdjustEye(pawn);
            Health(pawn, 50);
            pawn.ArmorValue = 100;
            pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet = true;
            CaorenCupPlayerMovement.SetMultiplier(pawn, 1.6f);
            RestrictedKit(p);
        }
        private void ResetSize(uint raw)
        {
            var pawn = new CounterStrikeSharp.API.Modules.Utils.CHandle<CCSPlayerPawn>(raw).Value;
            if (eyes.Remove(raw, out var z) && pawn is { IsValid: true } && pawn.ViewOffset.Z is 23 or 32)
            {
                pawn.ViewOffset.Z = z;
                NotifyEye(pawn);
            }
            if (scales.Remove(raw, out var scale))
                CaorenCupBodyScale.ReleaseTemporary(raw, this, scale, .5f);
        }
        private void ResetSizes()
        {
            foreach (var raw in scales.Keys.ToArray()) ResetSize(raw);
            eyes.Clear();
            scales.Clear();
        }
    }
}
