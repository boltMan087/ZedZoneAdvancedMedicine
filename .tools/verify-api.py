"""Exercise independently built AM API consumers in the real IL2CPP chainloader."""

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import time


spec = importlib.util.spec_from_file_location("game_test_mcp", Path(__file__).with_name("game-test-mcp.py"))
harness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(harness)

OPTIONAL = "am-api-sample.optional"
STRICT = "am-api-sample.strict"


def wait_file(game, filename, timeout):
    path = game.run / filename
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline and game.process.poll() is None:
        if path.is_file():
            return json.loads(path.read_text(encoding="utf-8"))
        time.sleep(0.2)
    raise RuntimeError(f"Missing {filename}. Game state: {game.game_status()}")


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def run_case(args, expected, provider):
    game = harness.TestGame()

    def stage(plugins, installed_provider):
        if provider is None:
            installed_provider.unlink()
        else:
            shutil.copy2(provider, installed_provider)
        for consumer in (args.optional, args.strict):
            shutil.copy2(consumer, plugins / consumer.name)

    try:
        game.start_game(seed=args.seed, stage_plugins=stage)
        print(f"{expected}: {game.run}", flush=True)
        discovery = wait_file(game, f"{OPTIONAL}.discovery.json", game.startup_timeout)
        require(discovery["status"] == expected, f"Expected {expected}, got {discovery}")
        report = {"expected": expected, "optional": discovery, "run": str(game.run)}
        if provider:
            report["providerSha256"] = hashlib.sha256(provider.read_bytes()).hexdigest()
        if expected == "Missing":
            log_path = game.game / "BepInEx/LogOutput.log"
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline:
                log = log_path.read_text(encoding="utf-8", errors="replace")
                if "missing dependencies" in log:
                    break
                time.sleep(0.2)
            require("missing dependencies" in log and "AM API strict sample" in log and "advancedmedicine" in log,
                    "The chainloader did not report the missing hard dependency")
            require(not (game.run / f"{STRICT}.discovery.json").exists(), "Hard dependency loaded without a provider")
            report["strict"] = "SkippedByChainloader"
            return report

        report["strict"] = wait_file(game, f"{STRICT}.discovery.json", 15)
        require(report["strict"]["status"] == expected, f"Unexpected strict discovery: {report['strict']}")
        if expected == "Compatible":
            for consumer in (OPTIONAL, STRICT):
                closed = wait_file(game, f"{consumer}.closed.json", 15)
                require(closed["status"] == "WorldUnavailable", f"World visible during startup: {closed}")
            ready = game.wait_for_phase("ready")
            require(ready["phase"] == "ready", f"World entry failed: {ready}")
            for consumer in (OPTIONAL, STRICT):
                read = wait_file(game, f"{consumer}.health.json", 15)
                require(read["Revision"] > 0 and read["ObservedGameMilliseconds"] >= 0 and read["Hp"] > 0 and
                        [part["Part"] for part in read["Parts"]] == list(range(6)) and
                        {"LocalPlayerHealth", "Treatments"} <= set(read["capability"].split(", ")) and read["treatment"] == "Ok" and
                        read["batch"] == ["Ok", "PatientNotFound", "Ok"] and read["readOnlyParts"] and
                        read["sameBatchSnapshot"] and read["overLimit"] == "InvalidRequest", f"Invalid health: {read}")
                report[consumer] = read
            require(report[OPTIONAL]["SessionId"] == report[STRICT]["SessionId"] and
                    report[OPTIONAL]["Patient"] == report[STRICT]["Patient"], "Consumers observed different identities")
            report["nativeSnapshot"] = game.run_one("api_health")
            require(report["nativeSnapshot"]["passed"], f"Native snapshot failed: {report['nativeSnapshot']}")
            if args.native_regressions:
                report["regressions"] = [game.run_scenario(name) for name in ("trauma_runtime", "native_persistence")]
                require(all(row["passed"] for row in report["regressions"]), f"Native regressions failed: {report['regressions']}")
        log = (game.game / "BepInEx/LogOutput.log").read_text(encoding="utf-8", errors="replace")
        provider_at = log.find("Loading [Advanced Medicine ")
        require(provider_at >= 0, "Provider loading entry missing")
        for name in ("optional", "strict"):
            require(log.find(f"Loading [AM API {name} sample ") > provider_at, f"{name} loaded before provider")
        if expected == "Compatible":
            require("[Error  :Advanced Medicine]" not in log and " failed:" not in log,
                    "See the game log for provider errors or failed patches")
        return report
    finally:
        game.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--old", type=Path)
    parser.add_argument("--optional", required=True, type=Path)
    parser.add_argument("--strict", required=True, type=Path)
    parser.add_argument("--candidate", type=Path, default=harness.PROJECT / "bin/Release/AdvancedMedicine.dll")
    parser.add_argument("--compatible-update", type=Path)
    parser.add_argument("--compatible-only", action="store_true")
    parser.add_argument("--seed")
    parser.add_argument("--native-regressions", action="store_true")
    args = parser.parse_args()
    if not args.compatible_only and args.old is None:
        parser.error("--old is required for the full discovery matrix")
    for path in (args.old, args.optional, args.strict, args.candidate, args.compatible_update):
        if path is None:
            continue
        if not path.is_file():
            parser.error(f"File not found: {path}")
    cases = [] if args.compatible_only else [("Missing", None), ("Incompatible", args.old)]
    cases.append(("Compatible", args.candidate))
    if args.compatible_update:
        if args.compatible_update.read_bytes() == args.candidate.read_bytes():
            parser.error("The compatible update must be a distinct provider binary")
        cases.append(("Compatible", args.compatible_update))
    report = {
        "consumerSha256": {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (args.optional, args.strict)},
        "cases": [run_case(args, expected, provider) for expected, provider in cases],
    }
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
