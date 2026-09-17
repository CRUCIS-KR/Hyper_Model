using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Bev
{
    public enum Bev_view { TopRight, TopLeft, BottomRight, BottomLeft }

    
    // 매 프레임: 소스 RT 4개 → 2x2 아틀라스(GPU 복사) → LUT 스티치 → 출력
    [RequireComponent(typeof(Bev_set))]
    public class Bev_compositor : MonoBehaviour
    {
        [Header("참조")]
        public Bev_set rig;
        public Bev_LUT baker;
        public Shader stitch;

        [Header("View UI")]
        [Tooltip("BEV 출력 위치")]
        public Bev_view corner = Bev_view.TopRight;
        [Tooltip("높이(px). 폭은 BEV 종횡비")]
        public float view_height = 260f;
        [Tooltip("여백")]
        public Vector2 view_margin = new Vector2(20f, 20f);
        [Tooltip("테두리 두께(px), 0 = 없음")]
        public float frame_thickness = 2f;
        public Color frame_color = new Color(1f, 1f, 1f, 0.35f);
        [Range(0f, 1f)] public float view_opacity = 1f;

        [Tooltip("직접 배치, 비우면 자동 생성.")]
        public RawImage display;

        [Header("Overlay")]
        [Tooltip("위에서 본 차량 모습 (선택)")]
        public Texture2D vehicle_icon;
        [Tooltip("아이콘 크기(m), 마스킹 크기와 동일")]
        public Vector2 vehicle_size = new Vector2(2f, 3f);

        [Header("Rendering")]
        public bool bakeOnStart = true;
        [Tooltip("상하 반전")]
        public bool flipY = false;
        public Color voidColor = new Color(0.04f, 0.04f, 0.05f, 1f);
        public Color vehicleColor = Color.black;

        [Tooltip("BEV 주사율(Hz), 0 = 매 프레임")]
        [Range(0f, 120f)] public float updateHz = 0f;

        public RenderTexture BevTexture => bev;

        static readonly int Atlas = Shader.PropertyToID("_Atlas");
        static readonly int Lut0 = Shader.PropertyToID("_Lut0");
        static readonly int Lut1 = Shader.PropertyToID("_Lut1");
        static readonly int Void = Shader.PropertyToID("_VoidColor");
        static readonly int Vehicle = Shader.PropertyToID("_VehicleColor");
        static readonly int FlipY = Shader.PropertyToID("_FlipY");

        RenderTexture atlas, bev;
        Material stitchMat;
        readonly Camera_setting[] cams = new Camera_setting[4];
        readonly Vector2Int[] tile = new Vector2Int[4];
        bool canCopy, compositeThisFrame, camsEnabled = true;
        float nextUpdate;
        Color lastVoid, lastVehicle;
        bool lastFlip;

        void Reset()
        {
            rig = GetComponent<Bev_set>();
            baker = GetComponent<Bev_LUT>();
        }

        void Start()
        {
            if (rig == null) rig = GetComponent<Bev_set>();
            if (baker == null) baker = GetComponent<Bev_LUT>();
            if (stitch == null) stitch = Shader.Find("Hidden/BEV/Stitch");
            if (stitch == null) { Debug.LogError("[BEV] Hidden/BEV/Stitch 없음"); enabled = false; return; }

            canCopy = SystemInfo.copyTextureSupport.HasFlag(CopyTextureSupport.Basic);

            var sr = rig.sourceResolution;
            atlas = NewRT(sr.x * 2, sr.y * 2, "BEV_Atlas");
            bev = NewRT(baker.output.width, baker.output.height, "BEV_Result");

            for (int c = 0; c < 4; c++)
            {
                cams[c] = rig.GetSlot(c);
                tile[c] = Bev_set.Atlas_TilePixel_Offset(c, sr);
            }

            if (bakeOnStart) baker.Bake();
            if (baker.Lut0 == null) { Debug.LogError("[BEV] LUT 없음"); enabled = false; return; }

            stitchMat = new Material(stitch) { hideFlags = HideFlags.HideAndDontSave };
            stitchMat.SetTexture(Atlas, atlas);
            stitchMat.SetTexture(Lut0, baker.Lut0);
            stitchMat.SetTexture(Lut1, baker.Lut1);
            PushColors();

            Build_UI();
            StartCoroutine(Composite_Loop());
        }

        void OnDestroy()
        {
            Set_Camera_Enabled(true);
            if (atlas != null) { atlas.Release(); Destroy(atlas); }
            if (bev != null) { bev.Release(); Destroy(bev); }
            if (stitchMat != null) Destroy(stitchMat);
        }

        void Update()
        {
            if (updateHz <= 0f)
            {
                compositeThisFrame = true;
                Set_Camera_Enabled(true);
                return;
            }

            compositeThisFrame = Time.unscaledTime >= nextUpdate;
            if (compositeThisFrame) nextUpdate = Time.unscaledTime + 1f / updateHz;
            Set_Camera_Enabled(compositeThisFrame);
        }

        void Set_Camera_Enabled(bool on)
        {
            if (camsEnabled == on) return;
            camsEnabled = on;
            for (int c = 0; c < 4; c++)
                if (cams[c]?.camera != null) cams[c].camera.enabled = on;
        }

        IEnumerator Composite_Loop()
        {
            var eof = new WaitForEndOfFrame();
            var sr = rig.sourceResolution;

            while (true)
            {
                yield return eof;
                if (!compositeThisFrame) continue;

                for (int c = 0; c < 4; c++)
                {
                    var slot = cams[c];
                    if (slot?.target == null) continue;

                    if (canCopy)
                    {
                        Graphics.CopyTexture(slot.target, 0, 0, 0, 0, sr.x, sr.y,
                                             atlas, 0, 0, tile[c].x, tile[c].y);
                    }
                    else
                    {
                        Graphics.SetRenderTarget(atlas);
                        GL.PushMatrix();
                        GL.LoadPixelMatrix(0, atlas.width, atlas.height, 0);
                        Graphics.DrawTexture(
                            new Rect(tile[c].x, atlas.height - tile[c].y - sr.y, sr.x, sr.y), slot.target);
                        GL.PopMatrix();
                        Graphics.SetRenderTarget(null);
                    }
                }

                if (voidColor != lastVoid || vehicleColor != lastVehicle || flipY != lastFlip)
                    PushColors();

                Graphics.Blit(null, bev, stitchMat);
            }
        }

        void PushColors()
        {
            stitchMat.SetColor(Void, voidColor);
            stitchMat.SetColor(Vehicle, vehicleColor);
            stitchMat.SetFloat(FlipY, flipY ? 1f : 0f);
            lastVoid = voidColor; lastVehicle = vehicleColor; lastFlip = flipY;
        }

        void Build_UI()
        {
            if (display == null)
            {
                var canvasGo = new GameObject("BEV_Canvas",
                    typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                var canvas = canvasGo.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 100;

                var scaler = canvasGo.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 1f;

                float aspect = (float)bev.width / bev.height;
                Vector2 size = new Vector2(view_height * aspect, view_height);
                GetAnchor(out Vector2 anchor, out Vector2 dir);
                Vector2 offset = new Vector2(view_margin.x * dir.x, view_margin.y * dir.y);

                RectTransform parent = canvasGo.GetComponent<RectTransform>();

                if (frame_thickness > 0f)
                {
                    var frame = new GameObject("BEV_Frame", typeof(Image)).GetComponent<Image>();
                    frame.transform.SetParent(canvasGo.transform, false);
                    frame.color = frame_color;
                    frame.raycastTarget = false;

                    var frt = frame.rectTransform;
                    frt.anchorMin = frt.anchorMax = frt.pivot = anchor;
                    frt.sizeDelta = size + Vector2.one * (frame_thickness * 2f);
                    frt.anchoredPosition = offset;
                    parent = frt;
                }

                display = new GameObject("BEV_Display", typeof(RawImage)).GetComponent<RawImage>();
                display.transform.SetParent(parent, false);

                var rt = display.rectTransform;
                bool inFrame = parent != canvasGo.GetComponent<RectTransform>();
                rt.anchorMin = rt.anchorMax = rt.pivot = inFrame ? new Vector2(0.5f, 0.5f) : anchor;
                rt.sizeDelta = size;
                rt.anchoredPosition = inFrame ? Vector2.zero : offset;
            }

            display.texture = bev;
            display.raycastTarget = false;
            display.color = new Color(1f, 1f, 1f, view_opacity);

            if (vehicle_icon == null) return;

            var icon = new GameObject("BEV_Vehicle_icon", typeof(RawImage)).GetComponent<RawImage>();
            icon.transform.SetParent(display.transform, false);
            icon.texture = vehicle_icon;
            icon.raycastTarget = false;

            Rect pr = display.rectTransform.rect;
            float pxPerMx = pr.width / baker.output.rangeX;
            float pxPerMz = pr.height / baker.output.rangeZ;

            var irt = icon.rectTransform;
            irt.anchorMin = irt.anchorMax = irt.pivot = new Vector2(0.5f, 0.5f);
            irt.sizeDelta = new Vector2(vehicle_size.x * pxPerMx, vehicle_size.y * pxPerMz);
            irt.anchoredPosition = new Vector2(
                (baker.maskCenter.x - baker.output.centerOffset.x) * pxPerMx,
                (baker.maskCenter.y - baker.output.centerOffset.y) * pxPerMz);
        }

        void GetAnchor(out Vector2 anchor, out Vector2 dir)
        {
            switch (corner)
            {
                case Bev_view.TopLeft:     anchor = new Vector2(0f, 1f); dir = new Vector2(1f, -1f); break;
                case Bev_view.BottomRight: anchor = new Vector2(1f, 0f); dir = new Vector2(-1f, 1f); break;
                case Bev_view.BottomLeft:  anchor = new Vector2(0f, 0f); dir = new Vector2(1f, 1f); break;
                default:                    anchor = new Vector2(1f, 1f); dir = new Vector2(-1f, -1f); break;
            }
        }

        static RenderTexture NewRT(int w, int h, string name)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            rt.Create();
            return rt;
        }
    }
}