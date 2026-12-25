package com.caoren.cushionwars.probe;

import java.util.UUID;

public final class TurnPauseTests {
    public static void main(String[] args) {
        var pause = new TurnPause();
        UUID a = UUID.randomUUID(), b = UUID.randomUUID();
        assert !pause.pending();
        assert pause.request(a) && !pause.request(a);
        assert pause.request(b);
        assert pause.cancel(a) && pause.pending();
        assert !pause.request(a);
        assert pause.cancel(b) && !pause.pending();
        pause.reset();
        assert pause.request(a) && pause.request(b);
        pause.clear();
        assert !pause.pending() && !pause.available(a) && !pause.available(b);
        pause.reset();
        assert !pause.pending() && pause.available(a);
        System.out.println("PASS: shared round break, cancellation, clearing, reset");
    }
}
