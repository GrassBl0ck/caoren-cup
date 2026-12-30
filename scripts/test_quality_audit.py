# SPDX-License-Identifier: GPL-3.0-only
import contextlib
import csv
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import quality_audit
from quality_audit import check_menu_resources, export_matrix, impact, preset_names
from quality_commands import command_names, register
from quality_web import entries


class IncrementalTests(unittest.TestCase):
    def test_only_unaffected_evidence_carries_and_old_reports_are_protected(self):
        current = {
            key: dict(entries=["first", "second"], fingerprint="1", scenario="repeat")
            for key in ("ability", "menu", "mc")
        }
        current["mc"]["expectations"] = {"first": "specific case"}
        files = {key: {} for key in current}
        with tempfile.TemporaryDirectory() as folder:
            before = Path(folder) / "old.tsv"
            after = Path(folder) / "new.tsv"
            export_matrix(before, None, current, files)
            with before.open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.reader(stream, delimiter="\t"))
            for row in rows[1:]:
                row[4] = "模拟通过"
                if row[1] == "first":
                    row[5] = "run.log"
            with before.open("w", encoding="utf-8-sig", newline="") as stream:
                csv.writer(stream, delimiter="\t").writerows(rows)
            current["ability"]["fingerprint"] = "2"
            current["ability"]["entries"].append("third")
            export_matrix(after, before, current, files)
            with after.open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.DictReader(stream, delimiter="\t"))
                actual = {(r["模块"], r["入口或实现"]): r["状态"] for r in rows}
                self.assertIn("specific case", [r["复测场景"] for r in rows])
            self.assertEqual(actual["ability", "first"], "待复测")
            self.assertEqual(actual["menu", "first"], "待复测")
            self.assertEqual(actual["mc", "first"], "模拟通过")
            self.assertEqual(actual["mc", "second"], "待核验")
            self.assertEqual(actual["ability", "third"], "待核验")
            with self.assertRaises(FileExistsError):
                export_matrix(before, None, current, files)

    def test_changed_scenario_and_added_dependency_require_new_evidence(self):
        current = {
            key: dict(entries=["case:x"], fingerprint="1", scenario="before")
            for key in ("menu", "web", "mc")
        }
        files = {key: {} for key in current}
        with tempfile.TemporaryDirectory() as folder:
            before, after = Path(folder) / "old.tsv", Path(folder) / "new.tsv"
            export_matrix(before, None, current, files)
            with before.open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.reader(stream, delimiter="\t"))
            for row in rows[1:]:
                row[4:] = ["模拟通过", "evidence.log"]
            with before.open("w", encoding="utf-8-sig", newline="") as stream:
                csv.writer(stream, delimiter="\t").writerows(rows)
            current["menu"]["scenario"] = "after"
            current["ability"] = dict(entries=["new"], fingerprint="2", scenario="new")
            files["ability"] = {}
            export_matrix(after, before, current, files)
            with after.open(encoding="utf-8-sig", newline="") as stream:
                status = {row["模块"]: row["状态"] for row in csv.DictReader(stream, delimiter="\t")}
            self.assertEqual(status, {"menu": "待复测", "web": "待复测", "ability": "待核验", "mc": "模拟通过"})

    def test_bad_or_incomplete_history_is_rejected_before_output(self):
        current = {"menu": dict(entries=["x"], fingerprint="1", scenario="repeat")}
        with tempfile.TemporaryDirectory() as folder:
            before, after = Path(folder) / "old.tsv", Path(folder) / "new.tsv"
            for bad in ("not a report", "模块\t入口或实现\t复测场景\t版本指纹\t状态\t证据\nmenu\tx\told\t1"):
                before.write_text(bad, encoding="utf-8")
                with self.assertRaises(ValueError):
                    export_matrix(after, before, current, {"menu": {}})
                self.assertFalse(after.exists())

    def test_scoped_write_does_not_sign_off_another_modules_changes(self):
        before = {key: dict(entries=["old"]) for key in ("admin", "bridge")}
        current = {key: dict(entries=["new"]) for key in before}
        with tempfile.TemporaryDirectory() as folder:
            base = Path(folder) / "baseline.json"
            base.write_text(json.dumps(before), encoding="utf-8")
            with patch.object(quality_audit, "BASE", base), patch.object(quality_audit, "collect", return_value=(current, {})), \
                    patch("sys.argv", ["quality_audit", "--write", "--only", "admin"]), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(quality_audit.main(), 1)
            self.assertEqual(json.loads(base.read_text(encoding="utf-8")),
                             {"admin": current["admin"], "bridge": before["bridge"]})

    def test_shared_changes_expand_the_regression_set(self):
        self.assertIn("random", impact(["core"]))
        self.assertIn("desktop", impact(["bridge"]))
        self.assertNotIn("mc", impact(["duel"]))

    def test_inventory_drift_invalidates_module_and_direct_dependents(self):
        for previous_names in (["keep"], ["keep", "new", "removed"]):
            with self.subTest(previous_names=previous_names), tempfile.TemporaryDirectory() as folder:
                old, new = Path(folder) / "before.tsv", Path(folder) / "after.tsv"
                current = {key: dict(entries=["keep"], fingerprint="same", scenario="repeat")
                           for key in ("admin", "menu", "desktop")}
                current["admin"]["entries"] = ["keep", "new"]
                with old.open("w", encoding="utf-8", newline="") as stream:
                    writer = csv.writer(stream, delimiter="\t")
                    writer.writerow(quality_audit.COLUMNS)
                    for key in current:
                        for name in previous_names if key == "admin" else ["keep"]:
                            writer.writerow([key, name, "repeat", "same", "模拟通过", "run.log"])
                export_matrix(new, old, current, {key: {} for key in current})
                with new.open(encoding="utf-8-sig", newline="") as stream:
                    rows = {(r["模块"], r["入口或实现"]): r["状态"]
                            for r in csv.DictReader(stream, delimiter="\t")}
                self.assertEqual(rows["admin", "keep"], "待复测")
                self.assertEqual(rows["menu", "keep"], "待复测")
                self.assertEqual(rows["desktop", "keep"], "模拟通过")
                self.assertNotIn(("admin", "removed"), rows)

    def test_incomplete_and_placeholder_evidence_cannot_become_success(self):
        statuses = [("待复测", "上轮：old.log"), ("部分验证", "part.log"), ("失败", "fail.log"),
                    ("模拟通过", "—"), ("模拟通过", "待补"), ("模拟通过", "result.log")]
        current = {"admin": dict(entries=list(map(str, range(len(statuses)))), fingerprint="x", scenario="s")}
        with tempfile.TemporaryDirectory() as folder:
            old = Path(folder) / "old.tsv"
            with old.open("w", encoding="utf-8", newline="") as stream:
                writer = csv.writer(stream, delimiter="\t")
                writer.writerow(quality_audit.COLUMNS)
                for i, pair in enumerate(statuses):
                    writer.writerow(["admin", str(i), "s", "x", *pair])
            for step in range(2):
                new = Path(folder) / f"{step}.tsv"
                export_matrix(new, old, current, {"admin": {}})
                with new.open(encoding="utf-8-sig", newline="") as stream:
                    self.assertEqual([r["状态"] for r in csv.DictReader(stream, delimiter="\t")],
                                     ["待复测", "部分验证", "失败", "待核验", "待核验", "模拟通过"])
                old = new

    def test_source_discovery_tracks_new_public_pages_and_default_configs(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(quality_audit, "ROOT", Path(folder)):
            root = Path(folder)
            (root / "desktop-client/scripts").mkdir(parents=True)
            mode = "cs/game-plugin/PluginSplit/CaotaiCupGamemode_Chaos/"
            names = ["cs/game-plugin/module-configs/extra.json", "cs/new/settings.example.json", mode + "rules.json",
                     "web-command-center/public/extra.html", "desktop-client/src/extra.cjs"]
            excluded = ["cs/new/caoren_config.json", mode + "runtime/state.json", mode + "bin/copy.json",
                        mode + "caoren_config.json", mode + "obj/project.assets.json"]
            for path in [*names, *excluded]:
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                (root / path).touch()
            with patch.object(quality_audit, "Policy") as policy, patch.object(quality_audit, "read"):
                policy.return_value.public = set()
                paths = list(quality_audit.sources())
            self.assertEqual(set(names) - set(paths), set())
            self.assertTrue(set(paths).isdisjoint(excluded))
            self.assertEqual(quality_audit.module(mode + "rules.json"), "chaos")
            self.assertEqual(paths.count("cs/web-bridge/CaotaiCupPlugin/caoren_config.example.json"), 1)

    def test_mc_pack_checks_are_outputs_not_sources(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(quality_audit, "ROOT", Path(folder)):
            root = Path(folder)
            (root / "desktop-client/scripts").mkdir(parents=True)
            pack = root / "mc/cushion-wars/cushion-wars-a"
            pack.mkdir(parents=True)
            (root / "mc/publication.json").write_text(json.dumps({
                "rootFiles": [], "platformModules": [],
                "games": {"cushion-wars": {"status": "public", "license": "AGPL-3.0-only"}},
            }), encoding="utf-8")
            source = pack / "rules.json"
            source.touch()
            before = set(quality_audit.sources())
            self.assertIn(source.relative_to(root).as_posix(), before)
            for filename in ("usercache.json", "ops.json", "whitelist.json", "server.properties"):
                (pack / filename).touch()
            for directory in ("checks", "dist", ".runtime", ".cache", "logs", "playerdata"):
                output = pack / directory / "PACK-VERIFY.json"
                output.parent.mkdir()
                output.touch()
            self.assertEqual(set(quality_audit.sources()), before)

    def test_copied_fields_are_not_evidence(self):
        current = {"admin": dict(entries=["command:a"], fingerprint="x", scenario="repeat")}
        with tempfile.TemporaryDirectory() as folder:
            old = Path(folder) / "before.tsv"
            for i, copied in enumerate(("command:a", "repeat", "模拟通过", "x")):
                with old.open("w", encoding="utf-8", newline="") as stream:
                    writer = csv.writer(stream, delimiter="\t")
                    writer.writerow(quality_audit.COLUMNS)
                    writer.writerow(["admin", "command:a", "repeat", "x", "模拟通过", copied])
                new = Path(folder) / f"{i}.tsv"
                export_matrix(new, old, current, {"admin": {}})
                with new.open(encoding="utf-8-sig", newline="") as stream:
                    self.assertEqual(next(csv.DictReader(stream, delimiter="\t"))["状态"], "待核验")


class RegistrationTests(unittest.TestCase):
    def test_both_directions_of_desktop_messages_are_paired(self):
        # A title update travels from the game host to the pinned bar, not the reverse.
        preload = """
            ipcRenderer . invoke('login', {});
            ipcRenderer.send('use', data);
            ipcRenderer.once("title", apply);
            // ipcRenderer.send('unused', data);
            const example = "ipcRenderer.on('example', ignored)";
        """
        host = """
            ipcMain . handle('login', handle);
            win.webContents.ipc.on('use', act);
            obj.webContents.send('title', 'ready');
            /* sender.send('unused') */
        """
        sent, received = set(), set()
        for source in (preload, host):
            for direction, method, channel in quality_audit.desktop_messages(source):
                (sent if direction == "send" else received).add((method, channel))
        self.assertEqual(sent, {("invoke", "login"), ("send", "use"), ("notify", "title")})
        self.assertEqual(received, sent)
        for source in ("ipcMain.handle(getName(), f)", "ipcRenderer.send(prefix + ':load')",
                       "sender.send(channel, data)", "ipcRenderer.on('ok' + suffix, f)"):
            with self.subTest(source=source), self.assertRaises(ValueError):
                list(quality_audit.desktop_messages(source))


    def test_arrays_prefixes_loops_regex_and_socket_enum(self):
        source = r"""
            const prefix = '/api';
            const pages = ['cs', 'mc'].flatMap(name => ['/' + name, '/' + name + '.html']);
            app.get([...pages, '/'], serve);
            app.post(prefix + '/save', save);
            for (const base of ['/one','/two'] as const) {
                app.get(`${base}/action`, handler);
            }
            app.get(/^\/data\/(a|b)$/i, stream);
            socket.on(WsEvents.READY, ready);
            // app.get('/old', old);
        """
        self.assertCountEqual(entries("example.ts", source, {"READY": "PLAYER_READY"}), [
            "get:/cs", "get:/cs.html", "get:/mc", "get:/mc.html", "get:/", "post:/api/save",
            "get:/one/action", "get:/two/action", r"get:/^\/data\/(a|b)$/i", "socket:PLAYER_READY",
        ])

    def test_unknown_registration_fails_instead_of_disappearing(self):
        for text in ("app.get(getPath(), handler);", "socket.on(unknownEvent, handler);"):
            with self.assertRaises(ValueError):
                list(entries("example.ts", text, {}))

        with self.assertRaises(ValueError):
            list(command_names("feature/Plugin.cs", "AddCommand(name, description, callback);"))

    def test_a_missing_or_stale_player_menu_is_reported(self):
        source = "const menuLayouts = ['test']; const menuStyles = [...menuLayouts, 'icons'];"
        entries = ["hud:panorama/layout/custom_game/caoren_test.vxml",
                   "hud:panorama/styles/custom_game/caoren_test.vcss",
                   "hud:panorama/styles/custom_game/caoren_icons.vcss"]
        check_menu_resources(entries, source)
        for broken in (entries[:-1], entries + ["hud:stale.vxml"]):
            with self.assertRaises(ValueError):
                check_menu_resources(broken, source)

    def test_shared_aliases_are_limited_to_the_two_known_owners(self):
        owners = {}
        register(owners, "css_god", "admin", "admin.cs")
        register(owners, "CSS_GOD", "bridge", "bridge.cs")
        for owner in ("bridge", "core"):
            with self.assertRaises(ValueError):
                register(owners, "css_god", owner, "again.cs")
        register(owners, "css_other", "bridge", "bridge.cs")
        with self.assertRaises(ValueError):
            register(owners, "css_other", "admin", "admin.cs")

    def test_preset_names_follow_case_insensitive_lookup(self):
        self.assertEqual(list(preset_names([{"name": " THROW "}])), ["preset:THROW"])
        with self.assertRaises(ValueError):
            list(preset_names([{"name": "Wave"}, {"name": " wave "}]))

    def test_default_admin_alias_without_handler_is_excluded(self):
        source = """
            new("css_list", Handler)
            {"css_list", new Command { Aliases = ["css_list","css_l"] }}
            {"css_unused", new Command { Aliases = ["css_unused"] }}
        """
        self.assertEqual(list(command_names("admin/RegisterCommands.cs", source)), ["css_list", "css_l"])
        mapping = '{"css_resize", new Command { Aliases = ["css_resize", "css_size"] }}'
        self.assertEqual(list(command_names("admin/RegisterCommands.cs", mapping)), [])
        self.assertEqual(list(command_names("admin/RegisterCommands.cs", mapping + " Modules.Start(aliases);")),
                         ["css_size"])

    def test_dynamic_commands_and_inactive_declarations(self):
        source = '''
            /* AddCommand("css_removed", desc, callback); */
            foreach (var prefix in new[] { "cc_", string.Empty }) {
                AddCommand($"{prefix}ping", desc, callback);
            }
            [ConsoleCommand("css_live")] // AddCommand("css_old", desc, callback);
        '''
        self.assertCountEqual(command_names("test.cs", source), ["cc_ping", "ping", "css_live"])
        for expr in ('[ConsoleCommand(Constants.Name)]', 'AddMenuCommand(name, "old", desc, cb);',
                     'AddCommand($"{prefix}ping", desc, callback);',
                     'AddCommand("css_" +\n alias, desc, callback);'):
            with self.subTest(expr=expr), self.assertRaises(ValueError):
                list(command_names("test.cs", expr))

    def test_alias_lists_do_not_drop_expressions_or_hyphens(self):
        path = "admin/CS2-SimpleAdmin_FunCommands/Config.cs"
        source = 'List<string> TestCommands { get; set; } = ["css_a-b", "css_two",];'
        self.assertEqual(list(command_names(path, source)), ["css_a-b", "css_two"])
        with self.assertRaises(ValueError):
            list(command_names(path, source.replace('"css_two"', "Alias")))

    def test_active_web_registrations_and_unsupported_forms(self):
        source = """
            const url = 'https://example.com'; // app.get('/old', serve);
            /* socket.on('removed', cb); */
            router . post ('/live', cb);
            socket . on ('ready', cb);
            socket.once('connected', cb);
        """
        self.assertCountEqual(entries("example.ts", source, {}), ["post:/live", "socket:ready", "socket:connected"])
        for expr in ("{const name = 'a'; socket.on(name, cb);} {const name = 'b'; socket.on(name, cb);}",
                     "app.route('/new').post(cb);", "app[verb]('/new', cb);",
                     "socket.on (eventName, cb);", "app.get([missing], cb);",
                     "for (const p of ['/a']) app.get(p, cb); for (const p of ['/b']) app.get(p, cb);"):
            with self.subTest(expr=expr), self.assertRaises(ValueError):
                list(entries("example.ts", expr, {}))

    def test_dynamic_registration_must_still_exist_at_its_owner(self):
        path = "cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/PluginRuntime.cs"
        call = 'AddCommand($"css_{alias}", desc, handler);'
        self.assertEqual(list(command_names(path, call)), [])
        for filename, source in ((path, "// " + call), (path, call + call), ("other/PluginRuntime.cs", call)):
            with self.subTest(filename=filename, source=source), self.assertRaises(ValueError):
                list(command_names(filename, source))

    def test_dynamic_dictionary_aliases_require_literal_keys(self):
        for name, field in (("SkinCommandCatalog", "PlayerCommands"), ("CaorenDuelPlugin", "DuelWeaponAliases")):
            path = "example/" + name + ".cs"
            source = field + ' = new() { ["a-b"] = SkinCommandTarget.Main };'
            self.assertEqual(list(command_names(path, source)), ["css_a-b"])
            with self.assertRaises(ValueError):
                list(command_names(path, source.replace('"a-b"', "unknown")))


if __name__ == "__main__":
    unittest.main()
