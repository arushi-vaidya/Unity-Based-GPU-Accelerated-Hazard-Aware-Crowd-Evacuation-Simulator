#!/usr/bin/env python3
"""Write provenance for non-benchmark experiment artifacts."""

import argparse
import json
import platform
import shutil
import subprocess
from datetime import datetime, timezone
from pathlib import Path


def version(command: str, flag: str) -> str | None:
    path = shutil.which(command)
    if not path:
        return None
    result = subprocess.run([path, flag], capture_output=True, text=True, check=False)
    value = (result.stdout or result.stderr).strip()
    return value[:1000] if value else None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--status", choices=("measured", "failed"), required=True)
    parser.add_argument("--metadata-output", type=Path)
    args = parser.parse_args()
    project_root = args.config.resolve().parent.parent.parent
    git = subprocess.run(["git", "rev-parse", "--show-toplevel"], cwd=project_root, capture_output=True, text=True, check=False)
    git_root = git.stdout.strip() if git.returncode == 0 else None
    project_git_root = git_root if git_root and Path(git_root).resolve() == project_root else None
    commit = None
    if project_git_root:
        result = subprocess.run(["git", "rev-parse", "HEAD"], cwd=project_root, capture_output=True, text=True, check=False)
        if result.returncode == 0:
            commit = result.stdout.strip()
    output = args.metadata_output or args.output.with_suffix(".metadata.json")
    payload = {
        "schema": "evacuation-artifact-metadata-v1",
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "config": str(args.config.resolve()),
        "executable": str(args.executable.resolve()),
        "output": str(args.output.resolve()),
        "machine": platform.node(),
        "system": platform.platform(),
        "architecture": platform.machine(),
        "compiler": version("c++", "--version"),
        "cmake": version("cmake", "--version"),
        "nvcc": version("nvcc", "--version"),
        "nvidia_smi": version("nvidia-smi", "--query-gpu=name,memory.total,driver_version --format=csv,noheader"),
        "git_root_detected": git_root,
        "project_git_root": project_git_root,
        "git_commit": commit,
        "status": args.status,
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(payload, indent=2) + "\n")
    print(f"experiment_metadata={output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
