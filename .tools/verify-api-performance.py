"""Measure public API delays and actual main-thread API work on an isolated ZED ZONE save."""

import argparse
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import shutil
import time


spec = importlib.util.spec_from_file_location("checkpoint", Path(__file__).with_name("verify-api-checkpoint.py"))
checkpoint = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checkpoint)


def stats(values):
    ordered = sorted(values)
    return {
        "count": len(ordered),
        **{f"p{percent}": ordered[math.ceil(percent * len(ordered) / 100) - 1] for percent in (50, 95, 99)},
        "max": ordered[-1],
    }


def submit_command(game, mode, identifier, *arguments):
    path = game.run / "api-performance.command"
    temp = path.with_suffix(".tmp")
    temp.write_text(" ".join(map(str, (mode, identifier, *arguments))), encoding="ascii")
    temp.replace(path)


def command(game, mode, identifier, *arguments):
    submit_command(game, mode, identifier, *arguments)
    result = checkpoint.public_result(game, f"perf-{identifier}")
    checkpoint.require(result["passed"], result)
    return result


def wait_for_write(game, condition):
    deadline = time.monotonic() + 12
    while True:
        report = checkpoint.run(game, "api_background_save_report")
        if condition(report):
            return report
        checkpoint.require(time.monotonic() < deadline, report)
        time.sleep(.05)


def exercise_background_writes(game, slot, operation_ids, count):
    def hold(mode, index):
        checkpoint.run(game, "api_perf_fixture")
        before = slot.read_bytes()
        checkpoint.run(game, f"api_background_save_{mode}")
        submit_command(game, "treatment", index)
        wait_for_write(game, lambda report: report["pending"] == 1)
        live = checkpoint.run(game, "api_background_save_receipts")
        pending = live["operations"][-1]
        checkpoint.require(pending["outcome"] == "PendingReconciliation" and slot.read_bytes() == before, live)
        return pending["id"], before

    failed_id, before = hold("fail", count)
    checkpoint.run(game, "api_background_save_release")
    failed = wait_for_write(game, lambda report: len(report["completed"]) >= count + 1)["completed"][count]
    checkpoint.require(failed["Outcome"] == "failed" and failed["SwapMs"] == 0 and slot.read_bytes() == before, failed)
    retry = checkpoint.public_result(game, f"perf-{count}")
    checkpoint.require(retry["passed"] and retry["OperationId"] == failed_id, retry)
    print("Failed publication left the slot intact and the same operation recovered on retry.", flush=True)

    overlapping_id, _ = hold("hold", count + 1)
    competitor = checkpoint.run(game, "api_background_save_compete")
    overlapped = checkpoint.public_result(game, f"perf-{count + 1}")
    completed = checkpoint.run(game, "api_background_save_report")
    stale = completed["completed"][-1]
    live = checkpoint.run(game, "api_background_save_receipts")
    checkpoint.require(overlapped["passed"] and overlapped["OperationId"] == overlapping_id and
                       stale["Outcome"] == "superseded" and stale["SwapMs"] == 0 and
                       competitor["generation"] > stale["Generation"] and
                       live["saveGeneration"] == competitor["generation"], (stale, competitor, overlapped, live))
    persisted = checkpoint.run(game, "api_perf_validate")
    checkpoint.require(persisted["operations"] == [*operation_ids, failed_id, overlapping_id] and
                       persisted["saveGeneration"] == competitor["generation"], persisted)
    print("A newer native write superseded the held candidate in the same slot.", flush=True)
    return {"failed": failed, "retry": retry, "superseded": stale, "competitor": competitor,
            "operations": persisted["operations"]}


def verify_restart(game, world_id, operation_ids):
    (game.run / "restart-character.txt").write_text(world_id, encoding="utf-8")
    pid = game.process.pid
    game.restart_game()
    checkpoint.ready(game)
    deadline = time.monotonic() + 12
    while True:
        recovered = game.run_one("api_background_save_receipts")
        if recovered.get("passed"):
            break
        checkpoint.require(time.monotonic() < deadline, recovered)
        time.sleep(.1)
    receipts = recovered["operations"][-len(operation_ids):]
    checkpoint.require([row["id"] for row in receipts] == operation_ids and
                       all(row["matches"] and row["outcome"] == "Succeeded" for row in receipts), recovered)
    return {"previousPid": pid, "restartedPid": game.process.pid, "verifiedReceipts": len(receipts)}


def verify_matching_payload(game, operation_ids):
    before = checkpoint.run(game, "api_background_save_report")
    checkpoint.run(game, "api_perf_fixture")
    checkpoint.run(game, "api_background_save_compare")
    result = command(game, "treatment", len(operation_ids))
    state = checkpoint.run(game, "api_background_save_report")
    comparison = state["completed"][-1]
    checkpoint.require(state["queued"] == before["queued"] + 1 and comparison["Outcome"] == "published" and
                       comparison["PayloadMatchesFile"] is True and comparison["PayloadBytes"] > 0, state)
    persisted = checkpoint.run(game, "api_perf_validate")
    checkpoint.require(persisted["operations"] == [*operation_ids, result["OperationId"]], persisted)
    print("Both serialization streams produced identical bytes for the same snapshot.", flush=True)
    return {"write": comparison, "operations": persisted["operations"]}


