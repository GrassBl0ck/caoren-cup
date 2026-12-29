package cn.caotaicup.legacy;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import org.bukkit.Bukkit;
import org.bukkit.Material;
import org.bukkit.NamespacedKey;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.world.ChunkLoadEvent;
import org.bukkit.plugin.java.JavaPlugin;

/**
 * Retired controls in the arcade copy of wifi_left's MiniGames a6cd13e.
 * Coordinates refer to this revision only; keep the map's LISENCE and credits.
 * Register only after validating the new arcade catalog, never on the original server.
 */
final class LegacySigns implements Listener {
    private record Area(NamespacedKey dimension, int chunkX, int chunkZ) {}
    private record Position(int x, int y, int z) {}

    private final Map<Area, List<Position>> retired = new HashMap<>();

    static void install(JavaPlugin plugin) {
        var signs = new LegacySigns();
        Bukkit.getPluginManager().registerEvents(signs, plugin);
        for (var world : Bukkit.getWorlds()) {
            for (var chunk : world.getLoadedChunks()) {
                signs.clear(world, chunk.getX(), chunk.getZ());
            }
        }
    }

    @EventHandler
    public void onLoad(ChunkLoadEvent event) {
        var chunk = event.getChunk();
        clear(event.getWorld(), chunk.getX(), chunk.getZ());
    }

    private void clear(World world, int chunkX, int chunkZ) {
        var positions = retired.get(new Area(world.getKey(), chunkX, chunkZ));
        if (positions == null) return;
        for (var pos : positions) {
            Block block = world.getBlockAt(pos.x(), pos.y(), pos.z());
            if (isSign(block)) block.setType(Material.AIR, false);
        }
    }

    // A structure restored after chunk load must not re-enable a command, even for one click.
    @EventHandler(priority = EventPriority.HIGHEST)
    public void onUse(PlayerInteractEvent event) {
        Block block = event.getClickedBlock();
        if (block == null || !isSign(block)) return;
        var area = new Area(block.getWorld().getKey(), block.getX() >> 4, block.getZ() >> 4);
        var positions = retired.get(area);
        if (positions == null || !positions.contains(new Position(block.getX(), block.getY(), block.getZ()))) return;
        event.setCancelled(true);
        block.setType(Material.AIR, false);
    }

    private static boolean isSign(Block block) {
        // On a fresh chunk Paper may still have lazy sign NBT. Read it while the
        // block is a sign so the subsequent block update cannot load it as air.
        return block.getType().name().endsWith("_SIGN")
                && block.getState() instanceof org.bukkit.block.Sign;
    }

    private void mark(String dimension, Position... positions) {
        var key = NamespacedKey.minecraft(dimension);
        for (var pos : positions) {
            var area = new Area(key, pos.x() >> 4, pos.z() >> 4);
            retired.computeIfAbsent(area, unused -> new ArrayList<>()).add(pos);
        }
    }

