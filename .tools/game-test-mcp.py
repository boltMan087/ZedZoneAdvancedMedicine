"""Local stdio MCP server for the Advanced Medicine integration tests."""

import json
import hashlib
import math
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import uuid
import xml.etree.ElementTree as ET


PROJECT = Path(__file__).resolve().parent.parent
SCENARIOS = ("companion_dressing", "companion_medkit", "companion_cancel", "companion_wound_closed",
             "companion_cloth", "companion_transfusion", "companion_transfusion_full", "companion_self_care",
             "bleed_severity", "med_item_codex", "medicine_bench", "shelter_recovery", "treatment_menu",
             "companion_moving", "companion_moving_cancel", "medkit_inventory", "trauma_runtime", "native_persistence")
PROTOCOLS = ("2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05")


def schema(**properties):
    return {"type": "object", "properties": properties, "additionalProperties": False}


TOOLS = [
    {"name": "verify_mod", "description": "Build Advanced Medicine in Release and run its static gates and unit tests without deploying to the installed game.",
     "inputSchema": schema()},
    {"name": "start_game", "description": "Start an offline ZED ZONE test process with a copied save. Uses the latest Release build.",
     "inputSchema": schema(seed={"type": "string", "description": "Optional .game filename in the local save folder. Defaults to the newest save."},
                           graphics={"type": "boolean", "description": "Enable rendering and capture the companion health panel during scenarios."})},
    {"name": "game_status", "description": "Read the background game's startup phase and diagnostic log paths.", "inputSchema": schema()},
    {"name": "run_scenario", "description": "Run a named in-game test, or all tests, and report assertions and measured values.",
     "inputSchema": {**schema(scenario={"type": "string", "enum": [*SCENARIOS, "all"]}), "required": ["scenario"]}},
    {"name": "stop_game", "description": "Stop the background test process started by this MCP session.", "inputSchema": schema()},
    {"name": "run_coop", "description": "Start two separate ZED ZONE processes and test co-op treatment over loopback.",
     "inputSchema": schema(seed={"type": "string", "description": "Optional host seed .game filename."},
                           mode={"type": "string", "enum": ["targeted", "native", "restart"]},
                           graphics={"type": "boolean", "description": "Capture the co-op treatment panel."})},
]


