import os
import argparse
from collections import defaultdict
from dataclasses import dataclass
from typing import Dict, List, Optional, Set, Tuple

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from mlagents_envs.environment import UnityEnvironment
from mlagents_envs.base_env import ActionTuple
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel

from custom_model import FrameStacker, HyperModel


@dataclass
class TrainConfig:
    env_path: Optional[str] = None          # None이면 Unity Editor Play 모드와 연결
    worker_id: int = 0
    time_scale: float = 10.0
    save_dir: str = "./agent"
    seed: int = 42

    # 알고리즘 공통 할인율 및 GAE
    gamma: float = 0.99
    gae_lambda: float = 0.95 # PPO 평활화 계수, 1.0 = 분산, 0.0 = 편향

    # PPO 하이퍼 파라미터
    stage1_total_steps: int = 5_000 # 총 학습 스텝
    ppo_rollout_steps: int = 2048 # 업데이트 샘플링 수
    ppo_epochs: int = 2 # 학습 주기
    ppo_batch_size: int = 256 # 미니 배치
    ppo_lr: float = 3e-4 # 초기 학습률 (빠르게 진행)
    ppo_lr_end: float = 1e-5 # 최종 학습률 (천천히 진행)
    ppo_clip_range: float = 0.2 # PPO 클립핑 계수
    ppo_vf_coef: float = 0.5
    ppo_ent_coef: float = 0.01
    ppo_target_kl: float = 0.03
    ppo_max_grad_norm: float = 0.5 # 기울기 폭발 방지

    # SAC 하이퍼 파라미터
    stage2_total_steps: int = 1_000_000
    stage3_total_steps: int = 500_000
    sac_buffer_size: int = 50_000
    sac_batch_size: int = 256
    sac_learning_starts: int = 5_000
    sac_updates_per_step: int = 1
    sac_stage2_lr: float = 3e-4
    sac_stage3_lr: float = 1e-4
    backbone_fine_tune_ratio: float = 0.1
    sac_tau: float = 0.005
    sac_init_alpha: float = 0.2
    sac_target_entropy: float = -2.5
    sac_max_grad_norm: float = 1.0

    log_interval: int = 10_000
    save_interval: int = 100_000


class UnityMLAgentsAdapter:
    # VehicleFusionSensor(4x96x96) + CarAgent(7, 3. 2) 통신 어댑터

    def __init__(self, env: UnityEnvironment):
        self.env = env
        self.env.reset()
        if not self.env.behavior_specs:
            raise RuntimeError("Unity 환경에서 활성화된 BehaviorSpec을 찾을 수 없습니다.")

        self.behavior_name = list(self.env.behavior_specs.keys())[0]
        self.spec = self.env.behavior_specs[self.behavior_name]

        self.vis_idx: Optional[int] = None
        self.vec_idx: Optional[int] = None
        for idx, obs_spec in enumerate(self.spec.observation_specs):
            if obs_spec.shape == (4, 96, 96):
                if self.vis_idx is None or obs_spec.name == "VehicleBEV4":
                    self.vis_idx = idx
            elif obs_spec.shape == (7,):
                self.vec_idx = idx

        if self.vis_idx is None or self.vec_idx is None:
            raise RuntimeError(
                f"Unity 관측 스펙 불일치. 필요: (4, 96, 96) 센서 + (7,) 벡터 / 현재: {self.spec.observation_specs}"
            )

        act_spec = self.spec.action_spec
        if act_spec.continuous_size != 3 or tuple(act_spec.discrete_branches) != (2,):
            raise RuntimeError(
                f"Unity 행동 스펙 불일치. 필요: Continuous(3), Discrete(2) / "
                f"현재: Continuous({act_spec.continuous_size}), Discrete({act_spec.discrete_branches})"
            )

    def get_steps(self):
        return self.env.get_steps(self.behavior_name)

    def extract_obs(self, steps) -> Tuple[np.ndarray, np.ndarray, np.ndarray]:
        agent_ids = steps.agent_id
        vis_obs = np.nan_to_num(
            steps.obs[self.vis_idx].astype(np.float32, copy=False),
            nan=-2.0, posinf=1.0, neginf=-2.0
        )
        vec_obs = np.nan_to_num(
            steps.obs[self.vec_idx].astype(np.float32, copy=False),
            nan=0.0, posinf=0.0, neginf=0.0
        )
        return agent_ids, vis_obs, vec_obs

    def send_actions_and_step(
        self,
        decision_agent_ids: np.ndarray,
        cont_actions: np.ndarray,
        disc_actions: np.ndarray
    ):
        if len(decision_agent_ids) > 0:
            action_tuple = ActionTuple(
                continuous=np.ascontiguousarray(cont_actions, dtype=np.float32),
                discrete=np.ascontiguousarray(disc_actions, dtype=np.int32)
            )
            self.env.set_actions(self.behavior_name, action_tuple)
        self.env.step()


