using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int failed = 0;
void Check(string name, Func<bool> scenario)
{
    Utilities.Players.Clear();
    CaorenCup.Contracts.CaorenCupChat.Messages.Clear();
    CEntityInstance.Registry.Clear();
    Server.CurrentTime = 0;
    try
    {
        if (!scenario()) throw new Exception("unexpected final state");
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

CCSPlayerController Join(uint slot, byte team=2)
{
    foreach (var old in Utilities.Players.Where(p => p.Index == slot))
        old.IsValid = false;
    var player = new CCSPlayerController(slot) { TeamNum = team };
    Utilities.Players.Add(player);
    player.Respawn();
    return player;
}

void Die(CaorenCupPlugin host, CCSPlayerController player)
{
    player.PawnIsAlive = false;
    host.Emit(new EventPlayerDeath(player));
}

float Hit(CaorenCupPlugin host, CCSPlayerController player, CCSPlayerController? source=null, float damage=100)
{
    var hit = new CTakeDamageInfo(damage, (source ?? player).Body);
    if (source == null) host.Listener<Listeners.OnEntityTakeDamagePre>()(player.Body, hit);
    else host.Listener<Listeners.OnPlayerTakeDamagePre>()(player.Body, hit);
    return hit.Damage;
}

CaorenCupPlugin Revive(string args="all 1 1 0.2 25 1")
{
    var host = new CaorenCupPlugin();
    var feature = new OneHpFeature();
    feature.Init(host);
    feature.OnConfigParsed(new());
    host.Command("css_1hp " + args);
    host.Emit(new EventRoundStart());
    Join(9);
    return host;
}

Check("revive parallel, duplicate death, lock and timeout", () =>
{
    var host = Revive();
    var a = Join(1);
    var b = Join(2);
    Die(host,a);
    Die(host,a);
    Die(host,b);
    host.Advance(.31f);
    if (a.Items != 5 || b.Body.Health != 25 || a.Spawns != 2) return false;
    a.Body.Health = 3;
    host.Emit(new EventPlayerHurt(a));
    if (a.Body.Health != 25) return false;
    host.Advance(1);
    a.Body.Health = 3;
    host.Emit(new EventPlayerHurt(a));
    return a.Body.Health == 3;
});
Check("revive last teammate excluded", () =>
{
    var host = Revive();
    var a = Join(1,3);
    Die(host,a);
    host.Advance(1);
    return !a.PawnIsAlive;
});
Check("explosion radius, teams and once per round", () =>
{
    var host = Revive("all 2 20 50");
    var a = Join(1);
    var b = Join(2,3);
    var c = Join(3,3);
    c.Body.AbsOrigin = new(51,0,0);
    Die(host,a);
    Die(host,a);
    return b.Body.Health == 80 && c.Body.Health == 100 && Utilities.Players[0].Body.Health == 100;
});
Check("revive disable and reenable before respawn", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    host.Command("css_1hp 0");
    host.Command("css_1hp all 1");
    host.Advance(.4f);
    return !a.PawnIsAlive;
});
Check("revive switch mode before gear", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    host.Advance(.21f);
    host.Command("css_1hp all 2");
    host.Advance(.2f);
    return a.Items == 0 && a.Body.Health == 100;
});
Check("revive new slot occupant independent", () =>
{
    var host = Revive();
    Die(host,Join(1));
    host.Advance(.4f);
    var b = Join(1);
    host.Emit(new EventPlayerHurt(b));
    if (b.Body.Health != 100) return false;
    Die(host,b);
    host.Advance(.4f);
    return b.Spawns == 2;
});
Check("revive old timeout cannot cancel new round lock", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    host.Advance(.4f);
    host.Emit(new EventRoundEnd());
    host.Emit(new EventRoundStart());
    Die(host,a);
    host.Advance(1);
    a.Body.Health = 7;
    host.Emit(new EventPlayerHurt(a));
    return a.Body.Health == 25;
});

