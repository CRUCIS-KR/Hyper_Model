using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bev
{
    [System.Serializable]
    public class Bev_Output
    {
        public int width = 480;
        public int height = 480;
        [Tooltip("좌우 폭(m)")] public float rangeX = 12f;
        [Tooltip("상하 폭(m)")] public float rangeZ = 12f;
        [Tooltip("BEV 중심, 차량 위치(x=우, y는 z=전방)")]
        public Vector2 centerOffset = Vector2.zero;
    }

    /// <summary>
    /// 역방향 매핑 테이블, BEV 픽셀마다 상위 2개 카메라의 아틀라스 UV 와 블렌드 가중치를 계산
    ///   Lut0 = (uvA.xy, uvB.xy)                RGBAFloat
    ///   Lut1 = (wA, wB, coverage, vehicleMask) RGBAHalf, wA + wB = 1
    /// </summary>
    [RequireComponent(typeof(Bev_set))]
    public class Bev_LUT : MonoBehaviour
    {
        // 월드 한 칸 크기 = 1m
        public const float Square_M = 1f;

        public Bev_set rig;
        public Bev_Output output = new Bev_Output();

        [Header("블렌딩")]
        [Tooltip("이미지 가장자리 페더 폭(uv)")]
        [Range(0f, 0.25f)] public float borderFeather = 0.08f;

        [Tooltip("섹터 경계 각도")]
        [Range(0f, 30f)] public float sectorFeatherDeg = 15f;

        [Tooltip("입사각 가중(지면을 가파르게 내려다보는 카메라일때), 0 = 사용 안함")]
        [Range(0f, 2f)] public float incidenceWeight = 0.5f;

        [Header("Vehicle mask")]
        [Tooltip("차량 마스킹 크기 (x, y 칸 개수)")]
        public Vector2 maskSquares = new Vector2(2f, 3f);

        [Tooltip("마스킹 중심 (x=좌우, y=상하)")]
        public Vector2 maskCenter = new Vector2(0f, 0.3f);

        [Range(0f, 0.5f)] public float maskFeatherM = 0.04f;

        public Texture2D Lut0 { get; private set; }
        public Texture2D Lut1 { get; private set; }
        public float LastCoverage { get; private set; }

        static readonly float[] Sector_CenterDeg = { 0f, 180f, -90f, 90f };
        const float Sector_HalfDeg = 45f;

        void Reset() { rig = GetComponent<Bev_set>(); }

        [ContextMenu("LUT 생성")]
        public void Bake()
        {
            if (rig == null) rig = GetComponent<Bev_set>();
            if (rig == null || rig.vehicle == null)
            {
                Debug.LogError("Bev_set / vehicle 미할당");
                return;
            }

            var sw = Stopwatch.StartNew();
            int W = output.width, Hgt = output.height;

            var Hs = new Matrix4x4[4];
            var camXZ = new Vector2[4];
            var camH = new float[4];
            var ok = new bool[4];
            int nCam = 0;
            float groundY = rig.GroundLocalY;

            for (int c = 0; c < 4; c++)
            {
                var slot = rig.GetSlot(c);
                if (slot?.camera == null) continue;

                slot.camera.aspect = rig.SourceAspect;
                Matrix4x4 H = rig.GroundToUV(slot.camera);
                if (!IsFinite(H))
                {
                    Debug.LogError($"{(cam_id)c}: 호모그래피에 NaN/Inf");
                    continue;
                }

                Vector3 lp = rig.vehicle.InverseTransformPoint(slot.camera.transform.position);
                Hs[c] = H;
                camXZ[c] = new Vector2(lp.x, lp.z);
                camH[c] = lp.y - groundY;
                ok[c] = true;
                nCam++;
            }

            if (nCam == 0) { Debug.LogError("유효 카메라 0개"); return; }

            var px0 = new Color[W * Hgt];
            var px1 = new Color[W * Hgt];
            var uv4 = new Vector2[4];

            float inset = 1.5f / Mathf.Min(rig.sourceResolution.x, rig.sourceResolution.y);
            float sectorIn = Sector_HalfDeg - Mathf.Max(sectorFeatherDeg, 0.01f);
            float sectorOut = Sector_HalfDeg + Mathf.Max(sectorFeatherDeg, 0.01f);
            bool useIncidence = incidenceWeight > 0f;
            bool incidenceIsSqrt = Mathf.Abs(incidenceWeight - 0.5f) < 1e-4f;
            float mhx = maskSquares.x * Square_M * 0.5f;
            float mhz = maskSquares.y * Square_M * 0.5f;

            int uncovered = 0, masked = 0;

            for (int j = 0; j < Hgt; j++)
            {
                float lz = ((j + 0.5f) / Hgt - 0.5f) * output.rangeZ + output.centerOffset.y;

                for (int i = 0; i < W; i++)
                {
                    float lx = ((i + 0.5f) / W - 0.5f) * output.rangeX + output.centerOffset.x;
                    int idx = j * W + i;

                    float maskA = VehicleMask(lx, lz, mhx, mhz);
                    if (maskA >= 0.999f)
                    {
                        px0[idx] = default;
                        px1[idx] = new Color(0f, 0f, 0f, 1f);
                        masked++;
                        continue;
                    }

                    float ang = Mathf.Atan2(lx, lz) * Mathf.Rad2Deg;

                    int bestC = -1, secC = -1;
                    float bestW = 0f, secW = 0f;

                    for (int c = 0; c < 4; c++)
                    {
                        if (!ok[c]) continue;

                        float d = Mathf.Abs(Mathf.DeltaAngle(ang, Sector_CenterDeg[c]));
                        if (d >= sectorOut) continue;
                        float ws = 1f - SmoothStep(sectorIn, sectorOut, d);

                        if (!Bev_set.Apply_H(Hs[c], lx, lz, out Vector2 uv)) continue;
                        if (!(uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f)) continue;

                        float m = Mathf.Min(Mathf.Min(uv.x, 1f - uv.x), Mathf.Min(uv.y, 1f - uv.y));
                        float wb = borderFeather <= 1e-5f ? 1f : SmoothStep(0f, borderFeather, m);
                        if (!(wb > 0f)) continue;

                        float w = wb * ws;

                        if (useIncidence)
                        {
                            float dx = lx - camXZ[c].x, dz = lz - camXZ[c].y, h = camH[c];
                            float cosInc = h / Mathf.Sqrt(dx * dx + dz * dz + h * h);
                            w *= incidenceIsSqrt ? Mathf.Sqrt(Mathf.Max(cosInc, 0f))
                                                 : Mathf.Pow(Mathf.Max(cosInc, 1e-4f), incidenceWeight);
                        }

                        if (!(w > 0f)) continue;

                        uv.x = Mathf.Clamp(uv.x, inset, 1f - inset);
                        uv.y = Mathf.Clamp(uv.y, inset, 1f - inset);
                        uv4[c] = Bev_set.Atlas_UV(c, uv);

                        if (w > bestW) { secC = bestC; secW = bestW; bestC = c; bestW = w; }
                        else if (w > secW) { secC = c; secW = w; }
                    }

                    if (bestC < 0)
                    {
                        px0[idx] = default;
                        px1[idx] = new Color(0f, 0f, 0f, maskA);
                        uncovered++;
                        continue;
                    }

                    Vector2 uvA = uv4[bestC];
                    Vector2 uvB = secC >= 0 ? uv4[secC] : uvA;
                    float total = bestW + secW;

                    px0[idx] = new Color(uvA.x, uvA.y, uvB.x, uvB.y);
                    px1[idx] = new Color(bestW / total, secC >= 0 ? secW / total : 0f,
                                         Mathf.Clamp01(total * 4f), maskA);
                }
            }

            Lut0 = MakeLut(W, Hgt, TextureFormat.RGBAFloat, "BEV_Lut0");
            Lut1 = MakeLut(W, Hgt, TextureFormat.RGBAHalf, "BEV_Lut1");
            Lut0.SetPixels(px0); Lut0.Apply(false, false);
            Lut1.SetPixels(px1); Lut1.Apply(false, false);

            sw.Stop();
            LastCoverage = 1f - (float)uncovered / Mathf.Max(W * Hgt - masked, 1);

            string msg = $"[BEV] LUT {W}x{Hgt}, {sw.ElapsedMilliseconds} ms, 커버리지 {LastCoverage * 100f:F1}%";
            if (LastCoverage < 0.5f)
                Debug.LogError(msg + "카메라 설정·ground_Y·id 배치 확인");
            else
                Debug.Log(msg);
        }

        float VehicleMask(float x, float z, float halfX, float halfZ)
        {
            float dx = Mathf.Abs(x - maskCenter.x) - halfX;
            float dz = Mathf.Abs(z - maskCenter.y) - halfZ;

            if (maskFeatherM <= 1e-4f) return (dx <= 0f && dz <= 0f) ? 1f : 0f;

            float ox = Mathf.Max(dx, 0f), oz = Mathf.Max(dz, 0f);
            return 1f - SmoothStep(0f, maskFeatherM, Mathf.Sqrt(ox * ox + oz * oz));
        }

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-6f));
            return t * t * (3f - 2f * t);
        }

        static bool IsFinite(in Matrix4x4 H)
        {
            float s = H.m00 + H.m01 + H.m02 + H.m10 + H.m11 + H.m12 + H.m20 + H.m21 + H.m22;
            return !float.IsNaN(s) && !float.IsInfinity(s);
        }

        static Texture2D MakeLut(int w, int h, TextureFormat fmt, string name) =>
            new Texture2D(w, h, fmt, false, true)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
    }
}