    // Only audited blocks: signs that choose jobs, weapons or routes, game objects and credits stay.
    private LegacySigns() {
        // repel
        mark("overworld",
                new Position(-35, 5, -12), new Position(-35, 5, -9), new Position(-33, 4, -6),
                new Position(-33, 5, -15), new Position(-33, 5, -12), new Position(-33, 5, -9),
                new Position(-33, 5, -6), new Position(-31, 5, -12), new Position(-31, 5, -9));
        // chair
        mark("overworld",
                new Position(-172, -51, -394), new Position(-160, -51, -394));
        // believer
        mark("overworld",
                new Position(13, 3, -46), new Position(14, 3, -46), new Position(14, 4, -46),
                new Position(14, 4, -42), new Position(14, 5, -46), new Position(15, 3, -46));
        // color
        mark("overworld",
                new Position(-36, 28, 31), new Position(-36, 28, 32), new Position(-36, 28, 33),
                new Position(-36, 28, 34), new Position(-36, 28, 35), new Position(-36, 29, 31),
                new Position(-36, 29, 32), new Position(-36, 29, 33), new Position(-36, 29, 34),
                new Position(-36, 29, 35), new Position(-36, 30, 31), new Position(-36, 30, 32),
                new Position(-36, 30, 33), new Position(-36, 30, 34), new Position(-36, 30, 35),
                new Position(-35, 33, 31), new Position(-35, 33, 32), new Position(-33, 33, 31),
                new Position(-33, 33, 32), new Position(-32, 29, 29), new Position(-32, 29, 37));
        // hideseek
        mark("overworld",
                new Position(400, 2, -431), new Position(406, 1, -437), new Position(406, 2, -437),
                new Position(406, 3, -437), new Position(412, 2, -432), new Position(412, 2, -431),
                new Position(412, 2, -430));
        // colorstorm
        mark("overworld",
                new Position(25, 33, -259), new Position(29, 33, -259));
        // hotpotever
        mark("overworld",
                new Position(-68, 61, -83), new Position(-67, 61, -85), new Position(-67, 61, -81),
                new Position(-66, 61, -85), new Position(-66, 61, -81), new Position(-65, 61, -85),
                new Position(-65, 61, -81), new Position(-64, 61, -83));
        // poolwar
        mark("overworld",
                new Position(-93, 18, -21), new Position(-93, 18, 0));
        // small_games/chess
        mark("overworld",
                new Position(84, 122, 29), new Position(84, 122, 30), new Position(84, 124, 26),
                new Position(85, 124, 26), new Position(85, 126, 20), new Position(90, 125, 19),
                new Position(90, 125, 20), new Position(90, 125, 21), new Position(90, 126, 19),
                new Position(90, 126, 20), new Position(90, 126, 21));
        // sneak
        mark("overworld",
                new Position(-154, 14, -6), new Position(-152, 19, -5), new Position(-150, 14, -6));
        // pacman
        mark("overworld",
                new Position(-151, -41, -255), new Position(-149, -36, -254), new Position(-147, -41, -255));
        // live
        mark("overworld",
                new Position(182, -61, 379), new Position(183, -61, 367), new Position(184, -61, 379));
        // miner
        mark("airworld",
                new Position(-102, -62, 482), new Position(-102, -61, 478), new Position(-102, -61, 482),
                new Position(-102, -60, 482));
        // fishing
        mark("overworld",
                new Position(-213, -59, 371), new Position(-213, -59, 379));
        // mining
        mark("airworld",
                new Position(-112, -62, 482), new Position(-112, -61, 478), new Position(-112, -61, 482),
                new Position(-112, -60, 482));
        // snow
        mark("overworld",
                new Position(-24, 33, -74), new Position(-22, 32, -76), new Position(-22, 32, -72),
                new Position(-22, 33, -76), new Position(-22, 33, -72), new Position(-22, 34, -76),
                new Position(-22, 34, -72), new Position(-20, 33, -74));
        // jumpice
        mark("overworld",
                new Position(3, 33, -147), new Position(5, 33, -149), new Position(7, 33, -147));
        // tntwars
        mark("overworld",
                new Position(496, 21, 239), new Position(496, 21, 240), new Position(496, 21, 241),
                new Position(496, 22, 240), new Position(502, 21, 234), new Position(502, 21, 246),
                new Position(502, 22, 234), new Position(502, 22, 246), new Position(508, 21, 239),
                new Position(508, 21, 240), new Position(508, 21, 241), new Position(508, 22, 240));
        // killerever
        mark("overworld",
                new Position(-245, -45, -286), new Position(-245, -45, -284), new Position(-245, -45, -282),
                new Position(-245, -44, -284), new Position(-245, -43, -284), new Position(-229, -44, -284));
        // one_arrow
        mark("overworld",
                new Position(-79, 38, 196), new Position(-79, 38, 204));
        // twolf
        mark("killerworld",
                new Position(15, 6, 26), new Position(15, 6, 27), new Position(15, 6, 28),
                new Position(15, 6, 29), new Position(15, 6, 30), new Position(15, 6, 31),
                new Position(15, 6, 32), new Position(15, 6, 33), new Position(15, 6, 34),
                new Position(15, 6, 35), new Position(15, 6, 36), new Position(15, 7, 26),
                new Position(15, 7, 27), new Position(15, 7, 28), new Position(15, 7, 29),
                new Position(15, 7, 30), new Position(15, 7, 31), new Position(15, 7, 32),
                new Position(15, 7, 33), new Position(15, 7, 34), new Position(15, 7, 35),
                new Position(15, 7, 36), new Position(15, 8, 26), new Position(15, 8, 27),
                new Position(15, 8, 28), new Position(15, 8, 29), new Position(15, 8, 30),
                new Position(15, 8, 31), new Position(15, 8, 32), new Position(15, 8, 33),
                new Position(15, 8, 34), new Position(15, 8, 35), new Position(15, 8, 36),
                new Position(15, 9, 31), new Position(20, 6, 30), new Position(20, 6, 32),
                new Position(28, 7, 40), new Position(30, 7, 13), new Position(30, 7, 50),
                new Position(32, 7, 40), new Position(41, 6, 31), new Position(50, 7, 28),
                new Position(50, 7, 30), new Position(50, 7, 32), new Position(50, 7, 34));
        // ballgame
        mark("overworld",
                new Position(778, -30, -173), new Position(778, -29, -173), new Position(783, -30, -178),
                new Position(783, -30, -168), new Position(788, -30, -173));
        // finder
        mark("overworld",
                new Position(72, -7, 572), new Position(74, -7, 568), new Position(74, -7, 576),
                new Position(76, -7, 572));
        // build_guess
        mark("parkourworld",
                new Position(-116, -48, 296), new Position(-116, -47, 292), new Position(-116, -47, 296),
                new Position(-116, -46, 296));
        // t_says
        mark("overworld",
                new Position(183, -51, 367), new Position(183, -51, 379), new Position(189, -51, 373));
        // build_parkour
        mark("parkourworld",
                new Position(-16, -48, 296), new Position(-16, -47, 292), new Position(-16, -47, 296),
                new Position(-16, -46, 296));
        // blockrace
        mark("airworld",
                new Position(144, -34, 219), new Position(150, -34, 219), new Position(150, -33, 219));
        // firstoutwins
        mark("airworld",
                new Position(199, -34, 94), new Position(199, -33, 94), new Position(202, -34, 91),
                new Position(205, -34, 94));
        // auction
        mark("overworld",
                new Position(-454, -44, 376), new Position(-452, -45, 381), new Position(-452, -44, 371),
                new Position(-452, -44, 381), new Position(-450, -44, 376));
        // ranch
        mark("overworld",
                new Position(-505, -44, 541), new Position(-503, -44, 536), new Position(-503, -44, 546),
                new Position(-501, -44, 541));
        // sculk
        mark("overworld",
                new Position(-360, -12, 258), new Position(-357, -12, 253), new Position(-357, -12, 263));
        // platform_drop
        mark("overworld",
                new Position(-367, 22, 361), new Position(-367, 22, 369), new Position(-363, 22, 365));
        // disaster/snow
        mark("airworld",
                new Position(320, -35, 160), new Position(320, -34, 149), new Position(320, -34, 160));
        // gemheist
        mark("overworld",
                new Position(673, -16, -341), new Position(673, -16, -331));
        // sheepwars
        mark("airworld",
                new Position(497, -60, 733), new Position(497, -60, 734), new Position(497, -60, 735),
                new Position(497, -59, 734), new Position(501, -60, 730), new Position(501, -60, 738),
                new Position(505, -60, 733), new Position(505, -60, 734), new Position(505, -60, 735),
                new Position(505, -59, 734));
        // duel
        mark("overworld",
                new Position(-111, 78, -88), new Position(-111, 79, -88), new Position(-108, 78, -95),
                new Position(-108, 78, -81));
        // pigfight
        mark("overworld",
                new Position(3, 33, -201), new Position(5, 32, -203), new Position(5, 33, -203),
                new Position(7, 33, -201));
        // battle
        mark("overworld",
                new Position(143, 29, -389), new Position(144, 29, -405), new Position(145, 29, -389));
        // endless_wolf
        mark("overworld",
                new Position(-375, 21, 624), new Position(-367, 21, 623), new Position(-367, 21, 624),
                new Position(-367, 21, 625), new Position(-367, 22, 623), new Position(-367, 22, 624),
                new Position(-367, 22, 625), new Position(-367, 23, 623), new Position(-367, 23, 624),
                new Position(-367, 23, 625));
        // job_pvp
        mark("overworld",
                new Position(-113, 7, 234));
        // hunger
        mark("airworld",
                new Position(433, -48, -308), new Position(455, -48, -308));
        // blaze
        mark("killerworld",
                new Position(61, 80, 362), new Position(61, 80, 376), new Position(61, 81, 362),
                new Position(61, 81, 376), new Position(61, 82, 362), new Position(61, 82, 376),
                new Position(68, 80, 367), new Position(68, 80, 369), new Position(68, 80, 371),
                new Position(68, 81, 367), new Position(68, 81, 369), new Position(68, 81, 371),
                new Position(68, 82, 369));
        // cloud
        mark("airworld",
                new Position(685, 45, 353), new Position(685, 46, 353), new Position(688, 44, 350),
                new Position(688, 45, 350), new Position(688, 45, 356), new Position(688, 46, 356),
                new Position(691, 45, 353), new Position(691, 46, 353));
        // pillar
        mark("airworld",
                new Position(-93, -61, 482), new Position(-92, -61, 478), new Position(-92, -61, 482),
                new Position(-92, -60, 482), new Position(-91, -61, 482));
        // surgame
        mark("airworld",
                new Position(-43, 182, -116), new Position(-43, 183, -116), new Position(-43, 184, -116),
                new Position(-40, 183, -119), new Position(-40, 183, -113), new Position(-37, 182, -117),
                new Position(-37, 182, -116), new Position(-37, 182, -115), new Position(-37, 183, -117),
                new Position(-37, 183, -116), new Position(-37, 183, -115), new Position(-37, 184, -116));
        // elytra
        mark("parkourworld",
                new Position(80, 108, 352), new Position(92, 108, 352));
        // desk
        mark("lobby",
                new Position(31, 7, 43), new Position(63, 6, 37), new Position(63, 6, 49),
                new Position(63, 7, 37), new Position(63, 7, 49), new Position(66, 6, 42),
                new Position(66, 6, 44), new Position(66, 7, 43));
        // bomb
        mark("overworld",
                new Position(411, -63, 598), new Position(411, -63, 599), new Position(411, -63, 600),
                new Position(411, -62, 598), new Position(411, -62, 599), new Position(411, -62, 600),
                new Position(411, -61, 599), new Position(411, -61, 600), new Position(413, -62, 604),
                new Position(414, -62, 604), new Position(415, -62, 604), new Position(416, -62, 592),
                new Position(417, -62, 592));
        // golf
        mark("golfworld",
                new Position(-126, -59, 115), new Position(-122, -60, 118), new Position(-122, -59, 112),
                new Position(-122, -59, 118), new Position(-121, -60, 118), new Position(-121, -59, 112),
                new Position(-121, -59, 118), new Position(-121, -58, 112), new Position(-121, -58, 118),
                new Position(-120, -60, 118), new Position(-120, -59, 112), new Position(-120, -59, 118),
                new Position(-109, -59, 115));
        // dropper
        mark("dropperworld",
                new Position(16, -58, 29), new Position(16, -58, 32), new Position(16, -58, 35),
                new Position(16, -58, 38), new Position(16, -58, 41), new Position(19, -58, 8),
                new Position(19, -58, 62), new Position(22, -58, 29), new Position(22, -58, 32),
                new Position(22, -58, 35), new Position(22, -58, 38), new Position(22, -58, 41));
        // rhythm
        mark("overworld",
                new Position(-452, -44, 327), new Position(-452, -44, 337));
        // sweeper
        mark("overworld",
                new Position(-454, -44, 288), new Position(-452, -44, 283), new Position(-452, -44, 293),
                new Position(-450, -44, 288));
        // quizzer
        mark("overworld",
                new Position(-454, -44, 420), new Position(-452, -44, 415), new Position(-452, -44, 425),
                new Position(-450, -44, 420));
        // blueprint
        mark("overworld",
                new Position(-505, -44, 288), new Position(-503, -44, 283), new Position(-503, -44, 293));
        // workshop
        mark("overworld",
                new Position(-505, -44, 414), new Position(-503, -44, 409), new Position(-503, -44, 419));
        // zombieever
        mark("overworld",
                new Position(347, 75, 20), new Position(347, 75, 21), new Position(347, 75, 22),
                new Position(347, 76, 20), new Position(347, 76, 21), new Position(347, 76, 22),
                new Position(347, 77, 21), new Position(355, 76, 21), new Position(355, 77, 21));
        // stronghold
        mark("lobby",
                new Position(189, -8, 190), new Position(189, -7, 190), new Position(189, -6, 190),
                new Position(192, -6, 190), new Position(194, -7, 188), new Position(195, -8, 188),
                new Position(195, -8, 192), new Position(196, -7, 188), new Position(198, -6, 190),
                new Position(201, -8, 190), new Position(201, -7, 190), new Position(201, -6, 190));
        // mutouren
        mark("parkourworld",
                new Position(32, -58, 421), new Position(44, -58, 421));
        // random_parkour
        mark("parkourworld",
                new Position(8, -53, 221), new Position(8, -53, 237));
        // parkourrace
        mark("parkourworld",
                new Position(12, -57, 304), new Position(12, -40, 297), new Position(12, -40, 301),
                new Position(12, -39, 301));
        // legacy
        mark("lobby",
                new Position(192, -58, 134));
        mark("overworld",
                new Position(-202, 15, 355), new Position(-202, 16, 355), new Position(20, 14, -2),
                new Position(21, 15, -6), new Position(23, 7, 2), new Position(24, 7, 11),
                new Position(24, 8, 11), new Position(24, 15, -9), new Position(24, 15, -6),
                new Position(25, 7, 11), new Position(25, 8, -11), new Position(25, 8, 11),
                new Position(25, 9, 11), new Position(25, 14, -3), new Position(26, 7, 11),
                new Position(26, 8, 11), new Position(26, 15, -8), new Position(27, 7, 2),
                new Position(28, 7, 0), new Position(28, 14, 6), new Position(28, 14, 10),
                new Position(29, 15, -7), new Position(30, 14, 6), new Position(30, 14, 10),
                new Position(32, 14, 2), new Position(33, 15, 2), new Position(35, 15, 2),
                new Position(36, 8, 0), new Position(36, 9, 0), new Position(58, 20, -52),
                new Position(58, 20, -51), new Position(72, 116, -15), new Position(74, 116, 43),
                new Position(243, 114, 64), new Position(243, 114, 65), new Position(431, 68, -264),
                new Position(431, 68, -260), new Position(670, -18, -51), new Position(670, -17, -51),
                new Position(671, -18, -52), new Position(671, -18, -50), new Position(671, -17, -52),
                new Position(671, -17, -50), new Position(672, -18, -51), new Position(672, -17, -51));
    }
}