CaorenCupPlugin Friendly(bool medic=false)
{
    var host = new CaorenCupPlugin();
    var feature = new FriendlyFireFeature();
    feature.Init(host);
    var config = new CaorenCupConfig();
    feature.OnConfigParsed(config);
    host.Command("css_ffire all -1 0");
    if (medic) host.RoundMedic = config.FriendlyFire;
    return host;
}
foreach (bool medic in new[]{false,true})
{
    Check($"friendly medic={medic} base controller, parallel heals cap", () =>
    {
        var host = Friendly(medic);
        var a = Join(1);
        var b = Join(2);
        a.Body.Controller = new ControllerView(a).EntityHandle;
        a.Body.Health = 60;
        if (Hit(host,a,b,9.9f) != 0 || Hit(host,a,b,9.9f) != 0 || a.Body.Health != 60) return false;
        host.Advance(.11f);
        return a.Body.Health == 100;
    });
    Check($"friendly medic={medic} round end cancels heal", () =>
    {
        var host = Friendly(medic);
        var a = Join(1);
        a.Body.Health = 30;
        Hit(host,a,Join(2),9.9f);
        host.Emit(new EventRoundEnd());
        host.Advance(.11f);
        return a.Body.Health == 30;
    });
}
Check("friendly disable reenable cancels heal", () =>
{
    var host = Friendly();
    var a = Join(1);
    a.Body.Health = 30;
    Hit(host,a,Join(2),9.9f);
    host.Command("css_ffire off");
    host.Command("css_ffire all -1 0");
    host.Advance(.11f);
    return a.Body.Health == 30;
});
Check("friendly self, enemy, no kill, zero and kill", () =>
{
    var host = Friendly();
    var a = Join(1);
    var b = Join(2);
    host.Command("css_ffire t 1 0");
    if (Hit(host,a,a) != 100 || Hit(host,a,Join(3,3)) != 100 || Hit(host,a,b) != 99) return false;
    host.Command("css_ffire all 0 0");
    if (Hit(host,a,b) != 0) return false;
    host.Command("css_ffire all 1 1");
    return Hit(host,a,b) > 100;
});

