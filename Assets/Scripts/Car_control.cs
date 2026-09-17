using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(Rigidbody))]
[DisallowMultipleComponent]
public class Car_control : MonoBehaviour
{
    public enum InputDevice { 게임패드, 키보드 }
    public enum Gear { R = -1, N = 0, D = 1 }
    public enum ScaleMode { 자동감지, 수동입력, 사용안함 }

    private struct DriverInput
    {
        public float throttle;
        public float brake;
        public float steer;
    }

    private const float RealMass = 2070f;      // kg
    private const float RealWheelBase = 2.96f; // m
    private const float RealTrack = 1.66f;     // m
    private const float RealRadius = 0.35f;    // m  245/45R19
    private const float RealCircle = 12.3f;    // m  회전 직경
    private const float G = 9.81f; // 중력 가속도
    private const float StopKmh = 0.6f; // 기어 변경 제한 속도
    private const float RpmToRad = Mathf.PI / 30f; // 각속도

    // ========================================================================

    [Header("━━━━━ 차량 제원 ━━━━━")]

    [Tooltip("모터축 합산 최대 토크 (Nm)\n" + "토크 X 감속비 = 휠 토크 / 765 -> 실차 모델과 동일한 스케일")]
    public float real_motor_torque = 765f;

    [Tooltip("모터 합산 최대 출력 (kW) / 670 hp ≈ 500 kW")]
    public float real_motor_power = 500f;

    [Tooltip("고정 감속기어비 (고정값)")]
    public float gear_ratio = 9.0f;

    [Range(0.80f, 1f)]
    [Tooltip("드라이브트레인 효율 (고정값)")]
    public float drivetrain = 0.95f;

    [Tooltip("모터 최대 회전수 (rpm)\n" + "토크 -> 0 전환점, 속도 한계점")]
    public float real_motor_max_rpm = 18000f;

    [Range(0.4f, 1f)]
    [Tooltip("출력 감소 시작점 (최대 회전수 대비 비율)\n" + "계자 약화 구간")]
    public float power_fade_start = 0.62f;

    [Range(0f, 1f)]
    [Tooltip("전륜 토크 배분\n" + "0 = 후륜 / 1 = 전륜\n" + "최소 0.33 (사륜 구동 + 가속 시 하중이 후륜에 집중)")]
    public float torque_bias = 0.35f;

    [Tooltip("최고속도 리미터 (km/h) / 과거 모델은 209, 최신 모델은 209 이상\n" + 
             "시뮬레이션 차량 한계를 고려해 209로 설정 권장\n" +
             "설정 상 속도 한계는 243 km/h, 0 -> 리미터 없음")]
    public float real_top_speed = 209f;

    [Tooltip("최고 속도 전 출력 감소 구간\n" + "토크 진동 방지, 부드러운 작동 (1 -> 209 km/h ..)")]
    public float limiter_taper = 2f;

    [Tooltip("후진 최고속도 (km/h)")]
    public float real_reverse_speed = 30f;

    [Range(0.1f, 1f)]
    [Tooltip("후진 출력 배율")]
    public float reverse_power = 0.35f;

    [Tooltip("실차 회전 직경 (m) / 12.3\n" + "해당 값을 통해 조향 역산")]
    public float real_turning_circle = 12.3f;

    // ========================================================================

    [Header("━━━━━ 월드 스케일 ━━━━━")]

    [Tooltip("자동감지 = 휠 콜라이더 축거를 실차 2.96 m 와 비교해 산출\n" +
             "수동입력 = 아래 값 사용\n" +
             "사용안함 = 스케일 1 (실차 제원 그대로 사용)\n" +
             "자동감지로 실행한 뒤 설정 권장 값 확인")]
    public ScaleMode scale_mode = ScaleMode.자동감지;

    [Range(0.1f, 2f)]
    [Tooltip("수동 스케일 값\n" + "측정 값 ÷ 2.96 = 스케일 값")]
    public float manual_scale = 0.6442f;

    // ========================================================================

    [Header("━━━━━ 트랙션 컨트롤 ━━━━━")]

    [Tooltip("휠 하중과 콜라이더 자신의 마찰 곡선에서 μ 를 읽어 구동력 상한 설정, 토크 강제 조절")]
    public bool traction_control = true;

    [Range(0.7f, 1.2f)]
    [Tooltip("접지 한계 대비 사용률 / 1.0 -> 최대")]
    public float traction_limit = 0.95f;

    [Range(0.02f, 1f)]
    [Tooltip("토크 상승 시간 (초)\n" + "순간적인 토크 상승으로 휠 스핀 발생")]
    public float torque_ramp = 0.15f;

    // ========================================================================

    [Header("━━━━━ 회생제동 ━━━━━")]

    [Range(0f, 0.35f)]
    [Tooltip("회생 감속도 (g)\n" + "배터리 조건 없이 일정량이 제동 발생")]
    public float regen_decel = 0.12f;

    [Range(0.01f, 0.4f)]
    [Tooltip("구동 / 회생 전환 액셀 위치\n" + "이 아래는 회생, 위는 구동")]
    public float coast_point = 0.1f;

    [Tooltip("회생 해제 속도 (km/h) / 정지 직전 덜컹거림 방지")]
    public float regen_fade_kmh = 10f;

    [Range(0.1f, 0.5f)]
    [Tooltip("회생 감소 슬립 구간 (강한 회생 제동으로 인한 슬립 방지 및 ABS 개입 방지)")]
    public float regen_slip_limit = 0.22f;

    // ========================================================================

    [Header("━━━━━ 브레이크 ━━━━━")]

    [Range(0.6f, 2f)]
    [Tooltip("최대 감속도 (g)\n" + "콜라이더 마찰 설정보다 높게 두어야 브레이크 동작 및 ABS 개입 가능")]
    public float brake_decel = 1.28f;

    [Range(0.5f, 0.85f)]
    [Tooltip("전륜 제동 배분 / 제동 시 하중이 앞으로 이동 -> 전륜 개입이 높다")]
    public float brake_bias = 0.65f;

    [Header("━━━━━ ABS ━━━━━")]

