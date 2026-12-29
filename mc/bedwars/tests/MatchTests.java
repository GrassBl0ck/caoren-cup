package cn.caotaicup.bedwars;

import java.util.List;
import java.util.Set;
import java.util.UUID;

import static cn.caotaicup.bedwars.BedWarsMatch.Phase.*;
import static cn.caotaicup.bedwars.BedWarsMatch.Reason.*;
import static cn.caotaicup.bedwars.BedWarsMatch.State.*;

public final class MatchTests {
    private static final UUID A = UUID.randomUUID();
    private static final UUID B = UUID.randomUUID();
    private static final UUID C = UUID.randomUUID();
    private static final UUID D = UUID.randomUUID();
    private static long time;
    private static int checks;

    private static void check(boolean condition, String description) {
        if (!condition) throw new AssertionError(description);
        checks++;
    }

    private static BedWarsMatch lobby() {
        BedWarsMatch match = new BedWarsMatch(List.of("red", "blue", "green", "yellow"), () -> time);
        match.join(A, false);
        match.join(B, false);
        match.join(C, true);
        return match;
    }

    private static BedWarsMatch duel() {
        BedWarsMatch match = lobby();
        match.choose(A, "red");
        match.choose(B, "blue");
        if (!match.startNow(true)) throw new AssertionError("duel");
        return match;
    }

    private static void advance(BedWarsMatch match, long millis) {
        time += millis;
        match.tick();
    }

    private static void lobbyStatus() {
        var game = lobby();
        game.name(A, "甲");
        game.name(B, "乙");
        game.choose(A, "blue");
        game.setReady(A, true);
        check(game.lobbyStatus().equals(new BedWarsMatch.LobbyStatus(2, 1, true)), "spectator not counted");
        check(game.waitingNames(null).equals(List.of("乙")) && game.participant(B).team() == null,
                "preview never chooses a team");
        game.choose(B, "blue");
        check(!game.lobbyStatus().canStart() && !game.startNow(true), "same-team start disabled");
        check(game.waitingNames("blue").equals(List.of("甲", "乙")), "see selected players");
        game.waitingSpectator(B, false);
        check(game.lobbyStatus().canStart() && !game.participant(B).ready(), "automatic choice restores eligibility");
        game.disconnect(A);
        check(game.lobbyStatus().entrants() == 1 && !game.lobbyStatus().canStart(), "leaver removed from count");
        game.choose(C, "blue");
        check(game.startNow(true) && game.participant(C).competing(), "eligible roster can start");
        game.die(C, B);
        check(game.participant(C).competing(), "pending respawn still requires forfeit confirmation");
        game.forceEliminate(C);
        check(!game.participant(C).competing(), "eliminated players no longer forfeit");
    }

    private static void formats() {
        BedWarsMatch match = new BedWarsMatch(List.of("red", "blue"), () -> time);
        match.join(A, false);
        check(!match.startNow(true), "single player rejected");
        match.choose(A, "blue");
        for (UUID id : List.of(B, C, D)) {
            match.join(id, false);
            match.choose(id, "red");
        }
        check(match.startNow(true) && match.participant(D).team().equals("red"), "1v3 retained");
        match.breakBed(A, "red");
        match.disconnect(B);
        match.join(B, false);
        check(match.participant(B).state() == ELIMINATED && match.result() == null,
                "eliminated player watches while team competes");
        match.withdraw(C, false);
        match.withdraw(D, false);
        check(match.result().winningTeam().equals("blue"), "last team after confirmed leaves");

        List<String> colors = List.of("red", "blue", "green", "yellow", "pink", "white", "cyan", "gray");
        match = new BedWarsMatch(colors, () -> time);
        for (int i = 0; i < colors.size(); i++) match.join(UUID.randomUUID(), false);
        check(match.startNow(true) && match.beds().equals(Set.copyOf(colors)), "eight teams filled");
    }

