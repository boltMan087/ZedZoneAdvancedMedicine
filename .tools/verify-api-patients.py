"""Verify the public patient registry with an independent plugin in one real game process."""

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import time


spec = importlib.util.spec_from_file_location("checkpoint", Path(__file__).with_name("verify-api-checkpoint.py"))
checkpoint = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checkpoint)


def wait_report(game, plugin, part, timeout=20):
    path = game.run / f"am-api-sample.{plugin}.{part}.json"
    error = game.run / "am-api-sample.optional.registry-error.json"
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline and game.process.poll() is None:
        if error.is_file():
            raise RuntimeError(error.read_text(encoding="utf-8"))
        if path.is_file():
            return json.loads(path.read_text(encoding="utf-8"))
        time.sleep(.1)
    raise RuntimeError(f"Missing {path.name}: {game.game_status()}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--consumer", required=True, type=Path)
    parser.add_argument("--previous-strict", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    game = checkpoint.harness.TestGame()

    def stage(plugins, _provider):
        for source in (args.consumer, args.previous_strict):
            shutil.copy2(source, plugins / source.name)

    try:
        game.start_game(stage_plugins=stage)
        print(game.run, flush=True)
        world = checkpoint.ready(game)
        strict = wait_report(game, "strict", "health")
        checkpoint.require(strict["treatment"] == "Ok" and strict["batch"] == ["Ok", "PatientNotFound", "Ok"], strict)
        health = checkpoint.run(game, "api_health")
        checkpoint.require(health["withoutTrauma"], health)
        native = checkpoint.run(game, "api_patients_spawn")
        marker = game.run / "api-patient-registry.request"
        temp = marker.with_suffix(".tmp")
        temp.write_text(native["patientId"]["Value"], encoding="ascii")
        time.sleep(.5)  # The native initialization sets the final name and health.
        wound = checkpoint.run(game, "api_npc_treatment_wound")
        temp.replace(marker)
        visible = wait_report(game, "optional", "registry-visible")
        checkpoint.require(visible["passed"] and visible["pages"] >= 2 and visible["Hp"] == wound["armHp"] and
                           visible["LocalPatient"] == strict["Patient"], visible)
        print("An independent plugin read the local player and native NPC in one batch.", flush=True)

        checkpoint.run(game, "api_patients_unload")
        unloaded = wait_report(game, "optional", "registry-unloaded")
        checkpoint.run(game, "api_patients_reload")
        reloaded = wait_report(game, "optional", "registry-reloaded")
        checkpoint.require(unloaded["status"] == "PatientNotFound" and reloaded["Id"] == visible["Id"] and
                           reloaded["revision"] > visible["revision"], (unloaded, reloaded))
        print("Native unload and reload preserved the NPC identity.", flush=True)

        baseline = checkpoint.run(game, "api_medkit_checkpoint_prepare")
        # The baseline write advances the save generation. Let the driver republish its executor
        # before the consumer submits a request against the fixture.
        time.sleep(1)
        marker = game.run / "api-public-treatment.request"
        marker.write_text("apply", encoding="ascii")
        checkpoint.public_result(game, "applied")
        marker.unlink()
        treatment = checkpoint.run(game, "api_medkit_checkpoint_verify_public")
        checkpoint.require(treatment["Serial"] == baseline["Serial"] and treatment["Points"] == baseline["points"] - 5 and
                           treatment["receipt"]["ConfirmedConsumption"]["MedkitPoints"] == 5, treatment)

        saves = game.run / "profile/GameData/GameData"
        suffix = "_SlotIndex5.game"
        other = next(path for path in sorted(saves.glob(f"*{suffix}")) if path.name != world["worldId"] + suffix)
        shutil.copy2(other, game.run / "api-medkit-rollback.game")
        checkpoint.run(game, "api_patients_switch_world")
        next_world = checkpoint.ready(game)
        switched = wait_report(game, "optional", "registry-switched")
        checkpoint.require(next_world["pid"] == world["pid"] and next_world["worldId"] == other.name.removesuffix(suffix) and
                           switched["SessionId"] != visible["SessionId"] and
                           switched["LocalPatient"] != visible["LocalPatient"], (next_world, switched))
        log = (game.game / "BepInEx/LogOutput.log").read_text(encoding="utf-8", errors="replace")
        checkpoint.require("[Error  :Advanced Medicine]" not in log and " failed:" not in log, game.game_status())
        report = {"run": str(game.run), "oldWorld": world, "newWorld": next_world, "previousStrict": strict,
                  "nativeHealth": health, "treatment": treatment,
                  "visible": visible, "unloaded": unloaded, "reloaded": reloaded, "switched": switched}
        for key, path in {
            "gameAssemblySha256": game.game / "GameAssembly.dll",
            "providerSha256": game.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll",
        }.items():
            with path.open("rb") as stream:
                report[key] = hashlib.file_digest(stream, "sha256").hexdigest()
        args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(args.output.resolve(), flush=True)
    finally:
        game.close()


if __name__ == "__main__":
    main()
