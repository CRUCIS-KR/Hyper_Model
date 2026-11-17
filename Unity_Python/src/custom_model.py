import copy
from typing import Dict, List, Set, Tuple, Sequence
import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from torchvision.models import resnet50


# 강화학습 배치 크기 변동 및 추론 안정성을 위한 BatchNorm2d -> GroupNorm 변환
# 활성화 함수를 ReLU -> SiLU 변환 (음수 반영)
def replace(module: nn.Module, num_groups: int = 16) -> nn.Module:
    for name, child in module.named_children():
        if isinstance(child, nn.BatchNorm2d):
            num_channels = child.num_features
            groups = min(num_groups, num_channels)
            while num_channels % groups != 0:
                groups //= 2
            setattr(module, name, nn.GroupNorm(groups, num_channels))
        elif isinstance(child, nn.ReLU):
            setattr(module, name, nn.SiLU(inplace=True))
        else:
            replace(child, num_groups)
    return module


# stable_baseline3 표준 직교 가중치 초기화 사용
def init_orthogonal(module: nn.Module, gain: float = np.sqrt(2)):
    if isinstance(module, (nn.Linear, nn.Conv2d)):
        nn.init.orthogonal_(module.weight, gain=gain)
        if module.bias is not None:
            nn.init.zeros_(module.bias)


class ResNetEncoder(nn.Module):
    # 4채널 BEV(96x96) ResNet-50 인코더
    # 4x4 공간 풀링(Spatial Grid)으로 BEV 전후좌우 위치 정보 보존

    def __init__(self, in_channels: int = 4, out_dim: int = 128):
        super().__init__()
        backbone = resnet50(weights=None)
        backbone.conv1 = nn.Conv2d(in_channels, 64, kernel_size=3, stride=2, padding=1, bias=False)
        backbone.maxpool = nn.Identity()
        backbone = replace(backbone)

        self.stage = nn.Sequential(
            backbone.conv1,
            backbone.bn1,
            backbone.relu,
            backbone.layer1,  # 48x48
            backbone.layer2,  # 24x24
            backbone.layer3,  # 12x12
            backbone.layer4,  # 6x6
        )

        # 4x4 공간 정보 보존 및 채널 압축 (2048x6x6 -> 64x4x4 = 1024 -> out_dim)
        self.spatial_compress = nn.Sequential(
            nn.AdaptiveAvgPool2d((4, 4)),
            nn.Conv2d(2048, 64, kernel_size=1, bias=False),
            nn.GroupNorm(8, 64),
            nn.SiLU(),
            nn.Flatten(),
            nn.Linear(64 * 4 * 4, out_dim),
            nn.LayerNorm(out_dim),
            nn.SiLU()
        )
        self.spatial_compress.apply(init_orthogonal)

    def forward(self, vis: torch.Tensor) -> torch.Tensor:
        return self.spatial_compress(self.stage(vis))


class MLPEncoder(nn.Module):
    # 6차원 차량 상태 MLP 인코더

    def __init__(self, in_dim: int = 6, out_dim: int = 64):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(in_dim, 64),
            nn.LayerNorm(64),
            nn.SiLU(),
            nn.Linear(64, out_dim),
            nn.LayerNorm(out_dim),
            nn.SiLU()
        )
        self.net.apply(init_orthogonal)

    def forward(self, state: torch.Tensor) -> torch.Tensor:
        return self.net(state)


