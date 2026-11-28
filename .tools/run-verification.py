"""Run release acceptance on copied profiles and write an exact-build proof."""
import importlib.util
import json
import re
from pathlib import Path
import sys
import uuid
from datetime import datetime, timezone

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / ".tools"))
import release_proof

spec = importlib.util.spec_from_file_location("verification_game", ROOT / ".tools/game-test-mcp.py")
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


def check_log(status):
    folder = Path(status["playerLog"]).parent
    log_names = [("BepInEx.log", "Player.log")]
    if (folder / "BepInEx-before-restart.log").is_file():
        log_names.append(("BepInEx-before-restart.log", "Player-before-restart.log"))
    for mod_log, player_log in log_names:
        path = folder / mod_log
        content = path.read_text(encoding="utf-8", errors="replace")
        patches = re.search(r"Patches: (\d+) ok, (\d+) failed", content)
        if not patches or patches[2] != "0" or re.search(r"\[Error\s*:Advanced Medicine\]", content):
            raise RuntimeError(f"Mod errors or failed patches in {path}")
        if "audio muted=True" not in content:
            raise RuntimeError(f"Background audio mute was not enabled in {path}")
        player_path = folder / player_log
        if "<LoadCloudSaveCoroutine>" in player_path.read_text(encoding="utf-8", errors="replace"):
            raise RuntimeError(f"The isolated game attempted Steam Cloud synchronization in {player_path}")


def main():
    single_only = "--single" in sys.argv
    output = ROOT / ".tools/dump/verification" / (datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:6])
    output.mkdir(parents=True)
    def record(name, result, *statuses):
        if result.get("passed") is True:
            try:
                for status in statuses:
                    check_log(status)
            except (OSError, RuntimeError) as error:
                result["passed"] = False
                result["logError"] = str(error)
        (output / (name + ".json")).write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps({"stage": name, "passed": result.get("passed"), "evidence": str(output / (name + ".json"))}), flush=True)
        return result.get("passed") is True
    game = bridge.TestGame()
    if not record("gates", game.verify_mod()):
        raise RuntimeError(f"Quality gates failed. Inspect {output / 'gates.json'}")
    identity = release_proof.current_identity()
    try:
        game.start_game(graphics=True)
        single = game.run_scenario("all")
        single["game"] = game.game_status()
    finally:
        game.close()
    single_passed = record("single", single, single["game"])
    if single_only:
        if not single_passed:
            raise RuntimeError(f"Single-player verification failed. Inspect {output / 'single.json'}")
        return
    results = {"single": single}
    for mode in ("targeted", "native", "restart"):
        results[mode] = game.run_coop(mode=mode, graphics=(mode in ("targeted", "restart")))
        statuses = (results[mode]["host"], results[mode]["guest"]) if results[mode].get("passed") is True else ()
        record(mode, results[mode], *statuses)
    failed = [name for name, result in results.items() if result.get("passed") is not True]
    if failed:
        raise RuntimeError(f"Verification failed in {', '.join(failed)}. Inspect {output}")
    if identity != release_proof.current_identity():
        raise RuntimeError("The build, game or sources changed during verification; no proof was issued.")
    proof = {**identity, "passed": True, "verifiedAtUtc": datetime.now(timezone.utc).isoformat(), "evidence": str(output),
             "results": {name: {"passed": result["passed"]} for name, result in results.items()}}
    release_proof.MANIFEST.write_text(json.dumps(proof, indent=2), encoding="utf-8")
    print(f"Release verification saved: {release_proof.MANIFEST}", flush=True)


if __name__ == "__main__":
    main()
