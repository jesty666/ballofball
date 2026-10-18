"""Bounded, resumable MA-POCA pilot; uses the official trainer with our C# BaseEnv."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
import subprocess
import time

os.environ.setdefault("OMP_NUM_THREADS", "2")
os.environ.setdefault("MKL_NUM_THREADS", "2")
os.environ.setdefault("HF_HUB_OFFLINE", "1")
os.environ.setdefault("DO_NOT_TRACK", "1")

import numpy as np
import torch
import mlagents.trainers
from mlagents.plugins.trainer_type import get_default_trainer_types
from mlagents.trainers.environment_parameter_manager import EnvironmentParameterManager
from mlagents.trainers.poca.optimizer_torch import POCASettings
from mlagents.trainers.settings import NetworkSettings, RewardSignalSettings, RewardSignalType, ScheduleType, TrainerSettings
from mlagents.trainers.simple_env_manager import SimpleEnvManager
from mlagents.trainers.stats import StatsReporter, StatsWriter, TensorboardWriter
from mlagents.trainers.trainer import TrainerFactory
from mlagents.trainers.trainer_controller import TrainerController
from mlagents_envs.side_channel.environment_parameters_channel import EnvironmentParametersChannel

from ball_env import BEHAVIOR, ROOT, BallEnv


class JsonStats(StatsWriter):
    def __init__(self, path):
        self.file = path.open("a", buffering=1)
        self.started = time.monotonic()

    def write_stats(self, category, values, step):
        row = dict(step=step, behavior=category, wall_seconds=round(time.monotonic() - self.started, 3),
                   stats={key: float(value.aggregated_value) for key, value in values.items()
                          if np.isscalar(value.aggregated_value)})
        self.file.write(json.dumps(row, allow_nan=False) + "\n")
        print(json.dumps(row, allow_nan=False), flush=True)


def file_hash(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def source_manifest():
    files = sorted((ROOT / "unity_ball/Assets/Ball/Domain").glob("*.cs"))
    files += sorted((ROOT / "training").rglob("*.cs"))
    files = [p for p in files if "obj" not in p.parts]
    files += sorted((ROOT / "training/python").glob("*.py"))
    files += [ROOT / "training/configs/team-poca-v1.json"]
    return {str(p.relative_to(ROOT)): file_hash(p) for p in files}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=Path, default=ROOT / "training/configs/team-poca-v1.json")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--steps", type=int)
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--initialize-from", type=Path, help="Explicit warm start from a trusted local run; starts a new step counter")
    args = parser.parse_args()
    c = json.loads(args.config.read_text())
    if args.steps is not None:
        c["max_steps"] = args.steps
    if not 1024 <= c["max_steps"] <= 10_000_000:
        parser.error("steps must be between 1024 and 10000000")
    if args.resume and args.initialize_from:
        parser.error("Choose either resume or initialization")
    output = args.output.resolve()
    if output.exists() and (output / "run-manifest.json").exists() and not args.resume:
        parser.error("Run exists; choose another output or explicitly use --resume")
    output.mkdir(parents=True, exist_ok=True)
    manifest = dict(configuration=c, sources=source_manifest(), trainer_version=mlagents.trainers.__version__,
                    trainer_commit="a2777719560e4676be99e2ea128c5eb1fbeb3dbb", algorithm="MA-POCA",
                    python=os.sys.version, torch=torch.__version__, production_deployed=False,
                    observation_schema="TeamTacticsV1/64", seed_partition="train 1000..; evaluation 500000..",
                    scope="hybrid tactical selector, pure-bot teams; no human-helper policy learning")
    manifest["configuration_file_sha256"] = file_hash(args.config)
    init_checkpoint = None
    if args.initialize_from:
        parent = args.initialize_from.resolve()
        init_checkpoint = parent / BEHAVIOR / "checkpoint.pt"
        parent_manifest = json.loads((parent / "run-manifest.json").read_text())
        if parent_manifest["observation_schema"] != manifest["observation_schema"]:
            raise RuntimeError("Warm-start observation contract differs")
        # The official loader tolerates partial loads. Verify actor shape/keys strictly first.
        from mlagents.trainers.torch_entities.networks import SimpleActor
        from ball_env import SPEC
        state = torch.load(init_checkpoint, map_location="cpu", weights_only=True)
        actor = SimpleActor(SPEC.observation_specs, NetworkSettings(hidden_units=c["hidden_units"], num_layers=c["num_layers"]),
                            SPEC.action_spec, conditional_sigma=False, tanh_squash=False)
        actor.load_state_dict(state["Policy"], strict=True)
        manifest["initialization"] = dict(parent_run=str(parent), checkpoint_sha256=file_hash(init_checkpoint),
                                           parent_manifest_sha256=file_hash(parent / "run-manifest.json"),
                                           step_counter_restarts=True)
    manifest_path = output / "run-manifest.json"
    if args.resume:
        old = json.loads(manifest_path.read_text())
        if old["sources"] != manifest["sources"]:
            raise RuntimeError("Source contract changed; start a new run instead of resuming")
        if any(old["configuration"][key] != c[key] for key in ("hidden_units", "num_layers", "trainer_seed")):
            raise RuntimeError("Resume cannot change network shape/trainer seed; start a new run")
        (output / f"resume-{int(time.time())}.json").write_text(json.dumps(manifest, indent=2))
    else:
        manifest_path.write_text(json.dumps(manifest, indent=2))
        (output / "python-freeze.txt").write_text(subprocess.check_output([os.sys.executable, "-m", "pip", "freeze"], text=True))
    seed = c["trainer_seed"]
    random.seed(seed); np.random.seed(seed); torch.manual_seed(seed)
    torch.set_num_threads(c["torch_threads"]); torch.set_num_interop_threads(1)
    get_default_trainer_types()
    settings = TrainerSettings(
        trainer_type="poca",
        hyperparameters=POCASettings(batch_size=c["batch_size"], buffer_size=c["buffer_size"],
            learning_rate=c["learning_rate"], beta=c["beta"], epsilon=c["epsilon"],
            lambd=c["lambd"], num_epoch=c["num_epoch"], learning_rate_schedule=ScheduleType.CONSTANT),
        network_settings=NetworkSettings(hidden_units=c["hidden_units"], num_layers=c["num_layers"], normalize=False),
        reward_signals={RewardSignalType.EXTRINSIC: RewardSignalSettings(gamma=c["gamma"])},
        max_steps=c["max_steps"], checkpoint_interval=min(c["checkpoint_interval"], c["max_steps"]),
        summary_freq=min(c["summary_freq"], c["max_steps"]), time_horizon=c["time_horizon"], keep_checkpoints=5,
        init_path=str(init_checkpoint) if init_checkpoint else None,
    )
    StatsReporter.writers.clear()
    writer = JsonStats(output / "stats.jsonl")
    StatsReporter.add_writer(writer)
    StatsReporter.add_writer(TensorboardWriter(str(output / "tensorboard")))
    env = BallEnv(output, c["environment_seed"], c["arenas"], c["episode_seconds"])
    manager = SimpleEnvManager(env, EnvironmentParametersChannel())
    parameters = EnvironmentParameterManager()
    factory = TrainerFactory({BEHAVIOR: settings}, str(output), True, args.resume, seed, parameters)
    controller = TrainerController(factory, str(output), output.name, parameters, True, seed)
    started = time.monotonic()
    try:
        controller.start_learning(manager)
        trainer = controller.trainers[BEHAVIOR]
        artifacts = {str(p.relative_to(output)): file_hash(p) for p in output.rglob("*")
                     if p.suffix in (".pt", ".onnx")}
        result = dict(completed=trainer.get_step >= c["max_steps"], steps=trainer.get_step, completed_episodes=env.completed_episodes,
                      wall_seconds=round(time.monotonic() - started, 3), artifacts=artifacts, production_deployed=False)
        (output / "completion.json").write_text(json.dumps(result, indent=2))
        print(json.dumps(result), flush=True)
    finally:
        manager.close()
        writer.file.close()


if __name__ == "__main__":
    main()
