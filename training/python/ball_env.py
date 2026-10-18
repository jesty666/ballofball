"""ML-Agents BaseEnv over the local, authoritative C# simulator (no live server)."""
from __future__ import annotations

import json
import os
from pathlib import Path
import selectors
import subprocess
import time

import numpy as np
from mlagents_envs.base_env import (
    ActionSpec, ActionTuple, BaseEnv, BehaviorMapping, BehaviorSpec, DecisionSteps,
    DimensionProperty, ObservationSpec, ObservationType, TerminalSteps,
)

ROOT = Path(__file__).resolve().parents[2]
BEHAVIOR = "TeamTacticsV1"
OBSERVATIONS = 64
ACTIONS = ("farm", "hunt", "escape", "harvest", "deliver", "merge")
SPEC = BehaviorSpec(
    [ObservationSpec((OBSERVATIONS,), (DimensionProperty.NONE,), ObservationType.DEFAULT, "tactics_v1")],
    ActionSpec(0, (len(ACTIONS),)),
)


class Bridge:
    def __init__(self, log_dir: Path):
        log_dir.mkdir(parents=True, exist_ok=True)
        self.stderr = (log_dir / "simulator-stderr.log").open("a")
        dotnet = os.environ.get("BALL_DOTNET", str(Path.home() / ".dotnet/dotnet"))
        dll = ROOT / "training/simulator/bin/Release/net10.0/Ball.Training.dll"
        if not dll.is_file():
            raise RuntimeError("Build training/simulator/Ball.Training.csproj in Release first")
        self.process = subprocess.Popen(
            [dotnet, str(dll)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=self.stderr, text=True, bufsize=1,
            env={**os.environ, "DOTNET_PROCESSOR_COUNT": "2"},
        )
        self.selector = selectors.DefaultSelector()
        self.selector.register(self.process.stdout, selectors.EVENT_READ)

    def request(self, payload: dict) -> dict:
        if self.process.poll() is not None:
            raise RuntimeError(f"Simulator exited {self.process.returncode}; see simulator-stderr.log")
        self.process.stdin.write(json.dumps(payload, separators=(",", ":")) + "\n")
        self.process.stdin.flush()
        if not self.selector.select(timeout=60):
            self.close()
            raise TimeoutError("Simulator did not respond within 60 seconds")
        response = self.process.stdout.readline()
        if not response:
            raise RuntimeError("Simulator closed its stdout")
        result = json.loads(response)
        if "error" in result:
            raise RuntimeError(result["error"])
        return result

    def close(self):
        if self.process.poll() is None:
            try:
                self.process.stdin.write('{"op":"close"}\n')
                self.process.stdin.flush()
                self.process.wait(timeout=3)
            except (BrokenPipeError, subprocess.TimeoutExpired):
                self.process.kill()
                self.process.wait(timeout=3)
        self.selector.close()
        self.stderr.close()


class BallEnv(BaseEnv):
    def __init__(self, log_dir: Path, seed: int = 1000, arenas: int = 4,
                 seconds: int = 120, mode: str = "model"):
        self.bridge = Bridge(log_dir)
        self.seed, self.arenas, self.seconds, self.mode = seed, arenas, seconds, mode
        self.episode_log = (log_dir / "episodes.jsonl").open("a", buffering=1)
        self._specs = BehaviorMapping({BEHAVIOR: SPEC})
        self._decisions = DecisionSteps.empty(SPEC)
        self._terminals = TerminalSteps.empty(SPEC)
        self._actions: dict[int, int] = {}
        self.last_response = {}
        self.completed_episodes = 0
        self.started = time.monotonic()

    @property
    def behavior_specs(self):
        return self._specs

    def reset(self):
        self._actions.clear()
        self._read(self.bridge.request(dict(op="reset", arenas=self.arenas, seed=self.seed,
                                           seconds=self.seconds, decisionTicks=10, mode=self.mode)))

    def _read(self, result):
        self.last_response = result
        self._decisions = self._batch(result["decisions"], terminal=False)
        self._terminals = self._batch(result["terminals"], terminal=True)
        for episode in result["episodes"]:
            episode["wall_seconds"] = round(time.monotonic() - self.started, 3)
            self.episode_log.write(json.dumps(episode, separators=(",", ":")) + "\n")
            self.completed_episodes += 1

    @staticmethod
    def _batch(rows, terminal):
        if not rows:
            return TerminalSteps.empty(SPEC) if terminal else DecisionSteps.empty(SPEC)
        obs = np.asarray([r["obs"] for r in rows], dtype=np.float32)
        if obs.shape != (len(rows), OBSERVATIONS) or not np.isfinite(obs).all():
            raise ValueError("Invalid simulator observation")
        kwargs = dict(obs=[obs], reward=np.asarray([r["reward"] for r in rows], np.float32),
                      agent_id=np.asarray([r["id"] for r in rows], np.int32),
                      group_id=np.asarray([r["group"] for r in rows], np.int32),
                      group_reward=np.asarray([r["groupReward"] for r in rows], np.float32))
        if terminal:
            return TerminalSteps(interrupted=np.asarray([r["interrupted"] for r in rows], bool), **kwargs)
        return DecisionSteps(action_mask=[np.asarray([r["mask"] for r in rows], bool)], **kwargs)

    def set_actions(self, behavior_name, action: ActionTuple):
        self._check_behavior(behavior_name)
        # ML-Agents ActionInfo.empty() supplies [] on all-terminal steps.
        if len(self._decisions) == 0:
            self._actions.clear()
            return
        choices = np.asarray(action.discrete)
        if choices.shape != (len(self._decisions), 1):
            raise ValueError("Expected one discrete tactic per live agent")
        for row, agent in enumerate(self._decisions.agent_id):
            self._assign(int(agent), int(choices[row, 0]))

    def set_action_for_agent(self, behavior_name, agent_id, action):
        self._check_behavior(behavior_name)
        if action.discrete.shape != (1, 1):
            raise ValueError("Expected a single tactic")
        self._assign(int(agent_id), int(action.discrete[0, 0]))

    def _assign(self, agent_id, choice):
        i = self._decisions.agent_id_to_index.get(agent_id)
        if i is None or choice < 0 or choice >= len(ACTIONS) or self._decisions.action_mask[0][i, choice]:
            raise ValueError(f"Illegal action {choice} for agent {agent_id}")
        self._actions[agent_id] = choice

    def get_steps(self, behavior_name):
        self._check_behavior(behavior_name)
        return self._decisions, self._terminals

    def step(self):
        if self.mode == "model" and set(self._actions) != set(int(i) for i in self._decisions.agent_id):
            raise ValueError("Actions missing for a live agent")
        result = self.bridge.request(dict(op="step", actions=list(self._actions.items())))
        self._actions.clear()
        self._read(result)

    def close(self):
        self.bridge.close()
        self.episode_log.close()

    @staticmethod
    def _check_behavior(name):
        if name != BEHAVIOR:
            raise KeyError(name)
