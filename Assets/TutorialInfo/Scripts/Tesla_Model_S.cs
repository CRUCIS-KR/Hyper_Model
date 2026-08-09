using UnityEngine;

/// <summary>
/// 테슬라 모델 S 실제 제원
/// [특징]
/// - 변속기 없음 (고정 감속기어 1개)
/// - 저속에서 최대토크가 즉시 발생 (전기 모터)
/// - 최대 출력 이후에는 출력이 일정하게 유지되며 토크가 속도에 반비례로 감소
/// - 가속페달을 떼면 회생제동 발생
/// </summary>

[RequireComponent(typeof(Rigidbody))]
public class Tesla_Model_S : MonoBehaviour
{
    [Header("테슬라 모델 S 실제 제원 (기본형)")]

    [Tooltip("모터 최대 출력 (kW), 670hp = 500kW")]
    public float motor_power = 500f;

    [Tooltip("모터 최대 토크 (Nm), 66kgf·m = 647 Nm")]
    public float max_torque = 647f;

    [Tooltip("공차 중량 (kg), 2070 kg")]
    public float weight = 2070f;

    [Tooltip("최고 속도 (km/h), 130 mph = 209 km/h (전자식 리미터로 제한된 속도)")]
    public float topspeed = 209f;

    [Tooltip("최대 토크가 유지되는 한계 속도 (km/h), 이 속도 전까지는 최대 토크 그대로, 이후 출력 일정")]
    public float basespeed = 65f;

    [Tooltip("고정 감속기어 비율 (근사, 후륜모터 기준)")]
    public float gear_reduction = 9.0f;

    [Tooltip("드라이브 트레인 효율 (감속기어/베어링 손실)")]
    public float drivetrain = 0.95f;

    [Header("공기 역학")]

    [Tooltip("항력 계수 (Cd), 공식 제공 0.23")]
    public float drag = 0.23f;

    [Tooltip("전면 투영면적 (m^2), 미공개, 실측 근사치")]
    public float front_area = 2.34f;

    [Tooltip("공기 밀도 (kg/m^3), 국제 표준 대기 기준")]
    public float air = 1.225f;

    [Tooltip("바퀴 구름 저항 계수 (타이어-노면 마찰), 일반적인 타이어")]
    public float rolling_resistance = 0.012f;

    [Header("AWD 토크 배분")]
    
    [Range(0f, 1f)]
    [Tooltip("토크 비율 (0~1), 0: 후륜, 1: 전륜, 실제는 가변 방식 (TC)")]
    public float torque_bias = 0.4f;

    [Header("회생 제동")]

    [Tooltip("가속페달을 뗐을 때 걸리는 회생제동 토크 (Nm), 확인 필요, 근사")]
    public float regenerate_torque = 1800f;

    [Tooltip("회생 제동 해제 속도 (km/h), 덜컹거림 방지, 근사")]
    public float regenerate_cutoff = 10f;

    [Header("조향")]
    public float max_steer_angle = 30f;

    [Tooltip("스티어링 감도")]
    public AnimationCurve steering_sensitive = AnimationCurve.Linear(0, 1, 250, 0.3f);

    [Header("브레이크")]
    public float max_brake_torque = 4500f;
    public float max_handbrake_torque = 7000f;

    [Header("다운포스 / 무게 중심")]
    public float downforce = 12f; // 근사
    public Vector3 center_of_mass = new Vector3(0, -0.45f, 0f); // 배터리 존재 반영, 근사

    [Header("서스펜션")]
    [Tooltip("WheelCollider의 spring/damper 수정, 필요 시")]
    public bool override_suspension = false;
    public float suspension_distance = 0.2f;
    public float spring_force = 45000f;
    public float damper_force = 5000f;
    public float suspension_target_pos = 0.5f;

    [Header("휠 콜라이더")]
    public WheelCollider wheelColliderFL;
    public WheelCollider wheelColliderFR;
    public WheelCollider wheelColliderRL;
    public WheelCollider wheelColliderRR;

