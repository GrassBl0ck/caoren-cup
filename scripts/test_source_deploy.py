"""Offline integration tests: real archives and remote filesystem, no SSH connections."""
import importlib.util
import json
import os
from io import BytesIO
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from xml.etree import ElementTree
from zipfile import ZipFile

from source_remote import digest, receive

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("deployment", HERE / "deploy-with-source.py")
deploy = importlib.util.module_from_spec(spec)
spec.loader.exec_module(deploy)


class LocalRemote:
    def __init__(self, root):
        self.root = root
        self.corrupt = False

    def action(self, run, action, manifest=None):
        receive(self.root, run, action, manifest)

    def upload(self, run, output, names):
        for name in names:
            dest = self.root / (".ccsource-" + run) / name
            shutil.copyfile(output / name, dest)
        if self.corrupt:
            dest.write_bytes(b"incomplete")


class SourceDeployment(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.output = Path(tmp.name).resolve()
        self.site = self.output / "site"
        self.site.mkdir()
        self.remote = LocalRemote(self.site)
        self.old = b'{"previous":true}'
        (self.site / "cs.json").write_bytes(self.old)
        (self.site / "web.json").write_bytes(self.old)
        self.manifest = {}
        self.events = []
        for area in ("cs", "mc"):
            commit = "a" * 40
            archive = self.output / f"{area}-{commit}.zip"
            with ZipFile(archive, "w") as f:
                f.writestr(area + "/README.md", area)
            self.manifest[area] = dict(version="2.10.0", mode="archive", commit=commit,
                                       sha256=digest(archive), bytes=archive.stat().st_size)

    def verify(self, records):
        for area, record in records.items():
            self.assertEqual(record, json.loads((self.site / (area + ".json")).read_bytes()))
            self.assertEqual(digest(self.site / deploy.files({area: record})[0]), record["sha256"])
        self.events.append("read")

    def execute(self, switch=None, verify=None, bootstrap=False):
        deploy.deploy(self.remote, self.output, self.manifest, switch or (lambda: self.events.append("switch")),
                      verify or self.verify, bootstrap)

    def test_batch_and_repeat(self):
        self.execute()
        self.execute()
        self.assertEqual(self.events, ["read", "switch", "read"] * 2)
        self.assertEqual((self.site / "web.json").read_bytes(), self.old)
        self.assertFalse((self.site / ".ccsource-lock").exists())

    def test_first_web_deployment(self):
        self.manifest = {"web": self.manifest["cs"]}
        shutil.copyfile(next(self.output.glob("cs-*.zip")), self.output / deploy.files(self.manifest)[0])
        self.execute(bootstrap=True)
        self.assertEqual(self.events, ["switch", "read"])

    def test_corrupt_last_upload_never_switches(self):
        self.remote.corrupt = True
        with self.assertRaisesRegex(ValueError, "Upload mismatch"):
            self.execute()
        self.assertEqual(self.events, [])
        self.assertEqual((self.site / "cs.json").read_bytes(), self.old)
        self.assertFalse((self.site / "mc.json").exists())

    def test_failed_read_restores_previous_and_missing(self):
        def failed(_):
            raise ValueError("download")
        with self.assertRaisesRegex(ValueError, "download"):
            self.execute(verify=failed)
        self.assertEqual(self.events, [])
        self.assertEqual((self.site / "cs.json").read_bytes(), self.old)
        self.assertFalse((self.site / "mc.json").exists())

    def test_old_service_confirmed(self):
        def rolled_back():
            raise subprocess.CalledProcessError(42, "switch")
        with self.assertRaises(subprocess.CalledProcessError):
            self.execute(switch=rolled_back)
        self.assertEqual((self.site / "cs.json").read_bytes(), self.old)
        self.assertFalse((self.site / ".ccsource-lock").exists())

    def test_uncertain_switch_requires_explicit_recovery(self):
        def interrupted():
            raise subprocess.CalledProcessError(1, "switch")
        with self.assertRaises(subprocess.CalledProcessError):
            self.execute(switch=interrupted)
        lock = (self.site / ".ccsource-lock").read_text()
        with self.assertRaises(FileExistsError):
            self.remote.action("b" * 32, "begin", self.manifest)
        with self.assertRaises(ValueError):
            self.remote.action("b" * 32, "restore")
        self.remote.action(lock, "restore")
        self.assertEqual((self.site / "cs.json").read_bytes(), self.old)

    def test_failure_after_switch_preserves_new_offer(self):
        def check(records):
            if "switch" in self.events:
                raise ValueError("offline")
            self.verify(records)
        with self.assertRaisesRegex(ValueError, "offline"):
            self.execute(verify=check)
        self.verify(self.manifest)
        self.remote.action((self.site / ".ccsource-lock").read_text(), "finish")

    def test_conflicting_archive_is_never_overwritten(self):
        path = self.site / deploy.files(self.manifest)[0]
        path.write_bytes(b"keep")
        with self.assertRaisesRegex(ValueError, "overwrite"):
            self.execute()
        self.assertEqual(path.read_bytes(), b"keep")

    def test_public_download(self):
        url = "https://example.invalid/source"
        names = deploy.files(self.manifest)
        page = "".join(f'<a href="/source/{n}">ZIP</a>' for n in names).encode()
        responses = {url: page, **{url + "/" + n: (self.output / n).read_bytes() for n in names}}

        def fetch(link, timeout):
            stream = BytesIO(responses[link])
            stream.geturl = lambda: link
            return stream

        with patch.object(deploy.urllib.request, "urlopen", fetch):
            deploy.verify_public(url[:-7], self.manifest)
            responses[url + "/" + names[-1]] = b"wrong"
            with self.assertRaisesRegex(ValueError, "校验失败"):
                deploy.verify_public(url[:-7], self.manifest)
            responses[url] = b"old page"
            with self.assertRaisesRegex(ValueError, "未列出"):
                deploy.verify_public(url[:-7], self.manifest)

    def test_finish_rechecks_download_before_unlock(self):
        run = "e" * 32
        with patch.dict(os.environ, CC_SOURCE_SSH="fixture", CC_SOURCE_DIR="/srv/fixture",
                        CC_SOURCE_ORIGIN="https://example.invalid"), patch.object(deploy, "Remote") as factory, \
                patch.object(deploy, "verify_public", side_effect=ValueError("offline")):
            remote = factory.return_value
            remote.action.return_value = self.manifest
            with self.assertRaisesRegex(ValueError, "offline"):
                deploy.main(["--live", "--recover", "finish", "--run", run])
            remote.action.assert_called_once_with(run, "inspect")

    def test_local_only_default(self):
        with patch.object(deploy, "prepare") as build, patch.object(deploy, "Remote") as remote:
            deploy.main(["web", "--output", str(self.output), "--commit", "a" * 40])
            build.assert_called_once()
            remote.assert_not_called()

    def test_actual_ssh_command_and_sftp_batch_without_network(self):
        remote = deploy.Remote("fixture", "/srv/cc-source")
        with patch.object(subprocess, "run") as runner:
            remote.action("d" * 32, "begin", self.manifest)
            remote.upload("d" * 32, self.output, deploy.files(self.manifest))
            ssh, sftp = runner.call_args_list
            self.assertIn("-oStrictHostKeyChecking=yes", ssh.args[0])
            self.assertEqual(ssh.kwargs["input"], (HERE / "source_remote.py").read_bytes())
            self.assertEqual(sftp.args[0][0], "sftp")
            self.assertEqual(sftp.kwargs["input"].count(b"put "), 2)
            self.assertNotIn(b"web-", sftp.kwargs["input"])

    def test_build_commit_must_match(self):
        with self.assertRaisesRegex(ValueError, "提交"):
            deploy.prepare(["cs"], self.output / "wrong", expected_commit="0" * 40)

    def test_cs_archive_includes_ability_resources_without_exporting_the_website(self):
        project = Path("cs/game-plugin/PluginSplit/CaotaiCupGamemode_Ability/CaotaiCupGamemode_Ability.csproj")
        root = HERE.parent
        inputs = {
            (root / project.parent / item.attrib["Include"]).resolve().relative_to(root).as_posix()
            for item in ElementTree.parse(root / project).iter("EmbeddedResource")
            if "web-command-center/" in item.attrib["Include"]
        }
        self.assertTrue(inputs)
        # Exercise the actual archive command on committed files, including in a dirty development tree.
        archive = self.output / "cs.zip"
        source = runpy.run_path(str(HERE / "prepare-source.py"))
        source["archive_area"]("cs", "HEAD", archive)
        with ZipFile(archive) as bundle:
            self.assertIn(project.as_posix(), bundle.namelist())
            shared = {name for name in bundle.namelist()
                      if name.startswith("web-command-center/") and not name.endswith("/")}
            self.assertEqual(shared, inputs)
            for name in shared:
                self.assertTrue(json.loads(bundle.read(name)))

    def test_web_archive_contains_the_bridge_source_used_by_the_stats_check(self):
        archive = self.output / "web.zip"
        source = runpy.run_path(str(HERE / "prepare-source.py"))
        source["archive_area"]("web", "HEAD", archive)
        with ZipFile(archive) as bundle:
            names = bundle.namelist()
            self.assertIn("desktop-client/package.json", names)
            self.assertIn("web-command-center/scripts/check-postmatch-fun-stats.cjs", names)
            bridge = "cs/web-bridge/CaotaiCupPlugin/CaotaiCupPlugin.cs"
            self.assertTrue(bridge in names, f"Missing web check input: {bridge}")
            self.assertIn(bridge, bundle.read("web-command-center/scripts/check-postmatch-fun-stats.cjs").decode())
            self.assertEqual([p for p in names if p.startswith("cs/web-bridge/") and not p.endswith("/")],
                             [bridge])


if __name__ == "__main__":
    unittest.main()
