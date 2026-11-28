#!/usr/bin/env python3
"""Run the available native CLI over machine-readable experiment configurations."""

import argparse
import csv
import json
import platform
import shutil
import subprocess
import tempfile
from datetime import datetime, timezone
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("config", type=Path)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--metadata-output", type=Path)
    args = parser.parse_args()
    config = json.loads(args.config.read_text())
    backend = config.get("backend", "cpu_reference")
    if backend not in {"cpu_reference", "cuda"}:
        raise SystemExit(f"unsupported backend: {backend}")
    rows = []
    for count in config["agent_counts"]:
        with tempfile.NamedTemporaryFile(suffix=".csv") as temp:
            command = [str(args.executable), "--scene", config["scene"], "--agents", str(count),
                       "--warmup", str(config["warmup_steps"]), "--samples",
                       str(config["measured_steps"]), "--seeds",
                       ",".join(str(seed) for seed in config["seeds"]), "--csv", temp.name]
            if backend == "cpu_reference":
                command.insert(1, "--benchmark")
            subprocess.run(command, check=True)
            with open(temp.name, newline="") as stream:
                rows.extend(csv.DictReader(stream))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)
    metadata_path = args.metadata_output or args.output.with_suffix(".metadata.json")

    def command_version(command: str, flag: str) -> str | None:
        executable = shutil.which(command)
        if executable is None:
            return None
        result = subprocess.run([executable, flag], capture_output=True, text=True, check=False)
        text = (result.stdout or result.stderr).strip()
        return text[:1000] if text else None

    project_root = args.config.resolve().parent.parent.parent
    git_root_result = subprocess.run(["git", "rev-parse", "--show-toplevel"], cwd=project_root, capture_output=True, text=True, check=False)
    git_root = git_root_result.stdout.strip() if git_root_result.returncode == 0 else None
    project_git_root = git_root if git_root and Path(git_root).resolve() == project_root else None
    git_commit = None
    if project_git_root:
        commit_result = subprocess.run(["git", "rev-parse", "HEAD"], cwd=project_git_root, capture_output=True, text=True, check=False)
        if commit_result.returncode == 0:
            git_commit = commit_result.stdout.strip()
    metadata = {
        "schema": "evacuation-run-metadata-v1",
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "backend": backend,
        "config": str(args.config.resolve()),
        "executable": str(args.executable.resolve()),
        "output": str(args.output.resolve()),
        "machine": platform.node(),
        "system": platform.platform(),
        "architecture": platform.machine(),
        "python": platform.python_version(),
        "compiler": command_version("c++", "--version"),
        "cmake": command_version("cmake", "--version"),
        "nvcc": command_version("nvcc", "--version"),
        "nvidia_smi": command_version("nvidia-smi", "--query-gpu=name,memory.total,driver_version --format=csv,noheader"),
        "git_root_detected": git_root,
        "project_git_root": project_git_root,
        "git_commit": git_commit,
        "rows": len(rows),
        "status": "measured" if rows else "failed",
    }
    metadata_path.parent.mkdir(parents=True, exist_ok=True)
    metadata_path.write_text(json.dumps(metadata, indent=2) + "\n")
    print(f"experiment_csv={args.output} rows={len(rows)} backend={rows[0]['backend']}")
    print(f"experiment_metadata={metadata_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
