#!/usr/bin/env python3
"""Run the full CUDA device-state pipeline and preserve telemetry/provenance."""

import argparse
import csv
import json
import platform
import shutil
import subprocess
from datetime import datetime, timezone
from pathlib import Path


EXPECTED = {
    "simulated_seconds", "step_ms", "total_agents", "alive_agents", "evacuated_agents",
    "unreachable_agents", "hazard_exposed_agents", "route_updates", "hazard_updates",
    "hazard_exposure_seconds", "average_speed", "max_speed",
}


def version(command: str, flag: str) -> str | None:
    path = shutil.which(command)
    if not path:
        return None
    result = subprocess.run([path, flag], capture_output=True, text=True, check=False)
    value = (result.stdout or result.stderr).strip()
    return value[:1000] if value else None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("config", type=Path)
    parser.add_argument("--executable", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--metadata-output", type=Path)
    parser.add_argument("--variant", choices=("brute", "sorted_grid", "counting_grid"))
    args = parser.parse_args()
    config = json.loads(args.config.read_text())
    metadata_path = args.metadata_output or args.output.with_suffix(".metadata.json")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    status = "failed"
    error = None
    rows = []
    variant = args.variant or config["variants"][0]
    if variant not in config["variants"]:
        raise SystemExit(f"variant {variant} is not listed in {args.config}")
    command = [str(args.executable), "--scene", config["scene"], "--agents", str(config["agent_counts"][0]),
               "--steps", str(config["steps"]), "--seed", str(config["seeds"][0]),
               "--variant", variant, "--telemetry", str(args.output)]
    try:
        result = subprocess.run(command, capture_output=True, text=True, check=False)
        if result.returncode != 0:
            error = (result.stderr or result.stdout or f"exit code {result.returncode}").strip()
        elif not args.output.exists():
            error = "CUDA pipeline exited successfully but did not create telemetry output"
        else:
            with args.output.open(newline="") as stream:
                rows = list(csv.DictReader(stream))
            if not rows:
                error = "CUDA pipeline telemetry is empty"
            elif set(rows[0]) != EXPECTED:
                error = "CUDA telemetry columns do not match the shared schema"
            elif len(rows) != int(config["steps"]):
                error = f"expected {config['steps']} telemetry rows, found {len(rows)}"
            else:
                for row in rows:
                    if any(float(row[key]) < 0 for key in ("step_ms", "hazard_exposure_seconds", "average_speed", "max_speed")):
                        error = "CUDA telemetry contains a negative metric"
                        break
                else:
                    status = "measured"
    except OSError as exc:
        error = f"cannot execute CUDA pipeline: {exc}"
    metadata = {
        "schema": "evacuation-cuda-pipeline-v1",
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "backend": "cuda",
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
        "rows": len(rows),
        "status": status,
        "variant": variant,
        "command": command,
        "exit_code": result.returncode if 'result' in locals() else None,
    }
    if error:
        metadata["error"] = error
    metadata_path.parent.mkdir(parents=True, exist_ok=True)
    metadata_path.write_text(json.dumps(metadata, indent=2) + "\n")
    if error:
        print(f"cuda_pipeline: FAILED {error}")
        print(f"cuda_pipeline_metadata={metadata_path}")
        return 1
    print(f"cuda_pipeline: PASS rows={len(rows)}")
    print(f"cuda_pipeline_metadata={metadata_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