def copy_tree(source, target, *exclusions):
    command = ["robocopy", str(source), str(target), "/E", "/XJ", "/R:0", "/W:0", "/MT:8", "/NP", *exclusions]
    result = subprocess.run(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode >= 8:
        raise RuntimeError(f"Could not copy {source} (robocopy exit {result.returncode}).")


class TestGame:
    def __init__(self, *, startup_timeout=None, world_timeout=None):
        self.root = None
        self.game = None
        self.run = None
        self.process = None
        self.started = 0.0
        self.startup_timeout = self.timeout_value(startup_timeout, "ADVANCED_MEDICINE_STARTUP_TIMEOUT", 180)
        self.world_timeout = self.timeout_value(world_timeout, "ADVANCED_MEDICINE_WORLD_TIMEOUT", 120)

    @staticmethod
    def timeout_value(value, variable, default):
        seconds = float(os.environ.get(variable, default) if value is None else value)
        if not math.isfinite(seconds) or seconds < 1 or seconds > 600:
            raise ValueError(f"{variable} must be between 1 and 600 seconds.")
        return seconds

    @staticmethod
    def copy_verified_interop(source, target):
        props = PROJECT / ".tools/interop.local.props"
        if not props.is_file():
            return
        values = {node.tag: node.text for node in ET.parse(props).getroot().find("PropertyGroup")}
        def digest(path):
            with path.open("rb") as stream:
                return hashlib.file_digest(stream, "sha256").hexdigest().upper()
        cache = Path(values["VerifiedInteropPath"])
        checks = ((source / "GameAssembly.dll", "VerifiedGameAssemblyHash"),
                  (source / "ZEDZONE_Data/il2cpp_data/Metadata/global-metadata.dat", "VerifiedMetadataHash"),
                  (source / "BepInEx/core/BepInEx.Unity.IL2CPP.dll", "VerifiedBepInExHash"),
                  (cache / "Assembly-CSharp.dll", "VerifiedInteropHash"))
        if all(path.is_file() and digest(path) == (values.get(key) or "").upper() for path, key in checks):
            shutil.copytree(cache, target / "BepInEx/interop", dirs_exist_ok=True)

    def verify_mod(self):
        env = {**os.environ, "SkipGameDeploy": "true"}
        if env.get("ZEDZONE_DIR"):
            env["GameDir"] = env["ZEDZONE_DIR"]
        result = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            str(PROJECT / ".agents/skills/quality-gates/verify.ps1")], cwd=PROJECT, env=env,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace",
            timeout=90, creationflags=subprocess.CREATE_NO_WINDOW)
        return {"passed": result.returncode == 0, "output": result.stdout.strip()}

    def start_game(self, seed=None, graphics=False, *, coop_role=None, coop_port=None, showcase=False,
                   regenerate_interop=False, stage_plugins=None):
        if self.process is not None and self.process.poll() is None:
            raise RuntimeError("The test game is already running. Use game_status or stop_game.")
        if not isinstance(graphics, bool):
            raise ValueError("graphics must be a boolean.")

        default_game = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Steam/steamapps/common/ZED ZONE"
        source = Path(os.environ.get("ZEDZONE_DIR", default_game)).resolve()
        local_profile = Path(os.environ.get("ADVANCED_MEDICINE_SEED_PROFILE",
            Path.home() / "AppData/LocalLow/LevenLiu/ZEDZONE")).resolve()
        saves = local_profile / "GameData/GameData"
        plugin = PROJECT / "bin/Release/AdvancedMedicine.dll"
        if not (source / "ZEDZONE.exe").is_file() or not (source / "BepInEx/core/BepInEx.Unity.IL2CPP.dll").is_file():
            raise RuntimeError("ZED ZONE and BepInEx must be installed. Set ZEDZONE_DIR for a custom install.")
        if not plugin.is_file():
            raise RuntimeError("Build AdvancedMedicine in Release before starting the test game.")
        if seed is None:
            seed = max(saves.glob("*.game"), key=lambda path: path.stat().st_mtime, default=None)
        elif isinstance(seed, str) and Path(seed).name == seed and seed.endswith(".game"):
            seed = saves / seed
        else:
            raise ValueError("seed must be a .game filename from the local save folder.")
        if seed is None or not seed.is_file():
            raise RuntimeError("A local single-player seed save is required.")

        if self.root is None:
            base = Path(os.environ["LOCALAPPDATA"]) / "AdvancedMedicine" / "mcp-tests"
            base.mkdir(parents=True, exist_ok=True)
            self.root = Path(tempfile.mkdtemp(prefix="session-", dir=base)).resolve()
            self.game = self.root / "game"
        excluded_dirs = ["Mods", "BepInEx/plugins", "BepInEx/config", "BepInEx/interop"]
        if regenerate_interop:
            excluded_dirs.append("BepInEx/cache")
        copy_tree(source, self.game, "/XD", *(str(source / path) for path in excluded_dirs),
                  "/XF", "LogOutput.log", "ErrorLog.log", "zztrauma_dump_*.txt")
        if not regenerate_interop:
            self.copy_verified_interop(source, self.game)
            if not (self.game / "BepInEx/interop/Assembly-CSharp.dll").is_file():
                raise RuntimeError("Verified interop is unavailable. Run .tools/refresh-interop.ps1 first.")

        self.run = Path(tempfile.mkdtemp(prefix="run-", dir=self.root))
        copy_tree(local_profile / "GameData", self.run / "profile/GameData")
        (self.run / "seed.txt").write_text(seed.name, encoding="utf-8")
        settings = self.game / "BepInEx/config"
        settings.mkdir(exist_ok=True)
        (settings / "advancedmedicine.cfg").write_text("[Debug]\nEnableTestTools = true\n", encoding="utf-8")
        (settings / "BepInEx.cfg").write_text("[Logging.Console]\nEnabled = false\n", encoding="utf-8")
        plugins = self.game / "BepInEx/plugins/AdvancedMedicine"
        plugins.mkdir(parents=True, exist_ok=True)
        shutil.copy2(plugin, plugins / plugin.name)
        if stage_plugins is not None:
            stage_plugins(plugins.parent, plugins / plugin.name)
        (self.game / "steam_appid.txt").write_text("1211600\n", encoding="ascii")

        environment = os.environ.copy()
        for key in ("SteamAppId", "SteamGameId", "SteamOverlayGameId"):
            environment.pop(key, None)
        environment["ADVANCED_MEDICINE_TEST_DIR"] = str(self.run)
        environment["ADVANCED_MEDICINE_CAPTURE_UI"] = "1" if graphics else "0"
        if coop_role:
            environment["ADVANCED_MEDICINE_COOP_ROLE"] = coop_role
            environment["ADVANCED_MEDICINE_COOP_PORT"] = str(coop_port)
        if showcase:
            environment["ADVANCED_MEDICINE_SHOWCASE"] = "1"
        command = [str(self.game / "ZEDZONE.exe"), "-logFile", str(self.run / "Player.log")]
        if not showcase:
            command.append("-batchmode")
        command.extend(["-screen-fullscreen", "0", "-screen-width", "1600", "-screen-height", "900"] if graphics else ["-nographics"])
        self.process = subprocess.Popen(command, cwd=self.game, env=environment, stdin=subprocess.DEVNULL,
                                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                        creationflags=subprocess.CREATE_NO_WINDOW)
        self.started = time.monotonic()
        self.command = command
        self.environment = environment
        return self.game_status()

    def restart_game(self):
        # The restart test has explicitly committed character snapshots first.
        # Terminate only these disposable processes to discard all managed caches.
        if self.process is None or not (self.run / "restart-character.txt").is_file():
            raise RuntimeError("A committed restart character is required.")
        if self.process.poll() is None:
            self.process.terminate()
            self.process.wait(timeout=5)
        for source, name in ((self.game / "BepInEx/LogOutput.log", "BepInEx-before-restart.log"),
                             (self.run / "Player.log", "Player-before-restart.log")):
            if source.is_file():
                shutil.copy2(source, self.run / name)
        for name in ("stop", "state.json"):
            (self.run / name).unlink(missing_ok=True)
        self.process = subprocess.Popen(self.command, cwd=self.game, env=self.environment, stdin=subprocess.DEVNULL,
                                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                       creationflags=subprocess.CREATE_NO_WINDOW)
        self.started = time.monotonic()
        return self.game_status()

    def game_status(self):
        if self.process is None:
            return {"phase": "stopped"}
        state_path = self.run / "state.json"
        state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.is_file() else {"phase": "booting"}
        code = self.process.poll()
        if code is not None:
            state["phase"] = "exited"
            state["exitCode"] = code
        state["pid"] = self.process.pid
        state["elapsedSeconds"] = round(time.monotonic() - self.started, 1)
        state["playerLog"] = str(self.run / "Player.log")
        state["modLog"] = str(self.game / "BepInEx/LogOutput.log")
        return state

    def run_scenario(self, scenario):
        if not isinstance(scenario, str) or scenario not in (*SCENARIOS, "all"):
            raise ValueError("Unknown scenario. Use tools/list to see the available tests.")
        state = self.wait_for_phase("ready")
        if state["phase"] != "ready":
            return {"passed": False, "error": "The background game is not ready.", "game": state}

        if scenario != "all":
            return self.run_one(scenario)
        results = [self.run_one(name) for name in SCENARIOS]
        return {"passed": all(result.get("passed") is True for result in results), "results": results}

    def run_coop(self, seed=None, mode="targeted", graphics=False):
        if mode not in ("targeted", "native", "restart"):
            raise ValueError("Unknown co-op test mode.")
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as address:
            address.bind(("127.0.0.1", 0))
            port = address.getsockname()[1]
        host, guest = TestGame(), TestGame()
        try:
            host.start_game(seed, graphics=graphics, coop_role="host", coop_port=port)
            listener = host.wait_for_phase("listening", "ready")
            if listener["phase"] not in ("listening", "ready"):
                return {"passed": False, "error": "The loopback host did not start.", "host": listener}
            guest.start_game(seed, coop_role="guest", coop_port=port)
            client = guest.wait_for_phase("ready")
            server = host.game_status()
            if client["phase"] == "ready":
                server = host.wait_for_phase("ready")
            connected = (client["phase"] == server["phase"] == "ready"
                         and client["playerId"] != server["playerId"]
                         and client["remoteId"] == server["playerId"]
                         and server["remoteId"] == client["playerId"])
            report = {"passed": False, "address": f"127.0.0.1:{port}", "host": server, "guest": client}
            if not connected:
                return report
            if mode == "targeted":
                self.test_targeted_aid(host, guest, report)
                return report
            if mode == "restart":
                self.test_restart_aid(host, guest, report)
                return report
            for label, preparation in (("baseline", "coop_prepare"), ("suppressed", "coop_prepare_drop")):
                before = self.prepare_coop_case(host, guest, guest, preparation, report)
                if not before.get("passed"):
                    return report
                treatment = host.run_one("coop_heal")
                after = guest.run_one("coop_observe")
                report[label] = {"before": before, "medic": treatment, "patient": after}
                if not (before.get("bleeding") and treatment.get("passed") and after.get("applications") == 1
                        and after.get("bleeding") is (label == "suppressed")):
                    return report
            before = self.prepare_coop_case(host, guest, guest, "coop_prepare_disconnect", report)
            if not before.get("passed"):
                return report
            treatment = host.run_one("coop_heal")
            disconnected = guest.wait_for_phase("disconnected", timeout=5)
            report["disconnect"] = {"before": before, "medic": treatment, "guestPhase": disconnected["phase"]}
            report["passed"] = (before.get("bleeding") is True and disconnected["phase"] == "disconnected"
                                and treatment.get("before") == treatment.get("after")
                                and treatment.get("escrowReleased") is True and treatment.get("peers") == 0)
            return report
        finally:
            try:
                guest.close()
            finally:
                host.close()

    @staticmethod
    def prepare_coop_case(host, guest, patient, scenario, report):
        if not TestGame.wait_for_peers(host, guest, report):
            return {"passed": False}
        result = patient.run_one(scenario)
        if not result.get("passed"):
            report["preparationFailure"] = result
            return result
        if not TestGame.wait_for_peers(host, guest, report):
            return {"passed": False}
        return result

    @staticmethod
    def wait_for_peers(host, guest, report, timeout=20):
        deadline = time.monotonic() + timeout
        while True:
            states = {side: peer.run_one("coop_readiness") for side, peer in (("host", host), ("guest", guest))}
            if all(state.get("passed") is True for state in states.values()):
                return True
            if time.monotonic() >= deadline:
                report["readinessFailure"] = states
                return False
            time.sleep(0.25)

    @staticmethod
    def test_restart_aid(host, guest, report):
        before = TestGame.prepare_coop_case(host, guest, host, "target_prepare_restart_medkit", report)
        if not before.get("passed"):
            return
        escrow = guest.run_one("target_restart_medkit")
        deadline = time.monotonic() + 20
        while True:
            applied = host.run_one("target_observe")
            if applied.get("droppedReceipts", 0) >= 1 or time.monotonic() >= deadline or not escrow.get("passed"):
                break
            time.sleep(.25)
        report["beforeRestart"] = {"patient": before, "medic": escrow, "applied": applied}
        if not (before.get("passed") and escrow.get("passed") and escrow.get("pending") and
                applied.get("treatments") == 1 and applied.get("droppedReceipts", 0) >= 1):
            return
        # Kill both processes after the mod commits, then reopen the actual native saves.
        # Restart the host first so the guest's retry can resolve against its receipt.
        if guest.process.poll() is None:
            guest.process.terminate()
            guest.process.wait(timeout=5)
        host.restart_game()
        listener = host.wait_for_phase("listening", "ready")
        if listener["phase"] not in ("listening", "ready"):
            report["restartError"] = listener
            return
        guest.restart_game()
        client = guest.wait_for_phase("ready")
        server = host.wait_for_phase("ready")
        report["restartedHost"], report["restartedGuest"] = server, client
        if client["phase"] != "ready" or server["phase"] != "ready":
            return
        deadline = time.monotonic() + 10
        while True:
            medic = guest.run_one(f"target_resume_observe {escrow['serial']} {escrow['otherSerial']}")
            if medic.get("passed") or time.monotonic() >= deadline:
                break
            time.sleep(.25)
        patient = host.run_one("target_observe")
        report["afterRestart"] = {"medic": medic, "patient": patient}
        report["passed"] = (medic.get("passed") is True and medic.get("character") == escrow.get("character") and
                            patient.get("character") == applied.get("character") and patient.get("treatments") == 0 and
                            patient.get("hp", 0) >= before.get("maxHp", 1) - .1)

    @staticmethod
    def test_targeted_aid(host, guest, report):
        def valid(name, before, medic, patient):
            if not (before.get("passed") and medic.get("passed") and patient.get("passed") and
                    (name == "blood" or patient.get("leftBleeding"))):
                return False
            count_change = medic["beforeCount"] - medic["count"]
            applications = patient["treatments"]
            if name == "cancel":
                return count_change == applications == 0 and patient["heavy"]
            if name == "closed":
                return count_change == applications == 0 and not patient["heavy"]
            if applications != 1:
                return False
            if name in ("medkit", "reuse_medkit"):
                return (count_change == 0 and
                        medic["remaining"] == medic["beforePoints"] - math.ceil(before["maxHp"] - before["hp"])
                         and medic["other"] == medic["otherBefore"]
                         and patient["droppedReceipts"] == (1 if name == "medkit" else 0)
                        and patient["hp"] >= patient["maxHp"] - 0.1)
            return count_change == 1 and {
                "dressing": not patient["heavy"],
                "splint": not patient["fracture"],
                "bandage": patient["bandage"] is not None,
                "blood": patient["blood"] > before["blood"] + 500,
            }[name]

        cases = (("dressing", host, guest), ("medkit", guest, host), ("reuse_medkit", guest, host), ("cancel", host, guest),
                 ("closed", host, guest), ("splint", host, guest), ("bandage", guest, host), ("blood", host, guest))
        report["foreignEscrow"] = {"host": host.run_one("target_foreign_reservation"),
                                   "guest": guest.run_one("target_foreign_reservation")}
        if not all(result.get("passed") for result in report["foreignEscrow"].values()):
            return
        for name, medic, patient in cases:
            before = TestGame.prepare_coop_case(host, guest, patient, f"target_prepare_{name}", report)
            if not before.get("passed"):
                return
            outcome = medic.run_one(f"target_{name}")
            after = patient.run_one("target_observe")
            report[name] = {"before": before, "medic": outcome, "patient": after}
            if not valid(name, before, outcome, after):
                return
        report["foreignRetained"] = {"host": host.run_one("target_foreign_status"),
                                     "guest": guest.run_one("target_foreign_status")}
        if not all(result.get("passed") for result in report["foreignRetained"].values()):
            return
        report["foreignAck"] = {"host": host.run_one("target_foreign_ack"), "guest": guest.run_one("target_foreign_ack")}
        if not all(result.get("passed") for result in report["foreignAck"].values()):
            return
        deadline = time.monotonic() + 8
        while True:
            report["foreignRefunded"] = {"host": host.run_one("target_foreign_refunded"),
                                         "guest": guest.run_one("target_foreign_refunded")}
            if all(result.get("passed") for result in report["foreignRefunded"].values()):
                break
            if time.monotonic() >= deadline:
                return
            time.sleep(.25)
        report["passed"] = True

    def wait_for_phase(self, *phases, timeout=None):
        # Startup can regenerate interop. Give world loading its own budget so
        # a cold loader does not consume the entire connection timeout.
        deadline = time.monotonic() + (self.startup_timeout if timeout is None else timeout)
        loading_world = False
        while True:
            state = self.game_status()
            if state["phase"] in (*phases, "failed", "exited", "stopped"):
                return state
            if timeout is None and not loading_world and state["phase"] in ("loading", "connecting", "listening"):
                loading_world = True
                deadline = time.monotonic() + self.world_timeout
            if time.monotonic() >= deadline:
                return {**state, "waitTimedOut": True, "waitingFor": list(phases),
                        "timeoutStage": "world" if loading_world else "startup"}
            time.sleep(0.2)

    def run_one(self, scenario):
        request = self.run / "request.json"
        if request.exists():
            return {"scenario": scenario, "passed": False, "error": "A game test request is still pending."}
        request_id = uuid.uuid4().hex
        temp = request.with_suffix(".tmp")
        response = self.run / f"{request_id}.json"
        temp.write_text(json.dumps({"id": request_id, "scenario": scenario}), encoding="utf-8")
        temp.replace(request)
        deadline = time.monotonic() + (30 if scenario == "target_restart_medkit" else 20)
        while time.monotonic() < deadline and self.process.poll() is None:
            if response.is_file():
                result = json.loads(response.read_text(encoding="utf-8"))
                result.setdefault("scenario", scenario)
                screenshot = self.run / f"{scenario}-health.png"
                if screenshot.is_file():
                    result["screenshot"] = str(screenshot)
                return result
            time.sleep(0.1)
        return {"scenario": scenario, "passed": False, "error": "No result from ZED ZONE.", "game": self.game_status()}

    def stop_game(self):
        if self.process is not None and self.process.poll() is None:
            (self.run / "stop").touch()
            try:
                self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.process.terminate()
                self.process.wait(timeout=5)
        return self.game_status()

    def close(self):
        self.stop_game()
        if self.game is None:
            return
        # Remove only the disposable installation. Keep the per-run JSON and logs.
        if self.run is not None:
            mod_log = self.game / "BepInEx/LogOutput.log"
            if mod_log.is_file():
                shutil.copy2(mod_log, self.run / "BepInEx.log")
        if self.game.is_dir() and self.game.resolve() == self.root / "game":
            shutil.rmtree(self.game)


