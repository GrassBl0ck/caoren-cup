package cn.caotaicup.terrain;

import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.UUID;
import java.util.stream.Stream;
import org.bukkit.Material;
import static cn.caotaicup.terrain.Field.Cell;
import static cn.caotaicup.terrain.Match.Change;
import static cn.caotaicup.terrain.Match.Side;
import static cn.caotaicup.terrain.Match.State;

public final class TerrainTests {
    private static final List<UUID> players = Stream.generate(UUID::randomUUID).limit(13).toList();

    private static void advance(Match match) {
        for (int i = 0; i < 200 && match.state != State.LIVE; i++) match.tick(match.teams.keySet());
        assert match.state == State.LIVE;
    }

    private static void rounds() {
        for (int i = 0; i <= 13; i++) {
            try {
                var match = new Match(players.subList(0, i), false);
                assert i >= 2 && i <= 12;
                assert match.survivors(Side.RED) - match.survivors(Side.BLUE) == i % 2;
            } catch (IllegalArgumentException error) {
                assert i < 2 || i > 12;
            }
        }
        for (int series = 0; series < 2; series++) {
            var match = new Match(players.subList(0, 4), false);
            for (int round = 1; round <= 3; round++) {
                advance(match);
                assert match.round == round && match.alive.size() == 4;
                match.leave(players.get(1), false);
                match.leave(players.get(3), false);
                assert match.tick(match.teams.keySet()) == (round < 3 ? Change.SCORE : Change.FINISH);
                assert match.red == round;
            }
            assert match.tick(match.teams.keySet()) == Change.NONE && match.red == 3;
        }
        var draw = new Match(players.subList(0, 2), false);
        for (int round = 1; round <= 3; round++) {
            advance(draw);
            if (round == 1) draw.alive.clear();
            else draw.elapsed = Match.DURATION - 1;
            assert draw.tick(draw.teams.keySet()) == (round == 3 ? Change.FINISH : Change.SCORE);
        }
        assert draw.red == 0 && draw.blue == 0 && draw.winner == null;
        var timed = new Match(players.subList(0, 3), false);
        advance(timed);
        timed.elapsed = Match.DURATION - 1;
        assert timed.tick(timed.teams.keySet()) == Change.SCORE && timed.red == 1;
        var solo = new Match(players.subList(0, 1), true);
        advance(solo);
        solo.alive.clear();
        assert solo.tick(solo.teams.keySet()) == Change.FINISH;
        var disconnected = new Match(players.subList(0, 1), true);
        disconnected.leave(players.getFirst(), false);
        assert disconnected.tick(java.util.Set.of()) == Change.ABORT;
    }

    private static void reconnect() {
        var match = new Match(players.subList(0, 4), false);
        advance(match);
        var online = new HashSet<>(match.teams.keySet());
        online.add(players.get(5));
        UUID red = players.get(0);
        UUID quit = players.get(2);
        match.leave(quit, true);
        match.leave(red, false);
        online.remove(red);
        assert match.tick(online) == Change.HOLD;
        for (int tick = 1; tick < Match.GRACE - 1; tick++) assert match.tick(online) == Change.NONE;
        assert match.elapsed == 0;
        online.add(red);
        assert match.tick(online) == Change.RESUME;
        assert !match.alive.contains(red);
        assert match.tick(online) == Change.SCORE;
        for (int i = 0; i < 140; i++) match.tick(online);
        assert match.state == State.LIVE && match.alive.size() == 3;
        assert match.alive.contains(red) && !match.alive.contains(quit) && !match.alive.contains(players.get(5));
        online.remove(red);
        match.leave(red, false);
        for (int i = 0; i < Match.GRACE; i++) match.tick(online);
        assert match.state == State.ABORTED;
    }

    private static void field() {
        var world = new HashMap<Cell, Material>();
        var field = new Field((cell, tile) -> {
            if (tile == Material.AIR) world.remove(cell);
            else world.put(cell, tile);
        });
        assert world.size() > 1500 && world.equals(field.base);
        for (var cell : world.keySet()) {
            assert world.containsKey(new Cell(-cell.x(), cell.y(), cell.z()));
            assert field.current().inside(cell);
        }
        for (int lane : Field.SPAWNS) {
            Cell floor = new Cell(12, Field.TOP, lane);
            assert world.containsKey(floor) && !world.containsKey(floor.plus(0, 1, 0));
        }
        field.trainingTargets();
        assert field.targetsTotal == 12;
        field.demolish(new Cell(3, Field.TOP + 1, 0), false);
        assert field.targetsHit == 1;
        field.warn();
        assert world.containsValue(Material.ORANGE_STAINED_GLASS);
        field.reset();
        assert field.targetsHit == 0 && field.base.equals(world);
        var origin = new Cell(-12, Field.TOP, 0);
        assert field.demolish(origin, false) == 5;
        assert field.demolish(origin, false) == 0;
        var wall = Field.construction(origin, -90, true, false);
        Cell blocked = wall.getFirst();
        assert blocked.equals(origin.plus(3, 1, 0));
        assert field.build(wall, 6, Material.GLASS, blocked::equals) == 5;
        assert !world.containsKey(blocked);
        assert field.demolish(blocked, true) >= 5;
        var stairs = Field.construction(origin, 180, false, true);
        assert stairs.getFirst().equals(origin.plus(0, 1, -1));
        assert field.build(stairs, 2, Material.GLASS, cell -> false) == 2;
        var bridge = Field.construction(origin, -90, false, false);
        assert bridge.getLast().equals(origin.plus(5, 0, 0));
        var pad = Field.pad(new Cell(0, Field.OUT, 0));
        assert field.build(pad, 5, Material.GLASS, cell -> false) == 5;
        assert field.build(Field.pad(new Cell(0, Field.OUT - 1, 0)), 5, Material.GLASS, cell -> false) == 0;
        while (field.next() != null) field.shrink();
        assert world.keySet().stream().allMatch(field.current()::inside);
        assert field.build(pad, 5, Material.GLASS, cell -> false) == 0;
        assert field.build(stairs, 5, Material.GLASS, cell -> false) == 0;
        field.reset();
        assert field.base.equals(world) && field.blocks.equals(world);
    }

