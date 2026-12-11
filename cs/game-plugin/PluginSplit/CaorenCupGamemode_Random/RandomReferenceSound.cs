using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.UserMessages;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    // Surface event names from the stock game_sounds_footsteps and game_sounds_player resources.
    private static readonly string[] ReferenceStepSurfaces =
    [
        "Concrete", "Ceiling_Tile", "Default", "Wood", "Wood_Solid", "SolidMetal", "ChainLink", "MetalGrate",
        "Ladder", "MetalVent", "MetalVehicle", "MetalBarrel", "Snow", "Dirt", "Mud", "Slime", "Grass", "Tile",
        "Water", "Wood_Basket", "Glass", "Gravel", "Flesh", "Sand", "GlassBottle", "Drywall", "Cardboard",
        "Plastic_Barrel", "Plastic_Box", "Rubber", "Grenade", "WoodBox", "Wood_Crate", "Wood_Panel", "Weapon",
        "Foliage", "Carpet", "SlipperySlime", "Silent", "WetTile", "PlayerFlesh", "Wood_Ladder", "WaterVol",
        "Wet_Sand", "Plastic_milkCrate", "Plastic_autoCover", "MetalRailing", "WetConcrete", "WetMud"
    ];

    private static readonly HashSet<uint> ReferenceMovementSoundEvents = ReferenceStepSurfaces
        .SelectMany(surface => new[] { "CT_", "T_", "Land_" }.SelectMany(prefix =>
            new[] { "StepLeft", "StepRight" }.Select(step => $"{prefix}{surface}.{step}")))
        .Concat(["Base.Footstep", "Base.Land", "Heavy.Step", "Default.WalkJump", "ct_wade.StepLeft", "t_wade.StepLeft",
            "ct_wade.StepRight", "t_wade.StepRight", "Player.Wade"])
        .Select(RandomReferenceRules.SoundEventHash).ToHashSet();

    private bool _referenceSoundFilter;

    private void RegisterReferenceSoundFilter()
    {
        try
        {
            // The message registry may not be ready during initial plugin Load.
            HookUserMessage((int)EBaseGameEvents.GE_SosStartSoundEvent, FilterReferenceMovementSound, HookMode.Pre);
            _referenceSoundFilter = true;
        }
        catch (Exception error)
        {
            Logger.LogWarning(error, "随机乱斗静音牌未能注册移动音效过滤");
        }
    }

    private HookResult FilterReferenceMovementSound(UserMessage message)
    {
        if (!IsRunning || !_match.RoundOpen || _referenceSilence.Count == 0 ||
            !ReferenceMovementSoundEvents.Contains(message.ReadUInt("soundevent_hash"))) return HookResult.Continue;
        var index = message.ReadInt("source_entity_index");
        if (index <= 0 || Controller(Utilities.GetEntityFromIndex<CBaseEntity>(index)) is not { PawnIsAlive: true } owner ||
            !_referenceSilence.TryGetValue(owner.PlayerPawn.Raw, out var state) || Server.CurrentTime >= state.Until ||
            _match.Level(Id(owner), ReferenceBuffs.SilentSteps) == 0) return HookResult.Continue;
        return HookResult.Handled;
    }
}