    [Tooltip("휠 잠김 방지. 휠 rpm + 속도로 슬립률 계산")]
    public bool abs = true;

    [Range(0.05f, 0.3f)]
    [Tooltip("목표 제동 슬립률\n" + "콜라이더 forwardFriction.extremumSlip 과 동일하게 설정 (최대 제동 발생 지점)")]
    public float abs_target_slip = 0.15f;

    [Range(1f, 8f)]
    [Tooltip("ABS 개입 강도\n" + "강한 개입 -> 언더 스티어 발생 / 약한 개입 -> 휠 잠김으로 오버 스티어 발생")]
    public float abs_gain = 3f;

    [Range(0.05f, 0.6f)]
    [Tooltip("제동 최소 배율 (하한)\n" + "0 -> 제동이 해제된 채 고착 상태 발생")]
    public float abs_floor = 0.25f;

    [Tooltip("제동 해제 속도 (1/초) / 전 구간 소요 = 1 ÷ 값")]
    public float abs_release_rate = 14f;

    [Tooltip("제동 복귀 속도 (1/초) / 해제보다 느려야 함 (ABS 작동 특징 발생)")]
    public float abs_apply_rate = 5f;

    [Tooltip("ABS 해제 속도 (km/h)")]
    public float abs_min_kmh = 10f;

    // ========================================================================

    [Header("━━━━━ 조향 ━━━━━")]

    [Tooltip("아커만 조향 기하 (사용 고정)")]
    public bool ackermann = true;

    [Tooltip("속도 별 조향각 배율 (Time = 실차 환산 km/h)")]
    public AnimationCurve steer_sensitivity = new AnimationCurve(
        new Keyframe(0f, 1.00f), new Keyframe(60f, 0.72f),
        new Keyframe(140f, 0.45f), new Keyframe(250f, 0.32f));

    [Tooltip("조향 입력 필터\n" + "부드러운 입력 사용 (미사용 시 입력에 즉각 반응)")]
    public bool steer_filter = true;

    [Range(0.01f, 0.4f)]
    [Tooltip("필터 반응 (초) / 높으면 부드럽지만 반응 느림")]
    public float steer_filter_time = 0.07f;

    [Range(1f, 3f)]
    [Tooltip("입력 비선형도 / 1 = 1:1, 1.5~1.8 -> 고속 주행 시 조향 안정")]
    public float steer_gamma = 1.6f;

    // ========================================================================

    [Header("━━━━━ 공기 역학 ━━━━━")]

    [Tooltip("항력계수 (Cd) / 공식 0.208\n" +"Rigidbody.linear damping -> 0 (이중 적용 발생)")]
    public float drag_cd = 0.21f;

    [Tooltip("실차 전면 투영면적 (m², 근사로 고정갑 사용). 스케일은 s² 로 적용")]
    public float real_frontal_area = 2.3f;

    [Tooltip("공기 밀도 (kg/m³, 고정값) / 1.225 = 해수면 표준")]
    public float air_density = 1.225f;

    [Range(0f, 0.6f)]
    [Tooltip("수직 공력계수 (Cl)\n" + "다운포스 역할")]
    public float lift_cl = 0.14f;

    // ========================================================================

    [Header("━━━━━ 안티롤바 ━━━━━")]

    [Tooltip("서스펜션 압축량 차이에 따른 강성 적용")]
    public bool anti_roll = true;

    [Tooltip("전륜 강성 (N) / 스케일은 s³로 적용")]
    public float real_arb_front = 1200f;

    [Tooltip("후륜 강성 (N) / 스케일은 s³로 적용")]
    public float real_arb_rear = 1000f;

    // ========================================================================

    [Header("━━━━━ 솔버 정밀도 ━━━━━")]

    [Tooltip("ConfigureVehicleSubsteps 적용, 저속 접지 계산 정밀도 향상")]
    public bool substep = true;

    [Tooltip("스텝 사용 속도 (m/s)")]
    public float substep_speed = 6f;

    [Range(1, 30)] public int substep_below = 14;
    [Range(1, 30)] public int substep_above = 6;

    // ========================================================================

    [Header("━━━━━ 휠 콜라이더 ━━━━━")]

    [Tooltip("좌 / 우는 운전자 시점 기준 (운전석에서 전방을 볼 때)")]
    public WheelCollider collider_FL;
    public WheelCollider collider_FR;
    public WheelCollider collider_RL;
    public WheelCollider collider_RR;

    [Header("━━━━━ 휠 메쉬 ━━━━━")]
    public Transform mesh_FL;
    public Transform mesh_FR;
    public Transform mesh_RL;
    public Transform mesh_RR;

    // ========================================================================

    [Header("━━━━━ 조작 ━━━━━")]

    public InputDevice device = InputDevice.게임패드;

    [Header("━━ 게임패드 ━━")]
    [Tooltip("RT = 액셀 / LT = 브레이크 / 좌스틱 X = 조향 / A = 시프트 업 / B = 시프트 다운")]
    [Range(0f, 0.3f)] public float trigger_deadzone = 0.03f;
    [Range(0f, 0.3f)] public float stick_deadzone = 0.08f;
    public bool swap_shift_buttons = false;

    [Header("━━ 키보드 ━━")]
    public KeyCode key_throttle = KeyCode.UpArrow;
    public KeyCode key_brake = KeyCode.DownArrow;
    public KeyCode key_left = KeyCode.LeftArrow;
    public KeyCode key_right = KeyCode.RightArrow;
    public KeyCode key_shift_up = KeyCode.E;
    public KeyCode key_shift_down = KeyCode.Q;

    [Space(4)]
    [Tooltip("페달을 끝까지 밟는 데 걸리는 시간 (초)")]
    public float key_press_time = 0.28f;
    [Tooltip("페달을 떼는 데 걸리는 시간 (초)")]
    public float key_release_time = 0.16f;
    [Tooltip("조향 최대까지 걸리는 시간 (초)")]
    public float key_turn_time = 0.32f;
    [Tooltip("조향 중앙 복귀 시간 (초)")]
    public float key_return_time = 0.20f;

