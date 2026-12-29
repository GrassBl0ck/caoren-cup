package cn.caotaicup.terrain;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.BiConsumer;
import java.util.function.Predicate;
import org.bukkit.Material;

import static org.bukkit.Material.*;

final class Field {
    static final int TOP = 79;
    static final int BOTTOM = 65;
    static final int OUT = 55;
    static final int[] SPAWNS = {0, -3, 3, -6, 6, 8};

    record Cell(int x, int y, int z) {
        Cell plus(int dx, int dy, int dz) { return new Cell(x + dx, y + dy, z + dz); }
    }

    record Zone(int second, int width, int depth, int floor, int ceiling, String warning) {
        boolean inside(Cell cell) {
            return Math.abs(cell.x) <= width && Math.abs(cell.z) <= depth
                    && cell.y >= floor && cell.y <= ceiling;
        }
    }

    static final List<Zone> ZONES = List.of(
            new Zone(0, 15, 11, OUT, 83, ""),
            new Zone(30, 12, 9, OUT, 83, "边缘塌落"),
            new Zone(52, 10, 8, OUT, 75, "上层和边缘塌落"),
            new Zone(74, 7, 6, OUT, 68, "中层和边缘塌落"),
            new Zone(90, 4, 4, BOTTOM, 68, "只留底层中间 9×9 格"));

    private final BiConsumer<Cell, Material> write;
    final Map<Cell, Material> base = new HashMap<>();
    final Map<Cell, Material> blocks = new HashMap<>();
    private int layout = -1;
    private int stage;
    private boolean warning;
    int targetsHit;
    int targetsTotal;

    Field(BiConsumer<Cell, Material> write) {
        this.write = write;
        select(0);
    }

    void select(int index) {
        if (layout != index) {
            layout = index;
            base.clear();
            draw();
        }
        reset();
    }

    private void draw() {
        for (int level = 0; level < 3; level++) {
            int y = TOP - 7 * level;
            for (int x = -15; x <= 15; x++) {
                for (int z = -11; z <= 11; z++) {
                    int a = Math.abs(x);
                    int b = Math.abs(z);
                    if (a + b > 23 || gap(level, a, b)) continue;
                    Material tile = switch (level) {
                        case 0 -> SMOOTH_QUARTZ;
                        case 1 -> PRISMARINE_BRICKS;
                        default -> POLISHED_DEEPSLATE;
                    };
                    if (a == 15 || b == 11 || a + b == 23) tile = YELLOW_CONCRETE;
                    else if (a == 12 && level == 0) tile = x < 0 ? RED_CONCRETE : BLUE_CONCRETE;
                    else if (a == 0 || b == 0) tile = SEA_LANTERN;
                    else if (a == 4 && b <= 4 || b == 4 && a <= 4) tile = GOLD_BLOCK;
                    else if (layout == 0 && (a + b) % 5 == 0) tile = LIGHT_BLUE_STAINED_GLASS;
                    if (layout == 0) {
                        if (level == 1 && a == 9 && b == 6 || level == 2 && a == 6 && b == 7) tile = LIME_CONCRETE;
                        else if (a == 11 && b < 9 && b % 3 != 0) tile = WARPED_PLANKS;
                    } else if (layout == 1) {
                        if (tile != GOLD_BLOCK && !(a == 12 && level == 0)) {
                            tile = b == 0 || b == 6 ? CUT_COPPER : (a + b) % 6 == 0 ? ORANGE_TERRACOTTA : SMOOTH_RED_SANDSTONE;
                            if (a == 0 && b % 2 == 0) tile = SHROOMLIGHT;
                        }
                        if (a == 7 && (b == 0 || b == 6)) tile = RAW_GOLD_BLOCK;
                    } else {
                        if (a <= 3 && (b == 3 || b == 8)) tile = LIGHT_BLUE_STAINED_GLASS;
                        else if (!(a == 12 && level == 0) && tile != GOLD_BLOCK && tile != SEA_LANTERN)
                            tile = b % 4 == 0 ? BLUE_CONCRETE : (a + b) % 4 == 0 ? LIGHT_BLUE_CONCRETE : SNOW_BLOCK;
                    }
                    Cell floor = new Cell(x, y, z);
                    base.put(floor, tile);
                    // Stagger cover between decks so a falling player has alternate landing routes.
                    boolean cover = switch (layout) {
                        case 0 -> a == 8 - level * 2 && b >= 2 && b <= 4
                                || b == 7 - level && a >= 1 && a <= 3;
                        case 1 -> a == 9 && b >= 4 && b <= 5 || b == 2 && a >= 5 && a <= 7;
                        default -> a == 6 + level && (b == 2 || b == 7) || a == 10 && b == 0;
                    };
                    if (cover) {
                        base.put(floor.plus(0, 1, 0), layout == 2 ? PACKED_ICE : WAXED_CUT_COPPER);
                        if (b != 4 && a != 3)
                            base.put(floor.plus(0, 2, 0), layout == 1 ? DARK_OAK_LOG : CYAN_STAINED_GLASS);
                    }
                }
            }
        }
    }

