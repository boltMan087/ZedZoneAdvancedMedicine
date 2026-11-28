"""Run the Advanced Medicine and preview.1 acceptance scenarios against one Release DLL."""

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import subprocess
import sys
from uuid import uuid4

import release_proof
from runtime_fingerprint import digest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--previous-optional", required=True, type=Path)
    parser.add_argument("--previous-strict", required=True, type=Path)
    parser.add_argument("--coop-seed", help="Starting .game filename for the LAN load test")
    parser.add_argument("--resume", type=Path, help="Retry failed stages from an acceptance.json with the same inputs")
    args = parser.parse_args()
    root = release_proof.ROOT
    consumer = root / "tests/AmApiConsumer/bin/Release/net6.0/AmApiConsumer.dll"
    for path in (args.previous_optional, args.previous_strict, consumer):
        if not path.is_file():
            parser.error(f"Missing consumer DLL: {path}")
    if digest(args.previous_optional) == digest(consumer):
        parser.error("The previous optional consumer must be a distinct, previously compiled DLL.")

    identity = release_proof.current_identity()
    consumers = {"current": digest(consumer), "previousOptional": digest(args.previous_optional),
                 "previousStrict": digest(args.previous_strict)}
    results = {}
    if args.resume:
        previous = json.loads(args.resume.read_text(encoding="utf-8"))
        if (not previous["unchanged"] or previous["consumerSha256"] != consumers or
                any(previous.get(key) != value for key, value in identity.items())):
            parser.error("Cannot resume with different build, game, or consumer inputs.")
        output = args.resume.resolve().parent
        results = previous["stages"]
    else:
        output = root / ".tools/dump/api-acceptance" / (
            datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S") + "-" + uuid4().hex[:6])
        output.mkdir(parents=True)
    print(f"Evidence: {output}", flush=True)
    stages = [
        ("mod-regression", "run-verification.py", []),
        ("previous-consumers", "verify-api.py", ["--compatible-only", "--optional", args.previous_optional,
                                                  "--strict", args.previous_strict]),
        ("patient-registry", "verify-api-patients.py", ["--consumer", consumer,
                                                       "--previous-strict", args.previous_strict]),
        ("checkpoint", "verify-api-checkpoint.py", ["--consumer", consumer, "--same-process"]),
        ("checkpoint-race", "verify-api-checkpoint.py", ["--consumer", consumer, "--save-failure-race"]),
        ("npc-treatment", "verify-api-npc-treatment.py", []),
        ("coop-npc-treatment", "verify-api-coop-npc-treatment.py", []),
        ("single-load", "verify-api-performance.py", ["--consumer", consumer, "--world-save-stages"]),
        ("coop-load", "verify-api-coop-npc-treatment.py", ["--samples", "6"] +
         (["--seed", args.coop_seed] if args.coop_seed else [])),
    ]
    for name, script, arguments in stages:
        if results.get(name, {}).get("passed") is True:
            continue
        log = output / f"{name}.log"
        command = [sys.executable, "-u", str(root / ".tools" / script), *map(str, arguments)]
        report = None
        if name in ("patient-registry", "npc-treatment", "coop-npc-treatment", "single-load", "coop-load"):
            report = output / f"{name}.json"
            command.extend(("--output", str(report)))
        print(f"Running {name}", flush=True)
        with log.open("w", encoding="utf-8") as stream:
            completed = subprocess.run(command, cwd=root, stdout=stream, stderr=subprocess.STDOUT, check=False)
        passed = completed.returncode == 0
        if passed and report:
            evidence = json.loads(report.read_text(encoding="utf-8"))
            passed = (evidence["providerSha256"] == identity["pluginSha256"] and
                      evidence.get("gameAssemblySha256", identity["gameSha256"]) == identity["gameSha256"])
        if name == "mod-regression":
            built = release_proof.current_identity()
            # The stock suite builds in the canonical checkout before launching the game.
            if any(built[key] != value for key, value in identity.items()
                   if key != "pluginSha256") or (args.resume and built != identity):
                raise RuntimeError("The acceptance inputs changed during the stock regression.")
            identity = built
            print(f"Provider SHA-256: {identity['pluginSha256']}", flush=True)
            if passed:
                proof = release_proof.verify()
                passed = all(proof[key] == value for key, value in identity.items())
        results[name] = {"passed": passed, "log": log.name, "report": report.name if report else None}
        print(json.dumps({"stage": name, "passed": passed, "log": str(log)}), flush=True)

    unchanged = identity == release_proof.current_identity() and consumers == {
        "current": digest(consumer), "previousOptional": digest(args.previous_optional),
        "previousStrict": digest(args.previous_strict),
    }
    passed = unchanged and all(row["passed"] for row in results.values())
    summary = {**identity, "passed": passed, "unchanged": unchanged, "consumerSha256": consumers,
               "stages": results}
    (output / "acceptance.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    if not passed:
        raise SystemExit(f"Acceptance failed. Inspect {output / 'acceptance.json'}.")
    print(f"Acceptance passed: {output / 'acceptance.json'}", flush=True)


if __name__ == "__main__":
    main()
