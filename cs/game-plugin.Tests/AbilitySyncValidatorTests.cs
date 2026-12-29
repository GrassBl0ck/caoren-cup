using Caoren;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class AbilitySyncValidatorTests
{
    private static AbilitySyncConfig ValidConfig() => new()
    {
        ProtocolVersion = 1,
        SyncId = "sync-1",
        MatchId = "match-1",
        Revision = 1,
        CatalogVersion = AbilityCatalogContract.Version,
        AbilityModeEnabled = true,
        BannedAbilityIds = ["witch"],
        ContentDigest = "",
        Seats =
        [
            new() { PlayerId = "A1", SteamId = "76561198000000001", RosterTeam = "A", InitialSide = "CT", AbilityId = "medic" },
            new() { PlayerId = "A2", SteamId = "76561198000000002", RosterTeam = "A", InitialSide = "CT", AbilityId = "berserker" },
            new() { PlayerId = "B1", SteamId = "76561198000000003", RosterTeam = "B", InitialSide = "T", AbilityId = "medic" },
            new() { PlayerId = "B2", SteamId = "76561198000000004", RosterTeam = "B", InitialSide = "T", AbilityId = "tank" },
        ],
    };

    private static AbilitySyncValidationContext Context() => new()
    {
        ExpectedMatchId = "match-1",
        ExpectedRevision = 1,
        ExpectedCatalogVersion = "ability-catalog-v1",
        ExpectedSeatCount = 4,
        KnownAbilityIds = ["medic", "berserker", "tank", "istaru", "witch"],
    };

    [Fact]
    public void Accepts_valid_complete_configuration()
    {
        var config = ValidConfig();
        config.ContentDigest = AbilitySyncDigest.Compute(config);
        Assert.Equal("ac32f1ad66252e7db94ea1373461f14bc7aaadefc271415346acf6a8afbf9189", config.ContentDigest);

        var result = AbilitySyncValidator.Validate(config, Context());

        Assert.True(result.Ok);
    }

    [Fact]
    public void Rejects_duplicate_steam_id_as_a_whole_transaction()
    {
        var config = ValidConfig();
        config.Seats[1].SteamId = config.Seats[0].SteamId;
        config.ContentDigest = AbilitySyncDigest.Compute(config);

        var result = AbilitySyncValidator.Validate(config, Context());

        Assert.Equal("DUPLICATE_STEAM_ID", result.Code);
    }

    [Fact]
    public void Rejects_unknown_banned_duplicate_and_multiple_global_unique_abilities()
    {
        var unknown = ValidConfig();
        unknown.Seats[0].AbilityId = "unknown";
        unknown.ContentDigest = AbilitySyncDigest.Compute(unknown);
        Assert.Equal("UNKNOWN_ABILITY", AbilitySyncValidator.Validate(unknown, Context()).Code);

        var banned = ValidConfig();
        banned.Seats[0].AbilityId = "witch";
        banned.ContentDigest = AbilitySyncDigest.Compute(banned);
        Assert.Equal("BANNED_ABILITY", AbilitySyncValidator.Validate(banned, Context()).Code);

        var duplicateTeam = ValidConfig();
        duplicateTeam.Seats[1].AbilityId = duplicateTeam.Seats[0].AbilityId;
        duplicateTeam.ContentDigest = AbilitySyncDigest.Compute(duplicateTeam);
        Assert.Equal("DUPLICATE_TEAM_ABILITY", AbilitySyncValidator.Validate(duplicateTeam, Context()).Code);

        var istaru = ValidConfig();
        istaru.Seats[0].AbilityId = "istaru";
        istaru.Seats[2].AbilityId = "istaru";
        istaru.ContentDigest = AbilitySyncDigest.Compute(istaru);
        Assert.Equal("GLOBAL_UNIQUE_ABILITY", AbilitySyncValidator.Validate(istaru, Context()).Code);
    }

    [Fact]
    public void Same_sync_or_content_digest_is_idempotent()
    {
        var config = ValidConfig();
        config.ContentDigest = AbilitySyncDigest.Compute(config);
        var applier = new AbilitySyncApplier(Context());

        var first = applier.Apply(config);
        var sameId = applier.Apply(config with { });
        var sameDigest = applier.Apply(config with { SyncId = "sync-2" });

        Assert.True(first.Ok);
        Assert.True(first.Applied);
        Assert.True(sameId.Ok);
        Assert.False(sameId.Applied);
        Assert.True(sameDigest.Ok);
        Assert.False(sameDigest.Applied);
        Assert.Equal("sync-1", applier.Current?.SyncId);
    }

    [Fact]
    public void Mixed_case_seat_ids_have_the_same_ordinal_digest_as_the_web()
    {
        var config = ValidConfig();
        config.Seats[0].PlayerId = "a1";
        Assert.Equal("d2c10f48d4bec2cee0c791e642dc589b8e5a8350cab5a493bd0719f73942d445",
            AbilitySyncDigest.Compute(config));
    }

    [Fact]
    public void A_new_transaction_uses_its_own_revision_but_cannot_overwrite_a_confirmed_revision()
    {
        var rejected = ValidConfig() with { ContentDigest = new string('a', 64) };
        Assert.False(new AbilitySyncApplier(Context()).Apply(rejected).Ok);
        var confirmed = ValidConfig() with { SyncId = "sync-confirmed", Revision = 3 };
        confirmed.ContentDigest = AbilitySyncDigest.Compute(confirmed);
        var thirdRevision = Context() with { ExpectedRevision = 3 };
        Assert.True(new AbilitySyncApplier(thirdRevision).Apply(confirmed).Applied);

        var replay = new AbilitySyncApplier(thirdRevision, confirmed);
        Assert.True(replay.Apply(confirmed with { SyncId = "sync-retry" }).Duplicate);
        var conflicting = ValidConfig() with { SyncId = "sync-conflict", Revision = 3, BannedAbilityIds = [] };
        conflicting.ContentDigest = AbilitySyncDigest.Compute(conflicting);
        Assert.Equal("REVISION_CONTENT_MISMATCH", replay.Apply(conflicting).Code);
        Assert.Equal(confirmed.ContentDigest, replay.Current?.ContentDigest);

        var stale = ValidConfig();
        stale.ContentDigest = AbilitySyncDigest.Compute(stale);
        Assert.Equal("STALE_REVISION", new AbilitySyncApplier(Context(), confirmed).Apply(stale).Code);
    }

    [Fact]
    public void Long_localized_failure_ack_keeps_identity_and_error_code_inside_the_console_limit()
    {
        var ack = new AbilitySyncFinalAckEnvelope("failed", Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), 3,
            new string('a', 64), 0, "ROLE_NOT_IMPLEMENTED", "职业 istaru 尚未在当前运行时实现，拒绝启动异能比赛。");
        Assert.Equal(ack, Read(ack));
        var bounded = Read(ack with { ErrorMessage = new string('错', 180) });
        Assert.Equal(ack with { ErrorMessage = null }, bounded);

        static AbilitySyncFinalAckEnvelope Read(AbilitySyncFinalAckEnvelope value)
        {
            var line = AbilitySyncInternalProtocol.FormatFinalAck(value);
            Assert.StartsWith("css_ability_sync_ack ", line);
            Assert.True(line.Length <= 511);
            return AbilitySyncInternalProtocol.Decode<AbilitySyncFinalAckEnvelope>(line.Split(' ')[1]);
        }
    }
}