CaorenCupPlugin LastLife()
{
    var host = new CaorenCupPlugin();
    new LhImmFeature().Init(host);
    host.Command("css_lhimm all 1 50");
    host.Emit(new EventRoundStart());
    return host;
}
Check("lastlife parallel, same frame, restore speed and one use", () =>
{
    var host = LastLife();
    var a = Join(1);
    var b = Join(2);
    a.Body.VelocityModifier = .8f;
    if (Hit(host,a,null,1) != 1 || Hit(host,a) != 0 || Hit(host,a) != 0 || Hit(host,b) != 0) return false;
    if (a.Body.VelocityModifier != 1.5f || b.Body.Health != 1) return false;
    host.Advance(1.2f);
    return a.Body.VelocityModifier == .8f && Hit(host,a) == 100 && Hit(host,b) == 100;
});
Check("lastlife repeated enable cannot grant second use", () =>
{
    var host = LastLife();
    var a = Join(1);
    Hit(host,a);
    host.Advance(1.2f);
    host.Command("css_lhimm all 1 50");
    return Hit(host,a) == 100 && host.LiveTimers == 1;
});
Check("lastlife delayed hurt not applied to next spawn", () =>
{
    var host = LastLife();
    var a = Join(1);
    Hit(host,a);
    host.Emit(new EventPlayerHurt(a));
    a.Respawn();
    host.Emit(new EventPlayerSpawn(a));
    host.Advance(.02f);
    return a.Body.Health == 100 && Hit(host,a) == 0;
});
Check("lastlife fallback consumes life even with spawn event", () =>
{
    var host = LastLife();
    var a = Join(1);
    a.SpawnEvent = () => host.Emit(new EventPlayerSpawn(a));
    Die(host,a);
    Die(host,a);
    host.Advance(.12f);
    if (a.Spawns != 2 || a.Body.Health != 1) return false;
    host.Advance(1.2f);
    return Hit(host,a) == 100;
});
Check("lastlife no fallback after round end", () =>
{
    var host = LastLife();
    var a = Join(1);
    Die(host,a);
    host.Emit(new EventRoundEnd());
    host.Advance(.2f);
    return !a.PawnIsAlive;
});
Check("lastlife stop mid fallback", () =>
{
    var host = LastLife();
    var a = Join(1);
    Die(host,a);
    host.Advance(.06f);
    host.Command("css_lhimm off");
    host.Advance(.2f);
    return a.Body.Health == 100 && host.LiveTimers == 0;
});
Check("lastlife map end restore and restart", () =>
{
    var host = LastLife();
    var a = Join(1);
    Hit(host,a);
    host.MapEnd();
    if (a.Body.VelocityModifier != 1 || host.LiveTimers != 0) return false;
    host.Emit(new EventRoundStart());
    return host.LiveTimers == 1 && Hit(host,a) == 0;
});
Check("lastlife replacement not boosted before spawn", () =>
{
    var host = LastLife();
    Hit(host,Join(1));
    var b = Join(1);
    host.Advance(.11f);
    return b.Body.VelocityModifier == 1 && Hit(host,b) == 0 && b.Body.VelocityModifier == 1.5f;
});
Check("revive map change before countdown", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    host.MapEnd();
    host.Emit(new EventRoundStart());
    host.Advance(.4f);
    return !a.PawnIsAlive;
});
Check("revive team change before countdown", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    a.TeamNum = 3;
    host.Advance(.4f);
    return !a.PawnIsAlive;
});
Check("revive disconnect while waiting and reused slot", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    var b = Join(1);
    Die(host,b);
    host.Advance(.4f);
    return a.Spawns == 1 && b.Items == 5;
});
Check("revive lock cleared on same pawn spawn", () =>
{
    var host = Revive();
    var a = Join(1);
    Die(host,a);
    host.Advance(.4f);
    host.Emit(new EventPlayerSpawn(a));
    a.Body.Health = 70;
    host.Emit(new EventPlayerHurt(a));
    return a.Body.Health == 70;
});
Check("friendly map change while healing", () =>
{
    var host = Friendly();
    var a = Join(1);
    a.Body.Health = 30;
    Hit(host,a,Join(2),9.9f);
    host.MapEnd();
    host.Advance(.11f);
    return a.Body.Health == 30;
});
Check("friendly heal isolated across same pawn spawn", () =>
{
    var host = Friendly();
    var a = Join(1);
    var b = Join(2);
    a.Body.Health = b.Body.Health = 30;
    Hit(host,a,b,9.9f);
    Hit(host,b,a,9.9f);
    host.Emit(new EventPlayerSpawn(a));
    host.Advance(.11f);
    return a.Body.Health == 30 && b.Body.Health == 60;
});
Check("friendly heal rejects team change and departed controller", () =>
{
    var host = Friendly();
    var a = Join(1);
    var b = Join(2);
    a.Body.Health = b.Body.Health = 30;
    Hit(host,a,b,9.9f);
    Hit(host,b,a,9.9f);
    a.TeamNum = 3;
    Join(2);
    host.Advance(.11f);
    return a.Body.Health == 30 && b.Body.Health == 30;
});
Check("lastlife spawn with same pawn resets usage", () =>
{
    var host = LastLife();
    var a = Join(1);
    Hit(host,a);
    host.Advance(1.2f);
    host.Emit(new EventPlayerSpawn(a));
    a.Body.Health = 100;
    return Hit(host,a) == 0;
});
Check("lastlife external spawn cancels fallback", () =>
{
    var host = LastLife();
    var a = Join(1);
    Die(host,a);
    a.Respawn();
    host.Emit(new EventPlayerSpawn(a));
    host.Advance(.2f);
    return a.Spawns == 2 && a.Body.Health == 100;
});
Check("lastlife disable reenable before fallback", () =>
{
    var host = LastLife();
    var a = Join(1);
    Die(host,a);
    host.Command("css_lhimm off");
    host.Command("css_lhimm all 1 50");
    host.Advance(.2f);
    return !a.PawnIsAlive;
});
Check("lastlife delayed spawn event after fallback", () =>
{
    var host = LastLife();
    var a = Join(1);
    Die(host,a);
    host.Advance(.06f);
    host.Emit(new EventPlayerSpawn(a));
    host.Advance(1.2f);
    return a.Body.Health == 1 && Hit(host,a) == 100;
});
Check("lastlife zero duration still consumes use", () =>
{
    var host = LastLife();
    host.Command("css_lhimm all 0 50");
    var a = Join(1);
    return Hit(host,a) == 0 && Hit(host,a) == 100 && a.Body.VelocityModifier == 1;
});

CaorenCupPlugin Combined()
{
    var host = new CaorenCupPlugin();
    var config = new CaorenCupConfig();
    var medic = new FriendlyFireFeature();
    medic.OnConfigParsed(config);
    medic.Init(host);
    var respawn = new OneHpFeature();
    respawn.OnConfigParsed(config);
    respawn.Init(host);
    var shield = new LhImmFeature();
    shield.OnConfigParsed(config);
    shield.Init(host);
    host.Command("css_ffire all -1 0");
    host.Command("css_1hp all 1 1 0.2 25 1");
    host.Command("css_lhimm all 1 50");
    host.Emit(new EventRoundStart());
    return host;
}

