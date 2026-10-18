"""Held-out seeded comparisons. Passing this pilot gate does not auto-deploy anything."""
import argparse
import hashlib
import json
from pathlib import Path
import statistics
import time

import numpy as np
import onnxruntime as ort
from mlagents_envs.base_env import ActionTuple

from ball_env import BEHAVIOR, BallEnv


class OnnxPolicy:
    def __init__(self, model: Path):
        options = ort.SessionOptions()
        options.intra_op_num_threads = 2
        options.inter_op_num_threads = 1
        self.session = ort.InferenceSession(str(model), sess_options=options, providers=["CPUExecutionProvider"])
        self.names = {i.name for i in self.session.get_inputs()}
        if self.names != {"obs_0", "action_masks"}:
            raise ValueError(f"Unexpected model input contract: {self.names}")
        if "deterministic_discrete_actions" not in {o.name for o in self.session.get_outputs()}:
            raise ValueError("Deterministic evaluation output missing")

    def actions(self, decisions):
        if len(decisions) == 0:
            return np.zeros((0, 1), np.int32)
        result = self.session.run(["deterministic_discrete_actions"], {
            "obs_0": decisions.obs[0],
            # BaseEnv true=unavailable, model input 1=available.
            "action_masks": (~decisions.action_mask[0]).astype(np.float32),
        })[0].astype(np.int32)
        if result.shape != (len(decisions), 1) or (result < 0).any() or (result >= 6).any():
            raise ValueError("Invalid ONNX action shape/range")
        if decisions.action_mask[0][np.arange(len(decisions)), result[:, 0]].any():
            raise ValueError("Model selected a masked action")
        return result


def run_episodes(mode, policy, output, seeds, seconds, arenas=4):
    if len(seeds) % arenas:
        raise ValueError("Use a multiple of arenas for paired evaluations")
    episodes = []
    for offset in range(0, len(seeds), arenas):
        batch = seeds[offset:offset + arenas]
        if batch != list(range(batch[0], batch[0] + arenas)):
            raise ValueError("Seeds in a batch must be consecutive")
        env = BallEnv(output / mode / f"{seconds}s-{batch[0]}", batch[0], arenas, seconds, mode)
        env.reset()
        try:
            while len(episodes) < offset + arenas:
                decisions, _ = env.get_steps(BEHAVIOR)
                if mode == "model":
                    env.set_actions(BEHAVIOR, ActionTuple(discrete=policy.actions(decisions)))
                env.step()
                episodes.extend(env.last_response["episodes"])
        finally:
            env.close()
    return episodes


def mean_ci(values):
    mean = statistics.mean(values)
    radius = 1.96 * statistics.stdev(values) / len(values) ** .5 if len(values) > 1 else float("inf")
    return {"mean": mean, "normal_approx_95_percent_interval": [mean - radius, mean + radius], "n": len(values)}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--episodes", type=int, default=12)
    parser.add_argument("--full-episodes", type=int, default=4)
    args = parser.parse_args()
    if args.episodes < 4 or args.episodes % 4 or args.full_episodes < 4 or args.full_episodes % 4:
        parser.error("Episode counts must be positive multiples of 4")
    if args.output.exists():
        parser.error("Output already exists; choose a fresh evaluation directory")
    args.output.mkdir(parents=True)
    policy = OnnxPolicy(args.model)
    results = {}; started = time.monotonic()
    for seconds, count, start_seed in [(120, args.episodes, 500000), (720, args.full_episodes, 600000)]:
        seeds = list(range(start_seed, start_seed + count))
        results[str(seconds)] = {}
        for mode in ("production", "scripted", "model"):
            rows = run_episodes(mode, policy, args.output, seeds, seconds)
            results[str(seconds)][mode] = rows
            print(json.dumps(dict(seconds=seconds, mode=mode, episodes=len(rows),
                mass=statistics.mean(r["teamMass"] for r in rows),
                rank=statistics.mean(r["rank"] for r in rows))), flush=True)
            (args.output / "partial.json").write_text(json.dumps(results, indent=2))
    comparison = {}
    for seconds, modes in results.items():
        summaries = {mode: {key: mean_ci([r[key] for r in rows]) for key in
            ("teamMass", "netGrowth", "rank", "deaths", "enemyEliminations", "directionReversals")}
            for mode, rows in modes.items()}
        deltas = {}
        for baseline in ("production", "scripted"):
            reference = {(r["seed"], r["team"]): r for r in modes[baseline]}
            differences = [r["netGrowth"] - reference[(r["seed"], r["team"])]["netGrowth"] for r in modes["model"]]
            deltas[baseline] = mean_ci(differences)
        comparison[seconds] = {"summaries": summaries, "paired_net_growth_improvement": deltas}
    # Strict initial evidence gate: positive lower interval vs both baselines at both horizons,
    # no worse mean rank, and no more deaths. A wider evaluation is still required before release.
    checks = {}
    for seconds, comparison_row in comparison.items():
        for baseline in ("production", "scripted"):
            summaries = comparison_row["summaries"]
            checks[f"{seconds}s-vs-{baseline}-growth"] = comparison_row["paired_net_growth_improvement"][baseline]["normal_approx_95_percent_interval"][0] > 0
            checks[f"{seconds}s-vs-{baseline}-rank"] = summaries["model"]["rank"]["mean"] <= summaries[baseline]["rank"]["mean"]
            checks[f"{seconds}s-vs-{baseline}-deaths"] = summaries["model"]["deaths"]["mean"] <= summaries[baseline]["deaths"]["mean"]
    report = dict(model=str(args.model.resolve()), sha256=hashlib.sha256(args.model.read_bytes()).hexdigest(),
        comparisons=comparison, checks=checks, pilot_gate_passed=all(checks.values()), production_deployed=False,
        limits=["Small seed sample; intervals are approximate, not deployment qualification",
                "One model-controlled team against seven current High rule teams; not self-play",
                "Rank is current score rank at cutoff; 120s is truncated, 720s is a full match",
                "Hybrid tactical selector, not learned movement or human-helper behavior"],
        wall_seconds=round(time.monotonic() - started, 3))
    (args.output / "report.json").write_text(json.dumps(report, indent=2))
    print(json.dumps(dict(pilot_gate_passed=report["pilot_gate_passed"], checks=checks)), flush=True)


if __name__ == "__main__":
    main()