    [Header("━━ 페달 응답 ━━")]
    [Tooltip("Time = 코스트 포인트 이후 엑셀 입력, Value = 구동 요구량")]
    public AnimationCurve throttle_curve = AnimationCurve.Linear(0, 0, 1, 1);
    [Tooltip("Time = 브레이크 입력, Value = 유압 비율")]
    public AnimationCurve brake_curve = AnimationCurve.Linear(0, 0, 1, 1);

    [Header("━━━━━ 로그 ━━━━━")]
    [Tooltip("스케일 환산 결과, 권장값 콘솔에 출력")]
    public bool log_on_start = true;

    // ========================================================================
    //  내부 상태
    
    private Rigidbody rb;
    private Transform tf;

    private readonly WheelCollider[] wheels = new WheelCollider[4];
    private readonly Transform[] wheel_tf = new Transform[4];
    private readonly Transform[] meshes = new Transform[4];
    private readonly float[] motor_torque = new float[4];
    private readonly float[] brake_torque = new float[4];

    // 콜라이더에서 초기화 시 한번만 읽음 (설정 값 개입 X)
    // wheel_r  : 콜라이더 설정값 (로컬 단위), 서스펜션 압축량 계산
    // wheel_rw : 루트 스케일을 곱한 유효 반경 (월드 단위), 물리 힘·속도 변환 사용
    private readonly float[] wheel_r = new float[4];
    private readonly float[] wheel_rw = new float[4];
    private readonly float[] inv_susp = new float[4];
    private readonly float[] mu_long = new float[4];
    private float object_scale = 1f;

    // 프레임당 1회 샘플링
    private readonly bool[] grounded = new bool[4];
    private readonly float[] load = new float[4];
    private readonly float[] travel = new float[4];
    private readonly float[] slip = new float[4];
    private readonly float[] abs_mod = new float[4] { 1f, 1f, 1f, 1f };

    // 스케일 및 파생 상수
    private float scale = 1f, sqrt_scale = 1f;
    private float mass = RealMass;
    private float wheel_base = RealWheelBase, half_track = RealTrack * 0.5f;
    private float radius = RealRadius, inv_radius = 1f / RealRadius;
    private float ref_steer_deg = 33f, inner_steer_deg = 38.4f, outer_steer_deg = 28.8f;
    private float turning_circle = RealCircle;
    private float peak_torque;      // 스케일 적용 모터축 토크 (Nm)
    private float peak_power;       // 스케일 적용 출력 (W)
    private float max_rpm;          // 스케일 적용 모터 최대 rpm
    private float fade_rpm;         // 계자 약화 시작 rpm
    private float base_rpm;         // 정토크 → 정출력 전환 rpm
    private float frontal_area, aero_k, lift_k;
    private float arb_front, arb_rear;
    private float regen_fade_ms, abs_min_ms;
    private float top_ms, reverse_ms, taper_ms;
    private float inv_coast, inv_coast_span, inv_ramp;
    private float total_load;

    // 주행 상태
    private DriverInput input;
    private float steer_raw;
    private int pending_shift;
    private Gear gear = Gear.N;
    private float speed_ms, forward_ms, speed_kmh, real_kmh;
    private float steer_deg;
    private float drive_force, regen_force;
    private float accel_g, prev_forward;
    private bool abs_active, traction_active;
    private float regen_cut = 1f;
    private bool gamepad_warned;

    private Vector3 Velocity
    {
#if UNITY_6000_0_OR_NEWER
        get => rb.linearVelocity;
#else
        get => rb.velocity;
#endif
    }

    // ========================================================================
    //  초기화
    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        tf = transform;
        mass = rb.mass;

        wheels[0] = collider_FL; wheels[1] = collider_FR;
        wheels[2] = collider_RL; wheels[3] = collider_RR;
        meshes[0] = mesh_FL; meshes[1] = mesh_FR;
        meshes[2] = mesh_RL; meshes[3] = mesh_RR;

