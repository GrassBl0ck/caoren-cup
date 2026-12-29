using System.Text.Json;

int failed = 0;
void Check(bool success, string label)
{
    if (!success) failed++;
    Console.WriteLine($"{(success ? "PASS" : "FAIL")} {label}");
}

var folder = Directory.CreateTempSubdirectory("caotai-preset-");
try
{
    var path = Path.Combine(folder.FullName, "presets.grass.json");
    var catalog = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "presets.grass.json"));
    File.WriteAllText(path, catalog);
    var host = new CaorenCupPlugin(folder.FullName);
    var presets = new PresetFeature();
    presets.OnConfigParsed(new());
    presets.Init(host);
    var modifier = new ModifierFeature();
    modifier.Init(host);
    var viewer = new CCSPlayerController();

    using var document = JsonDocument.Parse(catalog);
    foreach (var item in document.RootElement.GetProperty("presets").EnumerateArray())
    {
        var name = item.GetProperty("name").GetString()!;
        var status = item.GetProperty("status").GetString()!;
        host.Run("css_preset info " + name, viewer);
        var found = CaorenCupUtils.Messages.Any(message => message.Contains("preset: " + name));
        bool readOnly = Server.Commands.Count == 0;
        host.Run("preset " + name, viewer);
        readOnly &= Server.Commands.Count == 0;
        host.Run("css_preset " + name);
        var commands = item.GetProperty("commands").EnumerateArray()
            .Select(cmd => cmd.GetString()!.Trim()).Where(cmd => cmd.Length > 0).ToArray();
        bool applied = status == "active"
            ? commands.Length > 0 && Server.Commands.TakeLast(commands.Length).SequenceEqual(commands)
            : Server.Commands.Count == 0;
        Check(found && readOnly && applied, $"preset {name} {status}");
    }

    var rules = host.ClassicPresets.Active;
    host.Run("css_preset gravity_wave");
    Check(Server.Commands.Count == 0 && CaorenCupUtils.Messages.Any(line => line.Contains("/preset gravity_wave")),
        "gravity wave directs admins to the scoped rule");

    const string legacy = """
        {"presets":[{"name":"gravity_wave","status":"active","permission":"@css/root",
            "commands":["sv_gravity 800","say [草台杯] gravity_wave is archived as a root-only preset; full 36-step wave should become plugin timer logic later."]}]}
        """;
    File.WriteAllText(path, legacy);
    host.Run("preset reload");
    host.Run("preset gravity_wave");
    Check(Server.Commands.Count == 0 && CaorenCupUtils.Messages.Any(line => line.Contains("/preset gravity_wave"))
        && File.ReadAllText(path) == legacy, "legacy gravity placeholder migrated in memory only");
    File.WriteAllText(path, """{"presets":[{"name":"gravity_wave","commands":["sv_gravity 600"]}]}""");
    host.Run("preset reload");
    host.Run("preset gravity_wave");
    Check(Server.Commands.LastOrDefault() == "sv_gravity 600", "custom gravity preset retained");
    File.WriteAllText(path, catalog);
    host.Run("preset reload");

    foreach (var rule in ClassicPresetRules.Catalog)
    {
        host.Run($"css_preset {rule.Id} t");
        bool targeted = rules.For(2, 1)?.Rule == rule && rules.For(3, 2) == null;
        host.Run($"preset {rule.Key} 0");
        Check(targeted && !rules.Active, $"scoped {rule.Key}");
    }

    host.Run("css_preset headshot all");
    var original = presets.GetStatusInfo();
    string[] malformed =
    [
        "{", "null", "{}", """{"presets":[{"name":"partial"},null]}""",
        """{"presets":[{"name":"sample"},{"name":" SAMPLE "}]}"""
    ];
    foreach (string invalid in malformed)
    {
        File.WriteAllText(path, invalid);
        host.Run("preset reload");
        bool notified = CaorenCupUtils.Messages.Any(text => text.Contains("失败"));
        host.Run("css_preset info headshot");
        Check(notified && rules.Active && presets.GetStatusInfo() == original &&
            CaorenCupUtils.Messages.Any(line => line.Contains("preset: headshot")), "failed reload preserves library and active selection");
    }
    File.Delete(path);
    host.Run("css_preset reload");
    Check(rules.Active && presets.GetStatusInfo() == original, "missing file keeps last good state");
    File.WriteAllText(path, catalog);
    host.Run("css_preset reload", viewer);
    Check(rules.Active && Server.Commands.Count == 0, "ordinary player cannot reset active selections");
    host.Run("css_preset reload");
    Check(!rules.Active && presets.GetStatusInfo() == original, "corrected file can reload");
    host.Run("preset headshot ct");
    host.Run("preset reset");
    Check(!rules.Active && Server.Commands.Count > 0, "reset clears the scoped rule and dispatches defaults");

    Server.Values.Clear();
    Server.Values["mp_damage_scale_t_head"] = "1.25";
    Server.Values["mp_damage_scale_ct_body"] = "0.9";
    host.Run("css_combat hit-scale all 2 3", viewer);
    Check(Server.Commands.Count == 0 && host.ManagedCvars.Count == 0, "ordinary user cannot apply hit scales");
    host.Run("combat hitscale all 2 3");
    Check(Server.Commands.Count == 4 && Server.Values["mp_damage_scale_ct_body"] == "3", "both teams");
    host.Run("css_combat hit-scale t 4 2");
    Check(Server.Commands.Count == 2 && Server.Values["mp_damage_scale_t_head"] == "4"
        && Server.Values["mp_damage_scale_ct_body"] == "3", "team change only touches the selected pair");
    host.Run("css_combat headshot 1");
    host.Run("css_combat vampire 0.25");
    host.Run("css_combat selfdamage 0.5");
    host.Run("css_combat grenade-damage 2 0.5");
    Check(host.ManagedCvars.Count == 8 && Server.Commands.SequenceEqual(["sv_hegrenade_damage_multiplier 2"]),
        "legacy grenade action applies HE only");
    host.Run("combat vampire not-a-number");
    Check(Server.Commands.Count == 0 && Server.Values["mp_damage_vampiric_amount"] == "0.25", "invalid value does not mutate");
    host.Run("combat reset");
    Check(CaorenCupUtils.Messages.Any(message => message.Contains("修改前")), "reset describes the restored snapshot");
    Check(host.ManagedCvars.Count == 0 && Server.Values["mp_damage_scale_t_head"] == "1.25"
        && Server.Values["mp_damage_scale_ct_body"] == "0.9", "reset restores the original values");
    host.Run("css_combat reset");
    Check(Server.Commands.Count == 0, "repeated reset is idempotent");
    host.Run("css_combat he-damage 3");
    modifier.OnUnload();
    Check(Server.Values["sv_hegrenade_damage_multiplier"] == "1", "unload restores a second activation");
    var movement = new MovementRulesFeature();
    movement.Init(host);
    Server.Values["sv_gravity"] = "900";
    host.ManagedCvars.Set("waiting", "sv_gravity", "750", "800");
    host.Run("css_move gravity 500");
    host.Run("move gravity 250");
    host.Run("css_move reset");
    Check(Server.Values["sv_gravity"] == "750" && host.ManagedCvars.Count == 1,
        "movement reset reveals the waiting mode value");
    host.ManagedCvars.ResetOwner("waiting");
    Check(Server.Values["sv_gravity"] == "900", "last owner restores pre-game gravity");

    host.ManagedCvars.Set("active-mode", "mp_damage_vampiric_amount", "0.1", "0");
    host.Run("combat vampire 0.5");
    host.ManagedCvars.ResetOwner("active-mode");
    Check(Server.Values["mp_damage_vampiric_amount"] == "0.5", "removing a lower layer leaves the override active");
    host.Run("combat reset");
    Check(Server.Values["mp_damage_vampiric_amount"] == "0", "a removed lower layer does not reappear");

    foreach (var (command, argument, variable, module) in new (string, string, string, ICaorenFeature)[]
             { ("combat", "headshot 1", "mp_damage_headshot_only", modifier), ("move", "bhop 1", "sv_autobunnyhopping", movement) })
    {
        host.Run(command + " " + argument);
        Server.FailOnce = variable;
        bool threw = false;
        try { host.Run(command + " reset"); }
        catch (InvalidOperationException) { threw = true; }
        Check(!threw && module.GetPublicConfigInfo() != null
            && CaorenCupUtils.Messages.Any(line => line.Contains("/" + command + " reset")), command + " failure stays retryable");
        host.Run(command + " reset");
        Check(host.ManagedCvars.Count == 0 && module.GetPublicConfigInfo() == null, command + " retry clears owner");
        host.Run(command + " " + argument);
        host.Run("preset reset");
        Check(module.GetPublicConfigInfo() == null, command + " public status clears after global reset");
    }
    host.Run("css_move gravity 400");
    host.Run("css_combat vampire 0.5");
    Server.FailOnce = "mp_damage_vampiric_amount";
    bool escaped = false;
    try { host.Run("preset reset"); }
    catch (InvalidOperationException) { escaped = true; }
    Check(!escaped && modifier.GetPublicConfigInfo() != null &&
        CaorenCupUtils.Messages.Any(line => line.Contains("/preset reset")), "failed global reset exposes a retry");
    host.Run("css_preset reset");
    Check(host.ManagedCvars.Count == 0 && movement.GetPublicConfigInfo() == null &&
        modifier.GetPublicConfigInfo() == null, "global reset completes on retry");
    movement.OnUnload();
    modifier.OnUnload();
    presets.OnUnload();
}
finally
{
    folder.Delete(recursive: true);
}
return failed;