    private static void spectatorTeamSelection() {
        var match = lobby();
        match.choose(A, "red");
        match.setReady(A, true);
        match.waitingSpectator(A, true);
        check(!match.choose(A, "missing") && !match.setReady(A, true)
                && match.participant(A).state() == SPECTATOR, "invalid choice leaves spectator out");
        check(!match.choose(D, "blue"), "cannot select before admission");
        check(match.choose(A, "blue") && match.participant(A).state() == BedWarsMatch.State.WAITING
                && match.participant(A).team().equals("blue") && !match.participant(A).ready(),
                "a valid pick returns a spectator to the roster unready");
        check(match.setReady(A, true) && match.choose(A, "blue") && match.participant(A).ready(),
                "reselecting the same team preserves readiness");
        check(match.choose(B, "red") && match.startNow(true) && match.participant(A).team().equals("blue"),
                "manual team survives start");
        check(!match.choose(C, "red") && match.participant(C).state() == SPECTATOR
                && !match.choose(A, "red"), "live match rejects stale picks");
    }

    private static void manualStart() {
        BedWarsMatch match = lobby();
        match.choose(A, "red");
        match.choose(B, "red");
        check(!match.startNow(true), "admin cannot start one team");
        match.setReady(A, true);
        match.setReady(B, true);
        check(!match.startNow(true), "even ready players on one team cannot start");
        match.choose(B, "blue");
        check(!match.participant(B).ready(), "switch clears readiness");
        match.setReady(B, true);
        advance(match, 6000);
        check(match.phase() == BedWarsMatch.Phase.WAITING && match.participant(A).ready(),
                "ready is a status, not an automatic start");
        check(!match.startNow(false), "ready players cannot start without administrator permission");
        match.setReady(B, false);
        check(!match.participant(B).ready(), "ready can still be cancelled");
        match.setReady(B, true);
        match.join(D, false);
        match.waitingSpectator(D, true);
        advance(match, 6000);
        check(match.phase() == BedWarsMatch.Phase.WAITING, "spectating cannot trigger a start");
        match.waitingSpectator(D, false);
        match.disconnect(D);
        advance(match, 6000);
        check(match.phase() == BedWarsMatch.Phase.WAITING, "departure cannot trigger a start");
        match.join(D, false);
        check(match.startNow(true) && !match.startNow(true), "admin can start once without every ready flag");
        check(match.participant(D).team().equals("green"), "fill smallest team");
        check(match.beds().equals(Set.of("red", "blue", "green")), "no empty team beds");
    }

    private static void lossOfBed() {
        BedWarsMatch match = duel();
        match.disconnect(B);
        check(match.result() == null && !match.participant(B).online(), "offline team still competes");
        check(!match.breakBed(A, "red") && match.breakBed(A, "blue"), "only enemy bed");
        match.disconnect(B);
        check(match.result() == null, "duplicate disconnect does not evaluate a new death");
        match.join(B, false);
        check(match.participant(B).state() == ELIMINATED, "rejoin after bed loss eliminates");
        check(match.deaths(B) == 1, "final death counted once");
        var result = match.result();
        check(result.reason() == LAST_TEAM && result.winningTeam().equals("red") && result.recordStats(), "last team wins");
        match.join(B, false);
        advance(match, 1_800_000);
        check(!match.abort(STOP) && match.result() == result, "late events cannot re-settle");
    }

    private static void reconnect() {
        BedWarsMatch match = duel();
        match.disconnect(B);
        match.join(B, false);
        check(match.participant(B).state() == RESPAWNING && match.deaths(B) == 1, "reconnect is a death");
        advance(match, 9999);
        match.join(B, false);
        check(match.secondsRemaining(B) == 1 && match.deaths(B) == 1, "duplicate join does not reset timer");
        advance(match, 1);
        check(match.participant(B).state() == ALIVE && match.protectedFromDamage(B), "ten second respawn");
        match.attack(B);
        check(!match.protectedFromDamage(B), "attack cancels protection");
        match.die(B);
        match.disconnect(B);
        advance(match, 7000);
        match.join(B, false);
        check(match.deaths(B) == 2 && match.secondsRemaining(B) == 10, "offline pending death not charged twice");
        advance(match, 13000);
        advance(match, 3000);
        check(!match.protectedFromDamage(B), "protection expired");
        match.die(B);
        match.disconnect(B);
        match.breakBed(A, "blue");
        match.join(B, false);
        check(match.participant(B).state() == ELIMINATED && match.deaths(B) == 3, "pending offline loss");
    }

