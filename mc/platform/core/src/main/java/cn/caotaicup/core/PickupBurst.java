package cn.caotaicup.core;

import java.util.EnumMap;
import java.util.Map;
import org.bukkit.Material;

/** Count only committed receipts. The high-frequency window is bounded, even for a fast retro forge. */
final class PickupBurst {
    private final EnumMap<Material, Integer> totals = new EnumMap<>(Material.class);
    private int first;
    private int last;

    void received(Material type, int amount, int tick) {
        if (amount <= 0) return;
        if (totals.isEmpty()) first = tick;
        last = tick;
        totals.merge(type, amount, Integer::sum);
    }

    Map<Material, Integer> drain(int tick) {
        if (totals.isEmpty() || (tick - last < 4 && tick - first < 10)) return Map.of();
        var batch = new EnumMap<>(totals);
        totals.clear();
        return batch;
    }
}
