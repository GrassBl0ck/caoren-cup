"""Build the small Windows updater from a verified installed baseline and a new build."""

import argparse
import gzip
import hashlib
import os
from pathlib import Path
import struct
import subprocess
import tempfile


BLOCK_SIZE = 64 * 1024
EXE = "草台杯客户端.exe"


def sha(path):
    with path.open("rb") as handle:
        return hashlib.file_digest(handle, "sha256").digest()


def app_archive(directory):
    for path in (directory / "resources" / "app.asar", directory / "app.asar"):
        if path.is_file():
            return path
    raise ValueError(f"Missing app.asar: {directory}")


def executable_delta(base, target):
    old_exe, new_exe = base / EXE, target / EXE
    size = old_exe.stat().st_size
    if new_exe.stat().st_size != size:
        raise ValueError("This updater requires the same Electron runtime and executable length.")
    blocks = []
    with old_exe.open("rb") as before, new_exe.open("rb") as after:
        for offset in range(0, size, BLOCK_SIZE):
            first, second = before.read(BLOCK_SIZE), after.read(BLOCK_SIZE)
            if first != second:
                blocks.append((offset, second))
                if len(blocks) * BLOCK_SIZE > 8 * 1024 * 1024:
                    raise ValueError("Executable delta exceeds 8 MiB. Check runtime compatibility.")
    return size, blocks


def build_payload(base, target, output, additional=()):
    # One application archive can be used with several verified Electron builds.
    new_asar = app_archive(target)
    data = new_asar.read_bytes()
    pairs = [(base, target), *additional]
    if not 0 < len(data) <= 16 * 1024 * 1024 or len(pairs) > 32:
        raise ValueError("Unsupported update size or baseline count.")
    with gzip.open(output, "wb", compresslevel=9) as out:
        out.write(b"CCUPD2")
        out.write(sha(new_asar))
        out.write(struct.pack("<ii", len(data), len(pairs)))
        out.write(data)
        for source, destination in pairs:
            if app_archive(destination).read_bytes() != data:
                raise ValueError("All targets must contain the same app.asar.")
            size, blocks = executable_delta(source, destination)
            for member in (source / EXE, destination / EXE, app_archive(source)):
                out.write(sha(member))
            out.write(struct.pack("<qi", size, len(blocks)))
            for offset, block in blocks:
                out.write(struct.pack("<qi", offset, len(block)))
                out.write(block)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("target", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--also", action="append", nargs=2, type=Path, default=[],
                        metavar=("BASELINE", "TARGET"), help="Support another verified baseline and runtime.")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.exists():
        parser.error("Output already exists.")
    csc = Path(os.environ["SystemRoot"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    with tempfile.TemporaryDirectory() as tmp:
        payload = Path(tmp) / "update.bin.gz"
        build_payload(args.baseline, args.target, payload, args.also)
        subprocess.run([
            str(csc), "/nologo", "/optimize+", "/target:winexe", "/platform:x64",
            "/r:System.Windows.Forms.dll", "/resource:" + str(payload) + ",WorkshopUpdate",
            "/out:" + str(output), str(Path(__file__).with_name("IncrementalUpdate.cs")),
        ], check=True)
    print(f"{output.name}: {output.stat().st_size} bytes, SHA-256 {sha(output).hex()}")


if __name__ == "__main__":
    main()
