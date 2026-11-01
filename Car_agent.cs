using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Sensors;
using Unity.MLAgents.Actuators;

[RequireComponent(typeof(Car_control))]
public class CarAgent : Agent
{
    private Car_control carController;
    private Rigidbody carRigidbody;
    private VehicleState vehicleState; // 차량 상태, 위험도
    private VehicleFusionSensor fusionSensor; // 4채널 센서
    
    //[Header("Environment")]
    //public Env_Manager Env_Manager; // 외부 환경 상호작용 관리 스크립트 (랜덤 스폰 관리, 상호작용 보상 및 에피소드 관리)

    // 스크립트 연결 및 활성화
    public override void Initialize()
    {
        carController = GetComponent<Car_control>();
        carRigidbody = GetComponent<Rigidbody>();
        vehicleState = GetComponent<VehicleState>();
        fusionSensor = GetComponent<VehicleFusionSensor>();
        carController.AgentControl = true; // 에이전트 제어
    }
    
    // 센서 가동
    protected override void OnEnable()
    {
        base.OnEnable();
        // 준비 완료 이벤트
        if (fusionSensor != null)
        {
            fusionSensor.FrameReady += OnVisionFrameReady;
        }
    }
    
    // 센서 중지
    protected override void OnDisable()
    {
        base.OnDisable();
        // 해제
        if (fusionSensor != null)
        {
            fusionSensor.FrameReady -= OnVisionFrameReady;
        }
    }
    
    // 4채널 센서 정보 준비 시 호출
    private void OnVisionFrameReady(VehicleFusionSensor sensor)
    {
        // 비전 데이터와 벡터 데이터의 시간이 동기화
        // ML-Agents에게 현재 상태를 파이썬으로 전송하고 행동을 받아오라고 요청
        RequestDecision(); 
    }

    // 에피소드 초기화
    public override void OnEpisodeBegin()
    {
        // 물리 상태 초기화
        carRigidbody.linearVelocity = Vector3.zero;
        carRigidbody.angularVelocity = Vector3.zero;
        
        /*
        if (Env_Manager != null)
        {
            매니저로 부터 받은 랜덤 스폰 좌표 및 값 초기화
        }
        */
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        // RequestDecision()이 호출된 직후 실행
        // MLP 벡터 데이터 추가 (MLP 입력 + 최종 위험도 점수), 파이썬에서 슬라이싱해서 관리
        // 4채널 이미지는 자동으로 병렬 전송됨
        float[] stateObservation = vehicleState.GetObservationTensor();
        foreach (float obs in stateObservation)
        {
            sensor.AddObservation(obs);
        }
        sensor.AddObservation(vehicleState.RiskScore);
    }

    // 신경망 결과 반영 및 보상 측정
    public override void OnActionReceived(ActionBuffers actions)
    {
        // 연속 행동
        float throttle = actions.ContinuousActions[0]; // 0 ~ 1
        float brake = actions.ContinuousActions[1];    // 0 ~ 1
        float steer = actions.ContinuousActions[2];    // -1 ~ 1

        // 이산 행동
        int gearState = actions.DiscreteActions[0];    // 0(후진), 1(전진)

        // 차량 움직임 입력
        carController.SetAgentInput(throttle, brake, steer, gearState);
        
        // 내부 보상 적용 (차량 상태 관련)
        InternalRewards();
    }

    private void InternalRewards()
    {
        // 차량 상태 기반 보상 로직 처리
        // 외부 요소와 상호작용을 통한 보상 로직은 Env_Manager에서 처리해서 보상 전달
    }

    // 직접 조작 확인
    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var continuousActions = actionsOut.ContinuousActions;
        var discreteActions = actionsOut.DiscreteActions;

        continuousActions[0] = Input.GetKey(KeyCode.UpArrow) ? 1f : 0f;    // Throttle
        continuousActions[1] = Input.GetKey(KeyCode.DownArrow) ? 1f : 0f;  // Brake
        continuousActions[2] = Input.GetAxis("Horizontal");                // Steer (<- ->)

        // R 키 입력 시 후진(0), 그 외 전진(1)
        discreteActions[0] = Input.GetKey(KeyCode.R) ? 0 : 1;
    }
}