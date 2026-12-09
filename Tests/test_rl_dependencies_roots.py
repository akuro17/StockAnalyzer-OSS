import sys
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "StockAnalyzer.Python" / "training"))
import rl_dependencies  # noqa: E402


class RlDependenciesExecutionRootsTests(unittest.TestCase):
    def test_execution_roots_skips_base_prefix_when_in_virtualenv(self):
        with patch.object(sys, "prefix", str(ROOT / "venv_fake")), \
             patch.object(sys, "base_prefix", str(ROOT / "usr_fake")):
            roots = rl_dependencies.execution_roots()
            self.assertEqual(len(roots), 2)
            self.assertIn(Path(sys.prefix).resolve(), roots)
            self.assertNotIn(Path(sys.base_prefix).resolve(), roots)

    def test_execution_roots_keeps_prefix_when_not_in_virtualenv(self):
        same = str(ROOT)
        with patch.object(sys, "prefix", same), \
             patch.object(sys, "base_prefix", same):
            roots = rl_dependencies.execution_roots()
            self.assertIn(Path(same).resolve(), roots)


if __name__ == "__main__":
    unittest.main()