def validate_native_write_stages(frames, expected, background_write, serialize_to_memory):
    stages = frames["nativeWriteStages"]
    checkpoint.require(stages["successful"] == expected and stages["failed"] == 0
                       and len(stages["samples"]) == expected, stages)
    screenshot_fields = ("cameraRenderMs", "readPixelsMs", "encodePngMs")
    fields = (*screenshot_fields, "playerQuickbarMs", "serializeMs", "otherMs")
    timed_fields = (*fields, "flushToDiskMs", "fileSwapMs")
    if not background_write:
        fields = timed_fields
    for sample in stages["samples"]:
        checkpoint.require(sample["success"], sample)
        if not background_write:
            checkpoint.require(sample["fileSwapMethod"] in ("Move", "Replace"), sample)
        checkpoint.require(all(sample[field] is not None and sample[field] >= 0 for field in fields), sample)
        checkpoint.require(sample["serializeCpuMs"] is not None and sample["serializeCpuMs"] >= 0 and
                           sample["serializeThreadCycles"] is not None and sample["serializeThreadCycles"] > 0 and
                           0 <= sample["serializeLongestFileWriteMs"] <= sample["serializeFileWriteMs"]
                           <= sample["serializeMs"], sample)
        if serialize_to_memory:
            checkpoint.require(sample["serializeFileWriteCalls"] == sample["serializeFileWriteBytes"] == 0, sample)
        else:
            checkpoint.require(sample["serializeFileWriteCalls"] > 0 and sample["serializeFileWriteBytes"] > 0, sample)
        checkpoint.require(math.isclose(sample["screenshotMs"], sum(sample[field] for field in screenshot_fields),
                                        abs_tol=1e-6), sample)
        checkpoint.require(math.isclose(sample["totalMs"], sum(sample[field] or 0 for field in timed_fields),
                                        abs_tol=1e-6), sample)