    private static void respawn() {
        BedWarsMatch match = duel();
        check(match.die(B) && !match.die(B), "only one death");
        check(!match.breakBed(B, "red"), "dead player cannot break a bed");
        match.breakBed(A, "blue");
        advance(match, 4999);
        check(match.participant(B).state() == RESPAWNING, "still waiting");
        advance(match, 1);
        check(match.participant(B).state() == ALIVE, "earned respawn survives bed loss");
        match.die(B);
        check(match.result().reason() == LAST_TEAM, "final death");
        match = duel();
        match.die(B);
        match.breakBed(A, "blue");
        match.disconnect(B);
        advance(match, 5000);
        check(match.participant(B).state() == ELIMINATED, "no-bed quit cancels pending respawn");
    }

    private static void finishingBlows() {
        for (var cause : BedWarsMatch.Hit.values()) {
            check(!cause.meleeImpact(BedWarsMatch.Finish.NORMAL), "noncritical finish: " + cause);
            check(!cause.meleeImpact(BedWarsMatch.Finish.VOID), "void finish: " + cause);
            boolean eligible = cause == BedWarsMatch.Hit.MELEE || cause == BedWarsMatch.Hit.MACE;
            check(cause.meleeImpact(BedWarsMatch.Finish.CRITICAL) == eligible, "critical finish: " + cause);
        }
    }

    private static void voidCredit() {
        BedWarsMatch match = duel();
        match.recordHit(A, B, BedWarsMatch.Hit.ARROW);
        match.recordHit(A, B, BedWarsMatch.Hit.WIND);
        match.recordHit(A, A, BedWarsMatch.Hit.TNT);
        advance(match, 15_000);
        check(match.lastHit(A) == BedWarsMatch.Hit.WIND, "last enemy weapon survives self hit");
        check(B.equals(match.voidAttacker(A)), "15s inclusive");
        match.die(A, match.voidAttacker(A));
        check(match.voidAttacker(A) == null, "death clears credit");
        check(!match.die(A, B) && match.combatStats(B).kills() == 1, "duplicate lethal event ignored");
        advance(match, 5000);
        match.recordHit(A, B);
        advance(match, 15_001);
        check(match.voidAttacker(A) == null, "15s + 1ms expired");
        match.breakBed(B, "red");
        match.die(A, B);
        check(match.combatStats(B).finalKills() == 1, "final kill recorded once");
    }

    private static void separateClocks() {
        long[] game = {0};
        long[] wall = {1_000_000};
        BedWarsMatch match = new BedWarsMatch(List.of("red", "blue"), () -> game[0], () -> wall[0]);
        match.join(A, false);
        match.join(B, false);
        match.choose(A, "red");
        match.choose(B, "blue");
        check(match.startNow(true), "start with independent clocks");
        match.die(B, A);
        wall[0] += 60_000;
        match.tick();
        check(match.timeline().seconds() == 0 && match.secondsRemaining(B) == 5, "freeze pauses gameplay");
        game[0] += 5_000;
        match.tick();
        check(match.participant(B).state() == ALIVE && match.protectedFromDamage(B), "step advances respawn");
        match.disconnect(A);
        match.disconnect(B);
        game[0] += 900_000;
        match.tick();
        check(match.result() == null && match.timeline().seconds() == 905, "sprint does not expire reconnect grace");
        wall[0] += 600_000;
        match.tick();
        check(match.result().reason() == OFFLINE_TIMEOUT, "frozen server still expires real offline grace");
    }

