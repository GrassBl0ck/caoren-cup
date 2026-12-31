"""Packaging behavior checks using isolated temporary repositories."""
import subprocess
from pathlib import Path
import importlib.util,json,tempfile,unittest,zipfile
import hashlib
import sys
import tomllib
from contextlib import redirect_stderr
from io import StringIO
from unittest.mock import patch
from mc_public import Policy, check_index
import package_mc_network as network
from package_mc_network import legacy_plugins, validate_proxy

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('mc_package',ROOT/'scripts/package-caoren-mc.py')
package=importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)

class McPackageTests(unittest.TestCase):
    def test_world_exports_are_not_public(self):
        from io import BytesIO
        from mc_public import check_archive

        def packed(name, data):
            buffer = BytesIO()
            with zipfile.ZipFile(buffer, "w") as archive:
                archive.writestr(name, data)
            return buffer.getvalue()

        for path in ("custom/LEVEL.DAT_old", "DIM-1/region/r.0.0.mca", "playerdata/a.dat",
                     "maps/island.schem", "data/map_0.dat", "private/secret", "backup.7z"):
            self.assertFalse(package.POLICY.allows("bedwars/" + path))
            with self.assertRaises(ValueError):
                check_archive("release.zip", packed("nested.zip", packed(path, b"world")))
        check_archive("menu.zip", packed("data/menu/dialog/main.json", b"{}"))
        self.assertTrue(package.POLICY.allows("bedwars/examples/world.yml"))

    def test_network_menu_is_the_only_public_world_payload(self):
        from mc_public import check_archive
        stage = self.root / "stage"
        for base in ("network/lobby", "network/game", "optional/modes/terrain"):
            menu = stage / base / "world/datapacks/caotaicup-menu.zip"
            menu.parent.mkdir(parents=True)
            package.pack_datapack(ROOT / "mc/platform/menu/pack", menu)
        target = self.root / "public.zip"
        package.write_bundle(stage, target, "v2.10.1", {})
        check_archive(target.name, target.read_bytes())
        path = menu.relative_to(stage).as_posix()
        with self.assertRaises(ValueError):
            check_archive("unrelated/world/datapacks/caotaicup-menu.zip", menu.read_bytes())
        with self.assertRaises(ValueError):
            check_archive(path, b"not a menu")
        with zipfile.ZipFile(menu, "a") as archive:
            archive.writestr("region/r.0.0.mca", b"world")
        with self.assertRaises(ValueError):
            package.write_bundle(stage, self.root / "private.zip", "v2.10.1", {})
        with self.assertRaises(ValueError):
            check_archive(path, menu.read_bytes())
        with zipfile.ZipFile(menu, "w") as archive:
            for name in ("pack.mcmeta", "data/caotaicup/dialog/menu.json",
                         "data/minecraft/tags/dialog/pause_screen_additions.json"):
                archive.writestr(name, b"{}")
        with self.assertRaises(ValueError):
            check_archive(path, menu.read_bytes())

    def test_private_addon_stays_out_of_public_source(self):
        for name in ('adapter/GooseMenus.java', 'client/client-lock.json', 'build_private.py',
                     'bridge/CupRules.java', 'README.md', 'maps/oak_court.yml'):
            for mode in ('goose-duck', 'gooseduck', 'quiet'):
                self.assertFalse(package.is_source_file(Path(mode) / name))
        self.assertTrue(package.is_source_file(Path('platform/host/stack.py')))

    def test_policy_denies_unknown_pending_and_private_games(self):
        data = json.loads((ROOT / "mc/publication.json").read_bytes())
        data["games"]["next"] = {"status": "pending"}
        policy = Policy(json.dumps(data))
        for key in ("next", "unknown", "quiet", "goose-duck", "gooseduck"):
            for path in (f"{key}/build.py", f"platform/pack/chat/{key}.png", f"platform/{key}/Main.java"):
                self.assertFalse(policy.allows(path))
            for path in (f"source/{key}/Main.java", f"plugins/CaotaiCupGamemode_{key}.jar"):
                with self.assertRaises(ValueError):
                    policy.check_bundle(path)
        self.assertTrue(policy.allows("chain/src/Game.java"))
        self.assertTrue(package.is_source_file("platform/arcade/arcade.tsv"))
        self.assertFalse(package.is_source_file("future/README.md"))
        self.assertFalse(policy.allows("chain/../quiet/Main.java"))
        self.assertFalse(policy.allows("platform/core/src/quiet/Main.java"))
        policy.check_bundle("optional/modes/cushion_a/plugins/CaotaiCupGamemode_cushion_a.jar")

    def test_forced_private_add_is_rejected_by_index_check(self):
        subprocess.run(["git", "init", "--quiet"], cwd=self.root, check=True)
        mc = self.root / "mc"
        mc.mkdir()
        for name in (".gitignore", "publication.json"):
            (mc / name).write_bytes((ROOT / "mc" / name).read_bytes())
        for name in ("quiet", "goose-duck", "not-registered"):
            (mc / name).mkdir()
            path = mc / name / "Secret.java"
            path.write_bytes(b"fixture")
            subprocess.run(["git", "check-ignore", "-q", str(path)], cwd=self.root, check=True)
            subprocess.run(["git", "add", "-f", "--", str(path)], cwd=self.root, check=True)
        subprocess.run(["git", "add", "mc/publication.json"], cwd=self.root, check=True)
        with self.assertRaisesRegex(ValueError, "goose-duck.*not-registered.*quiet"):
            check_index(self.root)

    def test_final_zip_rejects_unregistered_source(self):
        stage = self.root / "stage"
        folder = stage / "source" / "next"
        folder.mkdir(parents=True)
        (folder / "Example.java").write_bytes(b"fixture")
        target = self.root / "unsafe.zip"
        with self.assertRaisesRegex(ValueError, "Unapproved"):
            package.write_bundle(stage, target, "v2.10.0", {})
        self.assertFalse(target.exists())

    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix='mc-package-test-')
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
    def commit_fixture(self, source, *paths):
        if not (source/'.git').is_dir():
            subprocess.run(['git','init','--quiet'],cwd=source,check=True)
        subprocess.run(['git','-c','core.autocrlf=false','add','--',*paths],cwd=source,check=True)
        subprocess.run(['git','-c','user.name=Fixture','-c','user.email=fixture@example.test',
                        '-c','commit.gpgSign=false','commit','--quiet','-m','package fixture'],cwd=source,check=True)

    def pack_source(self):
        source=self.root/'datapack';source.mkdir()
        (source/'pack.mcmeta').write_text('{"pack":{"pack_format":98,"description":"fixture"}}',encoding='utf-8')
        fn=source/'data/example/function/load.mcfunction';fn.parent.mkdir(parents=True)
        fn.write_text('say fixture\n',encoding='utf-8')
        self.commit_fixture(source, 'pack.mcmeta', 'data')
        return source
    def test_datapack_has_installable_root_and_no_runtime(self):
        source=self.pack_source();cache=source/'__pycache__';cache.mkdir();(cache/'x.pyc').write_bytes(b'cache')
        output=self.root/'pack.zip';package.pack_datapack(source,output)
        with zipfile.ZipFile(output) as z:
            self.assertEqual(set(z.namelist()),{'pack.mcmeta','data/example/function/load.mcfunction'})
    def test_local_collaboration_instructions_are_not_distributed(self):
        source=self.pack_source()
        (source/'AGENTS.md').write_text('private local workflow',encoding='utf-8')
        nested=source/'docs';nested.mkdir()
        (nested/'AGENTS.md').write_text('private nested workflow',encoding='utf-8')
        (nested/'README.md').write_text('public game guide',encoding='utf-8')
        self.commit_fixture(source, 'AGENTS.md', 'docs')
        (nested/'export.json').write_text('{}',encoding='utf-8')
        output=self.root/'pack.zip';package.pack_datapack(source,output)
        with zipfile.ZipFile(output) as z:
            self.assertIn('docs/README.md',z.namelist())
            self.assertNotIn('docs/export.json',z.namelist())
            self.assertFalse(any(Path(name).name=='AGENTS.md' for name in z.namelist()))
            self.assertFalse(any(b'private' in z.read(name) for name in z.namelist()))
    def test_missing_datapack_entry_fails_before_output(self):
        source=self.root/'empty';source.mkdir();output=self.root/'pack.zip'
        with self.assertRaises(ValueError): package.pack_datapack(source,output)
        self.assertFalse(output.exists())
    def test_existing_datapack_output_is_retained(self):
        source=self.pack_source();output=self.root/'pack.zip';output.write_bytes(b'original')
        with self.assertRaises(FileExistsError): package.pack_datapack(source,output)
        self.assertEqual(output.read_bytes(),b'original')
    def test_source_selection_preserves_wrappers_but_rejects_worlds_secrets_and_builds(self):
        for name in ['cushion-wars/cushion-wars-a/plugin/src/main/java/Game.java','third-party/old-combat-mechanics/gradle/wrapper/gradle-wrapper.jar','cushion-wars/cushion-wars-a/deploy/server/mapctl']:
            self.assertTrue(package.is_source_file(Path(name)),name)
        for name in ['minigames/source/datapacks/example/data/a/function/tick.mcfunction','minigames/fetch-assets.py','.local-maps/minigames/source/README.md','minigames/.assets/world/level.dat','cushion-wars/cushion-wars-a/plugin/lib/paper.jar','cross-era-pvp/stage03/build/libs/Probe.jar','server.properties','ops.json','.env','world/playerdata/a.dat']:
            self.assertFalse(package.is_source_file(Path(name)),name)
    def test_imported_sources_are_selected_after_directory_migration(self):
        manifest=json.loads((ROOT/'mc/source-manifest.json').read_text(encoding='utf-8-sig'))
        layout=json.loads((ROOT/'mc/source-layout.json').read_text(encoding='utf-8'))
        expected=package.imported_current_paths(manifest,layout)
        selected={p.relative_to(ROOT/'mc').as_posix() for p in package.source_files(ROOT/'mc')}
        self.assertTrue(expected.issubset(selected),sorted(expected-selected))
        excluded = {entry['path'] for entry in manifest['files']
                    if entry['path'] in layout.get('excludedPaths', {})
                    or any(entry['path'].startswith(prefix) for prefix in layout.get('excludedPrefixes', {}))}
        self.assertEqual(len(expected),len(manifest['files'])-len(excluded))
        self.assertFalse(any(name.startswith('minigames/') for name in expected | selected))
        missing=next(iter(expected))
        self.assertFalse(expected.issubset(selected-{missing}))
    def test_plugin_jar_rejects_embedded_runtime_snapshot(self):
        safe=self.root/'safe.jar'
        private=self.root/'private.jar'
        for output in (safe, private):
            with zipfile.ZipFile(output,'w') as jar:
                jar.writestr('plugin.yml','name: Fixture\nversion: 1.0.0\nmain: demo.Fixture\n')
                jar.writestr('demo/Fixture.class',b'fixture')
                if output==private:
                    jar.writestr('data/auth.previous.json','{}')
        package.validate_plugin(safe,'Fixture','1.0.0')
        with self.assertRaisesRegex(ValueError,'private runtime data'):
            package.validate_plugin(private,'Fixture','1.0.0')

    def test_bundle_manifest_paths_hashes_and_exclusive_output(self):
        stage=self.root/'stage';stage.mkdir();(stage/'INSTALL.md').write_text('install\n',encoding='utf-8')
        target=self.root/'bundle.zip';package.write_bundle(stage,target,'v2.0.0',{'experimentalDefaultEnabled':False})
        with zipfile.ZipFile(target) as z:
            manifest=json.loads(z.read('package-manifest.json'))
            self.assertEqual(manifest['version'],'v2.0.0')
            self.assertEqual([f['path'] for f in manifest['files']],['INSTALL.md'])
            self.assertFalse(manifest['provenance']['experimentalDefaultEnabled'])
            self.assertNotIn('MapMiniGames', manifest['modules'])
        original=target.read_bytes()
        with self.assertRaises(FileExistsError): package.write_bundle(stage,target,'v2.0.0',{})
        self.assertEqual(target.read_bytes(),original)

    def test_velocity_identity_and_entry_point(self):
        proxy = self.root / 'proxy.jar'
        meta = {'id': 'caotaicup', 'name': 'CaotaiCupProxy', 'version': network.PLUGIN_VERSION,
                'main': 'cn.caotaicup.proxy.CaotaiCupProxy'}
        with zipfile.ZipFile(proxy, 'w') as jar:
            jar.writestr('velocity-plugin.json', json.dumps(meta))
        with self.assertRaisesRegex(ValueError, 'entry point'):
            validate_proxy(proxy)
        with zipfile.ZipFile(proxy, 'a') as jar:
            jar.writestr('cn/caotaicup/proxy/CaotaiCupProxy.class', b'fixture')
        validate_proxy(proxy)

    def test_legacy_bundle_requires_pinned_hash(self):
        bundle = self.root / 'old.zip'
        bundle.write_bytes(b'unverified')
        with self.assertRaisesRegex(ValueError, 'v2.7.2'):
            legacy_plugins(bundle, [], ROOT / 'mc', self.root)
        self.assertFalse(list(self.root.glob('*.jar')))

    def test_rebuilding_standalone_does_not_allow_stale_cross_era(self):
        bundle = self.root / 'legacy.zip'
        source = self.root / 'cross-era-pvp/Example.java'
        source.parent.mkdir()
        source.write_bytes(b'changed')
        with zipfile.ZipFile(bundle, 'w') as archive:
            archive.writestr('source/cross-era-pvp/Example.java', b'previous')
        with patch.object(network, 'LEGACY_HASH', network.file_hash(bundle)):
            with self.assertRaisesRegex(ValueError, 'Legacy input changed'):
                legacy_plugins(bundle, [source], self.root, self.root, self.root / 'paper')

    def test_source_guard_catches_modified_packager_and_new_mc_input(self):
        scripts = self.root / "scripts"
        scripts.mkdir()
        (scripts / "deployment-guide-manifest.json").write_text(
            json.dumps({"files": [], "installationSources": ["docs/install.md"]}), encoding="utf8")
        packager = scripts / "package_mc_network.py"
        packager.write_bytes(b"fixture")
        self.commit_fixture(self.root, "scripts")
        self.assertEqual(len(package.checked_source_commit(self.root)), 40)
        packager.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Commit the MC sources"):
            package.checked_source_commit(self.root)
        packager.write_bytes(b"fixture")
        (self.root / "mc").mkdir()
        (self.root / "mc/New.java").write_bytes(b"new")
        with self.assertRaisesRegex(ValueError, "Commit the MC sources"):
            package.checked_source_commit(self.root)

    def test_210_refuses_legacy_or_missing_compile_inputs(self):
        base = ["package-caoren-mc.py", "--version", "v2.10.0", "--purpur-libraries", "purpur",
                "--velocity", "velocity.jar", "--output-root", str(self.root)]
        for extra in ([], ["--paper-libraries", "libs"],
                      ["--paper-libraries", "libs", "--legacy-bundle", "old.zip", "--ocm-jar", "ocm.jar"]):
            error = StringIO()
            with self.subTest(extra=extra), patch.object(sys, "argv", base + extra), redirect_stderr(error):
                with self.assertRaises(SystemExit):
                    package.main()
                self.assertIn("2.10+ requires", error.getvalue())
                self.assertFalse((self.root / "release-output").exists())

    def test_ocm_api_requires_correct_name_version_and_both_types(self):
        for name, version, complete in (("OCM", "2.8.0", True), ("OldCombatMechanics", "2.9.0", True),
                                        ("OldCombatMechanics", "2.8.0", False)):
            path = self.root / f"{name}-{version}.jar"
            with zipfile.ZipFile(path, "x") as archive:
                archive.writestr("plugin.yml", f"name: {name}\nversion: {version}\n")
                folder = "kernitus/plugin/OldCombatMechanics/api/"
                archive.writestr(folder + "OldCombatMechanicsAPI.class", b"fixture")
                if complete:
                    archive.writestr(folder + "PlayerModesetChangeEvent.class", b"fixture")
            with self.subTest(name=name, version=version, complete=complete), self.assertRaises(ValueError):
                network.check_ocm_api(path)

    def test_nested_resources_reject_private_and_unreviewed_assets(self):
        for index, name in enumerate(("assets/caotaicup/textures/font/chat/quiet.png",
                                      "assets/caotaicup/textures/font/chat/gooseduck.png",
                                      "assets/caotaicup/textures/font/chat/unlisted.png",
                                      "assets/caotaicup/sounds/music/demo.ogg", "../secret.txt", "other.jar")):
            path = self.root / f"resource-{index}.zip"
            with zipfile.ZipFile(path, "x") as pack:
                pack.writestr("pack.mcmeta", b"{}")
                pack.writestr(name, b"fixture")
            with self.subTest(name=name), self.assertRaises(ValueError):
                network.validate_resource_pack(ROOT / "mc", path)

    def test_unapproved_network_ids_fail_before_building(self):
        for name in ("partyhub", "goose-duck", "gooseduck", "quiet", "new-game"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "Unapproved"):
                network.check_public_modes(ROOT / "mc", [name])

    def optional_fixture(self):
        built = self.root / 'plugins'
        built.mkdir()
        for plugin in network.COMMON:
            (built / (plugin + '.jar')).write_bytes(plugin.encode())
        menu = self.root / 'caotaicup-menu.zip'
        menu.write_bytes(b'menu')
        output = self.root / 'optional-build'
        output.mkdir()
        games = ['[games]']
        for mode, (name, entry) in network.OPTIONAL_GAMES.items():
            games.append(f'{mode} = "{name}"')
            with zipfile.ZipFile(output / f'CaotaiCupGamemode_{mode}.jar', 'w') as jar:
                jar.writestr('plugin.yml', f"name: {name}\nversion: {network.PLUGIN_VERSION}\nmain: demo.{entry}\napi-version: '26.4.1'\n")
                jar.writestr(f'demo/{entry}.class', b'fixture')
        (output / 'modes.toml').write_text('\n'.join(games), encoding='utf8')
        return built, menu, self.root / 'stage'

    def test_optional_games_are_separate_and_need_explicit_registration(self):
        built, menu, stage = self.optional_fixture()
        with patch.object(network.subprocess, 'run'):
            games = network.stage_optional(ROOT / 'mc', self.root, stage, self.root, built, menu,
                                           package.validate_plugin, package.copy)
        self.assertEqual(set(games), {'spiritsky', 'cushion_a', 'cushion_b'})
        self.assertFalse(list(stage.rglob('modes.toml')))
        self.assertTrue((stage / 'optional/modes.example.toml').exists())
        for mode in games:
            folder = stage / 'optional/modes' / mode
            self.assertEqual({p.name for p in (folder / 'plugins').glob('*.jar')},
                             {f'CaotaiCupGamemode_{mode}.jar', *(n + '.jar' for n in network.COMMON)})
            self.assertEqual((folder / 'world/datapacks' / menu.name).read_bytes(), menu.read_bytes())

    def test_210_stages_all_public_modes_but_enables_none_by_default(self):
        built, menu, stage = self.optional_fixture()
        combat = self.root / "CrossEraCombat-0.1.0-dev.jar"
        combat.write_bytes(b"fixture")
        extra = {}
        for mode, (_, entry) in {**network.ARENA_GAMES, **network.CROSSAGE}.items():
            plugin = "CaotaiCupGamemode_" + mode
            path = self.root / (plugin + ".jar")
            with zipfile.ZipFile(path, "x") as jar:
                jar.writestr("plugin.yml", f"name: {plugin}\nversion: {network.PLUGIN_VERSION}\n"
                                           f"main: demo.{entry}\napi-version: '26.4'\n")
                jar.writestr(f"demo/{entry}.class", b"fixture")
            extra[mode] = path
        with patch.object(network.subprocess, "run"), patch.object(network, "build_additional_modes", return_value=extra):
            games = network.stage_optional(ROOT / "mc", self.root, stage, self.root, built, menu,
                                           package.validate_plugin, package.copy, combat=combat)
        expected = {"spiritsky", "cushion_a", "cushion_b", "terrain", "blastball", "chain", "gravity",
                    "disaster", "ricochet", "grapple", "devour", "vector", "crossage"}
        self.assertEqual(set(games), expected)
        self.assertTrue(games["crossage"]["experimental"])
        self.assertTrue(games["crossage"]["requiresExternalOCM"])
        self.assertFalse(list(stage.rglob("modes.toml")))
        sample = stage / "optional/modes.example.toml"
        catalog = tomllib.loads(sample.read_text(encoding="utf8"))["games"]
        self.assertEqual(catalog, {mode: game["name"] for mode, game in games.items()})
        for mode in expected:
            folder = stage / "optional/modes" / mode
            plugins = {f"CaotaiCupGamemode_{mode}.jar", *(name + ".jar" for name in network.COMMON)}
            if mode == "crossage":
                plugins.add(combat.name)
            self.assertEqual(plugins, {p.name for p in (folder / "plugins").iterdir()})
            self.assertEqual((folder / "world/datapacks" / menu.name).read_bytes(), menu.read_bytes())

    def test_menu_pack_has_pause_dialog_and_no_world(self):
        target = self.root / 'menu.zip'
        package.pack_datapack(ROOT / 'mc/platform/menu/pack', target)
        with zipfile.ZipFile(target) as archive:
            self.assertEqual(set(archive.namelist()), {
                'pack.mcmeta', 'data/caotaicup/dialog/menu.json',
                'data/minecraft/tags/dialog/pause_screen_additions.json'})
            for name in archive.namelist():
                json.loads(archive.read(name))

    def test_retired_board_pack_is_excluded_but_rule_and_menu_packs_remain_installable(self):
        stage=self.root/'retained-stage'
        package.stage_cushion_datapacks(ROOT/'mc',stage)
        prefix='cushion-wars/cushion-wars-a'
        expected={prefix+'/datapacks/cw-entry.zip',prefix+'/datapacks/cw-maps-menu.zip',
                  prefix+'/diagnostics/datapacks/cw-p0-probes.zip','shared/datapacks/cw-maps-menu.zip'}
        self.assertEqual({f.relative_to(stage).as_posix() for f in stage.rglob('*.zip')},expected)
        for file in stage.rglob('*.zip'):
            with zipfile.ZipFile(file) as z:
                self.assertIn('pack.mcmeta',z.namelist())
                self.assertFalse(any('cushionwars_a/' in n for n in z.namelist()))
                self.assertFalse(any(b'cushionwars_a:' in z.read(n) for n in z.namelist()))
        with zipfile.ZipFile(stage/prefix/'datapacks/cw-maps-menu.zip') as z:
            tag=json.loads(z.read('data/minecraft/tags/dialog/pause_screen_additions.json'))
            self.assertIn('cw_menu:menu',tag['values'])
            self.assertIn('data/cw_menu/dialog/menu.json',z.namelist())
        for name in ('src/round-a/data/cushionwars_a/function/arena/build.mcfunction',
                     'deploy/server/cw-maptest/data/cw_maptest/function/run.mcfunction',
                     'deploy/server/cw-autoverify/data/cw_autoverify/function/boot.mcfunction',
                     'maps/sizes/MAP-n4.json','tools/gen_map.py','tools/layout.py','tools/verify_map.py','tools/build_pack.py'):
            self.assertFalse(package.is_source_file(Path(prefix)/name),name)

    def test_deployment_guide_and_offline_entry_are_in_mc_bundle_manifest(self):
        stage = self.root / 'guide-stage'
        package.copy_deployment_guide(ROOT, stage, 'v9.8.7', 'mc/INSTALL.md')
        output = self.root / 'guide-bundle.zip'
        package.write_bundle(stage, output, 'v9.8.7', {})
        with zipfile.ZipFile(output) as archive:
            install = archive.read('INSTALL.md').decode('utf-8')
            self.assertIn('(guide/docs/deployment/README.md)', install)
            manifest = json.loads(archive.read('package-manifest.json'))
            rows = {row['path']: row for row in manifest['files']}
            name = 'guide/docs/deployment/README.md'
            self.assertEqual(rows[name]['sha256'], hashlib.sha256(archive.read(name)).hexdigest())
            self.assertEqual(rows[name]['size'], len(archive.read(name)))
            cs = archive.read('guide/docs/deployment/04-cs.md').decode('utf-8')
            self.assertIn('/blob/v9.8.7/cs/game-plugin/Features/HeadSizeFeature.cs', cs)

if __name__=='__main__': unittest.main()