class PPORolloutBuffer:
    def __init__(self, gamma: float = 0.99, gae_lambda: float = 0.95):
        self.gamma = gamma
        self.gae_lambda = gae_lambda
        self.trajectories: Dict[int, List[Dict]] = defaultdict(list)
        self.total_count = 0

    def add(
        self,
        agent_id: int,
        vis: np.ndarray,
        state: np.ndarray,
        raw_u: np.ndarray,
        act_disc: np.ndarray,
        logp: float,
        value: float,
        reward: float,
        done: bool,
        bootstrap_value: float = 0.0
    ):
        self.trajectories[agent_id].append({
            "vis": vis.astype(np.float16),
            "state": state.astype(np.float32),
            "raw_u": raw_u.astype(np.float32),
            "act_disc": act_disc.astype(np.int64),
            "logp": float(logp),
            "value": float(value),
            "reward": float(reward),
            "done": bool(done),
            "bootstrap_value": float(bootstrap_value),
        })
        self.total_count += 1

    def build_flat_dataset(
        self,
        last_values: Dict[int, float],
        device: torch.device
    ) -> Dict[str, torch.Tensor]:
        all_vis, all_state, all_raw_u, all_disc = [], [], [], []
        all_logp, all_adv, all_ret = [], [], []

        for aid, traj in self.trajectories.items():
            T = len(traj)
            if T == 0:
                continue

            advs = np.zeros(T, dtype=np.float32)
            last_gae = 0.0

            for t in reversed(range(T)):
                step = traj[t]
                if step["done"]:
                    next_non_terminal = 0.0
                    next_val = step["bootstrap_value"]
                elif t == T - 1:
                    next_non_terminal = 1.0
                    next_val = last_values.get(aid, 0.0)
                else:
                    next_non_terminal = 1.0
                    next_val = traj[t + 1]["value"]

                delta = step["reward"] + self.gamma * next_val * next_non_terminal - step["value"]
                last_gae = delta + self.gamma * self.gae_lambda * next_non_terminal * last_gae
                advs[t] = last_gae

            rets = advs + np.array([s["value"] for s in traj], dtype=np.float32)

            for t, step in enumerate(traj):
                all_vis.append(step["vis"])
                all_state.append(step["state"])
                all_raw_u.append(step["raw_u"])
                all_disc.append(step["act_disc"])
                all_logp.append(step["logp"])
                all_adv.append(advs[t])
                all_ret.append(rets[t])

        adv_arr = np.array(all_adv, dtype=np.float32)
        adv_arr = (adv_arr - adv_arr.mean()) / (adv_arr.std() + 1e-8)

        dataset = {
            "vis": torch.from_numpy(np.stack(all_vis)).to(device=device, dtype=torch.float32),
            "state": torch.from_numpy(np.stack(all_state)).to(device=device, dtype=torch.float32),
            "raw_u": torch.from_numpy(np.stack(all_raw_u)).to(device=device, dtype=torch.float32),
            "act_disc": torch.from_numpy(np.stack(all_disc)).to(device=device, dtype=torch.long),
            "old_logp": torch.from_numpy(np.array(all_logp, dtype=np.float32)).unsqueeze(-1).to(device),
            "advantages": torch.from_numpy(adv_arr).unsqueeze(-1).to(device),
            "returns": torch.from_numpy(np.array(all_ret, dtype=np.float32)).unsqueeze(-1).to(device),
        }
        self.clear()
        return dataset

    def clear(self):
        self.trajectories.clear()
        self.total_count = 0