    private static void timers() {
        BedWarsMatch match = duel();
        match.disconnect(A);
        match.disconnect(B);
        advance(match, 599999);
        match.join(D, false);
        check(match.participant(D).state() == SPECTATOR && match.result() == null, "late spectator");
        advance(match, 1);
        check(match.result().reason() == OFFLINE_TIMEOUT && !match.result().recordStats(), "spectator cannot keep match alive");

        match = duel();
        match.disconnect(A);
        match.disconnect(B);
        advance(match, 599999);
        match.join(A, false);
        advance(match, 2);
        check(match.result() == null, "return cancels timeout");
        match.disconnect(A);
        advance(match, 1_800_000);
        check(match.result().reason() == OFFLINE_TIMEOUT, "earlier timeout beats delayed tick");

        match = duel();
        advance(match, 1_200_000);
        check(match.beds().isEmpty(), "global bed loss");
        advance(match, 600_000);
        check(match.result().reason() == TIME_LIMIT && match.result().recordStats(), "normal draw");
    }

    private static void management() {
        BedWarsMatch match = duel();
        check(match.addSubstitute(C, "red") && !match.addSubstitute(C, "blue"), "substitute once");
        check(match.changeTeam(C, "blue"), "move active player");
        match.withdraw(B, true);
        match.disconnect(B);
        match.join(B, false);
        check(match.participant(B).state() == REMOVED, "removed player cannot return as active");
        match.withdraw(C, false);
        check(match.participant(C).state() == WITHDRAWN && !match.result().recordStats(), "changed roster not scored");
        match = duel();
        check(match.changeTeam(A, "blue") && !match.result().recordStats(), "forced switch unscored");
        match = duel();
        check(match.abort(SWITCH) && !match.result().recordStats(), "game switch unscored");
        match = duel();
        check(match.forceEliminate(A) && !match.result().recordStats(), "admin elimination unscored");
        match = duel();
        match.die(A);
        check(match.forceRespawn(A) && match.participant(A).state() == ALIVE, "manual revival");
        match.withdraw(B, false);
        check(!match.result().recordStats(), "manual revival unscored");
        match = duel();
        check(match.forceResult("blue") && !match.result().recordStats() && !match.forceResult(null), "forced result locks");
        match = lobby();
        match.waitingSpectator(B, true);
        check(!match.startNow(true), "spectator cannot satisfy minimum");
        match.waitingSpectator(B, false);
        check(match.startNow(true), "rejoin before start");
        BedWarsMatch next = lobby();
        check(!next.id().equals(match.id()) && !next.participant(A).ready()
                && next.participant(A).team() == null, "next match independent");
    }

    private static void mapPages() {
        var duel = new MapRotation.Format(false, 2);
        var quad = new MapRotation.Format(false, 4);
        var eight = new MapRotation.Format(false, 8);
        var retro = new MapRotation.Format(true, 2);
        var entries = new java.util.ArrayList<MapRotation.Entry>();
        var expected = new java.util.ArrayList<String>();
        for (int i = 0; i < 73; i++) {
            entries.add(new MapRotation.Entry("duel-" + i, duel));
            expected.add("duel-" + i);
            entries.add(new MapRotation.Entry("retro-" + i, retro));
            if (i < 36) entries.add(new MapRotation.Entry("quad-" + i, quad));
        }
        entries.add(new MapRotation.Entry("eight", eight));
        var maps = new MapRotation(entries);
        var visible = new java.util.ArrayList<String>();
        for (int i = 0; i < 3; i++) visible.addAll(maps.page(duel, i).entries());
        check(visible.equals(expected), "pagination lists only the selected ruleset and team count");
        check(maps.page(duel, 1).entries().getFirst().equals("duel-36"), "filter before pagination");
        check(maps.page(duel, 2).entries().equals(List.of("duel-72")), "last partial page");
        check(maps.page(quad, 9).index() == 0 && maps.page(quad, 0).total() == 1, "no empty trailing pages");
        check(maps.page(eight, -1).entries().getFirst().equals("eight"), "single eight-team map");
        check(maps.page(retro, 2).entries().equals(List.of("retro-72")), "retro does not leak classic maps");
        check(maps.compatible(new MapRotation.Format(true, 8)).isEmpty(), "absent combinations stay unavailable");
        check(maps.mode() == MapRotation.Mode.FIXED, "browsing does not change rotation");
    }