class FrameStacker:
    # 멀티 에이전트 환경에서 agent_id 별로 수집 (B = 요청 에이전트 수, 배치 크기)
    # 센서 정보와 위험도 점수를 프레임 단위로 관리 (시계열)
    # 프레임 스택 기본값은 3장 (stack_size)
    # 스택 대표 위험도는 평균값 사용

    def __init__(self, stack_size: int = 3, max_risk_score: float = 0.9, image_size: int = 96):
        self.stack_size = stack_size
        self.max_risk_score = max_risk_score
        self.image_size = image_size
        self.vis_buffers: Dict[int, np.ndarray] = {}
        self.state_buffers: Dict[int, np.ndarray] = {}
        self.risk_buffers: Dict[int, np.ndarray] = {}

    def reset_agent(self, agent_id: int):
        self.vis_buffers.pop(agent_id, None)
        self.state_buffers.pop(agent_id, None)
        self.risk_buffers.pop(agent_id, None)

    def reset_all(self):
        self.vis_buffers.clear()
        self.state_buffers.clear()
        self.risk_buffers.clear()

    def validate_inputs(self, vis_batch: np.ndarray, vec_batch: np.ndarray):
        expected_vis_shape = (4, self.image_size, self.image_size)
        if vis_batch.ndim != 4 or vis_batch.shape[1:] != expected_vis_shape:
            raise ValueError(
                f"센서 관측 형태 불일치: expected (N, 4, {self.image_size}, {self.image_size}), got {vis_batch.shape}")
        if vec_batch.ndim != 2 or vec_batch.shape[1] != 7:
            raise ValueError(f"벡터 관측 형태 불일치: expected (N, 7), got {vec_batch.shape}")

    def peek_next_obs(
            self,
            agent_ids: np.ndarray,
            vis_batch: np.ndarray,
            vec_batch: np.ndarray,
    ) -> Tuple[np.ndarray, np.ndarray, np.ndarray]:
        # 에피소드 종료(TerminalStep) 직전 관측의 프레임 스택을 버퍼 변경 없이 구성

        n = len(agent_ids)
        if n == 0:
            return (
                np.empty((0, self.stack_size, 4, self.image_size, self.image_size), dtype=np.float32),
                np.empty((0, self.stack_size, 6), dtype=np.float32),
                np.empty((0, 1), dtype=np.float32),
            )

        self.validate_inputs(vis_batch, vec_batch)
        out_vis = np.empty((n, self.stack_size, 4, self.image_size, self.image_size), dtype=np.float32)
        out_state = np.empty((n, self.stack_size, 6), dtype=np.float32)
        out_weight = np.empty((n, 1), dtype=np.float32)

        for i in range(n):
            aid = int(agent_ids[i])
            vis = vis_batch[i]
            state = vec_batch[i, :6]
            valid_risk = float(np.clip(vec_batch[i, 6], 0.0, self.max_risk_score))

            if aid not in self.vis_buffers:
                out_vis[i] = np.repeat(vis[None, ...], self.stack_size, axis=0)
                out_state[i] = np.repeat(state[None, ...], self.stack_size, axis=0)
                out_weight[i, 0] = valid_risk
            else:
                vb = self.vis_buffers[aid].copy()
                vb[:-1] = vb[1:]
                vb[-1] = vis

                sb = self.state_buffers[aid].copy()
                sb[:-1] = sb[1:]
                sb[-1] = state

                rb = self.risk_buffers[aid].copy()
                rb[:-1] = rb[1:]
                rb[-1] = valid_risk

                out_vis[i] = vb
                out_state[i] = sb
                out_weight[i, 0] = rb.mean()

        return out_vis, out_state, out_weight

    def push_and_get(
            self,
            agent_ids: np.ndarray,
            vis_batch: np.ndarray,
            vec_batch: np.ndarray,
            terminated_ids: Set[int],
            device: torch.device
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        # 프레임 스택킹

        for tid in terminated_ids:
            self.reset_agent(int(tid))

        n = len(agent_ids)
        if n == 0:
            return (
                torch.empty((0, self.stack_size, 4, self.image_size, self.image_size), dtype=torch.float32,
                            device=device),
                torch.empty((0, self.stack_size, 6), dtype=torch.float32, device=device),
                torch.empty((0, 1), dtype=torch.float32, device=device),
            )

        self.validate_inputs(vis_batch, vec_batch)
        out_vis = np.empty((n, self.stack_size, 4, self.image_size, self.image_size), dtype=np.float32)
        out_state = np.empty((n, self.stack_size, 6), dtype=np.float32)
        out_weight = np.empty((n, 1), dtype=np.float32)

        for i in range(n):
            aid = int(agent_ids[i])
            vis = vis_batch[i]
            state = vec_batch[i, :6]
            valid_risk = float(np.clip(vec_batch[i, 6], 0.0, self.max_risk_score))

            if aid not in self.vis_buffers:
                self.vis_buffers[aid] = np.repeat(vis[None, ...], self.stack_size, axis=0)
                self.state_buffers[aid] = np.repeat(state[None, ...], self.stack_size, axis=0)
                self.risk_buffers[aid] = np.full((self.stack_size,), valid_risk, dtype=np.float32)
            else:
                vb = self.vis_buffers[aid]
                vb[:-1] = vb[1:]
                vb[-1] = vis

                sb = self.state_buffers[aid]
                sb[:-1] = sb[1:]
                sb[-1] = state

                rb = self.risk_buffers[aid]
                rb[:-1] = rb[1:]
                rb[-1] = valid_risk

            out_vis[i] = self.vis_buffers[aid]
            out_state[i] = self.state_buffers[aid]
            out_weight[i, 0] = self.risk_buffers[aid].mean()

        return (
            torch.from_numpy(out_vis).to(device=device, non_blocking=True),
            torch.from_numpy(out_state).to(device=device, non_blocking=True),
            torch.from_numpy(out_weight).to(device=device, non_blocking=True),
        )


class FusionEncoder(nn.Module):
    # 프레임별 센서 정보(128) + 상태 정보(64) = 192차원 Concat
    # 프레임을 순서대로 결합하여 [B, 576] 텐서를 PPO 및 SAC에 전달

    def __init__(self, stack_size: int = 3, bev_dim: int = 128, state_dim: int = 64):
        super().__init__()
        self.stack_size = stack_size
        self.bev_encoder = ResNetEncoder(in_channels=4, out_dim=bev_dim)
        self.state_encoder = MLPEncoder(in_dim=6, out_dim=state_dim)
        self.output_dim = (bev_dim + state_dim) * stack_size  # 576

    def forward(self, stacked_vis: torch.Tensor, stacked_state: torch.Tensor) -> torch.Tensor:
        B, K, C, H, W = stacked_vis.shape
        bev_feat = self.bev_encoder(stacked_vis.reshape(B * K, C, H, W))
        state_feat = self.state_encoder(stacked_state.reshape(B * K, -1))
        frame_concat = torch.cat([bev_feat, state_feat], dim=-1)
        return frame_concat.reshape(B, K * frame_concat.shape[-1])


class HyperModel(nn.Module):
    # PPO + SAC 합성 신경망 (stable_baseline 표준)
    # 동일한 프레임 스태킹 특징([B, 576])을 PPO와 SAC의 독립 은닉층에 동시 입력
    # 위험도 평균 가중치(w_sac: 0.0 ~ 0.9)로 행동 합성: (1 - w_sac) * a_PPO + w_sac * a_SAC
    # 단계 별 학습 파이프라인 적용 (모델 파라미터 갱신)

    LOG_2: float = float(np.log(2.0))

    def __init__(
            self,
            stack_size: int = 3,
            bev_dim: int = 128,
            state_dim: int = 64,
            cont_dim: int = 3, # 엑셀, 브레이크, 조향
            disc_dim: int = 2, # 기어 (D, R)
    ):
        super().__init__()
        self.cont_dim = cont_dim
        self.disc_dim = disc_dim
        self.training_step = 1

        self.backbone = FusionEncoder(
            stack_size=stack_size, bev_dim=bev_dim, state_dim=state_dim
        )
        in_dim = self.backbone.output_dim

        # ---------------- [PPO] ----------------

        self.ppo_actor_net = nn.Sequential(
            nn.Linear(in_dim, 256), nn.SiLU(),
            nn.Linear(256, 256), nn.SiLU()
        )
        self.ppo_actor_cont_mean = nn.Linear(256, cont_dim)
        self.ppo_actor_cont_logstd = nn.Parameter(torch.zeros(1, cont_dim))
        self.ppo_actor_disc_logits = nn.Linear(256, disc_dim)

        self.ppo_critic_net = nn.Sequential(
            nn.Linear(in_dim, 256), nn.SiLU(),
            nn.Linear(256, 256), nn.SiLU(),
            nn.Linear(256, 1)
        )

        # ---------------- [SAC] ----------------
        # 두 개의 크리틱을 통한 평가 (연속, 이산 행동)
        # 타켓 크리틱을 통해 기준 생성

        self.sac_actor_net = nn.Sequential(
            nn.Linear(in_dim, 256), nn.SiLU(),
            nn.Linear(256, 256), nn.SiLU()
        )
        self.sac_actor_cont_mean = nn.Linear(256, cont_dim)
        self.sac_actor_cont_logstd = nn.Linear(256, cont_dim)
        self.sac_actor_disc_logits = nn.Linear(256, disc_dim)

        q_in_dim = in_dim + cont_dim + disc_dim
        self.sac_q1 = nn.Sequential(
            nn.Linear(q_in_dim, 256), nn.SiLU(),
            nn.Linear(256, 256), nn.SiLU(),
            nn.Linear(256, 1)
        )
        self.sac_q2 = nn.Sequential(
            nn.Linear(q_in_dim, 256), nn.SiLU(),
            nn.Linear(256, 256), nn.SiLU(),
            nn.Linear(256, 1)
        )

        # 직교 초기화
        for net in [self.ppo_actor_net, self.ppo_critic_net, self.sac_actor_net, self.sac_q1, self.sac_q2]:
            net.apply(init_orthogonal)
        init_orthogonal(self.ppo_actor_cont_mean, gain=0.01)
        init_orthogonal(self.ppo_actor_disc_logits, gain=0.01)
        init_orthogonal(self.sac_actor_cont_mean, gain=0.01)
        init_orthogonal(self.sac_actor_disc_logits, gain=0.01)

        # SAC Target Twin Critics
        self.sac_q1_target = copy.deepcopy(self.sac_q1)
        self.sac_q2_target = copy.deepcopy(self.sac_q2)
        self.set_requires_grad([self.sac_q1_target, self.sac_q2_target], False)

        self.set_training_step(1)


    @staticmethod
    def set_requires_grad(modules: Sequence[nn.Module], flag: bool):
        for m in modules:
            for p in m.parameters():
                p.requires_grad = flag


    @torch.no_grad()
    def sync_target_critics(self, tau: float = 1.0):
        # Target Critics Polyak 평균 업데이트

        for p, p_targ in zip(self.sac_q1.parameters(), self.sac_q1_target.parameters()):
            p_targ.data.mul_(1.0 - tau).add_(p.data, alpha=tau)
        for p, p_targ in zip(self.sac_q2.parameters(), self.sac_q2_target.parameters()):
            p_targ.data.mul_(1.0 - tau).add_(p.data, alpha=tau)


    def set_training_step(self, step_n: int):
        # 단계별 학습 파라미터 동결/해제, Target Critic 동기화 (SAC 사용 시 tau = 1.0)

        if step_n not in (1, 2, 3):
            raise ValueError(f"학습 단계 적용 오류: {step_n}. step_n = 1 or 2 or 3")
        self.training_step = step_n

        ppo_modules = [
            self.ppo_actor_net, self.ppo_actor_cont_mean,
            self.ppo_actor_disc_logits, self.ppo_critic_net
        ]
        sac_modules = [
            self.sac_actor_net, self.sac_actor_cont_mean,
            self.sac_actor_cont_logstd, self.sac_actor_disc_logits,
            self.sac_q1, self.sac_q2
        ]

        # 1단계: 백본 + PPO 전체 학습
        if step_n == 1:
            self.set_requires_grad([self.backbone, *ppo_modules], True)
            self.ppo_actor_cont_logstd.requires_grad = True
            self.set_requires_grad(sac_modules, False)

        # 2단계: 백본 + PPO 동결, SAC만 학습
        elif step_n == 2:
            self.set_requires_grad([self.backbone, *ppo_modules], False)
            self.ppo_actor_cont_logstd.requires_grad = False
            self.set_requires_grad(sac_modules, True)
            self.sync_target_critics(tau=1.0)

        # 3단계: PPO 동결, 백본 + SAC 미세 조정
        elif step_n == 3:
            self.set_requires_grad([self.backbone, *sac_modules], True)
            self.set_requires_grad(ppo_modules, False)
            self.ppo_actor_cont_logstd.requires_grad = False
            self.sync_target_critics(tau=1.0)


    def load_step(self, checkpoint_path: str, step_n: int, device: torch.device):
        # 학습된 모델(.pt) 로드
        # 학습 단계 반영 및 크리틱 동기화

        state_dict = torch.load(checkpoint_path, map_location=device, weights_only=True)
        incompat = self.load_state_dict(state_dict, strict=False)
        unexpected = [k for k in incompat.missing_keys if not k.startswith(("sac_q1_target", "sac_q2_target"))]
        if unexpected or incompat.unexpected_keys:
            raise RuntimeError(
                f"Checkpoint key mismatch -> missing: {unexpected}, unexpected: {incompat.unexpected_keys}")
        self.set_training_step(step_n)


    def get_optimizer_param_groups(self, base_lr: float = 3e-4, backbone_fine_tune_ratio: float = 0.1) -> List[Dict]:
        # 단게에 따른 학습률 반영

        if self.training_step == 1:
            return [{"params": [p for p in self.parameters() if p.requires_grad], "lr": base_lr}]
        elif self.training_step == 2:
            return [{"params": [p for p in self.parameters() if p.requires_grad], "lr": base_lr}]
        else:
            backbone_params = [p for p in self.backbone.parameters() if p.requires_grad]
            sac_params = [
                p for n, p in self.named_parameters()
                if p.requires_grad and not n.startswith("backbone.")
            ]
            return [
                {"params": backbone_params, "lr": base_lr * backbone_fine_tune_ratio},
                {"params": sac_params, "lr": base_lr},
            ]


    @staticmethod
    def mapping_car_range(u: torch.Tensor) -> torch.Tensor:
        # 엑셀/브레이크 -> [0.0, 1.0], 조향 -> [-1.0, 1.0]
        tanh_u = torch.tanh(u)
        throttle_brake = (tanh_u[:, :2] + 1.0) * 0.5
        steer = tanh_u[:, 2:3]
        return torch.cat([throttle_brake, steer], dim=-1)


    @classmethod
    def squashed_log_det_jacobian(cls, u: torch.Tensor) -> torch.Tensor:
        """
        제어 범위 변환에 대한 정확한 로그 야코비안 행렬식 합산:
        - u[:, :2] (throttle, brake): a = 0.5 * (tanh(u) + 1) -> log|da/du| = log(1 - tanh^2(u)) - log(2)
        - u[:, 2:3] (steer):          a = tanh(u)              -> log|da/du| = log(1 - tanh^2(u))
        """
        # -1~1 사이로 압축하면서 생기는 쏠림 현상을 보정
        # log(1 - tanh^2(u)) = 2 * (log(2) - u - softplus(-2u))

        tanh_log_det = 2.0 * (cls.LOG_2 - u - F.softplus(-2.0 * u))
        return tanh_log_det.sum(dim=-1, keepdim=True) - 2.0 * cls.LOG_2

    def sample_squashed_gaussian(
            self, mean: torch.Tensor, logstd: torch.Tensor, deterministic: bool = False
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor]:

        # 평균 샘플링
        if deterministic:
            action = self.mapping_car_range(mean)
            zero_logp = torch.zeros((mean.shape[0], 1), dtype=mean.dtype, device=mean.device)
            return action, mean, zero_logp

        # 정규 분포 샘플링
        std = torch.exp(logstd.clamp(-4.0, 2.0))
        normal = torch.distributions.Normal(mean, std)
        u = normal.rsample().clamp(-10.0, 10.0)

        # log p(a) = log p(u) - log|det(da/du)|
        logp = normal.log_prob(u).sum(dim=-1, keepdim=True) - self.squashed_log_det_jacobian(u)
        action = self.mapping_car_range(u)
        return action, u, logp

    def logp_squashed_gaussian(
            self, mean: torch.Tensor, logstd: torch.Tensor, raw_u: torch.Tensor
    ) -> torch.Tensor:
        # PPO 업데이트 전용 버퍼 구현

        std = torch.exp(logstd.clamp(-4.0, 2.0))
        normal = torch.distributions.Normal(mean, std)
        u = raw_u.clamp(-10.0, 10.0)
        return normal.log_prob(u).sum(dim=-1, keepdim=True) - self.squashed_log_det_jacobian(u)

    @torch.no_grad()
    def act(
            self,
            stacked_vis: torch.Tensor,
            stacked_state: torch.Tensor,
            w_sac: torch.Tensor,
            deterministic: bool = False
    ) -> Tuple[np.ndarray, np.ndarray, Dict[str, torch.Tensor]]:
        stacked_feat = self.backbone(stacked_vis, stacked_state)

        ppo_h = self.ppo_actor_net(stacked_feat)
        ppo_mean = self.ppo_actor_cont_mean(ppo_h)
        ppo_disc_probs = F.softmax(self.ppo_actor_disc_logits(ppo_h), dim=-1)

        # 1단계 시 단독 사용
        if self.training_step == 1:
            ppo_logstd = self.ppo_actor_cont_logstd.expand_as(ppo_mean)
            ppo_cont, ppo_raw_u, ppo_logp_cont = self.sample_squashed_gaussian(
                ppo_mean, ppo_logstd, deterministic=deterministic
            )
            final_disc = (
                torch.argmax(ppo_disc_probs, dim=-1, keepdim=True)
                if deterministic
                else torch.multinomial(ppo_disc_probs, num_samples=1)
            )
            ppo_logp_disc = torch.log(ppo_disc_probs.gather(1, final_disc) + 1e-8)
            ppo_value = self.ppo_critic_net(stacked_feat)

            aux = {
                "ppo_raw_u": ppo_raw_u,
                "ppo_logp": ppo_logp_cont + ppo_logp_disc,
                "ppo_value": ppo_value,
                "final_cont": ppo_cont,
                "final_disc": final_disc,
                "w_sac": torch.zeros_like(w_sac),
            }
            return ppo_cont.cpu().numpy(), final_disc.cpu().numpy().astype(np.int32), aux

        # 그 외 단계 적용
        ppo_cont = self.mapping_car_range(ppo_mean)
        w_ppo = 1.0 - w_sac

        sac_h = self.sac_actor_net(stacked_feat)
        sac_mean = self.sac_actor_cont_mean(sac_h)
        sac_logstd = self.sac_actor_cont_logstd(sac_h)
        sac_cont, _, _ = self.sample_squashed_gaussian(
            sac_mean, sac_logstd, deterministic=deterministic
        )
        sac_disc_probs = F.softmax(self.sac_actor_disc_logits(sac_h), dim=-1)

        final_cont = w_ppo * ppo_cont + w_sac * sac_cont
        final_disc_probs = w_ppo * ppo_disc_probs + w_sac * sac_disc_probs

        final_disc = (
            torch.argmax(final_disc_probs, dim=-1, keepdim=True)
            if deterministic
            else torch.multinomial(final_disc_probs, num_samples=1)
        )

        aux = {
            "final_cont": final_cont,
            "final_disc": final_disc,
            "w_sac": w_sac,
        }
        return final_cont.cpu().numpy(), final_disc.cpu().numpy().astype(np.int32), aux

    def evaluate_ppo(
            self,
            stacked_vis: torch.Tensor,
            stacked_state: torch.Tensor,
            ppo_raw_u: torch.Tensor,
            act_disc: torch.Tensor
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
        # PPO 평가

        assert self.training_step == 1, "1단계 평가 호출"
        stacked_feat = self.backbone(stacked_vis, stacked_state)

        ppo_h = self.ppo_actor_net(stacked_feat)
        ppo_mean = self.ppo_actor_cont_mean(ppo_h)
        ppo_logstd = self.ppo_actor_cont_logstd.expand_as(ppo_mean)
        logp_cont = self.logp_squashed_gaussian(ppo_mean, ppo_logstd, ppo_raw_u)

        std = torch.exp(ppo_logstd.clamp(-4.0, 2.0))
        entropy_cont = torch.distributions.Normal(ppo_mean, std).entropy().sum(dim=-1, keepdim=True)

        logits_disc = self.ppo_actor_disc_logits(ppo_h)
        dist_disc = torch.distributions.Categorical(logits=logits_disc)
        logp_disc = dist_disc.log_prob(act_disc.squeeze(-1)).unsqueeze(-1)
        entropy_disc = dist_disc.entropy().unsqueeze(-1)

        value = self.ppo_critic_net(stacked_feat)
        return logp_cont + logp_disc, entropy_cont + entropy_disc, value

    def evaluate_sac_actor_blended(
            self,
            stacked_vis: torch.Tensor,
            stacked_state: torch.Tensor,
            w_sac: torch.Tensor,
            detach_backbone: bool = True
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor]:

        # 동결된 PPO와 SAC의 위험도 합성 유효 행동 및 로그 확률 산출

        assert self.training_step in (2, 3), "2, 3단계 평가 호출"
        if detach_backbone:
            with torch.no_grad():
                stacked_feat = self.backbone(stacked_vis, stacked_state)
        else:
            stacked_feat = self.backbone(stacked_vis, stacked_state)

        w_ppo = 1.0 - w_sac

        with torch.no_grad():
            ppo_h = self.ppo_actor_net(stacked_feat)
            ppo_cont = self.mapping_car_range(self.ppo_actor_cont_mean(ppo_h))
            ppo_disc_probs = F.softmax(self.ppo_actor_disc_logits(ppo_h), dim=-1)

        sac_h = self.sac_actor_net(stacked_feat)
        sac_mean = self.sac_actor_cont_mean(sac_h)
        sac_logstd = self.sac_actor_cont_logstd(sac_h)
        sac_cont, _, logp_cont = self.sample_squashed_gaussian(sac_mean, sac_logstd, deterministic=False)

        sac_logits_disc = self.sac_actor_disc_logits(sac_h)
        sac_probs_disc = F.softmax(sac_logits_disc, dim=-1)
        sac_log_probs_disc = F.log_softmax(sac_logits_disc, dim=-1)
        sac_disc_onehot = F.gumbel_softmax(sac_logits_disc, tau=0.5, hard=True)
        logp_disc = (sac_probs_disc * sac_log_probs_disc).sum(dim=-1, keepdim=True)

        blended_cont = w_ppo * ppo_cont + w_sac * sac_cont
        blended_disc_onehot = w_ppo * ppo_disc_probs + w_sac * sac_disc_onehot

        return blended_cont, blended_disc_onehot, logp_cont + logp_disc


    def evaluate_sac_critics(
        self,
        stacked_vis: torch.Tensor,
        stacked_state: torch.Tensor,
        act_cont: torch.Tensor,
        act_disc_onehot: torch.Tensor,
        use_target: bool = False
    ) -> Tuple[torch.Tensor, torch.Tensor]:
        # 이중 크리틱 평가

        assert self.training_step in (2, 3), "2, 3단계 평가 호출"
        if use_target:
            with torch.no_grad():
                stacked_feat = self.backbone(stacked_vis, stacked_state)
                q_in = torch.cat([stacked_feat, act_cont, act_disc_onehot], dim=-1)
                return self.sac_q1_target(q_in), self.sac_q2_target(q_in)

        stacked_feat = self.backbone(stacked_vis, stacked_state)
        q_in = torch.cat([stacked_feat, act_cont, act_disc_onehot], dim=-1)
        return self.sac_q1(q_in), self.sac_q2(q_in)