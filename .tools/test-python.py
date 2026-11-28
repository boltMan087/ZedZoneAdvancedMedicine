import sys
from pathlib import Path
import unittest

suite = unittest.defaultTestLoader.discover(str(Path(__file__).resolve().parents[1] / "tests"), "test_*.py")
result = unittest.TextTestRunner(stream=sys.stdout, verbosity=1).run(suite)
sys.exit(0 if result.wasSuccessful() and result.testsRun > 0 else 1)
