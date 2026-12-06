"""Unit tests for tools/copy_to_stockanalyzer_drive.py provenance, sync logic, and atomic export."""

import contextlib
import io
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TOOLS_DIR = ROOT / "tools"
sys.path.insert(0, str(TOOLS_DIR))

import copy_to_stockanalyzer_drive as drive_export  # noqa: E402


def _rm_readonly(func, path, exc_info):
    os.chmod(path, stat.S_IWRITE)
    func(path)


def _git(cwd: Path, *args: str, env: dict[str, str] | None = None) -> str:
    merged_env = os.environ.copy()
    if env:
        merged_env.update(env)
    proc = subprocess.run(
        ["git", "-C", str(cwd), *args],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
        env=merged_env,
    )
    return proc.stdout.strip()


class CopyToStockAnalyzerDriveTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp_root = Path(tempfile.mkdtemp(prefix="sa_drive_test_"))

    def tearDown(self) -> None:
        if self._tmp_root.exists():
            shutil.rmtree(self._tmp_root, onexc=_rm_readonly)

    def _init_git_repo(self, path: Path) -> None:
        path.mkdir(parents=True, exist_ok=True)
        _git(path, "init")
        _git(path, "config", "user.email", "test@example.com")
        _git(path, "config", "user.name", "Test User")

    def test_target_files_manifest_has_33_existing_entries(self) -> None:
        self.assertEqual(33, len(drive_export.TARGET_FILES))
        self.assertIn("CHANGELOG.md", drive_export.TARGET_FILES)
        eval_rel = os.path.join("docs", "MCP", "tools", "sa_evaluate_expressions.md")
        self.assertIn(eval_rel, drive_export.TARGET_FILES)
        for rel_src in drive_export.TARGET_FILES:
            self.assertTrue(
                (ROOT / rel_src).is_file(),
                f"Manifest source missing in repository: {rel_src}",
            )

    def test_read_api_spec_version_supports_unquoted_and_quoted_yaml(self) -> None:
        repo = self._tmp_root / "yaml_repo"
        spec_dir = repo / "docs" / "ja"
        spec_dir.mkdir(parents=True, exist_ok=True)
        spec_file = spec_dir / "API_SPECIFICATION.md"

        spec_file.write_text("- subject: Version\n  value: v4.5.0\n", encoding="utf-8")
        self.assertEqual("v4.5.0", drive_export._read_api_spec_version(str(repo)))

        spec_file.write_text("- subject: Version\n  value: 'v4.5.1'\n", encoding="utf-8")
        self.assertEqual("v4.5.1", drive_export._read_api_spec_version(str(repo)))

        spec_file.write_text('- subject: Version\n  value: "v4.5.2"\n', encoding="utf-8")
        self.assertEqual("v4.5.2", drive_export._read_api_spec_version(str(repo)))

        self.assertEqual(
            "unknown",
            drive_export._read_api_spec_version(str(self._tmp_root / "missing")),
        )

    def test_collect_snapshot_metadata_all_branches_and_short_sha_marker(self) -> None:
        repo = self._tmp_root / "repo"
        oss = self._tmp_root / "oss"
        non_git = self._tmp_root / "non_git"
        non_git.mkdir(parents=True, exist_ok=True)

        self._init_git_repo(repo)
        spec = repo / "docs" / "ja" / "API_SPECIFICATION.md"
        spec.parent.mkdir(parents=True, exist_ok=True)
        spec.write_text("- subject: Version\n  value: 'v4.5.0'\n", encoding="utf-8")
        _git(repo, "add", ".")
        _git(repo, "commit", "-m", "c1")
        c1 = _git(repo, "rev-parse", "HEAD")

        spec.write_text('- subject: Version\n  value: "v4.5.1"\n', encoding="utf-8")
        _git(repo, "add", ".")
        _git(repo, "commit", "-m", "c2")
        c2 = _git(repo, "rev-parse", "HEAD")

        self._init_git_repo(oss)
        (oss / "README.md").write_text("1\n", encoding="utf-8")
        _git(
            oss,
            "add",
            ".",
        )
        _git(
            oss,
            "commit",
            "-m",
            "o1",
            env={
                "GIT_COMMITTER_DATE": "2026-12-01T00:00:00Z",
                "GIT_AUTHOR_DATE": "2026-12-01T00:00:00Z",
            },
        )
        _git(oss, "tag", "v1.0.261201-1")
        (oss / "README.md").write_text("2\n", encoding="utf-8")
        _git(oss, "add", ".")
        _git(
            oss,
            "commit",
            "-m",
            "o2",
            env={
                "GIT_COMMITTER_DATE": "2026-12-05T00:00:00Z",
                "GIT_AUTHOR_DATE": "2026-12-05T00:00:00Z",
            },
        )
        _git(oss, "tag", "v1.0.261205-1")

        marker = oss / ".git" / "oss_last_source_commit"

        # 1. Synced + clean + exact OSS HEAD tag
        marker.write_text(c2 + "\n", encoding="utf-8")
        meta = drive_export.collect_snapshot_metadata(str(repo), str(oss))
        self.assertEqual("v4.5.1", meta.api_spec_version)
        self.assertFalse(meta.repo_dirty)
        self.assertEqual("clean", meta.working_tree_label)
        self.assertTrue(meta.oss_sync_state.startswith("Synced with local OSS export"))
        self.assertEqual("v1.0.261205-1", meta.oss_tag)
        self.assertEqual("exact tag on local OSS HEAD", meta.oss_tag_source)

        # 2. Abbreviated 9-char marker matching HEAD must NOT fall into Ahead!
        marker.write_text(c2[:9] + "\n", encoding="utf-8")
        meta_short = drive_export.collect_snapshot_metadata(str(repo), str(oss))
        self.assertTrue(meta_short.oss_sync_state.startswith("Synced with local OSS export"))

        # 3. Dirty working tree at base commit + --oss-tag override still reads marker
        dirty_file = repo / "dirty.txt"
        dirty_file.write_text("dirty\n", encoding="utf-8")
        meta_dirty = drive_export.collect_snapshot_metadata(
            str(repo), str(oss), oss_tag_override="v9.9.9"
        )
        self.assertTrue(meta_dirty.repo_dirty)
        self.assertEqual("dirty (total=1: staged=0, modified=0, untracked=1)", meta_dirty.working_tree_label)
        self.assertIsNotNone(meta_dirty.dirty_status)
        self.assertEqual(("?? dirty.txt",), meta_dirty.dirty_status.display_paths)
        self.assertIn("working tree dirty/unknown", meta_dirty.oss_sync_state)
        self.assertEqual("v9.9.9", meta_dirty.oss_tag)
        self.assertEqual("specified via --oss-tag", meta_dirty.oss_tag_source)
        dirty_file.unlink()

        # 4. Ahead + untagged OSS HEAD fallback takes single latest tag
        (oss / "README.md").write_text("3\n", encoding="utf-8")
        _git(oss, "add", ".")
        _git(
            oss,
            "commit",
            "-m",
            "o3",
            env={
                "GIT_COMMITTER_DATE": "2026-12-06T00:00:00Z",
                "GIT_AUTHOR_DATE": "2026-12-06T00:00:00Z",
            },
        )
        marker.write_text(c1, encoding="utf-8")
        meta_ahead = drive_export.collect_snapshot_metadata(str(repo), str(oss))
        self.assertTrue(
            meta_ahead.oss_sync_state.startswith(f"Ahead of local OSS export ({c1[:9]}")
        )
        self.assertEqual("v1.0.261205-1", meta_ahead.oss_tag)
        self.assertEqual("latest local tag; local OSS HEAD untagged", meta_ahead.oss_tag_source)

        # 5. Behind / detached HEAD
        _git(repo, "checkout", c1)
        marker.write_text(c2, encoding="utf-8")
        meta_behind = drive_export.collect_snapshot_metadata(str(repo), str(oss))
        self.assertEqual("detached", meta_behind.repo_branch)
        self.assertEqual("v4.5.0", meta_behind.api_spec_version)
        self.assertEqual(
            f"Behind or diverged from local OSS export ({c2[:9]})",
            meta_behind.oss_sync_state,
        )

        # 6. Unknown marker commit SHA -> Divergence unknown
        marker.write_text("deadbeef" * 5, encoding="utf-8")
        meta_div = drive_export.collect_snapshot_metadata(str(repo), str(oss))
        self.assertTrue(
            meta_div.oss_sync_state.startswith("Divergence unknown vs local OSS export")
        )

        # 7. Missing marker + missing OSS dir -> Local development snapshot
        meta_no_oss = drive_export.collect_snapshot_metadata(
            str(repo), str(self._tmp_root / "missing_oss"), oss_tag_override="v1.0.261205-1"
        )
        self.assertTrue(
            meta_no_oss.oss_sync_state.startswith("Local development snapshot")
        )
        self.assertEqual("v1.0.261205-1", meta_no_oss.oss_tag)

        # 8. Git unavailable -> Unknown
        meta_unknown = drive_export.collect_snapshot_metadata(str(non_git), str(oss))
        self.assertEqual("Unknown (git unavailable)", meta_unknown.oss_sync_state)
        self.assertEqual("unknown", meta_unknown.working_tree_label)

    def test_generate_index_markdown_writes_bom_free_utf8_lf_atomically(self) -> None:
        out_dir = self._tmp_root / "index_out"
        out_dir.mkdir(parents=True, exist_ok=True)
        meta = drive_export.SnapshotMetadata(
            repo_commit_short="abc1234",
            repo_commit_full="a" * 40,
            repo_branch="main",
            repo_dirty=False,
            api_spec_version="v4.5.0",
            exported_at_utc="2026-12-06T00:00:00Z",
            oss_tag="v1.0.261205-1",
            oss_tag_source="specified via --oss-tag",
            oss_marker_sha=None,
            oss_sync_state="Local development snapshot (no local OSS export marker; GitHub release tags may differ)",
        )
        drive_export.generate_index_markdown(str(out_dir), meta)

        index_path = out_dir / "INDEX.md"
        raw = index_path.read_bytes()
        self.assertFalse(raw.startswith(b"\xef\xbb\xbf"))
        self.assertNotIn(b"\r\n", raw)
        text = raw.decode("utf-8")
        self.assertIn("## 0.", text)
        self.assertIn("## 5.", text)
        self.assertIn("## 6.", text)
        self.assertIn("sa_evaluate_expressions.md", text)
        self.assertIn("CHANGELOG.md", text)
        self.assertIn("v4.5.0", text)
        leftovers = [p.name for p in out_dir.iterdir() if p.name.endswith(".tmp")]
        self.assertEqual([], leftovers)

    def test_main_dry_run_and_error_exit_code(self) -> None:
        dry_target = self._tmp_root / "dry_target_missing"
        missing_oss = self._tmp_root / "missing_oss"
        stdout = io.StringIO()
        with contextlib.redirect_stdout(stdout):
            rc = drive_export.main(
                [
                    "--target-dir",
                    str(dry_target),
                    "--oss-dir",
                    str(missing_oss),
                    "--dry-run",
                ]
            )
        self.assertEqual(0, rc)
        self.assertFalse(dry_target.exists())
        self.assertIn("Total=33", stdout.getvalue())
        self.assertIn("Missing=0", stdout.getvalue())

        # Passing an existing regular file as --target-dir must fail with non-zero exit code.
        bad_target = self._tmp_root / "not_a_dir"
        bad_target.write_text("file", encoding="utf-8")
        stderr = io.StringIO()
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(stderr):
            rc_err = drive_export.main(
                [
                    "--target-dir",
                    str(bad_target),
                    "--oss-dir",
                    str(missing_oss),
                ]
            )
        self.assertEqual(1, rc_err)

    def test_env_var_defaults_override_at_runtime_and_fallback_when_unset(self) -> None:
        env_target = self._tmp_root / "env_target_missing"
        env_oss = self._tmp_root / "env_oss_missing"
        old_target = os.environ.get(drive_export._ENV_TARGET_DIR)
        old_oss = os.environ.get(drive_export._ENV_OSS_DIR)
        try:
            os.environ[drive_export._ENV_TARGET_DIR] = str(env_target)
            os.environ[drive_export._ENV_OSS_DIR] = str(env_oss)
            stdout = io.StringIO()
            with contextlib.redirect_stdout(stdout):
                rc = drive_export.main(["--dry-run"])
            self.assertEqual(0, rc)
            self.assertFalse(env_target.exists())
            out_text = stdout.getvalue()
            self.assertIn(str(env_target), out_text)
            self.assertIn(str(env_oss), out_text)

            os.environ.pop(drive_export._ENV_TARGET_DIR, None)
            os.environ.pop(drive_export._ENV_OSS_DIR, None)
            self.assertEqual(drive_export._FALLBACK_TARGET_DIR, drive_export._resolve_default_target_dir())
            self.assertEqual(drive_export._FALLBACK_OSS_DIR, drive_export._resolve_default_oss_dir())
        finally:
            if old_target is None:
                os.environ.pop(drive_export._ENV_TARGET_DIR, None)
            else:
                os.environ[drive_export._ENV_TARGET_DIR] = old_target
            if old_oss is None:
                os.environ.pop(drive_export._ENV_OSS_DIR, None)
            else:
                os.environ[drive_export._ENV_OSS_DIR] = old_oss

    def test_oss_tag_priority_and_sa_oss_tag_validation(self) -> None:
        repo = self._tmp_root / "tag_repo"
        oss = self._tmp_root / "tag_oss"
        missing_oss = self._tmp_root / "tag_missing_oss"
        self._init_git_repo(repo)
        (repo / "a.txt").write_text("a\n", encoding="utf-8")
        _git(repo, "add", ".")
        _git(repo, "commit", "-m", "c1")

        self._init_git_repo(oss)
        (oss / "README.md").write_text("1\n", encoding="utf-8")
        _git(oss, "add", ".")
        _git(oss, "commit", "-m", "o1")
        _git(oss, "tag", "v1.0.261205-1")

        old_oss_tag = os.environ.get(drive_export._ENV_OSS_TAG)
        try:
            # 1. Local OSS real tag beats SA_OSS_TAG
            os.environ[drive_export._ENV_OSS_TAG] = "  v1.0.261201-1  "
            meta_local = drive_export.collect_snapshot_metadata(str(repo), str(oss))
            self.assertEqual("v1.0.261205-1", meta_local.oss_tag)
            self.assertEqual("exact tag on local OSS HEAD", meta_local.oss_tag_source)

            # 2. --oss-tag beats both local OSS tag and SA_OSS_TAG
            meta_cli = drive_export.collect_snapshot_metadata(
                str(repo), str(oss), oss_tag_override=" v9.9.9 "
            )
            self.assertEqual("v9.9.9", meta_cli.oss_tag)
            self.assertEqual("specified via --oss-tag", meta_cli.oss_tag_source)

            # 3. SA_OSS_TAG applies when local OSS repo is absent (trimmed) and keeps sync offline
            meta_env = drive_export.collect_snapshot_metadata(str(repo), str(missing_oss))
            self.assertEqual("v1.0.261201-1", meta_env.oss_tag)
            self.assertEqual("env SA_OSS_TAG", meta_env.oss_tag_source)
            self.assertTrue(meta_env.oss_sync_state.startswith("Local development snapshot"))

            # 4. Empty or newline SA_OSS_TAG is ignored
            for bad_val in ("", "   ", "v1.0.261201-1\nv2", "v1.0.261201-1\rv2"):
                os.environ[drive_export._ENV_OSS_TAG] = bad_val
                meta_bad = drive_export.collect_snapshot_metadata(str(repo), str(missing_oss))
                self.assertEqual("unavailable", meta_bad.oss_tag)
                self.assertEqual("local OSS export directory not present", meta_bad.oss_tag_source)
        finally:
            if old_oss_tag is None:
                os.environ.pop(drive_export._ENV_OSS_TAG, None)
            else:
                os.environ[drive_export._ENV_OSS_TAG] = old_oss_tag

    def test_parse_porcelain_z_edge_cases_priority_and_20_item_cap(self) -> None:
        # Build > 20 entries:
        # - 18 untracked files (tier 2)
        # - 2 tracked files (leading space M + 2-token R rename) + 1 unmerged UU with space (tier 1)
        # - 2 Drive targets: MM docs/ja/API_SPECIFICATION.md + ?? CHANGELOG.md (tier 0)
        tokens = [
            " M z_first.cs",  # leading space must stay intact on token 0
            "MM docs/ja/API_SPECIFICATION.md",
            "R  new_file.py",
            "old_file.py",  # consumed as old_path, must not become phantom entry
            "UU conflict file.cs",
            "?? CHANGELOG.md",
        ]
        for idx in range(18):
            tokens.append(f"?? untracked_{idx:02d}.txt")

        raw_z = "\0".join(tokens) + "\0"
        ds = drive_export._parse_porcelain_z(raw_z)

        # Total = 5 non-loop entries (z_first, API_SPEC, new_file<-old_file, conflict file, CHANGELOG) + 18 = 23
        self.assertEqual(23, ds.total)
        # Non-unmerged/untracked tracked entries: z_first (M), API_SPEC (MM), new_file (R)
        # staged = API_SPEC (1) + new_file (1) = 2; modified = z_first (1) + API_SPEC (1) = 2
        self.assertEqual(2, ds.staged)
        self.assertEqual(2, ds.modified)
        self.assertEqual(1, ds.unmerged)
        self.assertEqual(19, ds.untracked)  # CHANGELOG.md + 18 untracked_xx.txt
        self.assertEqual(20, len(ds.display_paths))
        self.assertEqual(3, ds.truncated_count)

        # Tier 0: Drive targets first (alphabetical: CHANGELOG.md, docs/ja/API_SPECIFICATION.md)
        self.assertEqual("?? CHANGELOG.md", ds.display_paths[0])
        self.assertEqual("MM docs/ja/API_SPECIFICATION.md", ds.display_paths[1])
        # Tier 1: non-Drive tracked & unmerged next (alphabetical: conflict file.cs, new_file.py, z_first.cs)
        self.assertEqual("UU conflict file.cs", ds.display_paths[2])
        self.assertEqual("R new_file.py <- old_file.py", ds.display_paths[3])
        self.assertEqual("M z_first.cs", ds.display_paths[4])
        # Tier 2: untracked_00..untracked_14 fill remaining 15 slots; no phantom "old_file.py"
        self.assertEqual("?? untracked_00.txt", ds.display_paths[5])
        self.assertEqual("?? untracked_14.txt", ds.display_paths[19])
        self.assertFalse(any("old_file.py" == p.split(" ", 1)[1] for p in ds.display_paths))

    def test_generate_index_markdown_dirty_paths_and_clarity_notices(self) -> None:
        out_dir = self._tmp_root / "dirty_index_out"
        out_dir.mkdir(parents=True, exist_ok=True)
        dirty_status = drive_export.DirtyStatus(
            total=22,
            staged=1,
            modified=2,
            untracked=19,
            unmerged=0,
            display_paths=tuple(
                ["M docs/ja/API_SPECIFICATION.md", "A a.cs"]
                + [f"?? u_{i:02d}.txt" for i in range(18)]
            ),
            truncated_count=2,
        )
        meta = drive_export.SnapshotMetadata(
            repo_commit_short="abc1234",
            repo_commit_full="a" * 40,
            repo_branch="main",
            repo_dirty=True,
            api_spec_version="v4.5.0",
            exported_at_utc="2026-12-06T00:00:00Z",
            oss_tag="unavailable",
            oss_tag_source="local OSS export directory not present",
            oss_marker_sha=None,
            oss_sync_state="Local development snapshot (no local OSS export marker; GitHub release tags may differ)",
            dirty_status=dirty_status,
        )
        custom_oss = self._tmp_root / "custom_oss_dir"
        drive_export.generate_index_markdown(str(out_dir), meta, oss_dir=str(custom_oss))
        text = (out_dir / "INDEX.md").read_text(encoding="utf-8")

        self.assertIn("33", text)
        self.assertIn("34", text)
        self.assertIn("dirty (total=22: staged=1, modified=2, untracked=19)", text)
        self.assertIn("`M docs/ja/API_SPECIFICATION.md`", text)
        self.assertIn("`... (+2 more)`", text)
        self.assertIn("StockAnalyzer-OSS", text)
        self.assertIn("SA_OSS_TAG", text)
        self.assertIn(str(custom_oss), text)
        self.assertIn("## [Unreleased]", text)
        self.assertIn(".github/workflows/publish-release.yml", text)

        # Backtick-containing path uses double-backtick Markdown inline code escaping
        bt_status = drive_export.DirtyStatus(
            total=1,
            staged=0,
            modified=1,
            untracked=0,
            unmerged=0,
            display_paths=("M file`with`ticks.txt",),
            truncated_count=0,
        )
        self.assertEqual("`` M file`with`ticks.txt ``", bt_status.format_paths(quote=True))
        self.assertEqual("M file`with`ticks.txt", bt_status.format_paths(quote=False))


if __name__ == "__main__":
    unittest.main()
