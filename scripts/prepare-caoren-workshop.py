"""Build and locally verify the SteamCMD payload for the existing CS2 Workshop item.

Does not authenticate, upload, or change any installed game files.
"""
from argparse import ArgumentParser
from datetime import datetime
from hashlib import file_digest, md5
from pathlib import Path
from struct import pack, unpack_from
import json
import re
import shutil
import subprocess

ITEM = "3810054981"
MAGIC = 0x55AA1234
BLOCK_SIZE = 1 << 20
DIRECTORY = f"{ITEM}_dir.vpk"
VOLUME_NAME = re.compile(rf"{ITEM}_(\d{{3}})\.vpk")


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return file_digest(stream, "sha256").hexdigest()


def snapshot(root: Path) -> dict[str, str]:
    files = {}
    for path in sorted(root.rglob("*")):
        if path.is_symlink() or path.is_junction():
            raise ValueError(f"Unexpected link in package: {path.relative_to(root)}")
        if path.is_file():
            files[path.relative_to(root).as_posix()] = sha256(path)
    return files


def directory_tree(directory: Path) -> bytes:
    data = directory.read_bytes()
    magic, version, tree_size, embedded, archive_size, other_size, signature_size = unpack_from("<7I", data)
    if (magic, version, embedded) != (MAGIC, 2, 0) or len(data) != 28 + tree_size + archive_size + other_size + signature_size:
        raise ValueError(f"Expected a split VPK2 directory without embedded content: {directory}")
    return data[28:28 + tree_size]


def workshop_directory(tree: bytes, folder: Path) -> bytes:
    from blake3 import blake3

    volumes = sorted((int(match[1]), path) for path in folder.iterdir()
                     if (match := VOLUME_NAME.fullmatch(path.name)) is not None and path.is_file())
    if not volumes or [index for index, _ in volumes] != list(range(len(volumes))):
        raise ValueError("Expected contiguous Workshop archive volumes starting at 000.")

    records = bytearray()
    for index, path in volumes:
        with path.open("rb") as stream:
            offset = 0
            while chunk := stream.read(BLOCK_SIZE):
                records.extend(pack("<HHII16s", index, 1, offset, len(chunk), blake3(chunk).digest(length=16)))
                offset += len(chunk)
    # The public Valve Workshop samples use this unsigned descriptor.
    header = pack("<7I", MAGIC, 2, len(tree), 0, len(records), 48, 20)
    body = header + tree + bytes(records) + md5(tree).digest() + md5(records).digest()
    return body + md5(body).digest() + pack("<5I", MAGIC, 1, 0, 0, 0)


def quote_vdf(value: str) -> str:
    if any(character in value for character in ('"', "\r", "\n", "\0")):
        raise ValueError("VDF text must not contain quotes or line breaks.")
    return '"' + value.replace("\\", "\\\\") + '"'


def run(tool: Path, *args: str | Path) -> None:
    subprocess.run([str(tool), "--no-progress", *(str(arg) for arg in args)], check=True)


def effect_entries(resources: Path) -> set[str]:
    paths = {"panorama/layout/custom_game/caoren_hud_effects.vxml_c",
             "panorama/styles/custom_game/caoren_hud_effects.vcss_c",
             "panorama/images/custom_game/caoren_smoke_plus.vsvg_c",
             "panorama/images/custom_game/caoren_smoke_poison.vsvg_c"}
    for folder, suffix in (("particles", "vpcf"), ("materials", "vtex")):
        inputs = sorted((resources / folder / "caoren/effects").glob(f"*.{suffix}"))
        if not inputs:
            raise ValueError(f"No effect sources for {folder}")
        paths.update(p.relative_to(resources).as_posix() + "_c" for p in inputs)
    return paths


def check_effect_set(paths: dict[str, str], expected: set[str]) -> None:
    # A previous build can contain every current file plus obsolete particle systems.
    extra = sorted(p for p in paths if p.startswith(("particles/caoren/effects/", "materials/caoren/effects/"))
                   and p.endswith((".vpcf_c", ".vtex_c")) and p not in expected)
    if extra:
        raise ValueError(f"Unexpected compiled effects; check the build or reference: {extra}")


def validate_compiled_effects(compiled: Path, entries: set[str]) -> None:
    """Reject source files, placeholders and broken Source 2 block tables before staging."""
    for relative in sorted(entries):
        source = compiled / relative
        if not source.is_file():
            raise ValueError(f"Missing compiled effect: {relative}")
        data = source.read_bytes()
        if len(data) < 16:
            raise ValueError(f"Invalid compiled effect: {relative}")
        size, version, _, offset, count = unpack_from("<IHHII", data)
        table = 8 + offset
        end = table + count * 12
        # VTEX stores its image payload after the resource blocks.
        if version != 12 or table < 16 or not end <= size <= len(data):
            raise ValueError(f"Invalid resource header: {relative}")
        blocks = set()
        for pos in range(table, end, 12):
            kind, delta, length = unpack_from("<4sII", data, pos)
            start = pos + 4 + delta
            if length and (start < end or start + length > size):
                raise ValueError(f"Invalid resource block: {relative}")
            if length:
                blocks.add(kind)
        if b"DATA" not in blocks or (relative.endswith(".vtex_c") and len(data) == size):
            raise ValueError(f"Missing resource data: {relative}")