    private boolean gap(int level, int x, int z) {
        if (layout == 1) {
            // Three east-west mine tracks, with staggered crosscuts between decks.
            if (x >= 11 || z <= 1 || z == 6 || x == 3 || x == 7) return false;
            return z == 4 || z == 8 || x <= 1 && z < 6 || (x + level) % 4 < 2 && z >= 2;
        }
        if (layout == 2) {
            if (x <= 3) return z != 3 && z != 8 && !(level == 2 && z < 2);
            return x < 11 && (x == 8 - level && z >= 4 && z <= 6 || x == 5 && z < 2);
        }
        // Leave an open shaft above each launch tile.
        if (level == 0 && Math.abs(x - 9) <= 1 && Math.abs(z - 6) <= 1
                || level == 1 && Math.abs(x - 6) <= 1 && Math.abs(z - 7) <= 1) return true;
        return switch (level) {
            case 0 -> x <= 2 && z >= 2 || x >= 5 && x <= 6 && z <= 5;
            case 1 -> z >= 3 && z <= 4 && x >= 4 || x == 0 && z <= 1;
            default -> x >= 8 && x <= 10 && z >= 5 || x >= 2 && x <= 4 && z == 1;
        };
    }

    void reset() {
        boolean repaint = warning;
        stage = 0;
        warning = false;
        targetsTotal = 0;
        targetsHit = 0;
        for (Cell cell : blocks.keySet()) if (!base.containsKey(cell)) write.accept(cell, AIR);
        base.forEach((cell, material) -> {
            if (repaint || blocks.get(cell) != material) write.accept(cell, material);
        });
        blocks.clear();
        blocks.putAll(base);
    }

    void trainingTargets() {
        for (int y = BOTTOM; y <= TOP; y += 7) {
            for (int sign : new int[]{-1, 1}) {
                for (int z : new int[]{0, 4}) {
                    var target = new Cell(sign * (layout == 2 ? 4 : 3), y + 1, sign * z);
                    if (blocks.putIfAbsent(target, TARGET) == null) {
                        write.accept(target, TARGET);
                        targetsTotal++;
                    }
                }
            }
        }
    }

    void warn() {
        if (next() == null) return;
        warning = true;
        blocks.forEach((cell, tile) -> {
            // The floor warns of collapse; targets remain visible and hittable until it falls.
            if (tile != TARGET && !next().inside(cell)) write.accept(cell, ORANGE_STAINED_GLASS);
            else if (tile == LIME_CONCRETE && !next().inside(cell.plus(0, 7, 0))) write.accept(cell, SEA_LANTERN);
        });
    }

