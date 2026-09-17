using UnityEngine;

namespace user_camera
{
    public class Chase_Camera : MonoBehaviour
    {
        [Tooltip("차량 루트 오브젝트")]
        public Transform target;

        [Header("추적 속도")]
        [Tooltip("위치 추적 속도 / 0 = 상시 고정")]
        [Range(0f, 30f)] public float position_follow = 8f;

        [Tooltip("회전 추적 속도 / 0 = 상시 고정")]
        [Range(0f, 30f)] public float rotation_follow = 10f;

        [Tooltip("요(yaw)만 추적 / 어지러움 방지")]
        public bool yaw_follow_only = true;

        Vector3 offset;
        Quaternion rotation;
        Vector3 velocity;
        bool captured;

        void Start() { Capture(); }

        void LateUpdate()
        {
            if (target == null || !captured) return;

            Quaternion frame = FrameRotation();
            Vector3 pos = target.position + frame * offset;
            Quaternion desiredRot = frame * rotation;

            transform.position = position_follow <= 0f
                ? pos
                : Vector3.SmoothDamp(transform.position, pos, ref velocity,
                                     1f / position_follow, Mathf.Infinity, Time.deltaTime);

            transform.rotation = rotation_follow <= 0f
                ? desiredRot
                : Quaternion.Slerp(transform.rotation, desiredRot,
                                   1f - Mathf.Exp(-rotation_follow * Time.deltaTime));
        }

        [ContextMenu("사용자 카메라 세팅 기준으로 캡쳐")]
        public void Capture()
        {
            if (target == null)
            {
                Debug.LogWarning("target 미할당");
                captured = false;
                return;
            }

            Quaternion inv = Quaternion.Inverse(FrameRotation());
            offset = inv * (transform.position - target.position);
            rotation = inv * transform.rotation;
            velocity = Vector3.zero;
            captured = true;
        }

        Quaternion FrameRotation()
        {
            if (!yaw_follow_only) return target.rotation;

            Vector3 f = target.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
            return Quaternion.LookRotation(f.normalized, Vector3.up);
        }
    }
}