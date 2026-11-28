"""Create and replay the current mod's legacy-key save fixtures in disposable game profiles."""

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import tempfile
import time
from unittest.mock import patch
from uuid import UUID


spec = importlib.util.spec_from_file_location("checkpoint", Path(__file__).with_name("verify-api-checkpoint.py"))
checkpoint = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checkpoint)

CHECKPOINT_FILE = "api-medkit-checkpoint.json"


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def snapshot(game, branch):
    deadline = time.monotonic() + 20
    while True:
        result = game.run_one(f"api_legacy_snapshot_{branch}")
        if result.get("passed"):
            return result
        checkpoint.require(result.get("busy") and time.monotonic() < deadline, result)
        time.sleep(.15)


def copy_branch(game, branch, destination):
    source = game.run / "profile/GameData"
    target = destination / "profile/GameData"
    world, character, map_id = (str(UUID(branch[key])) for key in ("worldId", "characterId", "mapId"))
    seed = f"{world}_SlotIndex{branch['slotIndex']}.game"
    primary = source / "GameData" / seed
    original_hash = sha256(primary)
    (target / "GameData").mkdir(parents=True)
    shutil.copy2(primary, target / "GameData" / seed)
    backup = primary.with_name(seed + "_AutoBackUp")
    if backup.is_file():
        shutil.copy2(backup, target / "GameData" / backup.name)
    shutil.copytree(source / "MapData" / map_id, target / "MapData" / map_id)
    profiles = source / "MpCharacters"
    (target / "MpCharacters").mkdir()
    for profile in profiles.glob(f"{character}.mpchar*"):
        if profile.is_file():
            shutil.copy2(profile, target / "MpCharacters" / profile.name)
    for metadata in profiles.glob("_migration*.done"):
        shutil.copy2(metadata, target / "MpCharacters" / metadata.name)
    checkpoint.require(sha256(target / "GameData" / seed) == original_hash == sha256(primary), seed)
    return seed


def verify_branch(path, seed, expected, provider, treated):
    game = checkpoint.harness.TestGame()
    try:
        with patch.dict("os.environ", {"ADVANCED_MEDICINE_SEED_PROFILE": str(path / "profile")}):
            game.start_game(seed=seed, stage_plugins=lambda _, staged_provider: shutil.copy2(provider, staged_provider))
        shutil.copy2(path / CHECKPOINT_FILE, game.run / CHECKPOINT_FILE)
        checkpoint.ready(game)
        recovered = checkpoint.run(game, "api_medkit_checkpoint_recover")
        checkpoint.run(game, "api_legacy_reloaded_trauma")
        checkpoint.require(recovered["status"] == ("Recovered" if treated else "ReceiptNotFound") and
                           recovered["worldId"] == expected["worldId"] and
                           recovered["Serial"] == expected["legacyKeys"]["zzMedId"] and
                           recovered["armHp"] == expected["armHp"] and
                           recovered["Points" if treated else "points"] == int(expected["legacyKeys"]["zzMedPts"]) and
                           recovered.get("receipt") == expected["receipt"], recovered)
        return recovered
    finally:
        game.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--seed", help="Local .game filename to copy into the source test profile")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.exists():
        parser.error("choose a new output directory")
    output.parent.mkdir(parents=True, exist_ok=True)
    game = checkpoint.harness.TestGame()
    with tempfile.TemporaryDirectory(prefix="legacy-save-stage-", dir=output.parent) as temporary:
        stage = Path(temporary) / "fixture"
        provider = stage / "provider" / "AdvancedMedicine.dll"
        branches = {}
        try:
            game.start_game(seed=args.seed)
            print(game.run, flush=True)
            checkpoint.ready(game)
            checkpoint.run(game, "api_legacy_seed_trauma")
            checkpoint.run(game, "api_medkit_checkpoint_prepare")
            before = snapshot(game, "before")
            branches["before"] = {"expected": before, "seed": copy_branch(game, before, stage / "before")}
            checkpoint.run(game, "api_medkit_checkpoint")
            after = snapshot(game, "after")
            branches["after"] = {"expected": after, "seed": copy_branch(game, after, stage / "after")}
            checkpoint.require(before["legacyKeys"]["zzMedId"] == after["legacyKeys"]["zzMedId"] and
                               int(before["legacyKeys"]["zzMedPts"]) - int(after["legacyKeys"]["zzMedPts"]) == 5 and
                               after["armHp"] - before["armHp"] == 5 and before["receipt"] is None and
                               after["receipt"]["ConfirmedConsumption"]["MedkitPoints"] == 5, branches)
            for name in branches:
                shutil.copy2(game.run / CHECKPOINT_FILE, stage / name / CHECKPOINT_FILE)
            provider.parent.mkdir()
            shutil.copy2(game.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll", provider)
            fingerprint = {
                "gameAssemblySha256": sha256(game.game / "GameAssembly.dll"),
                "providerSha256": sha256(provider),
            }
        finally:
            game.close()
        for name, data in branches.items():
            data["replay"] = verify_branch(stage / name, data["seed"], data["expected"], provider, treated=name == "after")
            print(f"Replayed {name} branch.", flush=True)
        manifest = {**fingerprint, "branches": branches, "files": {
            path.relative_to(stage).as_posix(): sha256(path) for path in sorted(stage.rglob("*")) if path.is_file()
        }}
        (stage / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        stage.rename(output)
        print(output, flush=True)


if __name__ == "__main__":
    main()