Check("combined fallback supersedes delayed revive and old friendly heal", () =>
{
    var host = Combined();
    var player = Join(1);
    player.SpawnEvent = () => host.Emit(new EventPlayerSpawn(player));
    player.Body.Health = 50;
    if (Hit(host, player, Join(2), 9.9f) != 0) return false;
    Die(host, player);
    host.Advance(.4f);
    if (player.Spawns != 2 || player.Items != 0 || player.Body.Health != 1) return false;
    host.MapEnd();
    host.Advance(1.5f);
    return player.Body.VelocityModifier == 1 && host.LiveTimers == 0;
});

Check("combined used shield permits ordinary delayed respawn only once", () =>
{
    var host = Combined();
    var player = Join(1);
    Join(2);
    player.SpawnEvent = () => host.Emit(new EventPlayerSpawn(player));
    if (Hit(host, player) != 0) return false;
    host.Advance(1.1f);
    Die(host, player);
    host.Advance(.4f);
    if (player.Spawns != 2 || player.Items != 5 || player.Body.Health != 25) return false;
    host.Emit(new EventRoundEnd());
    player.Body.Health = 8;
    host.Emit(new EventPlayerHurt(player));
    return player.Body.Health == 8;
});

Check("combined round end cancels pending heal, shield and respawn", () =>
{
    var host = Combined();
    var player = Join(1);
    var teammate = Join(2);
    player.Body.Health = 20;
    Hit(host, player, teammate, 9.9f);
    Die(host, player);
    host.Emit(new EventRoundEnd());
    host.Emit(new EventRoundStart());
    host.Advance(1.5f);
    return !player.PawnIsAlive && player.Spawns == 1 && player.Body.Health == 20;
});

Check("friendly large healing multiplier saturates before integer conversion", () =>
{
    var host = Friendly();
    var player = Join(1);
    player.Body.Health = 20;
    host.Command("css_ffire all -1e30 0");
    if (Hit(host, player, Join(2)) != 0) return false;
    host.Advance(.11f);
    return player.Body.Health == player.Body.MaxHealth;
});

Check("friendly finite damage inputs keep a finite output", () =>
{
    var host = Friendly();
    host.Command("css_ffire all 1e38 1");
    var damage = Hit(host, Join(1), Join(2));
    return float.IsFinite(damage) && damage > 100;
});


Check("revive falls back to team spawn when death position is absent", () =>
{
    var host = Revive("all 1 0 0.2 25 1");
    var player = Join(1);
    player.Body.AbsOrigin = null;
    Die(host, player);
    host.Advance(.4f);
    return player.Spawns == 2 && player.Items == 5 && player.Body.Health == 25;
});

Check("an unresolved explosion target cannot block hits on other players", () =>
{
    var host = Revive("all 2 20 50");
    var player = Join(1);
    Join(2, 3).Body.AbsOrigin = null;
    var target = Join(3, 3);
    Die(host, player);
    return target.Body.Health == 80;
});

Check("invalid negative values do not replace an active revive rule", () =>
{
    var host = Revive();
    var player = Join(1);
    host.Command("css_1hp all 1 0 -3 25 1");
    host.Command("css_1hp all 2 -20 50");
    Die(host, player);
    host.Advance(.1f);
    if (player.PawnIsAlive) return false;
    host.Advance(.3f);
    return player.PawnIsAlive && player.Body.Health == 25;
});

Check("an explosion amount cannot silently become a spawn selector", () =>
{
    var host = Revive("all 2 20 50");
    var player = Join(1);
    var target = Join(2, 3);
    host.Command("css_1hp all 1");
    host.Command("css_1hp all 1 - 0.2 25 1");
    if (CaorenCup.Contracts.CaorenCupChat.Messages.Count(line => line.Contains("复活位置")) != 2) return false;
    Die(host, player);
    if (target.Body.Health != 80) return false;
    host.Emit(new EventRoundStart());
    host.Command("css_1hp all 1 1 0.2 25 1");
    var next = Join(3);
    Die(host, next);
    host.Advance(.4f);
    return next.PawnIsAlive && next.Body.Health == 25;
});
return failed;
