package cn.caotaicup.lobby;

import java.util.UUID;

/** No opponent's hand is exposed until both have locked in. */
final class HandGame {
    enum Hand {
        ROCK("石头"), PAPER("布"), SHEARS("剪刀");
        final String name;

        Hand(String name) { this.name = name; }

        int versus(Hand other) {
            if (this == other) return 0;
            return (ordinal() + 2) % 3 == other.ordinal() ? 1 : -1;
        }
    }

    final UUID host;
    final UUID guest;
    private Hand left;
    private Hand right;
    private boolean accepted;
    private long expires;

    HandGame(UUID host, UUID guest, long now) {
        if (host.equals(guest)) throw new IllegalArgumentException("不能邀请自己");
        this.host = host;
        this.guest = guest;
        expires = now + 300;
    }

    static HandGame practice(UUID player, Hand opponent, long now) {
        var game = new HandGame(player, null, now);
        game.right = opponent;
        game.accepted = true;
        return game;
    }

    boolean accepted() { return accepted; }
    int secondsLeft(long now) { return (int) Math.max(0, Math.ceilDiv(expires - now, 20)); }
    boolean expired(long now) { return now >= expires; }
    boolean finished() { return left != null && right != null; }

    boolean accept(UUID player, long now) {
        if (accepted || !player.equals(guest) || expired(now)) return false;
        accepted = true;
        expires = now + 300;
        return true;
    }

    boolean choose(UUID player, Hand hand, long now) {
        if (!accepted || expired(now) || finished()) return false;
        if (player.equals(host) && left == null) left = hand;
        else if (player.equals(guest) && right == null) right = hand;
        else return false;
        return true;
    }

    Hand own(UUID player) {
        if (host.equals(player)) return left;
        if (player.equals(guest)) return right;
        throw new IllegalArgumentException("不在本局");
    }

    Hand opponent(UUID player) {
        if (!finished()) throw new IllegalStateException("还没揭晓");
        if (host.equals(player)) return right;
        if (player.equals(guest)) return left;
        throw new IllegalArgumentException("不在本局");
    }
}
