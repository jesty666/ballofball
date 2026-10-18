#!/usr/bin/env python3
"""Install the isolated Apple Silicon trainer, without touching the game's Unity packages."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tarfile
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
COMMIT = "a2777719560e4676be99e2ea128c5eb1fbeb3dbb"
MAMBA_SHA = "500f5074feb8d02c4296ef9921c3650ed2874171805a9fbb8fbb53896433646b"
MAMBA_BINARY_SHA = "ec2a072f028e1a7cf20f3e2e74d5a8127cf5a5f27636375b5359811565f4e5be"
TORCH_SHA = "b520d14d2f2810ad5da758bea10caf7978ef3643565bc00f90de892e00d77925"


def run(*cmd):
    subprocess.run([str(c) for c in cmd], check=True)


def download(url, path, expected):
    if not path.exists() or hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        partial = path.with_suffix(path.suffix + ".partial")
        with urllib.request.urlopen(url, timeout=60) as response, partial.open("wb") as dest:
            while block := response.read(1024 * 1024):
                dest.write(block)
        if hashlib.sha256(partial.read_bytes()).hexdigest() != expected:
            raise RuntimeError(f"Download checksum mismatch: {url}")
        partial.replace(path)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--prefix", type=Path, default=Path.home() / ".local/share/ballofball/ml-training")
    parser.add_argument("--index-url", default="https://pypi.org/simple", help="Optional PyPI mirror for dependencies")
    args = parser.parse_args()
    import platform
    if platform.system() != "Darwin" or platform.machine() != "arm64":
        parser.error("This bootstrap/lock is for Apple Silicon macOS")
    prefix = args.prefix.resolve(); prefix.mkdir(parents=True, exist_ok=True)
    downloads = prefix / "downloads"; downloads.mkdir(exist_ok=True)
    archive = downloads / "micromamba-2.9.0-0-osx-arm64.tar.bz2"
    download("https://conda.anaconda.org/conda-forge/osx-arm64/micromamba-2.9.0-0.tar.bz2", archive, MAMBA_SHA)
    mamba = prefix / "bin/micromamba"
    if not mamba.exists():
        mamba.parent.mkdir(exist_ok=True)
        with tarfile.open(archive) as bundle:
            # Extract only the expected binary, with no archive-provided paths or links.
            stream = bundle.extractfile("bin/micromamba")
            if stream is None:
                raise RuntimeError("Micromamba binary absent")
            mamba.write_bytes(stream.read()); mamba.chmod(0o755)
    if hashlib.sha256(mamba.read_bytes()).hexdigest() != MAMBA_BINARY_SHA:
        raise RuntimeError("Existing micromamba binary differs; choose a clean prefix")
    python = prefix / "python/bin/python"
    if not python.exists():
        run(mamba, "create", "-y", "-r", prefix / "mamba-root", "-p", prefix / "python",
            "-c", "conda-forge", "--override-channels", "python=3.10.12", "pip=26.2.1")
    run(python, "-c", "import sys; assert sys.version_info[:3] == (3,10,12), sys.version")
    source = prefix / "ml-agents"
    if not source.exists():
        run("git", "clone", "--depth", "1", "--filter=blob:none", "--sparse", "--branch", "release_23_tag",
            "https://github.com/Unity-Technologies/ml-agents.git", source)
        run("git", "-C", source, "sparse-checkout", "set", "ml-agents", "ml-agents-envs")
    actual = subprocess.check_output(["git", "-C", str(source), "rev-parse", "HEAD"], text=True).strip()
    if actual != COMMIT or subprocess.check_output(["git", "-C", str(source), "status", "--porcelain", "--untracked-files=no"], text=True).strip():
        raise RuntimeError("Existing ML-Agents source differs from the pinned clean release; use another prefix")
    wheel = downloads / "torch-2.2.2-cp310-none-macosx_11_0_arm64.whl"
    download("https://download.pytorch.org/whl/cpu/torch-2.2.2-cp310-none-macosx_11_0_arm64.whl", wheel, TORCH_SHA)
    run(python, "-m", "pip", "install", "--index-url", args.index_url,
        "-r", ROOT / "training/requirements-macos-arm64.txt", wheel, source / "ml-agents-envs", source / "ml-agents")
    check = subprocess.run([str(python), "-m", "pip", "check"], capture_output=True, text=True)
    message = (check.stdout + check.stderr).strip()
    known_tag_issue = check.returncode != 0 and message == "grpcio 1.53.2 is not supported on this platform"
    if known_tag_issue:
        # Upstream 1.53.2 universal2 wheel contains both slices but its inner WHEEL says x86_64.
        # New pip reports a compatibility warning despite a working native arm64 import.
        run(python, "-c", "import grpc, grpc._cython.cygrpc as c, subprocess; assert grpc.__version__ == '1.53.2'; assert 'arm64' in subprocess.check_output(['file',c.__file__],text=True)")
    elif check.returncode:
        raise RuntimeError(message)
    run(python, "-c", "import torch, numpy, onnxruntime, mlagents.trainers; print('Ready:', torch.__version__, numpy.__version__, mlagents.trainers.__version__)")
    report = dict(python=str(python), ml_agents_commit=COMMIT, dependency_check=message,
                  upstream_universal2_tag_warning=known_tag_issue, package_index=args.index_url)
    (prefix / "setup-report.json").write_text(json.dumps(report, indent=2))
    print(f"Trainer ready: {python}")


if __name__ == "__main__":
    main()
