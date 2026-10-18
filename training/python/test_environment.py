"""Contract tests against the real C# bridge, including deaths and truncation."""
import argparse
from pathlib import Path
import json
import time

import numpy as np
from mlagents_envs.base_env import ActionTuple
from ball_env import BEHAVIOR, BallEnv


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    start = time.monotonic()
    env = BallEnv(args.output, seed=3201, arenas=4, seconds=120)
    rng = np.random.default_rng(1731)
    deaths, timeouts, decisions_count, steps = 0, 0, 0, 0
    try:
        native = env.bridge.request({"op": "selftest"})["metadata"]
        env.reset()
        assert env.last_response["metadata"]["duration"] == 720
        assert len(env.get_steps(BEHAVIOR)[0]) == 20
        seen, ended = set(), set()
        while env.completed_episodes < 4:
            decisions, terminals = env.get_steps(BEHAVIOR)
            assert not set(int(i) for i in decisions.agent_id) & ended
            assert not set(int(i) for i in terminals.agent_id) & ended
            ended.update(int(i) for i in terminals.agent_id)
            for i, row in enumerate(decisions.obs[0]):
                assert row.shape == (64,) and np.isfinite(row).all() and (np.abs(row) <= 1).all()
            mask = decisions.action_mask[0] if len(decisions) else np.empty((0, 6), dtype=bool)
            if len(decisions):
                assert not mask[:, 0].any()
            choices = np.asarray([[rng.choice(np.flatnonzero(~r))] for r in mask], np.int32).reshape(-1, 1)
            if len(decisions):
                try:
                    env.set_action_for_agent(BEHAVIOR, int(decisions.agent_id[0]), ActionTuple(discrete=np.array([[6]], np.int32)))
                    raise AssertionError("out-of-range tactic accepted")
                except ValueError:
                    pass
            env.set_actions(BEHAVIOR, ActionTuple(discrete=choices))
            decisions_count += len(decisions); seen.update(int(i) for i in decisions.agent_id)
            env.step(); steps += 1
            _, terms = env.get_steps(BEHAVIOR)
            deaths += int((~terms.interrupted).sum()); timeouts += int(terms.interrupted.sum())
        assert deaths > 0, "This fixed seed set must exercise terminal deaths/respawns"
        assert timeouts > 0
        episodes = env.last_response["episodes"]
        assert all(e["truncated"] and e["seconds"] == 120 for e in episodes)
        _, final_terminals = env.get_steps(BEHAVIOR)
        seen.update(int(i) for i in final_terminals.agent_id)
        assert sum(e["respawns"] for e in episodes) == len(seen) - 20
        for e in episodes:
            expected = (e["teamMass"] - 250 - 50 * e["respawns"]) / 500 + .1 * e["enemyEliminations"]
            assert abs(e["reward"] - expected) < .0001, "Respawn grants must not produce reward"
        report = dict(passed=True, csharp=native, steps=steps, decisions=decisions_count,
                      unique_lives=len(seen), terminal_deaths=deaths, timeouts=timeouts,
                      wall_seconds=round(time.monotonic() - start, 3))
        (args.output / "tests.json").write_text(json.dumps(report, indent=2))
        print(json.dumps(report))
    finally:
        env.close()


if __name__ == "__main__":
    main()
