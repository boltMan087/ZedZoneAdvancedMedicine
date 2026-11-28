"""Verify the test-only treatment checkpoint across native saves and game restarts."""

import argparse
import importlib.util
import json
from pathlib import Path
import shutil
import time


spec = importlib.util.spec_from_file_location("game_test_mcp", Path(__file__).with_name("game-test-mcp.py"))
harness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(harness)


def require(condition, detail):
    if not condition:
        raise RuntimeError(str(detail))


def ready(game):
    state = game.wait_for_phase("ready")
    require(state["phase"] == "ready", state)
    return state


def run(game, scenario):
    result = game.run_one(scenario)
    require(result["passed"], result)
    return result


def restart_and_recover(game, label):
    game.restart_game()
    for name in ("BepInEx", "Player"):
        log = game.run / f"{name}-before-restart.log"
        if log.is_file():
            shutil.copy2(log, game.run / f"{name}-before-{label}.log")
    ready(game)
    return run(game, "api_medkit_checkpoint_recover")


def public_result(game, kind):
    name = f"am-api-sample.optional.{kind}.json"
    deadline = time.monotonic() + 40
    while time.monotonic() < deadline and game.process.poll() is None:
        error = game.run / "am-api-sample.optional.treatment-error.json"
        if error.is_file():
            raise RuntimeError(error.read_text(encoding="utf-8"))
        result = game.run / name
        if result.is_file():
            return json.loads(result.read_text(encoding="utf-8"))
        time.sleep(0.1)
    raise RuntimeError(f"Missing {name}: {game.game_status()}")


