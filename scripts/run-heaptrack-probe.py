#!/usr/bin/env python3
"""Run Orson.NativeLeakProbe under heaptrack and verify native leak assertions."""

from __future__ import annotations

import argparse
from dataclasses import dataclass, field
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from typing import Iterable, Sequence

VALID_SCENARIOS = ("clean", "inner", "nodes", "transient", "rare")
DEFAULT_PROBE = "tests/Orson.NativeLeakProbe/bin/Release/net10.0/Orson.NativeLeakProbe"
DEFAULT_ARTIFACT_DIR = "TestResults/heaptrack"

HEADER_RE = re.compile(
    r"^(?P<size>-?[0-9]+(?:\.[0-9]+)?[BKMGT]?)\s+leaked over\s+(?P<calls>-?\d+)\s+calls from(?P<colon>:?)\s*$"
)
TOTAL_LEAKED_RE = re.compile(r"^total memory leaked:\s+(?P<total>\S+)", re.MULTILINE)
SUMMARY_START_RE = re.compile(r"^(?:total runtime:|calls to allocation functions:)")


class ParseError(Exception):
    """Raised when heaptrack_print output does not match the expected format."""


@dataclass(frozen=True)
class LeakEntry:
    size_text: str
    calls: int
    is_sub_backtrace: bool
    stack_lines: list[str] = field(default_factory=list)


@dataclass(frozen=True)
class LeakGroup:
    leaf: LeakEntry
    sub_backtraces: list[LeakEntry] = field(default_factory=list)


@dataclass(frozen=True)
class DiffReport:
    groups: list[LeakGroup]
    total_leaked_text: str


@dataclass(frozen=True)
class AssertionResult:
    passed: bool
    message: str


def parse_diff_report(text: str) -> DiffReport:
    """Parse heaptrack_print --print-leaks output into grouped leak entries."""
    lines = text.splitlines()

    leaks_idx: int | None = None
    for idx, line in enumerate(lines):
        if line.strip() == "MEMORY LEAKS":
            leaks_idx = idx
            break
    if leaks_idx is None:
        raise ParseError("Missing 'MEMORY LEAKS' section header.")

    footer_match = TOTAL_LEAKED_RE.search(text)
    if footer_match is None:
        raise ParseError("Missing 'total memory leaked:' footer.")
    total_leaked_text = footer_match.group("total")

    section_lines: list[str] = []
    for line in lines[leaks_idx + 1 :]:
        if SUMMARY_START_RE.match(line):
            break
        section_lines.append(line)

    entries: list[LeakEntry] = []
    current_entry: LeakEntry | None = None

    for line in section_lines:
        header_match = HEADER_RE.match(line)
        if header_match is not None:
            if current_entry is not None:
                entries.append(current_entry)
            current_entry = LeakEntry(
                size_text=header_match.group("size"),
                calls=int(header_match.group("calls")),
                is_sub_backtrace=bool(header_match.group("colon")),
                stack_lines=[],
            )
            continue

        if not line.strip():
            if current_entry is not None:
                entries.append(current_entry)
                current_entry = None
            continue

        if current_entry is not None:
            current_entry.stack_lines.append(line)

    if current_entry is not None:
        entries.append(current_entry)

    groups: list[LeakGroup] = []
    current_leaf: LeakEntry | None = None
    current_subs: list[LeakEntry] = []

    for entry in entries:
        if not entry.is_sub_backtrace:
            if current_leaf is not None:
                groups.append(LeakGroup(leaf=current_leaf, sub_backtraces=current_subs))
            current_leaf = entry
            current_subs = []
        else:
            if current_leaf is None:
                raise ParseError("Found 'from:' sub-backtrace entry before any 'from' leaf entry.")
            current_subs.append(entry)

    if current_leaf is not None:
        groups.append(LeakGroup(leaf=current_leaf, sub_backtraces=current_subs))

    return DiffReport(groups=groups, total_leaked_text=total_leaked_text)


def _lines_match_any(lines: Iterable[str], symbol_substrings: Sequence[str]) -> bool:
    return any(sub in line for line in lines for sub in symbol_substrings)


def count_leaf_calls(groups: Sequence[LeakGroup], symbol_substrings: Sequence[str]) -> int:
    """Sum leaf call counts across groups whose leaf stack lines match any substring."""
    return sum(
        group.leaf.calls
        for group in groups
        if _lines_match_any(group.leaf.stack_lines, symbol_substrings)
    )


def count_caller_calls(groups: Sequence[LeakGroup], symbol_substrings: Sequence[str]) -> int:
    """Sum sub-backtrace call counts matching any substring, capped at each group's leaf calls."""
    total = 0
    for group in groups:
        matched_subs = sum(
            sub.calls
            for sub in group.sub_backtraces
            if _lines_match_any(sub.stack_lines, symbol_substrings)
        )
        if matched_subs > 0:
            total += min(matched_subs, max(group.leaf.calls, 0))
    return total