class SACReplayBuffer:
    def __init__(self, capacity: int, stack_size: int = 3):
        self.capacity = capacity
        self.ptr = 0
        self.size = 0

        self.vis = np.zeros((capacity, stack_size, 4, 96, 96), dtype=np.float16)
        self.next_vis = np.zeros((capacity, stack_size, 4, 96, 96), dtype=np.float16)
        self.state = np.zeros((capacity, stack_size, 6), dtype=np.float32)
        self.next_state = np.zeros((capacity, stack_size, 6), dtype=np.float32)
        self.act_cont = np.zeros((capacity, 3), dtype=np.float32)
        self.act_disc = np.zeros((capacity, 1), dtype=np.int64)
        self.w_sac = np.zeros((capacity, 1), dtype=np.float32)
        self.next_w_sac = np.zeros((capacity, 1), dtype=np.float32)
        self.reward = np.zeros((capacity, 1), dtype=np.float32)
        self.done = np.zeros((capacity, 1), dtype=np.float32)

    def add(
        self,
        vis: np.ndarray,
        state: np.ndarray,
        act_cont: np.ndarray,
        act_disc: np.ndarray,
        w_sac: float,
        reward: float,
        next_vis: np.ndarray,
        next_state: np.ndarray,
        next_w_sac: float,
        done: bool
    ):
        idx = self.ptr
        self.vis[idx] = vis.astype(np.float16)
        self.next_vis[idx] = next_vis.astype(np.float16)
        self.state[idx] = state
        self.next_state[idx] = next_state
        self.act_cont[idx] = act_cont
        self.act_disc[idx] = act_disc
        self.w_sac[idx, 0] = w_sac
        self.next_w_sac[idx, 0] = next_w_sac
        self.reward[idx, 0] = reward
        self.done[idx, 0] = 1.0 if done else 0.0

        self.ptr = (self.ptr + 1) % self.capacity
        self.size = min(self.size + 1, self.capacity)

    def sample(self, batch_size: int, device: torch.device) -> Dict[str, torch.Tensor]:
        idxs = np.random.randint(0, self.size, size=batch_size)
        disc_idx = torch.from_numpy(self.act_disc[idxs]).to(device=device, dtype=torch.long)
        disc_onehot = F.one_hot(disc_idx.squeeze(-1), num_classes=2).to(dtype=torch.float32)

        return {
            "vis": torch.from_numpy(self.vis[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "next_vis": torch.from_numpy(self.next_vis[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "state": torch.from_numpy(self.state[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "next_state": torch.from_numpy(self.next_state[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "act_cont": torch.from_numpy(self.act_cont[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "act_disc_onehot": disc_onehot,
            "w_sac": torch.from_numpy(self.w_sac[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "next_w_sac": torch.from_numpy(self.next_w_sac[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "reward": torch.from_numpy(self.reward[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
            "done": torch.from_numpy(self.done[idxs]).to(device=device, dtype=torch.float32, non_blocking=True),
        }


def log_trainable_params(model: HyperModel, stage_n: int):
    trainable = sum(p.numel() for p in model.parameters() if p.requires_grad)
    total = sum(p.numel() for p in model.parameters())
    print(f"[Stage {stage_n}] 학습 가능 파라미터: {trainable:,} / 전체: {total:,}")


def update_ppo(
    model: HyperModel,
    optimizer: torch.optim.Optimizer,
    dataset: Dict[str, torch.Tensor],
    cfg: TrainConfig
) -> Dict[str, float]:
    n_samples = dataset["vis"].shape[0]
    metrics: Dict[str, list[float]] = defaultdict(list)

    for _ in range(cfg.ppo_epochs):
        perm = torch.randperm(n_samples, device=dataset["vis"].device)
        kl_exceeded = False

        for start in range(0, n_samples, cfg.ppo_batch_size):
            mb_idx = perm[start:start + cfg.ppo_batch_size]
            new_logp, entropy, values = model.evaluate_ppo(
                dataset["vis"][mb_idx],
                dataset["state"][mb_idx],
                dataset["raw_u"][mb_idx],
                dataset["act_disc"][mb_idx],
            )

            log_ratio = new_logp - dataset["old_logp"][mb_idx]
            ratio = torch.exp(log_ratio)
            adv = dataset["advantages"][mb_idx]

            surr1 = ratio * adv
            surr2 = torch.clamp(ratio, 1.0 - cfg.ppo_clip_range, 1.0 + cfg.ppo_clip_range) * adv
            policy_loss = -torch.min(surr1, surr2).mean()
            value_loss = F.mse_loss(values, dataset["returns"][mb_idx])
            entropy_loss = -entropy.mean()

            loss = policy_loss + cfg.ppo_vf_coef * value_loss + cfg.ppo_ent_coef * entropy_loss

            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), cfg.ppo_max_grad_norm)
            optimizer.step()

            with torch.no_grad():
                approx_kl = float(((ratio - 1.0) - log_ratio).mean().item())

            metrics["policy_loss"].append(float(policy_loss.item()))
            metrics["value_loss"].append(float(value_loss.item()))
            metrics["entropy"].append(float(-entropy_loss.item()))
            metrics["approx_kl"].append(approx_kl)

            if approx_kl > cfg.ppo_target_kl * 1.5:
                kl_exceeded = True
                break

        if kl_exceeded:
            break

    return {k: sum(v) / len(v) for k, v in metrics.items() if v}

def train_stage1(
    adapter: UnityMLAgentsAdapter,
    model: HyperModel,
    cfg: TrainConfig,
    device: torch.device
) -> str:
    model.set_training_step(1)
    model.train()
    log_trainable_params(model, 1)

    optimizer = torch.optim.AdamW(
        model.get_optimizer_param_groups(base_lr=cfg.ppo_lr),
        eps=1e-5,
        weight_decay=1e-4
    )
    stacker = FrameStacker(stack_size=3, max_risk_score=0.9, image_size=96)
    buffer = PPORolloutBuffer(gamma=cfg.gamma, gae_lambda=cfg.gae_lambda)

    pending: Dict[int, Dict] = {}
    terminated_ids: Set[int] = set()
    episode_rewards: List[float] = []
    running_ep_reward: Dict[int, float] = defaultdict(float)

    total_steps = 0
    next_log_step = cfg.log_interval
    next_save_step = cfg.save_interval

    while total_steps < cfg.stage1_total_steps:
        decision_steps, terminal_steps = adapter.get_steps()

        # 종료된 에이전트(TerminalSteps) 처리
        if len(terminal_steps) > 0:
            t_ids, t_vis, t_vec = adapter.extract_obs(terminal_steps)
            t_stack_vis, t_stack_state, _ = stacker.peek_next_obs(t_ids, t_vis, t_vec)

            with torch.no_grad():
                t_vis_t = torch.from_numpy(t_stack_vis).to(device)
                t_state_t = torch.from_numpy(t_stack_state).to(device)
                t_feat = model.backbone(t_vis_t, t_state_t)
                t_bootstrap_vals = model.ppo_critic_net(t_feat).squeeze(-1).cpu().numpy()

            for i, aid_raw in enumerate(t_ids):
                aid = int(aid_raw)
                rew = float(terminal_steps.reward[i])
                interrupted = bool(terminal_steps.interrupted[i])
                running_ep_reward[aid] += rew

                if aid in pending:
                    p = pending.pop(aid)
                    boot_val = float(t_bootstrap_vals[i]) if interrupted else 0.0
                    buffer.add(
                        agent_id=aid,
                        vis=p["vis"],
                        state=p["state"],
                        raw_u=p["raw_u"],
                        act_disc=p["act_disc"],
                        logp=p["logp"],
                        value=p["value"],
                        reward=rew,
                        done=True,
                        bootstrap_value=boot_val,
                    )
                    total_steps += 1

                episode_rewards.append(running_ep_reward.pop(aid, 0.0))
                terminated_ids.add(aid)

        d_ids, d_vis, d_vec = adapter.extract_obs(decision_steps)
        s_vis_t, s_state_t, w_sac_t = stacker.push_and_get(
            d_ids, d_vis, d_vec, terminated_ids, device
        )
        terminated_ids.clear()

        if len(d_ids) > 0:
            s_vis_np = s_vis_t.cpu().numpy()
            s_state_np = s_state_t.cpu().numpy()

            cont_np, disc_np, aux = model.act(s_vis_t, s_state_t, w_sac_t, deterministic=False)
            raw_u_np = aux["ppo_raw_u"].cpu().numpy()
            logp_np = aux["ppo_logp"].squeeze(-1).cpu().numpy()
            val_np = aux["ppo_value"].squeeze(-1).cpu().numpy()

            for i, aid_raw in enumerate(d_ids):
                aid = int(aid_raw)
                rew = float(decision_steps.reward[i])
                running_ep_reward[aid] += rew

                if aid in pending:
                    p = pending[aid]
                    buffer.add(
                        agent_id=aid,
                        vis=p["vis"],
                        state=p["state"],
                        raw_u=p["raw_u"],
                        act_disc=p["act_disc"],
                        logp=p["logp"],
                        value=p["value"],
                        reward=rew,
                        done=False,
                    )
                    total_steps += 1

                pending[aid] = {
                    "vis": s_vis_np[i],
                    "state": s_state_np[i],
                    "raw_u": raw_u_np[i],
                    "act_disc": disc_np[i],
                    "logp": float(logp_np[i]),
                    "value": float(val_np[i]),
                }

            adapter.send_actions_and_step(d_ids, cont_np, disc_np)
        else:
            adapter.send_actions_and_step(np.empty(0), np.empty((0, 3)), np.empty((0, 1)))

        if buffer.total_count >= cfg.ppo_rollout_steps:
            progress = min(1.0, total_steps / cfg.stage1_total_steps)
            cur_lr = cfg.ppo_lr + progress * (cfg.ppo_lr_end - cfg.ppo_lr)
            for pg in optimizer.param_groups:
                pg["lr"] = cur_lr

            last_values = {aid: p["value"] for aid, p in pending.items()}
            dataset = buffer.build_flat_dataset(last_values, device)
            stats = update_ppo(model, optimizer, dataset, cfg)

            if total_steps >= next_log_step:
                mean_ep_rew = float(np.mean(episode_rewards[-50:])) if episode_rewards else 0.0
                print(
                    f"[Stage 1 | Step {total_steps:>7d}/{cfg.stage1_total_steps}] "
                    f"EpRew(50): {mean_ep_rew:7.2f} | "
                    f"PiLoss: {stats['policy_loss']:.4f} | VLoss: {stats['value_loss']:.4f} | "
                    f"Ent: {stats['entropy']:.3f} | KL: {stats['approx_kl']:.4f}"
                )
                next_log_step += cfg.log_interval

            if total_steps >= next_save_step:
                ckpt = os.path.join(cfg.save_dir, f"stage1_step_{total_steps}.pt")
                torch.save(model.state_dict(), ckpt)
                next_save_step += cfg.save_interval

    final_ckpt = os.path.join(cfg.save_dir, "stage1_final.pt")
    torch.save(model.state_dict(), final_ckpt)
    print(f"[Stage 1 완료] 체크포인트 저장: {final_ckpt}")
    return final_ckpt


def update_sac(
    model: HyperModel,
    critic_optimizer: torch.optim.Optimizer,
    actor_optimizer: torch.optim.Optimizer,
    alpha_optimizer: torch.optim.Optimizer,
    log_alpha: torch.Tensor,
    batch: Dict[str, torch.Tensor],
    cfg: TrainConfig
) -> Dict[str, float]:
    alpha = log_alpha.exp().detach()

    with torch.no_grad():
        next_cont, next_disc_onehot, next_logp = model.evaluate_sac_actor_blended(
            batch["next_vis"], batch["next_state"], batch["next_w_sac"], detach_backbone=True
        )
        q1_next, q2_next = model.evaluate_sac_critics(
            batch["next_vis"], batch["next_state"], next_cont, next_disc_onehot, use_target=True
        )
        min_q_next = torch.min(q1_next, q2_next) - alpha * next_logp
        target_q = batch["reward"] + (1.0 - batch["done"]) * cfg.gamma * min_q_next

    q1_pred, q2_pred = model.evaluate_sac_critics(
        batch["vis"], batch["state"], batch["act_cont"], batch["act_disc_onehot"], use_target=False
    )
    critic_loss = F.mse_loss(q1_pred, target_q) + F.mse_loss(q2_pred, target_q)

    critic_optimizer.zero_grad(set_to_none=True)
    critic_loss.backward()
    nn.utils.clip_grad_norm_(model.parameters(), cfg.sac_max_grad_norm)
    critic_optimizer.step()

    blended_cont, blended_disc_onehot, logp = model.evaluate_sac_actor_blended(
        batch["vis"], batch["state"], batch["w_sac"], detach_backbone=True
    )
    q1_pi, q2_pi = model.evaluate_sac_critics(
        batch["vis"], batch["state"], blended_cont, blended_disc_onehot, use_target=False
    )
    min_q_pi = torch.min(q1_pi, q2_pi)
    actor_loss = (alpha * logp - min_q_pi).mean()

    actor_optimizer.zero_grad(set_to_none=True)
    actor_loss.backward()
    nn.utils.clip_grad_norm_(model.parameters(), cfg.sac_max_grad_norm)
    actor_optimizer.step()

    alpha_loss = -(log_alpha * (logp + cfg.sac_target_entropy).detach()).mean()
    alpha_optimizer.zero_grad(set_to_none=True)
    alpha_loss.backward()
    alpha_optimizer.step()

    model.sync_target_critics(tau=cfg.sac_tau)

    return {
        "critic_loss": float(critic_loss.item()),
        "actor_loss": float(actor_loss.item()),
        "alpha": float(log_alpha.exp().item()),
        "mean_q": float(min_q_pi.mean().item()),
    }


def train_stage2_or_3(
    adapter: UnityMLAgentsAdapter,
    model: HyperModel,
    stage_n: int,
    prev_ckpt_path: str,
    cfg: TrainConfig,
    device: torch.device
) -> str:
    assert stage_n in (2, 3)
    total_target_steps = cfg.stage2_total_steps if stage_n == 2 else cfg.stage3_total_steps
    base_lr = cfg.sac_stage2_lr if stage_n == 2 else cfg.sac_stage3_lr

    model.load_step(prev_ckpt_path, step_n=stage_n, device=device)
    model.train()
    log_trainable_params(model, stage_n)

    critic_param_groups = [
        {"params": list(model.sac_q1.parameters()) + list(model.sac_q2.parameters()), "lr": base_lr}
    ]
    if stage_n == 3:
        critic_param_groups.append({
            "params": [p for p in model.backbone.parameters() if p.requires_grad],
            "lr": base_lr * cfg.backbone_fine_tune_ratio,
        })

    actor_params = (
        list(model.sac_actor_net.parameters())
        + list(model.sac_actor_cont_mean.parameters())
        + list(model.sac_actor_cont_logstd.parameters())
        + list(model.sac_actor_disc_logits.parameters())
    )

    critic_optimizer = torch.optim.AdamW(critic_param_groups, weight_decay=1e-4)
    actor_optimizer = torch.optim.AdamW(actor_params, lr=base_lr, weight_decay=1e-4)

    log_alpha = torch.tensor(np.log(cfg.sac_init_alpha), dtype=torch.float32, device=device, requires_grad=True)
    alpha_optimizer = torch.optim.Adam([log_alpha], lr=base_lr)

    stacker = FrameStacker(stack_size=3, max_risk_score=0.9, image_size=96)
    replay_buffer = SACReplayBuffer(capacity=cfg.sac_buffer_size, stack_size=3)

    pending: Dict[int, Dict] = {}
    terminated_ids: Set[int] = set()
    episode_rewards: List[float] = []
    running_ep_reward: Dict[int, float] = defaultdict(float)
    recent_stats: List[Dict[str, float]] = []

    total_steps = 0
    next_log_step = cfg.log_interval
    next_save_step = cfg.save_interval

    while total_steps < total_target_steps:
        decision_steps, terminal_steps = adapter.get_steps()

        if len(terminal_steps) > 0:
            t_ids, t_vis, t_vec = adapter.extract_obs(terminal_steps)
            t_stack_vis, t_stack_state, t_w_sac = stacker.peek_next_obs(t_ids, t_vis, t_vec)

            for i, aid_raw in enumerate(t_ids):
                aid = int(aid_raw)
                rew = float(terminal_steps.reward[i])
                interrupted = bool(terminal_steps.interrupted[i])
                running_ep_reward[aid] += rew

                if aid in pending:
                    p = pending.pop(aid)
                    replay_buffer.add(
                        vis=p["vis"],
                        state=p["state"],
                        act_cont=p["act_cont"],
                        act_disc=p["act_disc"],
                        w_sac=p["w_sac"],
                        reward=rew,
                        next_vis=t_stack_vis[i],
                        next_state=t_stack_state[i],
                        next_w_sac=float(t_w_sac[i, 0]),
                        done=(not interrupted),
                    )
                    total_steps += 1

                episode_rewards.append(running_ep_reward.pop(aid, 0.0))
                terminated_ids.add(aid)

        d_ids, d_vis, d_vec = adapter.extract_obs(decision_steps)
        s_vis_t, s_state_t, w_sac_t = stacker.push_and_get(
            d_ids, d_vis, d_vec, terminated_ids, device
        )
        terminated_ids.clear()

        if len(d_ids) > 0:
            s_vis_np = s_vis_t.cpu().numpy()
            s_state_np = s_state_t.cpu().numpy()
            w_sac_np = w_sac_t.squeeze(-1).cpu().numpy()

            cont_np, disc_np, _ = model.act(s_vis_t, s_state_t, w_sac_t, deterministic=False)

            for i, aid_raw in enumerate(d_ids):
                aid = int(aid_raw)
                rew = float(decision_steps.reward[i])
                running_ep_reward[aid] += rew

                if aid in pending:
                    p = pending[aid]
                    replay_buffer.add(
                        vis=p["vis"],
                        state=p["state"],
                        act_cont=p["act_cont"],
                        act_disc=p["act_disc"],
                        w_sac=p["w_sac"],
                        reward=rew,
                        next_vis=s_vis_np[i],
                        next_state=s_state_np[i],
                        next_w_sac=float(w_sac_np[i]),
                        done=False,
                    )
                    total_steps += 1

                pending[aid] = {
                    "vis": s_vis_np[i],
                    "state": s_state_np[i],
                    "act_cont": cont_np[i],
                    "act_disc": disc_np[i],
                    "w_sac": float(w_sac_np[i]),
                }

            adapter.send_actions_and_step(d_ids, cont_np, disc_np)
        else:
            adapter.send_actions_and_step(np.empty(0), np.empty((0, 3)), np.empty((0, 1)))

        if replay_buffer.size >= cfg.sac_learning_starts:
            for _ in range(cfg.sac_updates_per_step):
                batch = replay_buffer.sample(cfg.sac_batch_size, device)
                st = update_sac(
                    model, critic_optimizer, actor_optimizer, alpha_optimizer, log_alpha, batch, cfg
                )
                recent_stats.append(st)

        if total_steps >= next_log_step and recent_stats:
            mean_ep_rew = float(np.mean(episode_rewards[-50:])) if episode_rewards else 0.0
            avg_q = float(np.mean([s["mean_q"] for s in recent_stats[-200:]]))
            avg_closs = float(np.mean([s["critic_loss"] for s in recent_stats[-200:]]))
            avg_aloss = float(np.mean([s["actor_loss"] for s in recent_stats[-200:]]))
            cur_alpha = recent_stats[-1]["alpha"]
            print(
                f"[Stage {stage_n} | Step {total_steps:>7d}/{total_target_steps}] "
                f"EpRew(50): {mean_ep_rew:7.2f} | Q: {avg_q:6.2f} | "
                f"CLoss: {avg_closs:.4f} | ALoss: {avg_aloss:.4f} | Alpha: {cur_alpha:.4f}"
            )
            next_log_step += cfg.log_interval

        if total_steps >= next_save_step:
            ckpt = os.path.join(cfg.save_dir, f"stage{stage_n}_sac_step_{total_steps}.pt")
            torch.save(model.state_dict(), ckpt)
            next_save_step += cfg.save_interval

    final_ckpt = os.path.join(cfg.save_dir, f"stage{stage_n}_final.pt")
    torch.save(model.state_dict(), final_ckpt)
    print(f"[Stage {stage_n} 완료] 체크포인트 저장: {final_ckpt}")
    return final_ckpt


def main():
    # 옵션
    parser = argparse.ArgumentParser()
    parser.add_argument("--env-path", type=str, default=None, help="빌드된 Unity 실행 파일 경로 (미지정 시 에디터 연결)")
    parser.add_argument("--worker-id", type=int, default=0)
    parser.add_argument("--stage", type=int, default=1, choices=[1, 2, 3], help="실행할 학습 단계 (1, 2, 3)")
    parser.add_argument("--resume-ckpt", type=str, default=None, help="다음 단계 진행 시 사용할 모델 파일")
    args = parser.parse_args()

    if args.stage in (2, 3) and not args.resume_ckpt:
        raise ValueError(f"Stage {args.stage} 실행을 위해 이전 단계의 체크포인트 파일이 필요")
    if args.resume_ckpt and not os.path.isfile(args.resume_ckpt):
        raise FileNotFoundError(f"체크포인트 파일을 찾을 수 없습니다: {args.resume_ckpt}")

    cfg = TrainConfig(env_path=args.env_path, worker_id=args.worker_id)
    os.makedirs(cfg.save_dir, exist_ok=True)

    np.random.seed(cfg.seed)
    torch.manual_seed(cfg.seed)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"실행 디바이스: {device} | 대상 학습 단계: Stage {args.stage}")

    engine_channel = EngineConfigurationChannel()
    engine_channel.set_configuration_parameters(time_scale=cfg.time_scale)

    env = UnityEnvironment(
        file_name=cfg.env_path,
        worker_id=cfg.worker_id,
        seed=cfg.seed,
        timeout_wait=300,
        side_channels=[engine_channel],
    )

    try:
        adapter = UnityMLAgentsAdapter(env)
        model = HyperModel(stack_size=3, bev_dim=128, state_dim=64, cont_dim=3, disc_dim=2).to(device)

        if args.stage == 1:
            if args.resume_ckpt:
                model.load_step(args.resume_ckpt, step_n=1, device=device)
            train_stage1(adapter, model, cfg, device)
        else:
            assert args.resume_ckpt is not None
            train_stage2_or_3(
                adapter=adapter,
                model=model,
                stage_n=args.stage,
                prev_ckpt_path=args.resume_ckpt,
                cfg=cfg,
                device=device,
            )
    finally:
        env.close()

if __name__ == "__main__":
    main()