    private static void rotation() {
        var two = new MapRotation.Format(false, 2);
        var four = new MapRotation.Format(false, 4);
        var eight = new MapRotation.Format(false, 8);
        var maps = new MapRotation(List.of(new MapRotation.Entry("a", two), new MapRotation.Entry("b", four),
                new MapRotation.Entry("retro", new MapRotation.Format(true, 2)),
                new MapRotation.Entry("c", two), new MapRotation.Entry("d", two), new MapRotation.Entry("e", eight)));
        var random = new java.util.Random(9);
        check(maps.choose("a", two, random).equals("a"), "fixed map");
        maps.setMode(MapRotation.Mode.SEQUENCE);
        check(maps.choose("a", two, random).equals("c"), "skip incompatible");
        check(maps.choose("d", two, random).equals("a"), "wrap sequence");
        maps.setMode(MapRotation.Mode.RANDOM);
        Set<String> candidates = new java.util.HashSet<>();
        for (int n = 0; n < 30; n++) candidates.add(maps.choose("a", two, random));
        check(candidates.equals(Set.of("a", "c", "d")), "random uses exactly the supported teams");
        check(maps.choose("e", eight, random).equals("e"), "single compatible map");
        maps.setMode(MapRotation.Mode.FIXED);
        check(maps.choose("c", two, random).equals("c"), "administrator fixes the chosen map");
        BedWarsMatch selected = duel();
        var before = selected.id();
        selected.retarget(List.of("yellow", "blue", "gray", "red"));
        check(selected.id().equals(before) && selected.participant(A).team().equals("red")
                && selected.participant(B).team().equals("blue"), "automatic map rotation keeps roster");
        selected.retarget(List.of("green", "blue", "white", "yellow"));
        String remapped = selected.participant(A).team();
        check(Set.of("green", "white").contains(remapped) && selected.beds().equals(Set.of(remapped, "blue")),
                "unavailable color remapped once");
    }

    private static void sharedPurchases() {
        var team = new TeamState();
        var diamonds = new java.util.concurrent.atomic.AtomicInteger(40);
        java.util.function.IntPredicate pay = cost -> diamonds.addAndGet(-cost) >= 0;
        check(team.upgrade(TeamState.Upgrade.SHARP, 0, pay), "buy sharp");
        check(!team.upgrade(TeamState.Upgrade.SHARP, 0, pay) && diamonds.get() == 32, "no double charge");
        check(team.buy(A, TeamState.Trap.WIND, 1, pay), "first trap");
        check(!team.buy(B, TeamState.Trap.WIND, 1, pay), "reject stale trap price");
        check(team.buy(A, TeamState.Trap.WIND, 2, pay), "duplicate trap");
        check(team.buy(B, TeamState.Trap.ALARM, 4, pay) && team.nextPrice() == 0, "queue full");
        var ticket = team.queue().get(1);
        check(!team.remove(B, ticket), "only buyer may remove");
        check(team.remove(A, ticket) && team.queue().size() == 2 && diamonds.get() == 25, "remove exactly one, no refund");
        check(team.enter(C, true, true) == null, "milk immunity");
        check(team.enter(C, true, false).trap() == TeamState.Trap.WIND, "milk expires while inside");
        check(team.enter(C, true, false) == null, "same entry cannot retrigger");
        check(team.enter(D, true, false).trap() == TeamState.Trap.ALARM, "second intruder same tick");
        team.buy(A, TeamState.Trap.RECALL, 1, pay);
        team.loseBed();
        check(team.queue().isEmpty(), "bed destroyed clears traps");
    }

