var a = new CCSPlayerController(1);
var b = new CCSPlayerController(2) { TeamNum = 3 };
var pawn = a.PlayerPawn.Value!;
var other = b.PlayerPawn.Value!;
var gun = new CCSWeaponBase(31);
var spare = new CCSWeaponBase(32);
var plugin = new CaorenCupPlugin();
var accuracy = new AccuracyFeature();
var speed = new WeaponSpeedFeature();

void Equal<T>(T expected, T actual)
{
    if (!Equals(expected, actual)) throw new Exception($"expected {expected}, got {actual}");
}
void Fields(CCSWeaponBase weapon, float movement, float recoil, int index)
{
    Equal(movement, Marshal.Fields[weapon.Handle + 4]);
    Equal(recoil, Marshal.Fields[weapon.Handle + 8]);
    Equal(index, Marshal.Fields[weapon.Handle + 12]);
}
void Check(string name, Action check)
{
    Server.TickCount = 100;
    Utilities.Players = [a, b];
    a.TeamNum = 2;
    a.Effect = null;
    pawn.ActiveWeapon.Value = gun;
    other.ActiveWeapon.Value = null;
    pawn.PredictableBaseAngle.X = 0;
    Marshal.FailWrite = 0;
    foreach (var weapon in new[] { gun, spare })
    {
        CEntityInstance.Entities[weapon.EntityHandle.Raw] = weapon;
        weapon.DesignerName = "weapon_ak47";
        weapon.NextPrimaryAttackTick = 120;
        weapon.NextSecondaryAttackTick = 140;
        Marshal.Fields[weapon.Handle + 4] = 8f;
        Marshal.Fields[weapon.Handle + 8] = 6f;
        Marshal.Fields[weapon.Handle + 12] = 4;
    }
    plugin = new();
    accuracy = new();
    speed = new();
    accuracy.Init(plugin);
    speed.Init(plugin);
    try
    {
        check();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        Environment.ExitCode = 1;
        Console.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

Check("permission, fire, repeated ticks, external update, unload", () =>
{
    plugin.Run("css_acc t 0.5 0.5", a);
    plugin.Run("css_wspd t 200 200", a);
    plugin.Tick();
    Fields(gun, 8, 6, 4);
    Equal(120, gun.NextPrimaryAttackTick);
    plugin.Run("acc t 0.5 0.5");
    plugin.Emit(new EventWeaponFire(a));
    plugin.Tick();
    plugin.Advance();
    Fields(gun, 4, 3, 2);
    Marshal.Fields[gun.Handle + 8] = 11f;
    accuracy.OnUnload();
    Fields(gun, 8, 11, 4);
});
Check("same model switch, transfer to CT", () =>
{
    plugin.Run("acc t 0 0");
    plugin.Tick();
    pawn.ActiveWeapon.Value = spare;
    other.ActiveWeapon.Value = gun;
    plugin.Advance();
    Fields(spare, 0, 0, 0);
    Fields(gun, 8, 6, 4);
});
Check("team exit, re-entry, personal override", () =>
{
    plugin.Run("acc t 2 2");
    plugin.Tick();
    a.TeamNum = 3;
    plugin.Advance();
    Fields(gun, 8, 6, 4);
    a.TeamNum = 2;
    plugin.Advance();
    Fields(gun, 16, 12, 8);
    a.Effect = new();
    plugin.Advance();
    Fields(gun, 8, 6, 4);
});
foreach (var offset in new[] { 4, 12 })
    Check($"failed restore {offset}, retry disabled, reopen", () =>
    {
        plugin.Run("acc all 0 0");
        plugin.Tick();
        Marshal.FailWrite = gun.Handle + offset;
        plugin.Run("acc off");
        Equal(false, CaorenCupPlugin.LastAnnouncement.Contains("已恢复"));
        Marshal.FailWrite = 0;
        plugin.Advance();
        Fields(gun, 8, 6, 4);
        plugin.Run("acc t 2 2");
        plugin.Advance();
        Fields(gun, 16, 12, 8);
        plugin.Run("acc 0");
        Fields(gun, 8, 6, 4);
    });
Check("failed restore during multiplier change", () =>
{
    plugin.Run("acc all 0 0");
    plugin.Tick();
    Marshal.FailWrite = gun.Handle + 4;
    plugin.Run("acc all 2 2");
    plugin.Tick();
    Marshal.FailWrite = 0;
    plugin.Advance();
    Fields(gun, 16, 12, 8);
});
Check("switch and fire use separate delays", () =>
{
    plugin.Run("wspd t 200 400");
    plugin.Tick();
    Equal(105, gun.NextPrimaryAttackTick);
    pawn.ActiveWeapon.Value = spare;
    plugin.Tick();
    plugin.Advance();
    Equal(111, spare.NextPrimaryAttackTick);
    spare.NextPrimaryAttackTick = 121;
    plugin.Tick();
    Equal(106, spare.NextPrimaryAttackTick);
});
Check("same cooldown on reopen", () =>
{
    plugin.Run("wspd t 100 200");
    plugin.Tick();
    plugin.Run("wspd off");
    plugin.Run("wspd t 100 200");
    plugin.Advance();
    Equal(110, gun.NextPrimaryAttackTick);
});
Check("same cooldown transferred to another player", () =>
{
    plugin.Run("wspd all 100 200");
    plugin.Tick();
    pawn.ActiveWeapon.Value = null;
    other.ActiveWeapon.Value = gun;
    plugin.Advance();
    Equal(110, gun.NextPrimaryAttackTick);
});
Check("pending knife switch cancelled across disable", () =>
{
    spare.DesignerName = "weapon_knife";
    plugin.Run("wspd t 200 100");
    plugin.Tick();
    pawn.ActiveWeapon.Value = spare;
    plugin.Tick();
    plugin.Run("wspd off");
    plugin.Run("wspd t 200 100");
    plugin.Advance();
    Equal(120, spare.NextPrimaryAttackTick);
    Equal(140, spare.NextSecondaryAttackTick);
});
Check("knife primary and secondary", () =>
{
    spare.DesignerName = "weapon_knife";
    plugin.Run("wspd t 200 100");
    plugin.Tick();
    pawn.ActiveWeapon.Value = spare;
    plugin.Tick();
    plugin.Advance();
    Equal(111, spare.NextPrimaryAttackTick);
    Equal(121, spare.NextSecondaryAttackTick);
});
foreach (var change in new[] { "team", "spawn", "disconnect", "weapon", "reopen", "none" })
    Check("delayed recoil " + change, () =>
    {
        plugin.Run("wspd t 100 200");
        plugin.Tick();
        plugin.Emit(new EventWeaponFire(a));
        switch (change)
        {
            case "team": a.TeamNum = 3; break;
            case "spawn": plugin.Emit(new EventPlayerSpawn(a)); break;
            case "disconnect": plugin.Emit(new EventPlayerDisconnect(a)); break;
            case "weapon": pawn.ActiveWeapon.Value = spare; break;
            case "reopen": plugin.Run("wspd off"); plugin.Run("wspd t 100 200"); break;
        }
        pawn.PredictableBaseAngle.X = 10;
        plugin.Advance();
        Equal(change == "none" ? 5f : 10f, pawn.PredictableBaseAngle.X);
    });
Check("default switch speed does not inherit fire speed", () =>
{
    plugin.Run("wspd t 100 400");
    plugin.Tick();
    pawn.ActiveWeapon.Value = spare;
    plugin.Tick();
    plugin.Advance();
    plugin.Advance();
    Equal(120, spare.NextPrimaryAttackTick);
    spare.NextPrimaryAttackTick = 122;
    plugin.Tick();
    Equal(107, spare.NextPrimaryAttackTick);
});
Check("failed field only, retry without clobbering external value", () =>
{
    plugin.Run("acc t 0 0");
    plugin.Tick();
    Marshal.FailWrite = gun.Handle + 12;
    plugin.Run("acc off");
    Fields(gun, 8, 6, 0);
    Marshal.Fields[gun.Handle + 4] = 0f;
    Marshal.FailWrite = 0;
    plugin.Advance();
    Fields(gun, 0, 6, 4);
});
Check("drop, invalid serial, new gun untouched", () =>
{
    plugin.Run("acc t 0 0");
    plugin.Tick();
    pawn.ActiveWeapon.Value = null;
    plugin.Advance();
    Fields(gun, 8, 6, 4);
    pawn.ActiveWeapon.Value = gun;
    plugin.Advance();
    CEntityInstance.Entities[gun.EntityHandle.Raw] = spare;
    plugin.Run("acc off");
    Fields(spare, 8, 6, 4);
});
Check("personal recoil cancelled across round", () =>
{
    a.Effect = new(RecoilMultiplier: 0.5f);
    plugin.Tick();
    plugin.Emit(new EventWeaponFire(a));
    a.Effect = a.Effect with { Round = 2 };
    pawn.PredictableBaseAngle.X = 10;
    plugin.Advance();
    Equal(10f, pawn.PredictableBaseAngle.X);
});

foreach (var boundary in new[] { "round", "map" })
{
    void ChangeWorld()
    {
        if (boundary == "round") plugin.Emit(new EventRoundStart());
        else plugin.EndMap();
    }

    Check($"discard delayed recoil across {boundary}", () =>
    {
        plugin.Run("acc t 0.5 0.5");
        plugin.Run("wspd t 100 200");
        plugin.Tick();
        plugin.Emit(new EventWeaponFire(a));
        ChangeWorld();
        pawn.PredictableBaseAngle.X = 10;
        plugin.Advance();
        Equal(10f, pawn.PredictableBaseAngle.X);
        plugin.Emit(new EventWeaponFire(a));
        pawn.PredictableBaseAngle.X = 20;
        plugin.Advance();
        Equal(15f, pawn.PredictableBaseAngle.X);
    });
    Check($"discard delayed knife switch across {boundary}", () =>
    {
        spare.DesignerName = "weapon_knife";
        plugin.Run("wspd all 200 100");
        plugin.Tick();
        pawn.ActiveWeapon.Value = spare;
        plugin.Tick();
        ChangeWorld();
        plugin.Advance();
        Equal(120, spare.NextPrimaryAttackTick);
        Equal(140, spare.NextSecondaryAttackTick);
    });
}
Check("map reuses handle and cooldown deadline", () =>
{
    plugin.Run("wspd t 100 200");
    plugin.Tick();
    Equal(110, gun.NextPrimaryAttackTick);
    plugin.EndMap();
    gun.NextPrimaryAttackTick = 110;
    plugin.Tick();
    Equal(105, gun.NextPrimaryAttackTick);
});
Check("failed precision restore cannot write into next map", () =>
{
    plugin.Run("acc t 0 0");
    plugin.Tick();
    Marshal.FailWrite = gun.Handle + 4;
    plugin.Run("acc off");
    plugin.EndMap();
    Marshal.FailWrite = 0;
    var replacement = new CCSWeaponBase(gun.EntityHandle.Raw);
    CEntityInstance.Entities[replacement.EntityHandle.Raw] = replacement;
    pawn.ActiveWeapon.Value = replacement;
    Marshal.Fields[replacement.Handle + 4] = 0f;
    plugin.Advance();
    Fields(replacement, 0, 6, 4);
});