    [Header("휠 메쉬")]
    public Transform wheelMeshFL;
    public Transform wheelMeshFR;
    public Transform wheelMeshRL;
    public Transform wheelMeshRR;

    [Header("입력 (기본값: 화살표, 스페이스)")]
    public string verticalAxis = "Vertical";
    public string horizontalAxis = "Horizontal";
    public KeyCode handbrake_key = KeyCode.Space;

    
    private Rigidbody rb;
    private float FD;
    private float steerInput, throttleInput;
    private bool handbrakeActive;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.mass = weight;
        rb.automaticCenterOfMass = false; // 무게 중심 수동 설정
        rb.centerOfMass = rb.centerOfMass + center_of_mass;
        // Automatic Tensor(관성 텐서)는 활성화

        // 공기 저항 공식: 0.5 X 공기 밀도 X 물체-공기 상대 속도 X 항력 계수 X 전면 투영 면적
        FD = 0.5f * air * drag * front_area; // 사전 계산

        if (override_suspension) ApplySuspensionSettings();
    }

    void ApplySuspensionSettings()
    {
        foreach (var w in new[] { wheelColliderFL, wheelColliderFR, wheelColliderRL, wheelColliderRR })
        {
            if (w == null) continue;
            w.suspensionDistance = suspension_distance;
            JointSpring spring = w.suspensionSpring;
            spring.spring = spring_force;
            spring.damper = damper_force;
            spring.targetPosition = suspension_target_pos;
            w.suspensionSpring = spring;
        }
    }

    void Update()
    {
        throttleInput = Input.GetAxis(verticalAxis);   // 윗 방향키 = 가속, 아래 방향키 = 브레이크/후진)
        steerInput = Input.GetAxis(horizontalAxis); // 왼쪽, 오른쪽 방향키
        handbrakeActive = Input.GetKey(handbrake_key); // 스페이스바

        Wheel_Visual(wheelColliderFL, wheelMeshFL);
        Wheel_Visual(wheelColliderFR, wheelMeshFR);
        Wheel_Visual(wheelColliderRL, wheelMeshRL);
        Wheel_Visual(wheelColliderRR, wheelMeshRR);
    }

    void FixedUpdate()
    {
        Motor_set();
        Steering_set();
        Brakes_set();
        Downforce_set();
    }

    void Motor_set()
    {
        float speed_m = rb.linearVelocity.magnitude; // m/s
        // km/h 단위로 변환
        float speed_km = speed_m * 3.6f;
        float baseSpeed_km = basespeed / 3.6f;
        float torque;
        
        if (speed_km < baseSpeed_km) 
        {
            torque = max_torque;
        }
        else
        {
            float power_watt = motor_power * 1000f;
            torque = Compute_Torque(power_watt, speed_m);
        }

        bool forward_input = throttleInput > 0.05f;
        bool reverse_input = throttleInput < -0.05f;
        bool moving_forward = Vector3.Dot(rb.linearVelocity, transform.forward) > 0.3f;
        bool moving_backward = Vector3.Dot(rb.linearVelocity, transform.forward) < -0.3f;

        // 최고속도 리미터 (실제 리미트 반영), 남은 출력과 무관하게 강제로 토크를 끊음
        bool speed_limit = speed_km >= topspeed && moving_forward;

        float wheel_torque = 0f;

        if (forward_input && !speed_limit)
        {
            wheel_torque = Convert_Torque(torque) * Mathf.Abs(throttleInput);
        }
        // 후진 입력으로 브레이크 처리 (임시)
        else if (reverse_input)
        {
            if (moving_forward)
            {
                wheel_torque = 0f;
            }
            else
            {
                wheel_torque = -Convert_Torque(torque) * Mathf.Abs(throttleInput) * 0.6f; // 출력 제한
            }
        }
        else
        {
            if (speed_km > regenerate_cutoff)
            {
                float regen_Torque = moving_forward ? -regenerate_torque : (moving_backward ? regenerate_torque : 0f);
                Apply_Torque(regen_Torque);
                Apply_AeroDrag(speed_m);
                return;
            }
        }

        Apply_Torque(wheel_torque);
        Apply_AeroDrag(speed_m);
    }

    // 모터축 토크 -> 감속기어를 거친 휠 토크
    float Convert_Torque(float motor_torque)
    {
        return motor_torque * gear_reduction * drivetrain;
    }

    // 휠 토크 = 구동력 * 유효반경
    // 휠 콜라이더 제공
    float Compute_Torque(float power_watt, float speed_m)
    {
        float driveForce = power_watt / Mathf.Max(speed_m, 0.1f);
        float wheelRadius = WheelRadius_AVG();
        return driveForce * wheelRadius;
    }

    float WheelRadius_AVG()
    {
        float sum = 0f; int count = 0;
        foreach (var w in new[] { wheelColliderFL, wheelColliderFR, wheelColliderRL, wheelColliderRR })
        {
            if (w == null) continue;
            sum += w.radius; count++;
        }
        return count > 0 ? sum / count : 0.35f;
    }

    void Apply_Torque(float total_torque)
    {
        float frontTorque = total_torque * torque_bias;
        float rearTorque = total_torque * (1f - torque_bias);

        wheelColliderFL.motorTorque = frontTorque * 0.5f;
        wheelColliderFR.motorTorque = frontTorque * 0.5f;
        wheelColliderRL.motorTorque = rearTorque * 0.5f;
        wheelColliderRR.motorTorque = rearTorque * 0.5f;
    }

    void Apply_AeroDrag(float speed_m)
    {
        if (speed_m <= 0.05f) return;

        // 최종 계산: FD X 속도^2
        float drag_force = FD * speed_m * speed_m;

        // 구름 저항: 계수 * 무게 * 중력 가속도 (속도 무관, 마찰)
        float rolling_force = rolling_resistance * rb.mass * 9.81f;

        float total_resistance = drag_force + rolling_force;
        rb.AddForce(-rb.linearVelocity.normalized * total_resistance);
    }

    // 조향
    void Steering_set()
    {
        float speedKmh = rb.linearVelocity.magnitude * 3.6f;
        float sensitivity = steering_sensitive.Evaluate(speedKmh);
        float targetAngle = steerInput * max_steer_angle * sensitivity;

        wheelColliderFL.steerAngle = targetAngle;
        wheelColliderFR.steerAngle = targetAngle;
    }

    // 브레이크 / 핸드브레이크
    void Brakes_set()
    {
        bool moving_forward = Vector3.Dot(rb.linearVelocity, transform.forward) > 0.3f;
        bool braking = throttleInput < -0.05f && moving_forward;

        float brakeTorque = braking ? max_brake_torque : 0f;

        wheelColliderFL.brakeTorque = brakeTorque;
        wheelColliderFR.brakeTorque = brakeTorque;
        wheelColliderRL.brakeTorque = brakeTorque;
        wheelColliderRR.brakeTorque = brakeTorque;

        if (handbrakeActive)
        {
            wheelColliderRL.brakeTorque = max_handbrake_torque;
            wheelColliderRR.brakeTorque = max_handbrake_torque;
        }
    }

    // 다운포스
    void Downforce_set()
    {
        float speedMS = rb.linearVelocity.magnitude;
        rb.AddForce(-transform.up * downforce * speedMS);
    }

    // 휠 비주얼 동기화 (서스펜션 움직임 반영)
    void Wheel_Visual(WheelCollider collider, Transform mesh)
    {
        if (collider == null || mesh == null) return;
        collider.GetWorldPose(out Vector3 pos, out Quaternion rot);
        mesh.position = pos;
        mesh.rotation = rot;
    }

    // 디버그
    public float CurrentSpeedKmh => rb != null ? rb.linearVelocity.magnitude * 3.6f : 0f;

    void OnValidate()
    {
        if (weight <= 0f) weight = 1000f;
        if (topspeed <= 0f) topspeed = 100f;
        if (motor_power <= 0f) motor_power = 100f;
    }
}

