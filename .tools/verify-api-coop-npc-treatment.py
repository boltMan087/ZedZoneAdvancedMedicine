"""Exercise public NPC treatment in two isolated native LAN processes."""

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import socket
import time


spec = importlib.util.spec_from_file_location("checkpoint", Path(__file__).with_name("verify-api-checkpoint.py"))
checkpoint = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checkpoint)
spec = importlib.util.spec_from_file_location("performance", Path(__file__).with_name("verify-api-performance.py"))
performance = importlib.util.module_from_spec(spec)
spec.loader.exec_module(performance)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--samples", type=int, choices=range(2, 33, 2), metavar="2..32 (even)")
    parser.add_argument("--seed", help="Starting .game filename in the source profile")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    host, guest = checkpoint.harness.TestGame(), checkpoint.harness.TestGame()
    root = Path(__file__).resolve().parents[1]
    consumer = root / "tests/AmApiConsumer/bin/Release/net6.0/AmApiConsumer.dll"
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]

    def stage(plugins, _provider):
        shutil.copy2(consumer, plugins / consumer.name)

    def issue(mode):
        marker = guest.run / "api-coop-npc.request"
        temporary = marker.with_suffix(".tmp")
        temporary.write_text(mode, encoding="ascii")
        temporary.replace(marker)

    def report(mode, timeout=40, *, reacquire=False):
        path = guest.run / f"am-api-sample.optional.coop-npc-{mode}.json"
        error = guest.run / "am-api-sample.optional.coop-npc-error.json"
        pending = guest.run / f"am-api-sample.optional.coop-npc-{mode}-pending.json"
        reacquire_at = time.monotonic() + 5
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline and guest.process.poll() is None:
            if error.is_file():
                raise RuntimeError(error.read_text(encoding="utf-8"))
            if path.is_file():
                return json.loads(path.read_text(encoding="utf-8"))
            if reacquire and time.monotonic() >= reacquire_at and not pending.is_file():
                case(guest, "move")
                reacquire = False
            time.sleep(.1)
        raise RuntimeError(f"Missing {path.name}: {guest.game_status()}")

    def case(game, name):
        return checkpoint.run(game, "api_coop_npc_" + name)

    def select_patient(npc):
        (host.run / "api-coop-npc-id.txt").write_text(npc["npcId"], encoding="ascii")
        (guest.run / "api-coop-npc-patient.txt").write_text(npc["patientId"]["Value"], encoding="ascii")

    def save_result(result, name):
        for key, path in {
            "providerSha256": host.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll",
            "guestProviderSha256": guest.game / "BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll",
            "gameAssemblySha256": host.game / "GameAssembly.dll",
        }.items():
            with path.open("rb") as stream:
                result[key] = hashlib.file_digest(stream, "sha256").hexdigest()
        checkpoint.require(result["providerSha256"] == result["guestProviderSha256"], result)
        output = args.output or root / "bin/Release" / name
        output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        print(output, flush=True)
        for game in (host, guest):
            path = game.game / "BepInEx/LogOutput.log"
            log = path.read_text(encoding="utf-8", errors="replace")
            checkpoint.require("[Error  :Advanced Medicine]" not in log and " failed:" not in log, path)

    def measure(result, npc):
        checkpoint.run(host, "api_world_save_probe")
        checkpoint.run(host, "api_perf_coop")
        checkpoint.run(guest, "api_perf_treatments")
        samples = []
        failure = None
        for index in range(args.samples):
            if index % 2 == 0:
                kit = case(guest, "kit")
                (guest.run / "api-coop-npc-serial.txt").write_text(kit["serial"], encoding="ascii")
            case(host, "wound")
            mode = f"load-{index}"
            issue(mode)
            try:
                row = report(mode, reacquire=True)
            except RuntimeError as error:
                failure = {"sample": index, "error": str(error), "guestState": guest.run_one("api_coop_npc_guest_state")}
                break
            state = case(guest, "guest_state")
            checkpoint.require(row["receipt"]["ConfirmedConsumption"]["MedkitPoints"] == 50 and
                               state["committed"] and state["copies"] == 1 and
                               state["points"] == (87 if index % 2 == 0 else 37), (row, state))
            samples.append(row)
            print(f"Confirmed co-op NPC treatment {index + 1}/{args.samples}.", flush=True)
        final_host = host.run_one("api_coop_npc_host_state") if failure else case(host, "host_state")
        if failure:
            failure["hostState"] = final_host
            result["incomplete"] = failure
        host_receipts = {r["Operation"]: r["Revision"] for r in final_host.get("receipts", [])
                         if r["Used"] is True and r["status"] == "Ok"}
        checkpoint.require(samples and (failure or (final_host["savedHeavy"] is False and
                           all(host_receipts.get(row["receipt"]["OperationId"]) == row["receipt"]["ResultRevision"]
                               for row in samples))), final_host)
        deadline = time.monotonic() + 15
        while True:
            saves = host.run_one("api_world_save_report")
            if saves.get("passed"):
                break
            checkpoint.require(time.monotonic() < deadline, saves)
            time.sleep(.1)
        result["hostFrames"] = checkpoint.run(host, "api_perf_stop")
        result["guestFrames"] = checkpoint.run(guest, "api_perf_stop")
        checkpoint.require(result["hostFrames"]["nativeWriteStages"]["successful"] >= len(samples) and
                           result["hostFrames"]["nativeWriteStages"]["failed"] == 0, result["hostFrames"])
        result["worldSaveStages"] = performance.world_save_summary(saves, len(saves["saves"]), require_all_stages=False)
        result["publicTreatment"] = {
            "samples": samples, "revisionRetries": sum(row["revisionRetries"] for row in samples),
            **{key: performance.stats([row[key] for row in samples]) for key in ("pendingMs", "confirmationMs")},
        }
        marker = host.run / "api-public-treatment.request"
        marker.write_text("performance", encoding="ascii")
        checkpoint.run(host, "api_perf_reads")
        try:
            if failure:
                npc = case(host, "spawn_next")
            result["registryReads"] = performance.command(host, "registry", "registry", npc["patientId"]["Value"])
            result["registryFrames"] = checkpoint.run(host, "api_perf_stop")
        except RuntimeError:
            save_result(result, "api-coop-npc-performance.json")
            raise
        save_result(result, "api-coop-npc-performance.json")
        if failure:
            raise RuntimeError(f"Incomplete LAN series: {len(samples)}/{args.samples} treatments. {failure['error']}")

    try:
        host.start_game(seed=args.seed, coop_role="host", coop_port=port, stage_plugins=stage if args.samples else None)
        print("Host", host.run, flush=True)
        listening = host.wait_for_phase("listening", "ready")
        checkpoint.require(listening["phase"] in ("listening", "ready"), listening)
        guest.start_game(seed=args.seed, coop_role="guest", coop_port=port, stage_plugins=stage)
        print("Guest", guest.run, flush=True)
        guest_world = checkpoint.ready(guest)
        host_world = checkpoint.ready(host)
        result = {"host": host_world, "guest": guest_world}
        checkpoint.require(host.wait_for_peers(host, guest, result), result)
        case(guest, "move")
        npc = case(host, "spawn")
        select_patient(npc)
        if args.samples:
            measure(result, npc)
            return
        kit = case(guest, "kit")
        (guest.run / "api-coop-npc-serial.txt").write_text(kit["serial"], encoding="ascii")
        wound = case(host, "wound")
        print(json.dumps({"fixture": npc, "wound": wound, "kit": kit}), flush=True)
        issue("success")
        result["success"] = report("success")
        host_first = case(host, "host_state")
        guest_first = case(guest, "guest_state")
        checkpoint.require(host_first["heavy"] is False and host_first["savedHeavy"] is False and
                           guest_first["committed"] and guest_first["copies"] == 1 and guest_first["points"] == 87,
                           (host_first, guest_first))
        print("Guest spent 50 points and host saved the stopped bleeding.", flush=True)

        case(host, "wound")
        case(host, "unload_next")
        issue("reject")
        result["rejected"] = report("reject")
        rejected = case(host, "host_state")
        guest_reject = case(guest, "guest_state")
        rejected_id = result["rejected"]["request"]["OperationId"]
        checkpoint.require(not rejected["active"] and rejected["heavy"] is True and
                           any(r["Operation"] == rejected_id and r["status"] == "PatientNotFound" for r in rejected["receipts"]) and
                           guest_reject["copies"] == 1 and guest_reject["points"] == 87, (rejected, guest_reject))
        print("Unloading the NPC before execution released the entire reservation.", flush=True)

        select_patient(case(host, "spawn_next"))
        case(guest, "move")
        case(host, "wound")
        case(host, "drop")
        issue("restart")
        original = report("restart-pending")
        deadline = time.monotonic() + 30
        while True:
            host_pending = case(host, "host_state")
            guest_pending = case(guest, "guest_state")
            if host_pending["dropped"] > 0 and guest_pending["committed"] and guest_pending["pending"]:
                break
            checkpoint.require(time.monotonic() < deadline, (host_pending, guest_pending))
            time.sleep(.2)
        checkpoint.require(host_pending["heavy"] is False and host_pending["savedHeavy"] is False and
                           guest_pending["pending"] == original["request"]["OperationId"] and guest_pending["copies"] == 0,
                           (host_pending, guest_pending, original))
        result["beforeRestart"] = {"host": host_pending, "guest": guest_pending, "operation": original}
        print("The host saved the effect and its reply was dropped with the guest escrow on disk.", flush=True)

        guest.process.terminate()
        guest.process.wait(timeout=5)
        host.restart_game()
        listening = host.wait_for_phase("listening", "ready")
        checkpoint.require(listening["phase"] in ("listening", "ready"), listening)
        issue("resume")
        guest.restart_game()
        restarted_guest = checkpoint.ready(guest)
        restarted_host = checkpoint.ready(host)
        checkpoint.require(restarted_host["pid"] != host_world["pid"] and restarted_guest["pid"] != guest_world["pid"],
                           (restarted_host, restarted_guest))
        result["resumed"] = report("resume")
        host_final = case(host, "host_activate")
        guest_final = case(guest, "guest_state")
        original_id = original["request"]["OperationId"]
        host_receipt = next(receipt for receipt in host_pending["receipts"] if receipt["Operation"] == original_id)
        checkpoint.require(result["resumed"]["receipt"]["OperationId"] == original_id and
                           result["resumed"]["receipt"]["ResultRevision"] == host_receipt["Revision"] and
                           result["resumed"]["receipt"]["SaveGeneration"] == original["request"]["SaveGeneration"] and
                           result["resumed"]["receipt"]["ConfirmedConsumption"]["MedkitPoints"] == 50 and
                           guest_final["committed"] and guest_final["pending"] is None and guest_final["copies"] == 1 and
                           guest_final["points"] == 37 and host_final["heavy"] is False and host_final["savedHeavy"] is False and
                           host_final["receipts"] == host_pending["receipts"], (host_final, guest_final, result["resumed"]))
        result["afterRestart"] = {"host": host_final, "guest": guest_final}
        for game in (host, guest):
            for path in (game.run / "BepInEx-before-restart.log", game.game / "BepInEx/LogOutput.log"):
                log = path.read_text(encoding="utf-8", errors="replace")
                checkpoint.require("[Error  :Advanced Medicine]" not in log and " failed:" not in log, path)
        save_result(result, "api-coop-npc-treatment.json")
    finally:
        try:
            guest.close()
        finally:
            host.close()


if __name__ == "__main__":
    main()
