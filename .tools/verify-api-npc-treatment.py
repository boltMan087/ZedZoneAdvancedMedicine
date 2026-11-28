"""Verify single-player NPC treatment with a separately built public API consumer."""

import argparse
import importlib.util
import hashlib
import json
import math
from pathlib import Path
import shutil
import time


spec = importlib.util.spec_from_file_location("checkpoint", Path(__file__).with_name("verify-api-checkpoint.py"))
checkpoint = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checkpoint)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    game = checkpoint.harness.TestGame()
    root = Path(__file__).resolve().parents[1]
    consumer = root / "tests/AmApiConsumer/bin/Release/net6.0/AmApiConsumer.dll"

    def stage(plugins, _provider):
        shutil.copy2(consumer, plugins / consumer.name)

    def command(name, timeout=30):
        marker = game.run / "api-npc-treatment.request"
        temp = marker.with_suffix(".tmp")
        temp.write_text(name, encoding="ascii")
        temp.replace(marker)
        deadline = time.monotonic() + timeout
        path = game.run / f"am-api-sample.optional.npc-{name}.json"
        error = game.run / "am-api-sample.optional.npc-error.json"
        while time.monotonic() < deadline and game.process.poll() is None:
            if error.is_file():
                raise RuntimeError(error.read_text(encoding="utf-8"))
            if path.is_file():
                return json.loads(path.read_text(encoding="utf-8"))
            time.sleep(.1)
        raise RuntimeError(f"Missing {path.name}: {game.game_status()}")

    try:
        game.start_game(stage_plugins=stage)
        print(game.run, flush=True)
        world = checkpoint.ready(game)
        npc = checkpoint.run(game, "api_npc_treatment_spawn")
        wound = checkpoint.run(game, "api_npc_treatment_wound")
        baseline = checkpoint.run(game, "api_medkit_checkpoint_prepare")
        (game.run / "api-npc-id.txt").write_text(npc["npcId"], encoding="ascii")
        (game.run / "api-npc-patient.txt").write_text(npc["patientId"]["Value"], encoding="ascii")
        (game.run / "api-npc-kit.txt").write_text(baseline["Serial"], encoding="ascii")
        (game.run / "restart-character.txt").write_text(world["worldId"], encoding="ascii")
        slot = game.run / "profile/GameData/GameData" / (world["worldId"] + "_SlotIndex5.game")
        before = slot.read_bytes()
        native_before = checkpoint.run(game, "api_npc_treatment_inspect")
        print(json.dumps({"npc": npc, "nativeBefore": native_before}), flush=True)
        quote = command("quote")
        arm_hp = wound["armHp"]
        checkpoint.require(quote["armHp"] == native_before["savedHp"] == arm_hp and native_before["savedPoints"] == 31,
                           (quote, native_before))

        checkpoint.run(game, "api_patients_unload")
        unloaded = command("unloaded")
        checkpoint.run(game, "api_patients_reload")
        stale = command("stale")
        print("Unloaded patient and stale revision rejected without charge.", flush=True)

        checkpoint.run(game, "api_medkit_save_failure_arm")
        applied = command("apply")
        pending = command("pending")
        deadline = time.monotonic() + 15
        while True:
            failed_disk = checkpoint.run(game, "api_npc_treatment_inspect")
            if failed_disk["failedAttempts"] >= 2:
                break
            checkpoint.require(time.monotonic() < deadline, failed_disk)
            time.sleep(.2)
        checkpoint.require(applied["outcome"] == "PendingReconciliation" and pending["receipt"] == applied["receipt"] and
                           pending["receipt"]["ConfirmedConsumption"] is None and slot.read_bytes() == before and
                           failed_disk["marker"] is None and failed_disk["savedHp"] == arm_hp and
                           failed_disk["savedPoints"] == 31 and failed_disk["livePoints"] == 26 and
                           failed_disk["liveHp"] == arm_hp + 5, (applied, pending, failed_disk))
        print("Two save failures preserved the previous slot. The retry did not treat or charge twice.", flush=True)

        checkpoint.run(game, "api_npc_treatment_release")
        confirmed = command("confirm")
        committed = checkpoint.run(game, "api_npc_treatment_inspect")
        checkpoint.require(confirmed["receipt"]["ConfirmedConsumption"]["MedkitPoints"] == 5 and
                           confirmed["receipt"]["ResultRevision"] == committed["receiptRevision"] and
                           committed["savedHp"] == arm_hp + 5 and committed["savedPoints"] == 26 and
                           committed["marker"].startswith(applied["request"]["OperationId"].replace("-", "")) and
                           math.isclose(committed["savedGlobalHp"], applied["expectedHp"], abs_tol=.5), (confirmed, committed))

        game.restart_game()
        restarted = checkpoint.ready(game)
        checkpoint.require(restarted["pid"] != world["pid"] and restarted["worldId"] == world["worldId"], restarted)
        native_recovered = checkpoint.run(game, "api_npc_treatment_activate")
        recovered = command("recover")
        checkpoint.require(recovered["receipt"] == confirmed["receipt"] and recovered["SessionId"] != confirmed["SessionId"] and
                           recovered["armHp"] == confirmed["armHp"] == native_recovered["liveHp"] and
                           math.isclose(recovered["Hp"], committed["savedGlobalHp"], abs_tol=.5) and recovered["fracture"] and
                           recovered["points"] == native_recovered["livePoints"] == 26, (recovered, native_recovered))
        print("The original NPC key, saved wound and exact receipt survived a new game process.", flush=True)
        for path in (game.run / "BepInEx-before-restart.log", game.game / "BepInEx/LogOutput.log"):
            log = path.read_text(encoding="utf-8", errors="replace")
            checkpoint.require("[Error  :Advanced Medicine]" not in log and " failed:" not in log, path)
        report = args.output or root / "bin/Release/api-npc-treatment.json"
        with (game.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll").open("rb") as stream:
            provider_sha256 = hashlib.file_digest(stream, "sha256").hexdigest()
        report.write_text(json.dumps({"run": str(game.run), "providerSha256": provider_sha256,
                                      "world": world, "quote": quote, "unloaded": unloaded,
                                      "stale": stale, "pending": pending, "failedDisk": failed_disk, "confirmed": confirmed,
                                      "committed": committed, "restarted": restarted, "recovered": recovered,
                                      "nativeRecovered": native_recovered}, indent=2) + "\n", encoding="utf-8")
        print(report, flush=True)
    finally:
        game.close()


if __name__ == "__main__":
    main()
