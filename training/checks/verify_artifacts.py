"""Check trusted local checkpoint/export parity and real optimizer updates."""
import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))

import numpy as np
import torch
from mlagents.trainers.settings import NetworkSettings
from mlagents.trainers.torch_entities.networks import SimpleActor
from mlagents.trainers.torch_entities.model_serialization import exporting_to_onnx
from ball_env import BEHAVIOR, SPEC, BallEnv
from evaluate import OnnxPolicy


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    c = json.loads((args.run / "run-manifest.json").read_text())["configuration"]
    torch.set_num_threads(2)
    checkpoint = torch.load(args.run / BEHAVIOR / "checkpoint.pt", map_location="cpu", weights_only=True)
    actor = SimpleActor(SPEC.observation_specs, NetworkSettings(hidden_units=c["hidden_units"], num_layers=c["num_layers"]),
                        SPEC.action_spec, conditional_sigma=False, tanh_squash=False)
    actor.load_state_dict(checkpoint["Policy"], strict=True); actor.eval()
    policy = OnnxPolicy(args.run / f"{BEHAVIOR}.onnx")
    # Test all legality masks, including absent tactics and all six available.
    rng = np.random.default_rng(990)
    env = BallEnv(args.output, seed=700000, arenas=4, seconds=8)
    samples = 0
    try:
        env.reset()
        for _ in range(20):
            decisions, _ = env.get_steps(BEHAVIOR)
            actions = policy.actions(decisions)
            with torch.no_grad(), exporting_to_onnx():
                expected = actor([torch.from_numpy(decisions.obs[0])],
                                 torch.from_numpy((~decisions.action_mask[0]).astype(np.float32)))[-1].numpy()
            assert np.array_equal(expected, actions), "Torch/ONNX deterministic actions differ"
            samples += len(actions)
            from mlagents_envs.base_env import ActionTuple
            env.set_actions(BEHAVIOR, ActionTuple(discrete=actions)); env.step()
        obs = rng.uniform(-1, 1, (256, 64)).astype(np.float32)
        masks = rng.random((256, 6)) > .5; masks[:, 0] = True
        with torch.no_grad(), exporting_to_onnx():
            expected = actor([torch.from_numpy(obs)], torch.from_numpy(masks.astype(np.float32)))[-1].numpy()
        actual = policy.session.run(["deterministic_discrete_actions"], {"obs_0": obs, "action_masks": masks.astype(np.float32)})[0]
        assert np.array_equal(expected, actual)
        samples += 256
        statistics = [json.loads(line) for line in (args.run / "stats.jsonl").read_text().splitlines()]
        losses = [row["stats"]["Losses/Policy Loss"] for row in statistics if "Losses/Policy Loss" in row["stats"]]
        assert losses and np.isfinite(losses).all(), "No evidence of real gradient updates"
        assert all(torch.isfinite(t).all() for t in checkpoint["Policy"].values() if isinstance(t, torch.Tensor))
        result = dict(passed=True, deterministic_action_samples=samples, gradient_summary_count=len(losses),
                      last_policy_loss=losses[-1], checkpoint_keys=list(checkpoint.keys()))
        (args.output / "verification.json").write_text(json.dumps(result, indent=2))
        print(json.dumps(result))
    finally:
        env.close()


if __name__ == "__main__":
    main()