    private static void variants() {
        var world = new HashMap<Cell, Material>();
        var field = new Field((c, m) -> { if (m == Material.AIR) world.remove(c); else world.put(c, m); });
        for (int index : new int[]{0, 1, 2, 0}) {
            field.select(index);
            assert world.equals(field.base) : "map left stale blocks";
            for (var cell : world.keySet())
                assert world.containsKey(new Cell(-cell.x(), cell.y(), cell.z()));
            for (int lane : Field.SPAWNS) {
                Cell start = new Cell(12, Field.TOP, lane);
                assert world.containsKey(start) && !world.containsKey(start.plus(0, 1, 0));
            }
            field.trainingTargets();
            assert field.targetsTotal == 12;
            switch (index) {
                case 0 -> {
                    Cell lift = new Cell(9, 72, 6);
                    assert field.lift(lift) && !world.containsKey(lift.plus(0, 7, 0));
                    field.demolish(lift, false);
                    assert !field.lift(lift);
                }
                case 1 -> {
                    Cell gold = new Cell(7, Field.TOP, 0);
                    assert field.vein(gold);
                    var kit = new Kit();
                    kit.reclaim(field.demolish(gold, false), true);
                    assert kit.stock == 17 && !field.vein(gold);
                }
                case 2 -> {
                    field.demolish(new Cell(12, Field.BOTTOM, 3), false);
                    assert world.containsKey(new Cell(0, Field.BOTTOM, 3)) : "distant hit broke the bridge";
                    field.demolish(new Cell(2, Field.TOP, 3), false);
                    for (int x = -3; x <= 3; x++) assert !world.containsKey(new Cell(x, Field.TOP, 3));
                    assert world.containsKey(new Cell(-2, Field.TOP, -3));
                }
            }
            while (field.next() != null) {
                long targets = world.values().stream().filter(tile -> tile == Material.TARGET).count();
                field.warn();
                assert world.values().stream().filter(tile -> tile == Material.TARGET).count() == targets;
                field.shrink();
            }
            assert world.keySet().stream().allMatch(field.current()::inside);
            field.reset();
            assert world.equals(field.base);
        }
    }

    private static void kit() {
        var kit = new Kit();
        assert kit.shoot(0, true) && !kit.shoot(1, false);
        assert kit.shoot(16, true) && !kit.shoot(32, false);
        for (int tick = 17; tick < 120; tick++) kit.reload(tick);
        assert kit.ammo == Kit.CAPACITY;
        kit.reclaim(27);
        assert kit.stock == 13;
        for (int i = 0; i < 20; i++) kit.reclaim(5);
        assert kit.stock == Kit.STOCK;
        for (int i = 0; i < 6; i++) {
            assert kit.canRescue();
            kit.rescue();
            assert kit.stock == Kit.STOCK - (i + 1) * 3;
        }
        assert kit.saves == 6 && !kit.canRescue();
        kit.reclaim(2);
        assert !kit.canRescue();
        kit.reclaim(1);
        assert kit.canRescue();
        kit.rescue();
        assert kit.stock == 0;
        kit.reclaim(2, true);
        kit.built(4, 100, 8);
        assert kit.stock == 2 && kit.placed == 4 && kit.nextBuild == 108;
        assert !kit.canRescue();
        var fresh = new Kit();
        assert fresh.stock == 10 && fresh.saves == 0;
    }

    private static void escape() {
        var field = new Field((c, m) -> {});
        for (int index = 0; index < 3; index++) {
            field.select(index);
            var floor = new Cell(0, Field.OUT, 0);
            int original = field.blocks.size();
            assert !field.catchPlayer(floor, floor::equals);
            assert !field.catchPlayer(floor.plus(0, -1, 0), c -> false);
            assert field.blocks.size() == original;
            Cell occupied = floor.plus(1, 0, 0);
            assert field.catchPlayer(floor, occupied::equals);
            assert !field.blocks.containsKey(occupied);
            assert field.blocks.size() == original + 4 && !field.catchPlayer(floor, c -> false);
            var kit = new Kit();
            kit.rescue();
            Cell edge = floor.plus(2, 0, 0);
            assert field.build(List.of(edge), kit.stock, Material.BLUE_STAINED_GLASS, c -> false) == 1;
            kit.built(1, 1, 3);
            for (int y = 1; y <= 6; y++) {
                var block = edge.plus(0, y, 0);
                assert field.build(List.of(block), kit.stock, Material.BLUE_STAINED_GLASS, block::equals) == 0;
                assert field.build(List.of(block), kit.stock, Material.BLUE_STAINED_GLASS, c -> false) == 1;
                kit.built(1, 1 + y * 3, 3);
            }
            assert kit.stock == 0 && kit.placed == 7;
            assert field.build(List.of(edge.plus(0, 7, 0)), kit.stock, Material.GLASS, c -> false) == 0;
            field.demolish(edge.plus(0, 6, 0), false);
            while (field.next() != null) field.shrink();
            assert !field.catchPlayer(floor, c -> false);
        }
    }

    public static void main(String[] args) {
        rounds();
        reconnect();
        field();
        kit();
        escape();
        variants();
        System.out.println("TERRAIN_OK roster, rounds, disconnect, field, kit, escape, variants");
    }
}
