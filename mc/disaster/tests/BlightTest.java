package cn.caotaicup.disaster;

import java.util.List;
import org.bukkit.util.Vector;

public final class BlightTest {
    public static void main(String[] args) {
        var flood = new Blight();
        for (int x = 0; x <= 6; x++) flood.deck.add(new Blight.Tile(x, 0));
        flood.warning.add(new Blight.Tile(0,0));
        assert flood.spread().size() == 1;
        assert flood.warning.contains(new Blight.Tile(1, 0));
        flood.spread();
        flood.cut(new Blight.Tile(2, 0));
        for (int i = 0; i < 5; i++) flood.spread();
        assert flood.active.size() == 2 && flood.warning.isEmpty();
        var a = new Vector(1,0,0);
        var b = new Vector(11,0,0);
        var c = new Vector(13,0,0);
        assert Blight.target(new Vector(), List.of(a,b,c)).equals(b);
        assert Blight.target(new Vector(), List.of(a,b)).equals(a);
        System.out.println("PASS: warning, cut bridge, crowd tracking and nearest tiebreak");
    }
}
