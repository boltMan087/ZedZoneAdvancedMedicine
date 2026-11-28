"""Bind game-test evidence and packaging to the exact tested build and inputs."""
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
import zipfile

from runtime_fingerprint import combined_hash, digest, game_hashes, interop_hashes, loader_hashes

ROOT = Path(__file__).resolve().parent.parent
MANIFEST = ROOT / "bin/Release/game-verification.json"


def inputs_digest():
    files = [ROOT / "AdvancedMedicine.csproj"]
    for folder in ("src", "data", "tests"):
        files.extend(p for p in (ROOT / folder).rglob("*") if p.is_file() and
                     p.suffix in (".cs", ".csproj", ".json", ".png", ".py") and
                     not {"bin", "obj", "__pycache__"}.intersection(p.relative_to(ROOT).parts))
    files.extend(ROOT / ".tools" / name for name in ("game-test-mcp.py", "run-verification.py", "release_proof.py",
        "deploy-local.ps1", "prepare-workshop.ps1", "refresh-interop.py", "refresh-interop.ps1", "env.ps1",
        "runtime_fingerprint.py", "test-python.py", "run-verification.ps1", "upload-workshop.ps1", "upload.bat"))
    files.append(ROOT / ".agents/skills/quality-gates/verify.ps1")
    checksum = hashlib.sha256()
    for path in sorted(files):
        checksum.update(path.relative_to(ROOT).as_posix().encode() + b"\0" + bytes.fromhex(digest(path)))
    return checksum.hexdigest()


def current_identity():
    game = Path(os.environ.get("ZEDZONE_DIR", r"C:\Program Files (x86)\Steam\steamapps\common\ZED ZONE"))
    game_files = game_hashes(game)
    props = ET.parse(ROOT / ".tools/interop.local.props")
    interop_directory = props.findtext("./PropertyGroup/VerifiedInteropPath")
    if not interop_directory:
        raise RuntimeError("Verified interop references are missing. Run .tools/refresh-interop.ps1 first.")
    return {"pluginSha256": digest(ROOT / "bin/Release/AdvancedMedicine.dll"), "inputsSha256": inputs_digest(),
            "gameSha256": game_files["GameAssembly.dll"],
            "metadataSha256": game_files["ZEDZONE_Data/il2cpp_data/Metadata/global-metadata.dat"],
            "gameRuntimeSha256": combined_hash(game_files),
            "loaderSha256": combined_hash(loader_hashes(game)),
            "interopSha256": combined_hash(interop_hashes(Path(interop_directory)))}


def verify():
    if not MANIFEST.is_file():
        raise RuntimeError("No game verification for this build. Run .tools/run-verification.ps1 first.")
    proof = json.loads(MANIFEST.read_text(encoding="utf-8"))
    if proof.get("passed") is not True or any(proof.get(key) != value for key, value in current_identity().items()):
        raise RuntimeError("Build, inputs, game, loader or interop changed after verification. Run .tools/run-verification.ps1 again.")
    if any(proof.get("results", {}).get(name, {}).get("passed") is not True for name in ("single", "targeted", "native", "restart")):
        raise RuntimeError("Single-player, targeted/native co-op and process-restart verification must pass.")
    return proof


def check_vdf(path):
    # The descriptor is a flat KeyValues object with quoted keys and values.
    quoted = r'"((?:[^"\\]|\\.)*)"'
    text = path.read_text(encoding="utf-8-sig")
    document = re.fullmatch(r'\s*"workshopitem"\s*\{\s*(.*?)\s*\}\s*', text, re.DOTALL | re.IGNORECASE)
    if document is None:
        raise RuntimeError(f"Invalid Workshop item descriptor: {path}.")
    fields = re.compile(rf'\s*{quoted}\s+{quoted}\s*', re.DOTALL)
    body = document[1]
    position = 0
    pairs = []
    while position < len(body):
        match = fields.match(body, position)
        if match is None:
            raise RuntimeError(f"Invalid Workshop item descriptor: {path}.")
        pairs.append((match[1].casefold(), re.sub(r'\\(["\\])', r'\1', match[2])))
        position = match.end()
    app_ids = [value for key, value in pairs if key == "appid"]
    content = [Path(value) for key, value in pairs if key == "contentfolder"]
    expected = ROOT.resolve() / "workshop" / "content"
    if app_ids != ["1211600"] or len(content) != 1 or not content[0].is_absolute() or content[0].resolve() != expected:
        raise RuntimeError(f"Workshop VDF must target app 1211600 and use staging at {expected}. Update {path} first.")


def check_payload(proof):
    stage = ROOT / "workshop/content"
    files = list(stage.iterdir())
    if (len(files) != 1 or files[0].name != "AdvancedMedicine.dll" or
            files[0].resolve() != ROOT.resolve() / "workshop/content/AdvancedMedicine.dll" or
            digest(files[0]) != proof["pluginSha256"]):
        raise RuntimeError("Staging must contain only the verified AdvancedMedicine.dll.")
    path = ROOT / "workshop/AdvancedMedicine.zedmod"
    with zipfile.ZipFile(path) as archive:
        if archive.namelist() != ["AdvancedMedicine.dll"] or hashlib.sha256(archive.read("AdvancedMedicine.dll")).hexdigest() != proof["pluginSha256"]:
            raise RuntimeError("Archive does not contain exactly the verified DLL.")
    return {**proof, "archiveSha256": digest(path)}


def package():
    manifest = check_payload(verify())
    (ROOT / "workshop/release-manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print("Verified package: DLL-only; build, staging and archive hashes match.")


def check_upload():
    check_vdf(ROOT / "workshop/workshop.vdf")
    manifest = check_payload(verify())
    recorded = json.loads((ROOT / "workshop/release-manifest.json").read_text(encoding="utf-8"))
    if recorded != manifest:
        raise RuntimeError("Workshop release manifest is outdated. Run .tools/prepare-workshop.ps1 again.")
    print("Verified Workshop upload: VDF, staging, archive and current game verification match.")


if __name__ == "__main__":
    try:
        command = sys.argv[1] if len(sys.argv) > 1 else "verify"
        if command == "package":
            package()
        elif command == "upload":
            check_upload()
        elif command == "vdf":
            check_vdf(ROOT / "workshop/workshop.vdf")
        elif command == "verify":
            verify()
            print("Exact build and game verification confirmed.")
        else:
            raise ValueError(f"Unknown release proof command: {command}.")
    except (OSError, ValueError, RuntimeError, ET.ParseError, zipfile.BadZipFile) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