    Zone current() { return ZONES.get(stage); }
    Zone next() { return stage + 1 < ZONES.size() ? ZONES.get(stage + 1) : null; }

    void shrink() {
        if (next() == null) return;
        warning = false;
        stage++;
        blocks.keySet().removeIf(cell -> {
            if (current().inside(cell)) return false;
            write.accept(cell, AIR);
            return true;
        });
        if (layout == 0) blocks.replaceAll((cell, tile) -> {
            if (tile != LIME_CONCRETE || current().inside(cell.plus(0, 7, 0))) return tile;
            write.accept(cell, SEA_LANTERN);
            return SEA_LANTERN;
        });
    }

    boolean lift(Cell floor) {
        return blocks.get(floor) == LIME_CONCRETE && current().ceiling() >= floor.y() + 7
                && (next() == null || !warning || next().inside(floor.plus(0, 7, 0)));
    }

    boolean vein(Cell hit) { return layout == 1 && blocks.get(hit) == RAW_GOLD_BLOCK; }

    private int fracture(Cell bridge) {
        int count = 0;
        for (int x = -3; x <= 3; x++) {
            Cell cell = new Cell(x, bridge.y(), bridge.z());
            if (blocks.remove(cell, LIGHT_BLUE_STAINED_GLASS)) {
                write.accept(cell, AIR);
                count++;
            }
        }
        return count;
    }

    int demolish(Cell hit, boolean blast) {
        int removed = 0;
        for (int x = -1; x <= 1; x++) {
            for (int z = -1; z <= 1; z++) {
                if (!blast && x != 0 && z != 0) continue;
                for (int y = blast ? -1 : 0; y <= (blast ? 1 : 0); y++) {
                    Cell cell = hit.plus(x, y, z);
                    Material tile = blocks.remove(cell);
                    if (tile == TARGET) targetsHit++;
                    if (layout == 2 && tile == LIGHT_BLUE_STAINED_GLASS) removed += fracture(cell);
                    if (tile != null) {
                        write.accept(cell, AIR);
                        removed++;
                    }
                }
            }
        }
        return removed;
    }

    static List<Cell> construction(Cell origin, double yaw, boolean wall, boolean stairs) {
        int quadrant = Math.floorMod((int) Math.round(yaw / 90), 4);
        int dx = quadrant == 1 ? -1 : quadrant == 3 ? 1 : 0;
        int dz = quadrant == 0 ? 1 : quadrant == 2 ? -1 : 0;
        List<Cell> cells = new ArrayList<>();
        if (wall) {
            for (int height = 1; height <= 2; height++) {
                for (int offset : new int[]{0, -1, 1}) {
                    cells.add(origin.plus(dx * 3 - dz * offset, height, dz * 3 + dx * offset));
                }
            }
        } else {
            for (int i = 1; i <= 5; i++) {
                cells.add(origin.plus(dx * i, stairs ? i : 0, dz * i));
            }
        }
        return cells;
    }

    static List<Cell> pad(Cell floor) {
        return List.of(floor, floor.plus(1, 0, 0), floor.plus(-1, 0, 0),
                floor.plus(0, 0, 1), floor.plus(0, 0, -1));
    }

    boolean catchPlayer(Cell floor, Predicate<Cell> occupied) {
        if (!current().inside(floor) || blocks.containsKey(floor) || occupied.test(floor)) return false;
        var cells = pad(floor);
        build(cells, cells.size(), LIME_STAINED_GLASS, occupied);
        return true;
    }

    int build(List<Cell> plan, int budget, Material material, Predicate<Cell> occupied) {
        int count = 0;
        for (Cell cell : plan) {
            if (count >= budget) break;
            if (!current().inside(cell) || blocks.containsKey(cell) || occupied.test(cell)) continue;
            blocks.put(cell, material);
            write.accept(cell, warning && !next().inside(cell) ? ORANGE_STAINED_GLASS : material);
            count++;
        }
        return count;
    }
}
