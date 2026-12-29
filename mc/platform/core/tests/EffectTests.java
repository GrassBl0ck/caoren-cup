package cn.caotaicup.core;

import java.util.HashSet;
import java.util.Map;
import org.bukkit.Material;

public final class EffectTests {
    public static void main(String[] args) {
        if (!EffectTests.class.desiredAssertionStatus()) throw new IllegalStateException("Use -ea");
        var slots = new HashSet<Integer>();
        var keys = new HashSet<String>();
        for (Effect effect : Effect.values()) {
            assert slots.add(effect.slot) && effect.slot < 45;
            assert keys.add(effect.key());
            assert !effect.label(1).equals(effect.label(2)) && effect.label(0).equals("关闭");
        }
        var burst = new PickupBurst();
        burst.received(Material.IRON_INGOT, 0, 1);
        assert burst.drain(4).isEmpty();
        burst.received(Material.IRON_INGOT, 4, 5);
        burst.received(Material.IRON_INGOT, 2, 6);
        burst.received(Material.GOLD_INGOT, 1, 8);
        assert burst.drain(11).isEmpty();
        assert burst.drain(12).equals(Map.of(Material.IRON_INGOT, 6, Material.GOLD_INGOT, 1));
        assert burst.drain(13).isEmpty();
        int sum = 0;
        int updates = 0;
        for (int tick = 0; tick < 1000; tick++) {
            burst.received(Material.COPPER_INGOT, 4, tick);
            var batch = burst.drain(tick);
            if (!batch.isEmpty()) {
                updates++;
                sum += batch.get(Material.COPPER_INGOT);
            }
        }
        sum += burst.drain(1005).getOrDefault(Material.COPPER_INGOT, 0);
        assert sum == 4000 && updates > 80 && updates < 100;
        assert PickupGlyph.from(Map.of(Material.IRON_INGOT, 4, Material.GOLD_INGOT, 1), false) == null;
        assert PickupGlyph.from(Map.of(Material.COPPER_INGOT, 10, Material.IRON_INGOT, 1), true) == null;
        assert PickupGlyph.from(Map.of(Material.GOLD_INGOT, 1), true) == PickupGlyph.Gem.GOLD;
        assert PickupGlyph.from(Map.of(Material.DIAMOND, 2), false) == PickupGlyph.Gem.DIAMOND;
        assert PickupGlyph.from(Map.of(Material.EMERALD, 1, Material.DIAMOND, 2), false) == PickupGlyph.Gem.EMERALD;
        assert PickupGlyph.INTERVAL >= 20;
        for (String id : new String[]{"quiet", "gooseduck", "partyhub", "", "unknown"}) {
            assert !new SharedEffects(null, id).enabled();
        }
        for (String id : new String[]{"bedwars", "chain", "blastball", "terrain", "gravity", "crossage",
                "disaster", "ricochet", "grapple", "devour", "vector", "spiritsky", "cushion_a", "cushion_b"}) {
            assert new SharedEffects(null, id).enabled();
        }
        System.out.println("PASS: preferences, 4000 units in 1000 ticks, three rare glyph triggers, mode allowlist");
    }
}
