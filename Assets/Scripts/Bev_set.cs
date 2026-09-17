using UnityEngine;

namespace Bev
{
    public enum cam_id { Front = 0, Rear = 1, Left = 2, Right = 3 }

    [System.Serializable]
    public class Camera_setting
    {
        public cam_id id = cam_id.Front;
        public Camera camera;
        [HideInInspector] public RenderTexture target;
    }

    [DisallowMultipleComponent]
    public class Bev_set : MonoBehaviour
    {
        [Header("차량")]
        [Tooltip("차량 루트, BEV용 카메라는 자식으로 배치")]
        public Transform vehicle;

        public Camera_setting[] slots = new Camera_setting[4];

        [Header("바닥 기준값")]
        [Tooltip("바닥의 월드 y")]
        public float ground_Y = 0f;

        [Tooltip("수동값, 해제 권장(서스펜션 압축 변화에 따른 차고 변화)")]
        public bool derive_Y = true;
        public float ground_Y_manual = 0f;

        [Header("render targets")]
        [Tooltip("소스 RT 해상도, 16:9 비율 권장")]
        public Vector2Int sourceResolution = new Vector2Int(1600, 900);

        [Tooltip("카메라에서 제외할 레이어 / 0 이면 변경 없음, 차체는 제외 설정")]
        public LayerMask excludeLayers = 0;

        public float SourceAspect => (float)sourceResolution.x / sourceResolution.y;

        public float GroundLocalY
        {
            get
            {
                if (!derive_Y || vehicle == null) return ground_Y_manual;
                Vector3 p = new Vector3(vehicle.position.x, ground_Y, vehicle.position.z);
                return vehicle.InverseTransformPoint(p).y;
            }
        }

        // 아틀라스 2x2 (uv 원점 좌하단): Front 좌상, Rear 우상, Left 좌하, Right 우하
        static readonly Vector2[] tile_offset =
        {
            new Vector2(0.0f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.0f, 0.0f), new Vector2(0.5f, 0.0f),
        };
        public const float tile_scale = 0.5f;

        public static Vector2 Atlas_UV(int c, Vector2 camUV) => tile_offset[c] + camUV * tile_scale;

        public static Vector2Int Atlas_TilePixel_Offset(int c, Vector2Int srcRes)
            => new Vector2Int(Mathf.RoundToInt(tile_offset[c].x * 2f * srcRes.x),
                              Mathf.RoundToInt(tile_offset[c].y * 2f * srcRes.y));

        readonly Camera_setting[] byId = new Camera_setting[4];
        bool indexBuilt;

        void Awake() { AllocateTargets(); }
        void OnDestroy() { ReleaseTargets(); }

        public Camera_setting GetSlot(int camIndex)
        {
            if (!indexBuilt) Index_set();
            return byId[camIndex];
        }

        void Index_set()
        {
            for (int i = 0; i < 4; i++) byId[i] = null;
            foreach (var s in slots)
                if (s?.camera != null) byId[(int)s.id] = s;
            indexBuilt = true;
        }

        [ContextMenu("Allocate Targets")]
        public void AllocateTargets()
        {
            ReleaseTargets();
            Index_set();

            foreach (var s in slots)
            {
                if (s?.camera == null) continue;

                var rt = new RenderTexture(sourceResolution.x, sourceResolution.y, 24,
                                           RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = $"BEV_Src_{s.id}",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                rt.Create();
                s.target = rt;

                s.camera.targetTexture = rt;
                s.camera.aspect = SourceAspect;
                if (excludeLayers.value != 0)
                    s.camera.cullingMask &= ~excludeLayers.value;
            }
        }

        public void ReleaseTargets()
        {
            indexBuilt = false;
            foreach (var s in slots)
            {
                if (s?.target == null) continue;
                if (s.camera != null && s.camera.targetTexture == s.target) s.camera.targetTexture = null;
                s.target.Release();
                if (Application.isPlaying) Destroy(s.target); else DestroyImmediate(s.target);
                s.target = null;
            }
        }

        /// <summary>
        /// 지면 평면(로컬 y = GroundLocalY) → 카메라 UV(0..1) 호모그래피
        /// clip = P·V·M·(x, g, z, 1)ᵀ 에서 y 를 상수 g 로 고정하면 (x, z, 1) 의 3x3
        /// NDC→UV 변환을 곱한 반환 행렬의 좌상단 3x3 이 H
        /// cam.projectionMatrix(OpenGL 규약)를 사용해 셰이더 uv 와 y축을 일치
        /// </summary>
        public Matrix4x4 GroundToUV(Camera cam)
        {
            Matrix4x4 VP = cam.projectionMatrix * cam.worldToCameraMatrix * vehicle.localToWorldMatrix;
            float g = GroundLocalY;

            Matrix4x4 H = Matrix4x4.identity;
            H.m00 = VP.m00; H.m01 = VP.m02; H.m02 = VP.m01 * g + VP.m03;
            H.m10 = VP.m10; H.m11 = VP.m12; H.m12 = VP.m11 * g + VP.m13;
            H.m20 = VP.m30; H.m21 = VP.m32; H.m22 = VP.m31 * g + VP.m33;

            Matrix4x4 A = Matrix4x4.identity;
            A.m00 = 0.5f; A.m02 = 0.5f;
            A.m11 = 0.5f; A.m12 = 0.5f;
            return A * H;
        }

        // 지면점 (x,z) 에 H 적용, 카메라 뒤와 잘못된 값은 false.
        public static bool Apply_H(in Matrix4x4 H, float x, float z, out Vector2 uv)
        {
            float u = H.m00 * x + H.m01 * z + H.m02;
            float v = H.m10 * x + H.m11 * z + H.m12;
            float w = H.m20 * x + H.m21 * z + H.m22;
            if (!(w > 1e-6f)) { uv = default; return false; }
            uv = new Vector2(u / w, v / w);
            return true;
        }
    }
}