    private static void delayedEvents() {
        var match = duel();
        var timeline = match.timeline();
        advance(match, 1_141_000);
        check(timeline.drain().equals(List.of(240, 480, 720, 960, 1140)), "late bed warning");
        advance(match, 60_000);
        check(timeline.drain().equals(List.of(1200)), "expired warnings discarded");
        advance(match, 290_000);
        check(timeline.drain().equals(List.of(1490)), "only most recent erosion warning");
        advance(match, 10_000);
        check(timeline.drain().equals(List.of(1500)), "erosion fires once");
        match = duel();
        match.addSubstitute(C, "red");
        match.recordHit(B, A);
        check(match.changeTeam(A, "blue") && match.voidAttacker(B) == null, "no credit to a new teammate");
        match.recordHit(A, C);
        check(match.changeTeam(A, "red") && match.voidAttacker(A) == null, "clear stale hit when changing team");
        match = duel();
        match.addSubstitute(C, "blue");
        match.forceEliminate(C);
        match.disconnect(A);
        match.disconnect(B);
        check(match.canRejoin(A) && !match.canRejoin(C), "only an offline contender can rejoin");
        check(match.forceRespawn(C), "manager restored the sole online player");
        advance(match, 600_001);
        check(match.result() == null, "forced return cancels all-offline deadline");
    }

    private static void clockRules() {
        var game = duel();
        Timeline timeline = game.timeline();
        check(timeline.jump(960) && timeline.drain().equals(List.of(240, 480, 720, 960)), "crossed resource events once");
        check(!timeline.jump(480), "cannot reverse a completed event");
        check(timeline.setRemaining(60) && timeline.drain().equals(List.of(1140)), "one minute warning");
        timeline.resetStage();
        timeline.setRemaining(60);
        check(timeline.drain().isEmpty(), "no duplicate warnings");
        timeline.jump(1200);
        game.tick();
        check(game.beds().isEmpty(), "admin destroys beds");
        timeline.jump(1500);
        advance(game, 150_000);
        int progress = timeline.progress();
        timeline.resetStage();
        check(timeline.progress() == progress, "reset cannot rebuild islands");
        for (boolean octagon : List.of(false, true)) {
            var plan = new ErosionPlan(95, octagon);
            check(plan.halfSize(0) == 95.5 && plan.halfSize(5300) == 7.5, "border end points");
            check(plan.sweptAt(7, 7) == ErosionPlan.NEVER && plan.sweptAt(-7, -7) == ErosionPlan.NEVER,
                    "centre corners remain");
            check(plan.sweptAt(8, 0) == 5300 && plan.sweptAt(0, -8) + ErosionPlan.MAX_DELAY == 5400,
                    "last ring cleared by 29:30");
            for (int r = 8; r <= 96; r++) {
                check(plan.sweptAt(r, 0) == plan.sweptAt(0, -r), "mirrored axes");
                check(plan.sweptAt(r, r) <= plan.sweptAt(r, 0), "corners swept no later than axes");
                check(plan.sweptAt(r, 0) < plan.sweptAt(r - 1, 0), "continuous shrink");
            }
            check(plan.sweptAt(50, 49) == plan.sweptAt(-49, 50), "diagonal symmetry");
            if (octagon) {
                check(plan.sweptAt(8, 8) < plan.sweptAt(8, 0), "last diagonal touches before square");
                check(Math.abs(plan.sweptAt(71, 0) - plan.sweptAt(51, -48)) < 100, "windmill homes within 5s");
                check(plan.corner(0) < plan.halfSize(0) && plan.corner(5300) == 7.5, "octagon to square");
            } else {
                check(plan.sweptAt(50, 49) == plan.sweptAt(50, 0), "vanilla square");
            }
        }
        check(!timeline.setRemaining(301), "cannot extend past stage start");
        timeline.jump(1800);
        game.tick();
        check(game.result().reason() == TIME_LIMIT, "force through natural timer");
    }

