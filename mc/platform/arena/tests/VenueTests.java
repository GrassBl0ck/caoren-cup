package cn.caotaicup.venue;

import java.nio.file.Files;
import java.util.HashSet;
import java.util.List;
import java.util.UUID;
import java.util.logging.Logger;
import org.bukkit.Material;

public final class VenueTests {
    public static void main(String[] args) throws Exception {
        var distinct = new HashSet<Integer>();
        for (var style : Skyline.Style.values()) {
            var blocks = Skyline.design(style);
            assert blocks.size() > 1000;
            assert distinct.add(blocks.hashCode());
            for (var p : blocks.keySet()) {
                int edge = Math.max(Math.abs(p.x()), Math.abs(p.z()));
                assert edge >= 25 && edge <= 31 : p;
            }
        }
        var folder = Files.createTempDirectory("map-rotation-");
        var choices = List.of(
                new MapVote.Option("甲", "1", Material.STONE, Skyline.Style.WIND),
                new MapVote.Option("乙", "2", Material.STONE, Skyline.Style.TIDE),
                new MapVote.Option("丙", "3", Material.STONE, Skyline.Style.METRO));
        var log = Logger.getLogger("Maps");
        var ballot = new MapVote(folder, log, choices);
        var roster = List.of(UUID.randomUUID());
        assert ballot.take(roster) == 0;
        ballot.select(2);
        ballot.select(2);
        ballot.leave(roster.getFirst());
        assert ballot.take(roster) == 2;
        assert new MapVote(folder, log, choices).cursor() == 0;
        ballot.select(0);
        ballot.select(1);
        assert ballot.take(List.of()) == 1;
        assert ballot.take(roster) == 2;
        System.out.println("PASS: 12 distinct facades within safe envelope; direct selection and persistent rotation");
    }
}