def release_failed_save(game, autosave, before):
    pending = public_result(game, "pending")
    deadline = time.monotonic() + 10
    while True:
        probe = run(game, "api_medkit_save_failure_probe")
        if probe["failedAttempts"] >= 2:
            break
        require(time.monotonic() < deadline, probe)
        time.sleep(0.2)
    (game.run / "api-public-treatment.probe").touch()
    after_retry = public_result(game, "retry-state")
    require(pending["OperationId"] == probe["operationId"] and pending["outcome"] == "PendingReconciliation" and
            after_retry["OperationId"] == pending["OperationId"] and after_retry["outcome"] == "PendingReconciliation" and
            after_retry["consumption"] is None and
            pending["queueBusy"] == 5 and pending["duplicates"] == 6 and pending["lateStatus"] == "Busy" and
            pending["cancelledWaiter"] and pending["conflict"] == "OperationConflict" and
            autosave.read_bytes() == before, {"pending": pending, "probe": probe})
    print(json.dumps({"duringSaveFailure": pending, "nativeProbe": probe, "publicAfterRetry": after_retry}), flush=True)
    return run(game, "api_medkit_save_failure_release")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", help="Single-player .game filename used to start the test world")
    parser.add_argument("--same-process", action="store_true", help="Load the earlier save via the main menu before restarting")
    parser.add_argument("--consumer", type=Path, help="Separately built optional plugin to execute treatment through V1")
    parser.add_argument("--save-failure-race", action="store_true",
                        help="Reject native autosaves until the concurrent public API requests have been inspected")
    args = parser.parse_args()
    if args.save_failure_race and not args.consumer:
        parser.error("--save-failure-race requires --consumer")
    game = harness.TestGame()
    try:
        def stage_plugins(plugins, _provider):
            shutil.copy2(args.consumer, plugins / args.consumer.name)

        game.start_game(seed=args.seed, stage_plugins=stage_plugins if args.consumer else None)
        print(game.run, flush=True)
        saves = game.run / "profile/GameData/GameData"
        world_id = ready(game)["worldId"]
        slot_suffix = "_SlotIndex5.game"
        other = next((path.name.removesuffix(slot_suffix) for path in sorted(saves.glob(f"*{slot_suffix}"))
                      if path.name != world_id + slot_suffix), None)
        require(other is not None, "The isolated profile needs a second world with an autosave.")

        profile = run(game, "native_persistence")
        baseline = run(game, "api_medkit_checkpoint_prepare")
        autosave = saves / (world_id + slot_suffix)
        rollback = autosave.read_bytes()
        print(json.dumps({"profile": profile, "baseline": baseline}), flush=True)
        if args.consumer:
            marker = game.run / "api-public-treatment.request"
            if args.save_failure_race:
                run(game, "api_medkit_save_failure_arm")
            temp = marker.with_suffix(".tmp")
            temp.write_text("race" if args.save_failure_race else "apply", encoding="utf-8")
            temp.replace(marker)
            if args.save_failure_race:
                released = release_failed_save(game, autosave, rollback)
                race = public_result(game, "race")
                require(released["released"] and race["passed"] and race["OperationId"] == released["operationId"], race)
                print(json.dumps({"released": released, "competition": race}), flush=True)
            public_result(game, "applied")
            marker.unlink()
            checkpoint = run(game, "api_medkit_checkpoint_verify_public")
        else:
            checkpoint = run(game, "api_medkit_checkpoint")
        require(checkpoint["Serial"] == baseline["Serial"] and checkpoint["Points"] == baseline["points"] - 5 and
                checkpoint["armHp"] == baseline["armHp"] + 5 and checkpoint["parent"] == baseline["checkpoint"] and
                checkpoint["checkpoint"] != baseline["checkpoint"] and checkpoint["revision"] > baseline["revision"], checkpoint)
        print(json.dumps(checkpoint), flush=True)

        if args.same_process:
            pid = game.process.pid
            treated = autosave.read_bytes()
            (game.run / "api-medkit-rollback.game").write_bytes(rollback)
            run(game, "api_medkit_checkpoint_reload")
            reloaded = ready(game)
            require(reloaded["pid"] == pid, reloaded)
            rolled_back = run(game, "api_medkit_checkpoint_recover")
            require(rolled_back["previousWorldClosed"], rolled_back)
            game.stop_game()
            autosave.write_bytes(treated)

        recovered = restart_and_recover(game, "recovery")
        if args.consumer:
            marker.write_text("recover", encoding="utf-8")
            public_recovery = public_result(game, "recovered")
            require(public_recovery["passed"] and public_recovery["receipt"] == checkpoint["receipt"], public_recovery)
            print(json.dumps({"publicRecovery": public_recovery}), flush=True)
            marker.unlink()
        require(recovered["status"] == "Recovered" and recovered["carriedObjects"] == 1 and
                recovered["receipt"] == checkpoint["receipt"] and recovered["Serial"] == baseline["Serial"] and
                recovered["Points"] == checkpoint["Points"] and recovered["checkpoint"] == checkpoint["checkpoint"] and
                recovered["revision"] > checkpoint["revision"] and recovered["generation"] != checkpoint["generation"], recovered)
        print(json.dumps(recovered), flush=True)

        if not args.same_process:
            # Replace only the copied autosave with the same world's pre-treatment snapshot.
            game.stop_game()
            autosave.write_bytes(rollback)
            rolled_back = restart_and_recover(game, "rollback")
        require(rolled_back["worldId"] == world_id and rolled_back["status"] == "ReceiptNotFound" and
                rolled_back["carriedObjects"] == 1 and rolled_back["Serial"] == baseline["Serial"] and
                rolled_back["points"] == baseline["points"] and rolled_back["armHp"] == baseline["armHp"] and
                rolled_back["checkpoint"] == baseline["checkpoint"] and rolled_back["revision"] > baseline["revision"] and
                rolled_back["generation"] != checkpoint["generation"] and rolled_back["generation"] != recovered["generation"] and
                rolled_back["staleItem"] == "NotAuthorized" and rolled_back["staleRevision"] == "RevisionConflict", rolled_back)
        print(json.dumps(rolled_back), flush=True)

        game.stop_game()
        (game.run / "restart-character.txt").write_text(other, encoding="utf-8")
        changed_world = restart_and_recover(game, "world-switch")
        require(changed_world["worldId"] == other and changed_world["status"] == "DifferentWorldOrCharacter", changed_world)
        print(json.dumps(changed_world), flush=True)
    finally:
        game.close()


if __name__ == "__main__":
    main()