def overlay_effects(base: Path, compiled: Path, resources: Path) -> dict[str, str]:
    """Only modify the newly extracted copy. Retain existing models, audio and menus byte-for-byte."""
    original = snapshot(base)
    updates = effect_entries(resources)
    if "addoninfo.txt" not in original or not any(p.startswith("models/caoren/infection/") for p in original):
        raise ValueError("Incomplete workshop reference: missing metadata or infection models")
    check_effect_set(original, updates)
    validate_compiled_effects(compiled, updates)
    for relative in sorted(updates):
        target = base / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(compiled / relative, target)
        original[relative] = sha256(compiled / relative)
    if snapshot(base) != original:
        raise ValueError("Effect overlay changed unrelated resources or lost files")
    return original


def main() -> None:
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--compiled", type=Path, required=True, help="Validated compiled Workshop addon directory")
    parser.add_argument("--reference", type=Path, required=True, help="Known-good publicly downloaded item folder")
    parser.add_argument("--output", type=Path, required=True, help="New preparation directory")
    parser.add_argument("--vpkedit", type=Path, required=True, help="Path to vpkeditcli")
    parser.add_argument("--changenote", required=True, help="One-line public Workshop changelog")
    parser.add_argument("--effects-only", action="store_true",
                        help="Overlay the new HUD and particle assets on a verified full Workshop reference")
    a = parser.parse_args()
    compiled, reference, output, tool = (p.resolve() for p in (a.compiled, a.reference, a.output, a.vpkedit))
    if output.is_relative_to(compiled) or output.is_relative_to(reference):
        raise ValueError("Output must not be located inside either input folder.")
    changenote = quote_vdf(a.changenote)
    source_addon = quote_vdf(compiled.name)
    title = re.search(r'(?m)^\s*"title"\s*"([^"]+)"', (reference / "publish_data.txt").read_text(encoding="utf-8-sig"))
    if not title:
        raise ValueError("The reference Workshop metadata has no title.")
    reference_dir = reference / DIRECTORY
    if workshop_directory(directory_tree(reference_dir), reference) != reference_dir.read_bytes():
        raise ValueError("The reference is not byte-for-byte compatible with the known Valve Workshop chunk format.")
    expected = snapshot(compiled)

    output.mkdir(parents=True)
    resources = Path(__file__).resolve().parents[1] / "cs/game-plugin/Features/InGameMenu/resources"
    updates = effect_entries(resources)
    check_effect_set(expected, updates)
    if a.effects_only:
        extracted = output / "reference-readback"
        extracted.mkdir()
        run(tool, "--output", extracted, "--extract", "/", reference_dir)
        base, = extracted.iterdir()
        if not base.is_dir() or base.is_symlink() or base.is_junction():
            raise ValueError("Unexpected reference extraction root")
        expected = overlay_effects(base, compiled, resources)
        compiled = base
    elif updates.intersection(expected):
        validate_compiled_effects(compiled, updates)
        if not any(p.startswith("models/caoren/infection/") for p in expected):
            raise ValueError("Missing infection models: use --effects-only for a visual-only update")
    if "AllowCustomGameUI = true" not in (compiled / "addoninfo.txt").read_text(encoding="utf-8-sig"):
        raise ValueError("The final addon does not allow the custom HUD.")
    item = output / "item"
    item.mkdir()
    packed_dir = item / DIRECTORY
    run(tool, "--type", "vpk", "--version", "2", "--output", packed_dir, compiled)
    packed_dir.write_bytes(workshop_directory(directory_tree(packed_dir), item))
    run(tool, "--verify-checksums", "files", packed_dir)
    readback = output / "readback"
    readback.mkdir()
    run(tool, "--output", readback, "--extract", "/", packed_dir)
    unpacked_dir, = readback.iterdir()
    if snapshot(unpacked_dir) != expected:
        raise ValueError("The VPK readback differs from the original compiled addon.")

    now = datetime.now().astimezone()
    (item / "publish_data.txt").write_text(
        f'"publish_data"\n{{\n\t"title"\t{quote_vdf(title[1])}\n\t"source_folder"\t{source_addon}\n'
        f'\t"publish_time"\t"{int(now.timestamp())}"\n\t"publish_time_readable"\t"{now.isoformat(sep=" ", timespec="seconds")}"\n}}\n',
        encoding="utf-8", newline="\n")
    (output / "upload.vdf").write_text(
        f'"workshopitem"\n{{\n\t"appid"\t"730"\n\t"publishedfileid"\t"{ITEM}"\n'
        f'\t"contentfolder"\t{quote_vdf(str(item))}\n\t"changenote"\t{changenote}\n}}\n',
        encoding="utf-8", newline="\n")
    proof = {"workshopItem": ITEM, "effectsOnly": a.effects_only, "files": snapshot(item), "assetCount": len(expected),
             "referenceIndexSha256": sha256(reference_dir), "nativeEngineTested": False, "published": False}
    (output / "payload-proof.json").write_text(json.dumps(proof, indent=2) + "\n", encoding="utf-8")
    print(f"Prepared {len(expected)} verified assets. VDF: {output / 'upload.vdf'}")


if __name__ == "__main__":
    main()