def world_save_summary(report, expected, *, require_all_stages=True):
    saves = report["saves"]
    checkpoint.require(len(saves) == expected, report)
    stages = tuple(saves[0]["frames"][0]["stagesMs"])
    frames = []
    for save in saves:
        intervals = ("elapsedMs", "chunkWindowMs", "backupWaitMs") if require_all_stages else ("elapsedMs",)
        checkpoint.require(all(save[field] is not None and save[field] > 0 for field in intervals), save)
        totals = {stage: sum(frame["stagesMs"][stage] for frame in save["frames"]) for stage in stages}
        required_stages = ("ChunkCollection", "ChunkWrite", "GameFile", "CharacterProfile", "BackupLaunch")
        checkpoint.require(all(totals[stage] > 0 for stage in
                               (required_stages if require_all_stages else ("GameFile",))), save)
        for frame in save["frames"]:
            frame["mainThreadMs"] = frame["coroutineMs"] + frame["deferredMs"]
            frame["otherMs"] = frame["mainThreadMs"] - sum(frame["stagesMs"].values())
            checkpoint.require(frame["otherMs"] >= -1e-6, frame)
        save["mainThreadStagesMs"] = totals
        save["mainThreadMs"] = sum(frame["mainThreadMs"] for frame in save["frames"])
        save["maxFrameMainThreadMs"] = max(frame["mainThreadMs"] for frame in save["frames"])
        save["mainThreadOtherMs"] = sum(frame["otherMs"] for frame in save["frames"])
        frames.extend(save["frames"])
    return {
        "samples": saves,
        "slowestFrame": max(frames, key=lambda frame: frame["mainThreadMs"]),
        "mainThreadStagesMs": {name: stats([save["mainThreadStagesMs"][name] for save in saves]) for name in stages},
        **{field: stats([save[field] for save in saves if save[field] is not None]) for field in
           ("elapsedMs", "chunkWindowMs", "backupWaitMs", "mainThreadMs", "mainThreadOtherMs", "maxFrameMainThreadMs")
           if any(save[field] is not None for save in saves)},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--consumer", type=Path, required=True)
    parser.add_argument("--samples", type=int, default=32, choices=range(1, 65), metavar="1..64")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--background-write", action="store_true")
    parser.add_argument("--serialize-to-memory", action="store_true")
    parser.add_argument("--world-save-stages", action="store_true")
    parser.add_argument("--exercise-write-faults", action="store_true")
    args = parser.parse_args()
    if args.exercise_write_faults and not args.background_write:
        parser.error("--exercise-write-faults requires --background-write")
    if args.serialize_to_memory and not args.background_write:
        parser.error("--serialize-to-memory requires --background-write")
    game = checkpoint.harness.TestGame()

    def stage(plugins, _provider):
        shutil.copy2(args.consumer, plugins / args.consumer.name)

    try:
        game.start_game(stage_plugins=stage)
        print(game.run, flush=True)
        world_id = checkpoint.ready(game)["worldId"]
        checkpoint.run(game, "api_medkit_checkpoint_prepare")
        report = {"run": str(game.run), "graphics": False, "backgroundWrite": args.background_write,
                  "serializeToMemory": args.serialize_to_memory}

        checkpoint.run(game, "api_perf_idle")
        time.sleep(8)
        report["idleFrames"] = checkpoint.run(game, "api_perf_stop")
        print("Idle frames measured.", flush=True)

        marker = game.run / "api-public-treatment.request"
        temp = marker.with_suffix(".tmp")
        temp.write_text("performance", encoding="ascii")
        temp.replace(marker)
        checkpoint.run(game, "api_perf_reads")
        report["publicReads"] = command(game, "reads", "reads")
        report["readLoadFrames"] = checkpoint.run(game, "api_perf_stop")
        print("Single-worker and four-worker public reads measured.", flush=True)

        if args.background_write:
            mode = "memory" if args.serialize_to_memory else "enable"
            slot = Path(checkpoint.run(game, f"api_background_save_{mode}")["slot"])
        if args.world_save_stages:
            checkpoint.run(game, "api_world_save_probe")
        checkpoint.run(game, "api_perf_treatments")
        samples = []
        for index in range(args.samples):
            checkpoint.run(game, "api_perf_fixture")
            samples.append(command(game, "treatment", index))
            if (index + 1) % 8 == 0:
                print(f"Committed treatments: {index + 1}/{args.samples}.", flush=True)
        report["treatmentFrames"] = checkpoint.run(game, "api_perf_stop")
        validate_native_write_stages(report["treatmentFrames"], args.samples, args.background_write, args.serialize_to_memory)
        if args.world_save_stages:
            report["worldSaveStages"] = world_save_summary(checkpoint.run(game, "api_world_save_report"), args.samples)
        if args.background_write:
            writes = checkpoint.run(game, "api_background_save_report")
            checkpoint.require(writes["queued"] == args.samples and not writes["pending"] and not writes["faulted"] and
                               writes["completedBackups"] == args.samples and
                               len(writes["completed"]) == args.samples and
                               all(row["Outcome"] == "published" for row in writes["completed"]), writes)
            report["backgroundWrites"] = writes["completed"]
            report["completedNativeBackups"] = writes["completedBackups"]
            report["peakWorkingSetBytes"] = writes["peakWorkingSetBytes"]
            if args.serialize_to_memory:
                checkpoint.require(all(row["PayloadBytes"] > 0 and row["PayloadMatchesFile"] is None
                                       for row in writes["completed"]), writes)
            report["mainThreadStageSemantics"] = {
                "flushToDiskMs": "drain the IL2CPP stream buffer without requesting a durable flush",
                "fileSwapMs": "rename the temporary file to a unique staging name without publishing the slot",
            }
        persisted = checkpoint.run(game, "api_perf_validate")
        checkpoint.require(persisted["operations"] == [row["OperationId"] for row in samples], persisted)
        report["publicTreatment"] = {
            "persisted": len(persisted["operations"]),
            "rejectedAttempts": sum(row["rejected"] for row in samples),
            **{field: stats([row[field] for row in samples]) for field in
               ("submissionUs", "firstReceiptMs", "confirmationMs", "totalMs", "fixtureWaitMs")},
            "samples": samples,
        }
        if args.exercise_write_faults:
            report["writeFaults"] = exercise_background_writes(game, slot, persisted["operations"], args.samples)
        if args.background_write:
            operation_ids = report["writeFaults"]["operations"] if args.exercise_write_faults else persisted["operations"]
            if args.serialize_to_memory:
                report["payloadComparison"] = verify_matching_payload(game, operation_ids)
                operation_ids = report["payloadComparison"]["operations"]
            marker.unlink()
            report["restart"] = verify_restart(game, world_id, operation_ids)
        report["seed"] = (game.run / "seed.txt").read_text(encoding="utf-8").strip()
        with (game.game / "GameAssembly.dll").open("rb") as assembly:
            report["gameAssemblySha256"] = hashlib.file_digest(assembly, "sha256").hexdigest()
        with (game.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll").open("rb") as provider:
            report["providerSha256"] = hashlib.file_digest(provider, "sha256").hexdigest()
        npc = checkpoint.run(game, "api_patients_spawn")
        time.sleep(.5)  # Let the native NPC finish setting its display name.
        checkpoint.run(game, "api_perf_reads")
        try:
            report["registryReads"] = command(game, "registry", "registry", npc["patientId"]["Value"])
            report["registryFrames"] = checkpoint.run(game, "api_perf_stop")
        except RuntimeError:
            partial = args.output.with_suffix(".partial.json")
            partial.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
            raise
        args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(args.output.resolve(), flush=True)
    finally:
        game.close()


if __name__ == "__main__":
    main()
