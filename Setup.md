# Hyper-model 새 Windows PC 세팅

## 고정 환경

| 항목 | 버전/조건 |
|---|---|
| 운영체제 | Windows x64 |
| Unity Editor | **6000.3.19f1** — 소스 수정·재빌드 시 필요 |
| Python | **3.10.12**, Conda 환경 이름 `ct` |
| PyTorch | **2.5.1** |
| torchvision | **0.20.1** |
| NVIDIA 경로 | PyTorch CUDA **12.4** 배포판과 호환되는 GPU·드라이버 |
| CPU 경로 | 동일한 PyTorch/torchvision의 CPU 배포판 |
| Unity ML-Agents 패키지 | **4.2.0**, `Packages/manifest.json` |
| Python mlagents-envs | **1.1.0**, `requirements-runtime.txt` |
| NumPy | **1.23.5** |

## 1. 압축 풀기

1. 프로젝트 ZIP을 새 폴더에 풉니다. 예: `C:\work\Hyper-model`.
2. 빌드 ZIP도 압축 해제합니다.
3. 빌드 ZIP의 `Build` 폴더와 `BUILD_INFO.json`을 프로젝트 루트에 넣습니다.
4. 아래 구조인지 확인합니다. `Build` 안에 다시 `Build`가 들어가지 않도록 주의합니다.

Hyper-model/
├─ Assets/
├─ Packages/
├─ ProjectSettings/
├─ python/
├─ train.py
├─ setup_windows.cmd
├─ check_setup.py
├─ BUILD_INFO.json
└─ Build/
   └─ Hyper/
      ├─ Hyper.exe
      ├─ Hyper_Data/
      └─ 나머지 DLL·런타임 파일

Unity Editor로만 실행한다면 빌드 ZIP은 필요하지 않습니다.
`--exe` 옵션으로 실행하려면 빌드 ZIP을 추가해야 합니다.

## 2. Python 환경 설치

1. [Conda의 Windows 설치 안내](https://docs.conda.io/projects/conda/en/latest/user-guide/install/windows.html)에 따라 Miniconda 또는 Anaconda를 설치합니다.
2. 설치 후*Miniconda Prompt 또는 Anaconda Prompt 를 새로 엽니다.
3. NVIDIA GPU 사용 시 해당 GPU에 맞는 NVIDIA 드라이버도 설치합니다. `nvidia-smi`로 인식 여부를 확인합니다.

NVIDIA GPU로 설치:

```bat
cd /d C:\work\Hyper-model
setup_windows.cmd cuda
```

GPU 없이 CPU로 설치:

```bat
cd /d C:\work\Hyper-model
setup_windows.cmd cpu
```

자동 설치와 수동 설치는 둘 중 하나만 실행. setup_windows.cmd로 설치했다면 아래의 conda env create부터 시작하는 수동 설치 명령은 건너뜁니다.

```bat
conda env create -f environment.yml
conda activate ct
python -m pip install torch==2.5.1 torchvision==0.20.1 --index-url https://download.pytorch.org/whl/cu124
python -m pip install -r requirements-runtime.txt
python -m pip check
python check_setup.py --device cuda
```

CPU 설치 시 PyTorch 설치 명령의 URL을 `https://download.pytorch.org/whl/cpu`로 바꾸고 마지막 옵션은 `--device cpu`로 사용합니다. GPU용과 CPU용을 같은 환경에 순서대로 설치하지 말고 한 가지를 선택

## 3. 설치 확인

새 터미널을 열 때마다 환경을 활성화합니다.

```bat
conda activate ct
cd /d C:\work\Hyper-model
python check_setup.py --device auto
python train.py --help
```

`check_setup.py`는 Python·필수 패키지 버전, PyTorch 실행 장치, 학습 명령 파서와 포함된 빌드의 필수 파일·해시를 확인합니다.

## 4. 포함된 EXE로 새 학습 시작

핵심 학습 명령어
가상환경 활성화 후
Python train.py 뒤에 옵션 설정
--name 이번 저장 모델의 이름 지정
--stage 알고리즘 학습 단계 선택 (1,2,3)
1단계 = 공유 인코더 + PPO
2단계 = 공유 인코더와 PPO 고정 후 SAC만 학습
3단계 = 공유 인코더 및 SAC 
--resume 기존 모델을 불러와 이어학습
--steps 학습할 추가 샘플 수 지정
--exe 실행파일로 학습 (1~3개 지정 가능)
--time-scale 배속 지정
--ppo-longitudinal-std 가감속 탐색 표준편차
--ppo-steering-std 조향 표준편차
--ppo-lr, --ppo-lr-end 시작/종료 학습률 지정
--eval 저장 모델 주행 시 사용

예시

```bat
conda activate ct
cd /d C:\work\Hyper-model
python train.py --stage 1 --name test --steps 100000 --exe 1 // 실행파일 1개로 이름 test로 스테이지1(PPO) 100000스텝 학습
python train.py --stage 1 --name test --resume stage1_test --steps 100000 --exe 2
```

- `Build/Hyper/Hyper.exe`를 Python이 자동 실행합니다. EXE를 먼저 수동으로 실행하지 마세요.
- CPU 설치 시 명령 끝에 `--device cpu`를 추가합니다.
- Ctrl+C를 한 번 누르면 현재 작업을 마치고 저장합니다. 저장 완료를 기다립니다.
- 결과는 `agent/fusion3/ 에 생성됩니다.

Stage2/3 예시 — 앞 단계 학습을 완료한 후 실행합니다:

```bat
python train.py --stage 2 --name test2 --resume stage1_test1 --steps 100000 --exe 1
python train.py --stage 3 --name test3 --resume stage2_test2 --steps 100000 --exe 1
```

저장한 모델 평가:

```bat
python train.py --stage 1 --eval --resume stage1_test
이후 유니티에서 원하는 트랙 1 ~ 5 를 연 후 플레이
```

평가의 `--stage`는 저장 모델 단계에 맞춥니다. 평가는 차량 1대를 사용하며 가중치를 갱신하지 않습니다.

## 5. Unity 소스 수정·재빌드

1. [Unity Hub/다운로드 아카이브](https://unity.com/releases/editor/archive)에서 **6000.3.19f1**을 설치합니다. 최초 실행 시 Unity 계정과 에디터 라이선스 활성화가 필요할 수 있습니다.
2. Windows용 빌드 지원을 설치합니다. 현재 Windows 빌드에는 Mono 런타임이 포함되며, IL2CPP로 전환하지 않습니다.
3. Unity Hub의 프로젝트 추가에서 `Assets`가 들어 있는 `Hyper-model` 루트를 선택합니다.
4. 최초 임포트와 패키지 다운로드가 끝날 때까지 기다립니다. `Library`는 자동으로 생성됩니다.
5. 학습 씬 `Assets/Scenes/Training_4Tracks_Parallel.unity`를 엽니다.
6. EXE 재빌드는 **Tools → Hyper → Build Training Executable**을 사용합니다. (파일 수정 뒤에도 사용하여야 빌드파일에도 적용)

에디터에 직접 연결할 때는 EXE 옵션 없이 Python을 실행한 뒤 Unity에서 학습 씬의 Play를 누릅니다.

소스 ZIP에는 `Assets`와 필요한 `.meta`, `Packages`, `ProjectSettings`, Python 소스, 고정 의존성, 설치 도구, 실행 빌드를 포함