def dispatch(game, method, params):
    if method == "initialize":
        requested = params.get("protocolVersion")
        return {"protocolVersion": requested if requested in PROTOCOLS else PROTOCOLS[0],
                "capabilities": {"tools": {}}, "serverInfo": {"name": "zedzone-tests", "version": "1.0.0"}}
    if method == "ping":
        return {}
    if method == "tools/list":
        return {"tools": TOOLS}
    if method == "tools/call":
        name = params.get("name")
        if name not in {tool["name"] for tool in TOOLS}:
            raise LookupError("Unknown tool.")
        try:
            data = getattr(game, name)(**params.get("arguments", {}))
        except (OSError, RuntimeError, ValueError, TypeError, subprocess.TimeoutExpired) as error:
            data = {"error": str(error), "passed": False}
        return {"content": [{"type": "text", "text": json.dumps(data, ensure_ascii=False)}],
                "structuredContent": data, "isError": data.get("passed") is False}
    raise LookupError("Unknown method.")


def serve():
    game = TestGame()
    try:
        for line in sys.stdin.buffer:
            message_id = None
            try:
                message = json.loads(line)
                if not isinstance(message, dict) or message.get("jsonrpc") != "2.0" or not isinstance(message.get("method"), str):
                    raise TypeError("Invalid JSON-RPC request.")
                if "id" not in message:
                    continue
                message_id = message["id"]
                result = dispatch(game, message["method"], message.get("params", {}))
                reply = {"result": result}
            except json.JSONDecodeError:
                reply = {"error": {"code": -32700, "message": "Invalid JSON."}}
            except LookupError as error:
                reply = {"error": {"code": -32601, "message": str(error)}}
            except (TypeError, AttributeError) as error:
                reply = {"error": {"code": -32600, "message": str(error)}}
            data = json.dumps({"jsonrpc": "2.0", "id": message_id, **reply}, ensure_ascii=False)
            sys.stdout.buffer.write(data.encode("utf-8") + b"\n")
            sys.stdout.buffer.flush()
    finally:
        game.close()


if __name__ == "__main__":
    serve()