def has_positive_symbol_leak(
    groups: Sequence[LeakGroup], symbol_substrings: Sequence[str]
) -> bool:
    """Return True if any positive-call group contains any matching symbol in leaf or callers."""
    for group in groups:
        if group.leaf.calls <= 0:
            continue
        if _lines_match_any(group.leaf.stack_lines, symbol_substrings):
            return True
        for sub in group.sub_backtraces:
            if _lines_match_any(sub.stack_lines, symbol_substrings):
                return True
    return False


def evaluate_scenario(
    scenario: str, report: DiffReport, n1: int, n2: int
) -> AssertionResult:
    """Evaluate scenario-specific leak assertions against a parsed DiffReport."""
    delta_n = n2 - n1
    groups = report.groups

    if scenario == "clean":
        leaked = has_positive_symbol_leak(groups, ("libalpm.so", "alpm_", "__strdup"))
        if leaked:
            return AssertionResult(
                passed=False,
                message="clean: expected no positive-call leak matching libalpm.so, alpm_, or __strdup, but found one.",
            )
        return AssertionResult(
            passed=True,
            message="clean: no positive-call leaks matching libalpm.so, alpm_, or __strdup.",
        )

    if scenario == "inner":
        expected = 3 * delta_n
        actual = count_leaf_calls(groups, ("__strdup", "strdup"))
        passed = actual == expected
        return AssertionResult(
            passed=passed,
            message=f"inner: expected __strdup/strdup leaf calls == {expected}, actual == {actual}.",
        )

    if scenario == "nodes":
        expected = 3 * delta_n
        actual = count_caller_calls(groups, ("alpm_list_add",))
        if actual == 0:
            actual = count_leaf_calls(groups, ("alpm_list_add",))
        passed = actual == expected
        return AssertionResult(
            passed=passed,
            message=f"nodes: expected alpm_list_add calls == {expected}, actual == {actual}.",
        )

    if scenario == "transient":
        expected = 3 * delta_n
        filtered_groups = [
            group
            for group in groups
            if _lines_match_any(group.leaf.stack_lines, ("in ??", "malloc", "calloc"))
            and not _lines_match_any(group.leaf.stack_lines, ("libalpm.so", "alpm_", "__strdup"))
            and not any(
                _lines_match_any(sub.stack_lines, ("libalpm.so", "alpm_", "__strdup"))
                for sub in group.sub_backtraces
            )
            and (
                _lines_match_any(group.leaf.stack_lines, ("malloc", "calloc"))
                or any(
                    _lines_match_any(
                        sub.stack_lines,
                        ("coreclr_execute_assembly", "libcoreclr.so", "NativeMemory.Alloc"),
                    )
                    for sub in group.sub_backtraces
                )
            )
        ]
        actual = count_leaf_calls(filtered_groups, ("in ??", "malloc", "calloc"))
        passed = actual == expected
        return AssertionResult(
            passed=passed,
            message=f"transient: expected NativeMemory.Alloc leaf calls == {expected}, actual == {actual}.",
        )

    if scenario == "rare":
        expected = (n2 // 500) - (n1 // 500)
        actual = count_leaf_calls(groups, ("__strdup", "strdup"))
        passed = actual == expected
        return AssertionResult(
            passed=passed,
            message=f"rare: expected __strdup/strdup leaf calls == {expected}, actual == {actual}.",
        )

    raise ValueError(f"Unknown scenario: {scenario}")


def _copy_artifacts(tmp_dir: Path, artifact_dir: Path) -> None:
    artifact_dir.mkdir(parents=True, exist_ok=True)
    for pattern in ("*.zst", "*_diff.txt"):
        for src in tmp_dir.glob(pattern):
            shutil.copy2(src, artifact_dir / src.name)


def _check_tools() -> None:
    for tool in ("heaptrack", "heaptrack_print"):
        if shutil.which(tool) is None:
            raise RuntimeError(f"Required tool '{tool}' was not found on PATH.")


def _run_scenario(
    scenario: str,
    probe: Path,
    n1: int,
    n2: int,
    tmp_dir: Path,
    env: dict[str, str],
) -> AssertionResult:
    out_n1 = tmp_dir / f"heaptrack_{scenario}_n1"
    out_n2 = tmp_dir / f"heaptrack_{scenario}_n2"
    zst_n1 = tmp_dir / f"heaptrack_{scenario}_n1.zst"
    zst_n2 = tmp_dir / f"heaptrack_{scenario}_n2.zst"
    diff_path = tmp_dir / f"{scenario}_diff.txt"

    for label, out_base, n_val in (("n1", out_n1, n1), ("n2", out_n2, n2)):
        cmd = [
            "heaptrack",
            "--record-only",
            "-o",
            str(out_base),
            str(probe),
            scenario,
            str(n_val),
        ]
        proc = subprocess.run(cmd, env=env, capture_output=True, text=True, check=False)
        if proc.returncode != 0:
            raise RuntimeError(
                f"heaptrack record ({scenario} {label}={n_val}) failed with exit code {proc.returncode}.\n"
                f"stdout: {proc.stdout}\nstderr: {proc.stderr}"
            )

    if not zst_n1.is_file() or not zst_n2.is_file():
        raise RuntimeError(
            f"Expected heaptrack output files '{zst_n1}' and '{zst_n2}' were not created."
        )

    diff_cmd = [
        "heaptrack_print",
        "-f",
        str(zst_n2),
        "-d",
        str(zst_n1),
        "--print-leaks",
        "--print-peaks=0",
        "--print-allocators=0",
        "--print-temporary=0",
        "--peak-limit=100",
        "--sub-peak-limit=10",
    ]
    diff_proc = subprocess.run(diff_cmd, capture_output=True, text=True, check=False)
    diff_path.write_text(diff_proc.stdout, encoding="utf-8")
    if diff_proc.returncode != 0:
        raise RuntimeError(
            f"heaptrack_print diff ({scenario}) failed with exit code {diff_proc.returncode}.\n"
            f"stderr: {diff_proc.stderr}"
        )

    report = parse_diff_report(diff_proc.stdout)
    return evaluate_scenario(scenario, report, n1, n2)


def _parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Run Orson.NativeLeakProbe under heaptrack and verify native leak assertions."
    )
    parser.add_argument(
        "--probe",
        type=Path,
        default=Path(DEFAULT_PROBE),
        help=f"Path to Orson.NativeLeakProbe executable (default: {DEFAULT_PROBE})",
    )
    parser.add_argument(
        "--n1",
        type=int,
        default=1000,
        help="Low iteration count (default: 1000, must be > 0)",
    )
    parser.add_argument(
        "--n2",
        type=int,
        default=10000,
        help="High iteration count (default: 10000, must be > n1)",
    )
    parser.add_argument(
        "--scenarios",
        default=",".join(VALID_SCENARIOS),
        help="Comma-separated list of scenarios (default: clean,inner,nodes,transient,rare)",
    )
    parser.add_argument(
        "--artifact-dir",
        type=Path,
        default=Path(DEFAULT_ARTIFACT_DIR),
        help=f"Directory to store .zst and _diff.txt artifacts (default: {DEFAULT_ARTIFACT_DIR})",
    )
    parser.add_argument(
        "--keep-artifacts",
        action="store_true",
        help="Retain .zst and _diff.txt artifacts even when all scenarios pass",
    )
    args = parser.parse_args(argv)

    if args.n1 <= 0:
        parser.error("--n1 must be > 0")
    if args.n2 <= args.n1:
        parser.error("--n2 must be > --n1")

    scenarios = [s.strip() for s in args.scenarios.split(",") if s.strip()]
    if not scenarios:
        parser.error("--scenarios must not be empty")
    unknown = [s for s in scenarios if s not in VALID_SCENARIOS]
    if unknown:
        parser.error(f"Unknown scenario(s): {', '.join(unknown)}")
    args.scenarios_list = scenarios

    return args


def main(argv: Sequence[str] | None = None) -> int:
    args = _parse_args(argv)

    if not args.probe.is_file():
        print(f"ERROR: Probe executable not found at '{args.probe}'.", file=sys.stderr)
        return 1

    try:
        _check_tools()
    except RuntimeError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1

    env = os.environ.copy()
    env["DOTNET_TieredCompilation"] = "0"

    all_passed = True
    with tempfile.TemporaryDirectory(prefix="orson-heaptrack-") as tmp_str:
        tmp_dir = Path(tmp_str)
        try:
            for scenario in args.scenarios_list:
                result = _run_scenario(scenario, args.probe, args.n1, args.n2, tmp_dir, env)
                if result.passed:
                    print(f"[PASS] {result.message}")
                else:
                    print(f"[FAIL] {result.message}", file=sys.stderr)
                    all_passed = False
        except (RuntimeError, ParseError) as exc:
            print(f"[ERROR] {exc}", file=sys.stderr)
            _copy_artifacts(tmp_dir, args.artifact_dir)
            return 1

        if not all_passed or args.keep_artifacts:
            _copy_artifacts(tmp_dir, args.artifact_dir)

    return 0 if all_passed else 1


if __name__ == "__main__":
    sys.exit(main())