    private static void retro() {
        var match = new BedWarsMatch(List.of("Red", "Green", "Blue", "Yellow"), () -> time, () -> time, true);
        match.join(A, false);
        match.join(B, false);
        match.choose(A, "Red");
        match.choose(B, "Blue");
        check(match.startNow(true), "retro four bases two players");
        var timeline = match.timeline();
        check(timeline.remaining() == 1200 && !timeline.jump(960), "no diamond or emerald phases");
        match.disconnect(B);
        match.join(B, false);
        check(match.secondsRemaining(B) == 10, "retro reconnect");
        advance(match, 13000);
        check(match.die(B), "retro ordinary death");
        match.breakBed(A, "Blue");
        advance(match, 2999);
        check(match.participant(B).state() == RESPAWNING, "retro still waiting");
        advance(match, 1);
        check(match.participant(B).state() == ALIVE && match.protectedFromDamage(B), "retro pending revive after bed loss");
        timeline.resetStage();
        check(timeline.remaining() == 1200, "reset starts at zero");
        check(timeline.jump(1200) && timeline.drain().equals(List.of(1200)), "retro only bed event");
        check(timeline.jump(1500) && timeline.drain().equals(List.of(1500)), "retro erosion");
        advance(match, 300000);
        check(match.phase() == ENDED, "retro timeout");
        var economy = new RetroEconomy();
        String team = "Red";
        var generator = new RetroEconomy.Generator();
        for (var resource : RetroEconomy.Resource.values()) {
            int interval = economy.interval(resource);
            int total = 0;
            for (int i = 1; i < interval; i++) total += generator.advance(interval, 0);
            check(total == 0 && generator.advance(interval, 0) == 1, "first output " + resource);
        }
        check(!economy.upgrade(team, 0, cost -> false) && economy.level(team) == 0, "no silver");
        for (int i = 0; i < 3; i++) {
            int cost = 4 << i;
            check(economy.upgrade(team, i, payment -> payment == cost), "silver upgrade " + cost);
            check(!economy.upgrade(team, i, payment -> true), "stale quote");
        }
        check(!economy.upgrade(team, 3, cost -> true) && RetroEconomy.capacity(3) == 320, "forge cap");
        int interval = economy.adjust(RetroEconomy.Resource.COPPER, -10);
        int amount = 0;
        for (int tick = 0; tick < 20; tick++) amount += generator.advance(interval, economy.level(team));
        check(amount == 8, "accelerated copper");
        economy.clearRound();
        check(economy.level(team) == 0 && economy.interval(RetroEconomy.Resource.COPPER) == 10, "reset only upgrades");
        check(BlastRules.retroTnt("CHEST") && BlastRules.retroTnt("SMOOTH_SANDSTONE")
                && BlastRules.retroTnt("COBWEB") && !BlastRules.retroTnt("ENDER_CHEST"), "retro blast whitelist");
    }

    public static void main(String[] args) {
        retro();
        check(BlastRules.breaks(BlastRules.Kind.FIREBALL, "BLUE_WOOL"), "wool breaks");
        check(!BlastRules.breaks(BlastRules.Kind.FIREBALL, "BLUE_CONCRETE"), "concrete fireball");
        check(BlastRules.breaks(BlastRules.Kind.TNT, "BLUE_CONCRETE"), "concrete TNT");
        check(!BlastRules.breaks(BlastRules.Kind.TNT, "BLUE_STAINED_GLASS"), "glass protects");
        check(!BlastRules.breaks(BlastRules.Kind.TNT, "BLUE_BED"), "bed protects");
        check(BlastRules.tntDamage(true, 40) == 6 && BlastRules.tntDamage(false, 40) == 12, "TNT caps");
        check(BlastRules.tntDamage(false, 2.5) == 2.5 && BlastRules.tntDamage(true, 0) == 0, "TNT falloff");
        check(!BlastRules.breaks(BlastRules.Kind.WIND, "RED_WOOL"), "wind preserves blocks");
        check(BlastRules.maceDamage(1.99, false) == 4 && BlastRules.maceDamage(2, false) == 5.6, "mace threshold");
        check(BlastRules.maceDamage(100, true) == 14, "mace upper bound");
        delayedEvents();
        clockRules();
        sharedPurchases();
        mapPages();
        rotation();
        lobbyStatus();
        formats();
        spectatorTeamSelection();
        manualStart();
        lossOfBed();
        reconnect();
        respawn();
        finishingBlows();
        voidCredit();
        timers();
        separateClocks();
        management();
        System.out.println("PASS: " + checks + " BedWars checks");
    }
}
