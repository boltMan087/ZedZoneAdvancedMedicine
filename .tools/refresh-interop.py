"""Regenerate build references in a disposable game, leaving the installed game alone."""
import importlib.util
import os
from pathlib import Path
import shutil
import tempfile
import time
import xml.etree.ElementTree as ET

from runtime_fingerprint import combined_hash, core_hashes, game_hashes, interop_hashes, loader_hashes

ROOT = Path(__file__).resolve().parent.parent


def fingerprint(game):
    return game_hashes(game), loader_hashes(game)


def main():
    game_dir = Path(os.environ["ZEDZONE_DIR"]).resolve()
    game_files, loader_files = fingerprint(game_dir)
    spec = importlib.util.spec_from_file_location("interop_game_tests", ROOT / ".tools/game-test-mcp.py")
    bridge = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(bridge)
    game = bridge.TestGame()
    try:
        print("Generating interop in an isolated installation/profile...", flush=True)
        game.start_game(regenerate_interop=True)
        log = game.game / "BepInEx/LogOutput.log"
        deadline = time.monotonic() + 180
        while True:
            output = log.read_text(encoding="utf-8", errors="replace") if log.is_file() else ""
            if "Chainloader startup complete" in output:
                break
            if game.process.poll() is not None or time.monotonic() >= deadline:
                raise RuntimeError(f"Interop generation did not finish. Inspect {log} and {game.run / 'Player.log'}")
            time.sleep(.25)
        if (game_files, loader_files) != fingerprint(game_dir) or (game_files, loader_files) != fingerprint(game.game):
            raise RuntimeError("The installed game changed during generation. Retry after Steam finishes updating.")
        source_interop = game.game / "BepInEx/interop"
        interop_files = interop_hashes(source_interop)
        core_files = core_hashes(game.game)
        identity = combined_hash({"game": game_files, "loader": loader_files, "interop": interop_files})[:20]
        cache_root = Path(os.environ["LOCALAPPDATA"]) / "AdvancedMedicine/interop"
        cache_root.mkdir(parents=True, exist_ok=True)
        cache = cache_root / identity
        if not cache.exists():
            with tempfile.TemporaryDirectory(dir=cache_root) as temporary:
                staged = Path(temporary) / "interop"
                shutil.copytree(source_interop, staged)
                if interop_files != interop_hashes(staged):
                    raise RuntimeError("Generated interop changed while copying it to the cache.")
                try:
                    staged.rename(cache)
                except FileExistsError:
                    pass
        if interop_files != interop_hashes(cache):
            raise RuntimeError(f"The generated references differ from the existing cache at {cache}.")
        project = ET.Element("Project")
        group = ET.SubElement(project, "PropertyGroup")
        for key, value in {
            "VerifiedInteropPath": str(cache),
            "VerifiedGameAssemblyHash": game_files["GameAssembly.dll"],
            "VerifiedMetadataHash": game_files["ZEDZONE_Data/il2cpp_data/Metadata/global-metadata.dat"],
            "VerifiedBepInExHash": core_files["BepInEx.Unity.IL2CPP.dll"],
            "VerifiedInteropHash": interop_files["Assembly-CSharp.dll"],
        }.items():
            ET.SubElement(group, key).text = value if key == "VerifiedInteropPath" else value.upper()
        items = ET.SubElement(project, "ItemGroup")
        for archive, files in (("VerifiedBepInExFile", core_files), ("VerifiedInteropFile", interop_files)):
            for relative, sha256 in files.items():
                item = ET.SubElement(items, archive, Include=relative.replace("/", "\\"))
                ET.SubElement(item, "ExpectedHash").text = sha256
        props = ROOT / ".tools/interop.local.props"
        ET.indent(project)
        with tempfile.NamedTemporaryFile(dir=props.parent, suffix=".tmp", delete=False) as output:
            temporary = Path(output.name)
            ET.ElementTree(project).write(output, encoding="utf-8", xml_declaration=True)
        try:
            temporary.replace(props)
        finally:
            temporary.unlink(missing_ok=True)
        print(f"Verified references: {cache}", flush=True)
        print(f"Build configuration: {props}", flush=True)
    finally:
        game.close()


if __name__ == "__main__":
    main()
