package cn.caotaicup.bedwars;

import java.util.ArrayDeque;
import java.util.EnumMap;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;
import java.util.function.IntPredicate;

/** One team's upgrades and traps, scoped to a single match. */
final class TeamState {
    enum Upgrade {
        SHARP("锋利武器", 8), ARMOR("强化护甲", 5, 10, 20, 30), MINER("疯狂矿工", 4, 6),
        FORGE("资源熔炉", 4, 8, 12, 16), HOME("基地强化", 3, 6, 10), FEATHER("轻盈步伐", 4, 8);

        final String title;
        final int[] prices;
        Upgrade(String title, int... prices) {
            this.title = title;
            this.prices = prices;
        }
    }

    enum Trap {
        COUNTER("反攻"), FATIGUE("挖掘疲劳"), LIGHTNING("雷击"),
        WIND("风爆"), RECALL("紧急召回"), ALARM("战斗警报");

        final String title;
        Trap(String title) { this.title = title; }
    }

    record Ticket(UUID buyer, Trap trap) {}

    private final EnumMap<Upgrade, Integer> levels = new EnumMap<>(Upgrade.class);
    private final ArrayDeque<Ticket> traps = new ArrayDeque<>();
    private final Set<UUID> inside = new HashSet<>();

    int level(Upgrade upgrade) { return levels.getOrDefault(upgrade, 0); }

    int price(Upgrade upgrade) {
        int level = level(upgrade);
        return level >= upgrade.prices.length ? 0 : upgrade.prices[level];
    }

    boolean upgrade(Upgrade upgrade, int expectedLevel, IntPredicate charge) {
        int cost = price(upgrade);
        if (cost == 0 || level(upgrade) != expectedLevel || !charge.test(cost)) return false;
        levels.put(upgrade, expectedLevel + 1);
        return true;
    }

    int nextPrice() { return traps.size() == 3 ? 0 : 1 << traps.size(); }
    List<Ticket> queue() { return List.copyOf(traps); }

    boolean buy(UUID buyer, Trap trap, int quoted, IntPredicate charge) {
        if (quoted <= 0 || quoted != nextPrice() || !charge.test(quoted)) return false;
        traps.addLast(new Ticket(buyer, trap));
        return true;
    }

    boolean remove(UUID buyer, Ticket ticket) {
        return ticket.buyer().equals(buyer) && traps.removeIf(current -> current == ticket);
    }

    void leave(UUID id) { inside.remove(id); }

    Ticket enter(UUID id, boolean inBase, boolean immune) {
        if (!inBase) {
            leave(id);
            return null;
        }
        if (immune || !inside.add(id)) return null;
        return traps.pollFirst();
    }

    void loseBed() {
        traps.clear();
        inside.clear();
    }
}
