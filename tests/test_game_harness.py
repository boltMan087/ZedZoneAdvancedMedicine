"""Deterministic readiness regressions; no game processes or user data."""
import importlib.util
from pathlib import Path
import unittest
import sys
from unittest.mock import Mock, patch

spec = importlib.util.spec_from_file_location("game_harness", Path(__file__).resolve().parents[1] / ".tools/game-test-mcp.py")
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


class ReadinessTests(unittest.TestCase):
    def wait(self, state, *, startup=180, world=120, explicit=None):
        now = [0.0]
        game = bridge.TestGame(startup_timeout=startup, world_timeout=world)
        game.game_status = lambda: {"phase": state(now[0])}
        def advance(seconds):
            now[0] += seconds
        with patch.object(bridge.time, "monotonic", side_effect=lambda: now[0]), patch.object(bridge.time, "sleep", side_effect=advance):
            result = game.wait_for_phase("ready", timeout=explicit)
        return result, now[0]

    def test_cold_start_and_world_have_separate_budgets(self):
        result, elapsed = self.wait(lambda t: "starting" if t < 170 else "loading" if t < 220 else "ready")
        self.assertEqual(result["phase"], "ready")
        self.assertGreater(elapsed, 180)

    def test_original_65_second_regression(self):
        result, _ = self.wait(lambda t: "connecting" if t < 66.5 else "ready")
        self.assertEqual(result["phase"], "ready")

    def test_stuck_startup_is_bounded(self):
        result, elapsed = self.wait(lambda _: "starting", startup=10)
        self.assertTrue(result["waitTimedOut"])
        self.assertEqual(result["timeoutStage"], "startup")
        self.assertLess(elapsed, 11)

    def test_world_budget_does_not_restart_on_each_poll(self):
        result, elapsed = self.wait(lambda _: "connecting", world=8)
        self.assertEqual(result["timeoutStage"], "world")
        self.assertLess(elapsed, 9)

    def test_explicit_disconnect_timeout_is_preserved(self):
        result, elapsed = self.wait(lambda _: "connecting", explicit=5)
        self.assertTrue(result["waitTimedOut"])
        self.assertLess(elapsed, 6)

    def test_invalid_budgets_rejected(self):
        for value in (0, -1, float("nan"), float("inf"), 601):
            with self.assertRaises(ValueError):
                bridge.TestGame(startup_timeout=value)

    def test_checks_peer_readiness_on_both_sides_of_preparation(self):
        host, guest = object(), object()
        patient = Mock()
        order = []
        patient.run_one.side_effect = lambda scenario: order.append(scenario) or {"passed": True}
        with patch.object(bridge.TestGame, "wait_for_peers", side_effect=lambda *_: order.append("ready") or True):
            result = bridge.TestGame.prepare_coop_case(host, guest, patient, "prepare", {})
        self.assertTrue(result["passed"])
        self.assertEqual(order, ["ready", "prepare", "ready"])

    def test_rejects_failed_preparation_before_starting_treatment(self):
        patient = Mock()
        patient.run_one.return_value = {"passed": False, "error": "Prepared actor is unavailable"}
        report = {}
        with patch.object(bridge.TestGame, "wait_for_peers", return_value=True) as ready:
            result = bridge.TestGame.prepare_coop_case(object(), object(), patient, "prepare", report)
        self.assertFalse(result["passed"])
        self.assertEqual(report["preparationFailure"], result)
        ready.assert_called_once()


if __name__ == "__main__":
    unittest.main(testRunner=unittest.TextTestRunner(stream=sys.stdout))