        ReadColliders();
        ResolveScale();
        BuildSteering();
        BuildDerived();
        ApplySubsteps();
    }

    void Start()
    {
        if (log_on_start) LogSpec();
    }

    // 콜라이더 값 개입 X (읽기 전용)
    public void ReadColliders()
    {
        Vector3 ls = tf.lossyScale;
        object_scale = (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f;
        if (object_scale < 1e-3f) object_scale = 1f;

        for (int i = 0; i < 4; i++)
        {
            WheelCollider wc = wheels[i];
            if (wc == null)
            {
                wheel_tf[i] = null;
                wheel_r[i] = RealRadius;
                wheel_rw[i] = RealRadius * object_scale;
                inv_susp[i] = 1f;
                mu_long[i] = 1f;
                continue;
            }

            wheel_tf[i] = wc.transform;
            wheel_r[i] = wc.radius;
            wheel_rw[i] = wc.radius * object_scale;
            inv_susp[i] = 1f / Mathf.Max(wc.suspensionDistance, 1e-4f);
            WheelFrictionCurve f = wc.forwardFriction;
            mu_long[i] = Mathf.Max(f.extremumValue * f.stiffness, 0.05f);
        }
    }

    // 스케일 s = 측정 축거 / 실차 축거.
    // 프루드 수 (길이 비율) = 스케일
    void ResolveScale()
    {
        MeasureChassis();

        switch (scale_mode)
        {
            case ScaleMode.자동감지:
                scale = Mathf.Clamp(wheel_base / RealWheelBase, 0.05f, 4f);
                break;
            case ScaleMode.수동입력:
                scale = Mathf.Clamp(manual_scale, 0.05f, 4f);
                break;
            default:
                scale = 1f;
                break;
        }
        sqrt_scale = Mathf.Sqrt(scale);
    }

    void MeasureChassis()
    {
        float sum = 0f;
        int n = 0;
        for (int i = 0; i < 4; i++)
        {
            if (wheels[i] == null) continue;
            sum += wheel_rw[i];
            n++;
        }
        radius = n > 0 ? sum / n : RealRadius * object_scale;
        inv_radius = 1f / Mathf.Max(radius, 0.02f);

        if (wheel_tf[0] == null || wheel_tf[1] == null || wheel_tf[2] == null || wheel_tf[3] == null)
        {
            wheel_base = RealWheelBase * object_scale;
            half_track = RealTrack * object_scale * 0.5f;
            return;
        }

        // 월드 공간에서 측정
        Vector3 frontMid = (wheel_tf[0].position + wheel_tf[1].position) * 0.5f;
        Vector3 rearMid = (wheel_tf[2].position + wheel_tf[3].position) * 0.5f;

        float wb = Mathf.Abs(Vector3.Dot(frontMid - rearMid, tf.forward));
        float tw = Mathf.Abs(Vector3.Dot(wheel_tf[1].position - wheel_tf[0].position, tf.right));

        wheel_base = wb > 0.05f ? wb : RealWheelBase * object_scale;
        half_track = (tw > 0.05f ? tw : RealTrack * object_scale) * 0.5f;
    }

    //   D = 2·√(L² + (R_c + t/2)²)  →  R_c = √((D/2)² − L²) − t/2
    //   기준각 δ_ref = atan(L / R_c)         : 자전거 모델 해석
    //   안쪽   δ_in  = atan(L / (R_c − t/2))
    //   바깥   δ_out = atan(L / (R_c + t/2))
    void BuildSteering()
    {
        float halfCircleScaled = real_turning_circle * scale * 0.5f;
        float inner = halfCircleScaled * halfCircleScaled - wheel_base * wheel_base;

        float rc = inner > 0.01f ? Mathf.Max(Mathf.Sqrt(inner) - half_track, 0.2f) : wheel_base; // 회전 직경이 축거보다 작게 잡힌 비정상 입력 방지
        ref_steer_deg = Mathf.Atan(wheel_base / rc) * Mathf.Rad2Deg;
        inner_steer_deg = Mathf.Atan(wheel_base / Mathf.Max(rc - half_track, 0.05f)) * Mathf.Rad2Deg;
        outer_steer_deg = Mathf.Atan(wheel_base / (rc + half_track)) * Mathf.Rad2Deg;

        float outerTrack = rc + half_track;
        turning_circle = 2f * Mathf.Sqrt(wheel_base * wheel_base + outerTrack * outerTrack);
    }

    // 프루드 수 적용, 토크 s⁴ / 출력 s^3.5 / 면적 s² / 힘 s³ / rpm 1÷√s
    // 중력은 현실과 동일하게 적용 -> 실제 시간에 비해 동작 시간이 더 빠르게 흐름
    void BuildDerived()
    {
        float s2 = scale * scale;
        float s3 = s2 * scale;
        float s4 = s3 * scale;

        peak_torque = real_motor_torque * s4;
        peak_power = real_motor_power * 1000f * s3 * sqrt_scale;
        max_rpm = real_motor_max_rpm / sqrt_scale;

        // 정토크 → 정출력 전환점 : P = T·ω 가 성립하는 회전수
        base_rpm = peak_torque > 1e-3f ? peak_power / peak_torque / RpmToRad : max_rpm;
        fade_rpm = Mathf.Clamp(max_rpm * power_fade_start, base_rpm, max_rpm * 0.99f);

        frontal_area = real_frontal_area * s2;
        float half = 0.5f * air_density * frontal_area;
        aero_k = half * drag_cd;
        lift_k = half * lift_cl;

        arb_front = real_arb_front * s3;
        arb_rear = real_arb_rear * s3;

        // 실차 기준 속도 입력을 시뮬 속도로 환산 (속도는 √s 배)
        regen_fade_ms = regen_fade_kmh / 3.6f * sqrt_scale;
        abs_min_ms = abs_min_kmh / 3.6f * sqrt_scale;
        top_ms = real_top_speed > 0.1f ? real_top_speed / 3.6f * sqrt_scale : float.MaxValue;
        reverse_ms = real_reverse_speed / 3.6f * sqrt_scale;
        taper_ms = Mathf.Max(limiter_taper / 3.6f * sqrt_scale, 0.05f);

        inv_coast = 1f / Mathf.Max(coast_point, 0.005f);
        inv_coast_span = 1f / Mathf.Max(1f - coast_point, 0.01f);
        inv_ramp = 1f / Mathf.Max(torque_ramp, 0.02f);
    }

    void ApplySubsteps()
    {
        if (!substep) return;

        int below = Mathf.Clamp(substep_below, 1, 30);
        int above = Mathf.Clamp(substep_above, 1, 30);
        float critical = Mathf.Max(substep_speed, 0.1f);

        for (int i = 0; i < 4; i++)
            if (wheels[i] != null) wheels[i].ConfigureVehicleSubsteps(critical, below, above);
    }

    //  진단용 — 직접 설정해서 맞춰야 할 값
    void LogSpec()
    {
        float s3 = scale * scale * scale;
        float needMass = RealMass * s3;
        float maxForce = peak_torque * gear_ratio * drivetrain * inv_radius;
        float aMax = maxForce / Mathf.Max(mass, 1f);
        float muNeed = aMax / G;

        float sprung = Mathf.Max(needMass, 1f) * 0.25f;
        float suspDist = wheels[0] != null ? wheels[0].suspensionDistance : 0.25f * scale;
        float needSpring = sprung * G / Mathf.Max(suspDist * 0.5f, 0.01f);
        float needDamper = 2f * Mathf.Sqrt(needSpring * sprung) * 0.40f;

        float baseKmh = base_rpm * RpmToRad / gear_ratio * radius * 3.6f;
        float topKmh = max_rpm * RpmToRad / gear_ratio * radius * 3.6f;

        var sb = new System.Text.StringBuilder(1400);
        sb.Append("[Car_control] ══ 스케일 환산 ══\n");
        sb.Append($"  모드 {scale_mode} → s = {scale:F4}  (월드 축거 {wheel_base:F3} m / 실차 {RealWheelBase:F2} m)\n");
        sb.Append($"  루트 트랜스폼 스케일 {object_scale:F4} / 유효 휠 반경 {radius:F4} m (설정값 {wheel_r[0]:F3})\n");
        sb.Append($"  속도 ×{sqrt_scale:F3} · 힘 ×{s3:F4} · 토크 ×{s3 * scale:F4} · 시간 ×{sqrt_scale:F3}\n");
        sb.Append("\n  ── 스케일 적용 제원 ──\n");
        sb.Append($"     모터 토크 {peak_torque:F1} Nm / 출력 {peak_power / 1000f:F1} kW / 최대 {max_rpm:F0} rpm\n");
        sb.Append($"     최대 구동력 {maxForce:F0} N → {aMax:F2} m/s² ({muNeed:F2} g)\n");
        sb.Append($"     정출력 전환 {baseKmh:F1} km/h (실차환산 {baseKmh / sqrt_scale:F1})\n");
        sb.Append($"     계자약화 시작 {fade_rpm:F0} rpm / 모터 한계 {topKmh / sqrt_scale:F0} km/h 실차환산\n");
        sb.Append($"     전자 리미터 {(real_top_speed > 0.1f ? $"{real_top_speed:F0} km/h" : "없음")} / 후진 {real_reverse_speed:F0} km/h\n");
        sb.Append($"     시간 배율 ×{1f / sqrt_scale:F3} — 스톱워치 0-100 은 실차 3.2 s 가 {3.2f * sqrt_scale:F2} s 로 측정됩니다\n");
        sb.Append("\n  ── 조향 기하 ──\n");
        sb.Append($"     기준 {ref_steer_deg:F1}° / 안쪽 {inner_steer_deg:F1}° / 바깥 {outer_steer_deg:F1}°\n");
        sb.Append($"     회전 직경 {turning_circle:F2} m (실차환산 {turning_circle / Mathf.Max(scale, 1e-3f):F2} m / 목표 {real_turning_circle:F1} m)\n");
        sb.Append("\n  ── 타이어 μ (콜라이더에서 읽음) ──\n");
        sb.Append($"     전 {mu_long[0]:F2} / 후 {mu_long[2]:F2}\n");

        sb.Append("\n  ══ 인스펙터에서 직접 맞춰야 할 값 ══\n");
        sb.Append($"   · Rigidbody.mass         = {needMass:F0} kg   (현재 {mass:F0})\n");
        sb.Append("   · Rigidbody.drag         = 0        (공기저항은 Cd 로 계산)\n");
        sb.Append("   · Rigidbody.angularDrag  = 0.05\n");
        sb.Append($"   · WheelCollider.mass     = {needMass * 0.0145f:F1} kg  (스프렁 대비 약 1.5 %)\n");
        sb.Append("   · wheelDampingRate       = 0.25     (구름저항 담당)\n");
        sb.Append($"   · suspensionSpring.spring= {needSpring:F0} N/m\n");
        sb.Append($"   · suspensionSpring.damper= {needDamper:F0} Ns/m\n");
        sb.Append($"   · forwardFriction.extremumSlip ≈ {abs_target_slip:F2} (ABS 목표 슬립과 일치시킬 것)\n");
        sb.Append($"   · Time.fixedDeltaTime    = 0.005    (현재 {Time.fixedDeltaTime:F4})\n");

        if (Mathf.Abs(object_scale - 1f) > 0.01f)
        {
            sb.Append($"\n  ⚠ 루트 트랜스폼 스케일이 {object_scale:F3} 입니다.\n");
            sb.Append("     축거·반경은 월드 기준으로 보정했지만, WheelCollider 는 스케일된 트랜스폼을\n");
            sb.Append("     완전히 지원하지 않습니다 (서스펜션 거동·접지 판정이 불안정해질 수 있음).\n");
            sb.Append("     루트 스케일은 1 로 두고 메쉬와 콜라이더를 원하는 크기로 직접 제작하는 것을 권장합니다.\n");
        }
        if (Mathf.Abs(mass - needMass) > needMass * 0.08f)
            sb.Append($"\n  ⚠ 질량이 스케일 환산값과 {Mathf.Abs(mass / needMass - 1f) * 100f:F0} % 어긋납니다. 가속·제동이 전부 틀어집니다.\n");
        if (muNeed > mu_long[2] * 1.05f)
            sb.Append($"  ⚠ 요구 마찰계수 {muNeed:F2} 가 타이어 μ {mu_long[2]:F2} 를 넘습니다. 트랙션이 개입하거나 휠스핀이 납니다.\n");
        if (Time.fixedDeltaTime > 0.011f)
            sb.Append("  ⚠ Fixed Timestep 이 큽니다. 저속 접지 계산이 성겨져 출발 슬립이 커집니다.\n");
        if (Mathf.Abs(turning_circle / Mathf.Max(real_turning_circle * scale, 1e-3f) - 1f) > 0.08f)
            sb.Append("  ⚠ 회전 직경 오차 8 % 초과. 휠 콜라이더 배치를 확인하세요.\n");

        sb.Append(CheckWheelSlots());
        Debug.Log(sb.ToString(), this);
    }

    string CheckWheelSlots()
    {
        if (wheel_tf[0] == null || wheel_tf[1] == null || wheel_tf[2] == null || wheel_tf[3] == null)
            return "  ⚠ 휠 콜라이더 슬롯이 비어 있습니다 (FL / FR / RL / RR)\n";

        Vector3 fl = tf.InverseTransformPoint(wheel_tf[0].position);
        Vector3 fr = tf.InverseTransformPoint(wheel_tf[1].position);
        Vector3 rl = tf.InverseTransformPoint(wheel_tf[2].position);

        string w = "";
        if (fl.x > fr.x)
            w += "  ⚠ FL / FR 좌우가 바뀌었습니다. 좌우는 운전자 시점 기준입니다.\n";
        if (fl.z < rl.z)
            w += "  ⚠ 앞뒤가 바뀌었습니다. 동작이 반대가 됩니다.\n";
        return w;
    }

    void Update()
    {
        if (device == InputDevice.게임패드) ReadPad();
        else ReadKeys();

        float target = steer_raw;
        if (steer_filter)
        {
            float k = Mathf.Clamp01(Time.deltaTime / Mathf.Max(steer_filter_time, 0.005f));
            input.steer = Mathf.Lerp(input.steer, target, k);
        }
        else
        {
            input.steer = target;
        }

        UpdateMeshes();
    }

    void ReadPad()
    {
#if ENABLE_INPUT_SYSTEM
        Gamepad pad = Gamepad.current;
        if (pad == null) { input.throttle = 0f; input.brake = 0f; steer_raw = 0f; return; }

        input.throttle = Deadzone(pad.rightTrigger.ReadValue(), trigger_deadzone);
        input.brake = Deadzone(pad.leftTrigger.ReadValue(), trigger_deadzone);

        float x = pad.leftStick.ReadValue().x;
        float mag = Deadzone(Mathf.Abs(x), stick_deadzone);
        steer_raw = mag > 0f ? Mathf.Sign(x) * Mathf.Pow(mag, steer_gamma) : 0f;

        bool up = swap_shift_buttons ? pad.buttonEast.wasPressedThisFrame : pad.buttonSouth.wasPressedThisFrame;
        bool down = swap_shift_buttons ? pad.buttonSouth.wasPressedThisFrame : pad.buttonEast.wasPressedThisFrame;
        if (up) pending_shift = +1;
        else if (down) pending_shift = -1;
#else
        if (!gamepad_warned)
        {
            gamepad_warned = true;
            Debug.LogWarning("게임패드에는 Input System 패키지가 필요합니다. " + "Active Input Handling 을 Both 로 바꾸거나 조작을 키보드로 설정하세요.", this);
        }
        input.throttle = 0f; input.brake = 0f; steer_raw = 0f;
#endif
    }

    void ReadKeys()
    {
        float dt = Time.deltaTime;
        float press = dt / Mathf.Max(key_press_time, 0.01f);
        float release = dt / Mathf.Max(key_release_time, 0.01f);

        input.throttle = Input.GetKey(key_throttle)
            ? Mathf.MoveTowards(input.throttle, 1f, press)
            : Mathf.MoveTowards(input.throttle, 0f, release);

        input.brake = Input.GetKey(key_brake)
            ? Mathf.MoveTowards(input.brake, 1f, press)
            : Mathf.MoveTowards(input.brake, 0f, release);

        bool l = Input.GetKey(key_left);
        bool r = Input.GetKey(key_right);
        steer_raw = l ^ r
            ? Mathf.MoveTowards(steer_raw, r ? 1f : -1f, dt / Mathf.Max(key_turn_time, 0.01f))
            : Mathf.MoveTowards(steer_raw, 0f, dt / Mathf.Max(key_return_time, 0.01f));

        if (Input.GetKeyDown(key_shift_up)) pending_shift = +1;
        else if (Input.GetKeyDown(key_shift_down)) pending_shift = -1;
    }

    static float Deadzone(float raw, float dz) =>
        raw > dz ? Mathf.InverseLerp(dz, 1f, raw) : 0f;

    void ShiftGear(int dir)
    {
        Gear target = (Gear)Mathf.Clamp((int)gear + dir, (int)Gear.R, (int)Gear.D);
        if (target == gear) return;

        bool touchesR = target == Gear.R || gear == Gear.R;
        if (touchesR && real_kmh >= StopKmh) return;

        gear = target;
    }

    //  물리
    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        Vector3 v = Velocity;

        speed_ms = v.magnitude;
        forward_ms = Vector3.Dot(v, tf.forward);
        speed_kmh = speed_ms * 3.6f;
        real_kmh = speed_kmh / sqrt_scale;

        float raw = (forward_ms - prev_forward) / dt / G;
        prev_forward = forward_ms;
        accel_g = Mathf.Lerp(accel_g, raw, Mathf.Clamp01(dt / 0.1f));

        if (pending_shift != 0) { ShiftGear(pending_shift); pending_shift = 0; }

        SampleWheels();
        Drivetrain(dt);
        Brakes(dt);
        Steering();
        PushWheelCommands();
        Aero(v);
        if (anti_roll) AntiRoll();
    }

    void SampleWheels()
    {
        float dirSign = Mathf.Abs(forward_ms) > 0.4f
            ? Mathf.Sign(forward_ms)
            : (gear == Gear.R ? -1f : 1f);

        // 슬립률 분모는 차체 속도와 휠 속도 중 큰 쪽
        // 하한은 스케일에 비례시켜야 저속 판정 기준이 실차와 같아진다
        float floor = 1.0f * sqrt_scale;
        float absFwd = Mathf.Abs(forward_ms);
        total_load = 0f;

        for (int i = 0; i < 4; i++)
        {
            WheelCollider wc = wheels[i];
            if (wc == null)
            {
                grounded[i] = false; load[i] = 0f; travel[i] = 1f; slip[i] = 0f;
                continue;
            }

            float surface = wc.rpm * RpmToRad * wheel_rw[i];
            float absSurf = surface < 0f ? -surface : surface;

            float denom = absFwd > absSurf ? absFwd : absSurf;
            if (denom < floor) denom = floor;
            slip[i] = (surface - forward_ms) * dirSign / denom;

            if (wc.GetGroundHit(out WheelHit hit))
            {
                grounded[i] = true;
                load[i] = hit.force;
                total_load += hit.force;
                travel[i] = Mathf.Clamp01(
                    (-wheel_tf[i].InverseTransformPoint(hit.point).y - wheel_r[i]) * inv_susp[i]);
            }
            else
            {
                grounded[i] = false;
                load[i] = 0f;
                travel[i] = 1f;
            }
        }
    }

    // 모터 특성 : 정토크 → 정출력 → 계자약화 감소
    // 회전수는 구동륜 평균 휠 rpm × 감속비로 구한다 (실제 회전 상태 반영)
    float MotorTorqueAt(float motorRpm)
    {
        if (motorRpm >= max_rpm) return 0f;

        float t;
        if (motorRpm <= base_rpm)
        {
            t = peak_torque;
        }
        else
        {
            // 정출력 구간 : T = P / ω
            t = peak_power / (motorRpm * RpmToRad);
        }

        if (motorRpm > fade_rpm)
        {
            // 계자약화 : fade_rpm 에서 1, max_rpm 에서 0 으로 선형 감소
            t *= Mathf.Clamp01((max_rpm - motorRpm) / Mathf.Max(max_rpm - fade_rpm, 1f));
        }

        return t;
    }

    void Drivetrain(float dt)
    {
        regen_force = 0f;
        traction_active = false;

        if (gear == Gear.N)
        {
            drive_force = 0f;
            motor_torque[0] = motor_torque[1] = motor_torque[2] = motor_torque[3] = 0f;
            regen_cut = Mathf.MoveTowards(regen_cut, 1f, 3f * dt);
            return;
        }

        float dir = gear == Gear.D ? 1f : -1f;
        float pedal = input.throttle;

        // 코스트 포인트 판정은 원본 페달 위치로. 응답 커브는 그 이후 구간에만 적용
        float driveDemand, regenDemand;
        if (pedal >= coast_point)
        {
            driveDemand = Mathf.Clamp01(throttle_curve.Evaluate((pedal - coast_point) * inv_coast_span));
            regenDemand = 0f;
        }
        else
        {
            driveDemand = 0f;
            regenDemand = (1f - pedal * inv_coast) * (1f - Mathf.Clamp01(input.brake * 3f));
        }

        // ── 구동력 ──
        float target = 0f;
        if (driveDemand > 1e-4f)
        {
            // 구동륜 평균 휠 rpm → 모터 rpm
            float wheelRpm = 0f;
            int n = 0;
            for (int i = 0; i < 4; i++)
            {
                if (wheels[i] == null) continue;
                wheelRpm += wheels[i].rpm;
                n++;
            }
            if (n > 0) wheelRpm /= n;

            float motorRpm = Mathf.Abs(wheelRpm) * gear_ratio;
            float shaft = MotorTorqueAt(motorRpm);

            target = shaft * gear_ratio * drivetrain * inv_radius * driveDemand;
            if (gear == Gear.R) target *= reverse_power;

            // 진행 방향 속도가 상한에 가까워지면 출력을 선형으로 감소
            // 하드컷하면 경계에서 토크가 진동해 차가 떨림
            float limit = gear == Gear.D ? top_ms : reverse_ms;
            if (limit < float.MaxValue)
                target *= Mathf.Clamp01((limit - forward_ms * dir) / taper_ms);
        }

        // 트랙션 상한 : 구동륜 하중 × 콜라이더 자신의 μ
        if (traction_control && target > 1f)
        {
            float capF = (grounded[0] ? load[0] * mu_long[0] : 0f) + (grounded[1] ? load[1] * mu_long[1] : 0f);
            float capR = (grounded[2] ? load[2] * mu_long[2] : 0f) + (grounded[3] ? load[3] * mu_long[3] : 0f);

            // 축 별 배분 비율을 고려한 전체 허용 구동력
            float byFront = torque_bias > 1e-3f ? capF / torque_bias : float.MaxValue;
            float byRear = torque_bias < 0.999f ? capR / (1f - torque_bias) : float.MaxValue;
            float cap = Mathf.Min(byFront, byRear) * traction_limit;

            if (target > cap)
            {
                target = cap;
                traction_active = true;
            }
        }

        // 상한은 정토크 구간 구동력 기준으로 잡아 속도와 무관하게 일정하다.
        float rampCeil = peak_torque * gear_ratio * drivetrain * inv_radius;
        drive_force = Mathf.MoveTowards(drive_force, target, rampCeil * inv_ramp * dt);

        float axleTorque = drive_force * radius * dir;
        motor_torque[0] = motor_torque[1] = axleTorque * torque_bias * 0.5f;
        motor_torque[2] = motor_torque[3] = axleTorque * (1f - torque_bias) * 0.5f;

        // 회생
        if (regenDemand <= 1e-4f)
        {
            regen_cut = Mathf.MoveTowards(regen_cut, 1f, 3f * dt);
            return;
        }

        float worst = 0f;
        for (int i = 0; i < 4; i++)
            if (grounded[i] && -slip[i] > worst) worst = -slip[i];

        float lim = Mathf.Max(regen_slip_limit, 0.05f);
        regen_cut = worst > lim
            ? Mathf.MoveTowards(regen_cut, Mathf.Clamp01(1f - (worst - lim) / lim), 6f * dt)
            : Mathf.MoveTowards(regen_cut, 1f, 3f * dt);

        float fade = Mathf.Clamp01(Mathf.Abs(forward_ms) / Mathf.Max(regen_fade_ms, 0.01f));
        regen_force = regen_decel * G * mass * regenDemand * fade * regen_cut;
    }

    void Brakes(float dt)
    {
        abs_active = false;

        float cmd = Mathf.Clamp01(brake_curve.Evaluate(input.brake));
        float friction = brake_decel * G * mass * radius * cmd;

        float front = friction * brake_bias * 0.5f;
        float rear = friction * (1f - brake_bias) * 0.5f;

        // 회전의 반대 motorTorque 가 아니라 brakeTorque 로 걸어 저속에서 역회전 방지
        if (regen_force > 0.01f)
        {
            float rt = regen_force * radius;
            front += rt * torque_bias * 0.5f;
            rear += rt * (1f - torque_bias) * 0.5f;
        }

        brake_torque[0] = brake_torque[1] = front;
        brake_torque[2] = brake_torque[3] = rear;

        // 회생 제동은 개입하지 않는다.
        if (!abs || speed_ms < abs_min_ms || cmd <= 0.02f)
        {
            abs_mod[0] = abs_mod[1] = abs_mod[2] = abs_mod[3] = 1f;
            return;
        }

        float releaseStep = abs_release_rate * dt;
        float applyStep = abs_apply_rate * dt;
        float floor = Mathf.Clamp01(abs_floor);

        for (int i = 0; i < 4; i++)
        {
            if (brake_torque[i] < 1f) { abs_mod[i] = 1f; continue; }

            float brakeSlip = grounded[i] && slip[i] < 0f ? -slip[i] : 0f;
            float err = brakeSlip - abs_target_slip;

            if (err > 0f)
            {
                abs_mod[i] = Mathf.MoveTowards(abs_mod[i],
                                 Mathf.Clamp(1f - err * abs_gain, floor, 1f), releaseStep);
                abs_active = true;
            }
            else
            {
                abs_mod[i] = Mathf.MoveTowards(abs_mod[i], 1f, applyStep);
            }

            brake_torque[i] *= abs_mod[i];
        }
    }

    void Steering()
    {
        steer_deg = input.steer * ref_steer_deg * steer_sensitivity.Evaluate(real_kmh);
    }

    void PushWheelCommands()
    {
        float left = steer_deg, right = steer_deg;
        float mag = steer_deg < 0f ? -steer_deg : steer_deg;

        if (ackermann && mag > 0.05f)
        {
            float rc = wheel_base / Mathf.Max(Mathf.Tan(mag * Mathf.Deg2Rad), 1e-4f);
            float inner = Mathf.Atan(wheel_base / Mathf.Max(rc - half_track, 0.05f)) * Mathf.Rad2Deg;
            float outer = Mathf.Atan(wheel_base / (rc + half_track)) * Mathf.Rad2Deg;

            if (steer_deg > 0f) { right = inner; left = outer; }
            else { left = -inner; right = -outer; }
        }

        for (int i = 0; i < 4; i++)
        {
            WheelCollider wc = wheels[i];
            if (wc == null) continue;
            wc.motorTorque = motor_torque[i];
            wc.brakeTorque = brake_torque[i];
        }

        if (wheels[0] != null) wheels[0].steerAngle = left;
        if (wheels[1] != null) wheels[1].steerAngle = right;
    }

    // 항력과 수직 공력만 계산, 구름 저항은 wheelDampingRate로 사용
    void Aero(Vector3 v)
    {
        if (speed_ms <= 0.05f) return;

        float v2 = speed_ms * speed_ms;
        Vector3 f = v * (-aero_k * v2 / speed_ms);
        if (lift_k > 0f) f -= tf.up * (lift_k * v2);

        rb.AddForce(f);
    }

    void AntiRoll()
    {
        AntiRollAxle(0, 1, arb_front);
        AntiRollAxle(2, 3, arb_rear);
    }

    void AntiRollAxle(int li, int ri, float stiffness)
    {
        if (stiffness <= 0f) return;

        bool gl = grounded[li], gr = grounded[ri];
        if (!gl && !gr) return;

        Transform lt = wheel_tf[li], rt = wheel_tf[ri];
        if (lt == null || rt == null) return;

        float f = (travel[li] - travel[ri]) * stiffness;
        if (gl) rb.AddForceAtPosition(lt.up * -f, lt.position);
        if (gr) rb.AddForceAtPosition(rt.up * f, rt.position);
    }

    void UpdateMeshes()
    {
        for (int i = 0; i < 4; i++)
        {
            WheelCollider wc = wheels[i];
            Transform m = meshes[i];
            if (wc == null || m == null) continue;

            wc.GetWorldPose(out Vector3 p, out Quaternion q);
            m.SetPositionAndRotation(p, q);
        }
    }

    // HUD 용 값 조회
    // 실차 환산 속도 (km/h). 시뮬 속도가 √s 배이므로 나눠서 표시한다.
    public float CurrentSpeedKmh => real_kmh;
    public float SimSpeedKmh => speed_kmh;
    public float ForwardSpeedKmh => forward_ms * 3.6f / sqrt_scale;

    public float ThrottlePedal => input.throttle;
    public float BrakePedal => input.brake;
    public float SteerNormalized => input.steer;
    public float SteerAngleDeg => steer_deg;
    public Gear CurrentGear => gear;
    public string CurrentGearLabel => gear == Gear.D ? "D" : gear == Gear.R ? "R" : "N";

    public float TopSpeedKmh
    {
        get
        {
            float motorLimit = max_rpm * RpmToRad / gear_ratio * radius * 3.6f / sqrt_scale;
            return real_top_speed > 0.1f ? Mathf.Min(real_top_speed, motorLimit) : motorLimit;
        }
    }
    public float LongitudinalG => accel_g;
    public bool AbsActive => abs_active;
    public bool TractionActive => traction_active;
    public float RegenCut => regen_cut;
    public float WorldScale => scale;

    public float CurrentPowerKW => (drive_force - regen_force) * Mathf.Abs(forward_ms) * 0.001f;

    public float DriveLoad01 =>
        Mathf.Clamp01(drive_force / Mathf.Max(peak_torque * gear_ratio * drivetrain * inv_radius, 1f));
    public float RegenLoad01 =>
        Mathf.Clamp01(regen_force / Mathf.Max(regen_decel * G * mass, 1f));

    public float GetWheelSlipRatio(int i) => (uint)i > 3u ? 0f : slip[i];
    public float GetWheelDriveSlip(int i) => Mathf.Max(GetWheelSlipRatio(i), 0f);
    public bool IsWheelGrounded(int i) => (uint)i > 3u ? false : grounded[i];
    public float GetWheelLoad(int i) => (uint)i > 3u ? 0f : load[i];
    public float GetAbsModulation(int i) => (uint)i > 3u ? 1f : abs_mod[i];

    public float TotalWheelLoadN => total_load;
    public float VehicleWeightN => mass * G;
    public float GroundSupportRatio => total_load / Mathf.Max(VehicleWeightN, 1f);

    void OnValidate()
    {
        real_motor_torque = Mathf.Max(1f, real_motor_torque);
        real_motor_power = Mathf.Max(1f, real_motor_power);
        gear_ratio = Mathf.Max(1f, gear_ratio);
        real_motor_max_rpm = Mathf.Max(1000f, real_motor_max_rpm);
        real_turning_circle = Mathf.Max(1f, real_turning_circle);
        real_top_speed = Mathf.Max(0f, real_top_speed);
        real_reverse_speed = Mathf.Max(1f, real_reverse_speed);
        limiter_taper = Mathf.Max(0.5f, limiter_taper);
        real_frontal_area = Mathf.Max(0.1f, real_frontal_area);
        abs_release_rate = Mathf.Max(0.1f, abs_release_rate);
        abs_apply_rate = Mathf.Max(0.1f, abs_apply_rate);

        if (!Application.isPlaying) return;
        BuildSteering();
        BuildDerived();
    }
}
