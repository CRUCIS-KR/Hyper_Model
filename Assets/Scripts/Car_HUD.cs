using UnityEngine;

[DisallowMultipleComponent]
public class Car_HUD : MonoBehaviour
{
    [Header("━━ 참조 ━━")]
    public Car_control controller;

    [Header("━━ 레이아웃 ━━")]
    [Range(0.5f, 2f)] public float uiScale = 1f;
    public float bottomMargin = 28f;

    [Header("━━ 게이지 ━━")]
    public float gaugeMaxKmh = 240f;
    public float majorTickStep = 40f;
    public float minorTickStep = 10f;

    [Header("━━ 진단 ━━")]
    public KeyCode debugPanelKey = KeyCode.F1;
    public bool showDebugPanel = false;
    [Range(0.1f, 1f)] public float spinWarnSlip = 0.30f;

    [Header("━━ 스티어링 ━━")]
    public float steeringWheelLockDeg = 420f;

    [Header("━━ 색상 ━━")]
    public Color panelColor = new Color(0.05f, 0.06f, 0.08f, 0.72f);
    public Color accentColor = new Color(0.30f, 0.85f, 1.00f, 1f);
    public Color throttleColor = new Color(0.30f, 0.90f, 0.45f, 1f);
    public Color brakeColor = new Color(0.95f, 0.28f, 0.28f, 1f);
    public Color regenColor = new Color(0.45f, 0.75f, 1.00f, 1f);
    public Color dimColor = new Color(1f, 1f, 1f, 0.18f);
    public Color textColor = new Color(0.92f, 0.94f, 0.96f, 1f);
    public Color warnColor = new Color(1.00f, 0.72f, 0.15f, 1f);

    private const float RefHeight = 1080f;
    private const float PanelW = 720f;
    private const float PanelH = 250f;
    private const float GaugeRadius = 100f;
    private const float StartAngle = 135f;
    private const float Sweep = 270f;
    private const int ArcSegments = 64;

    private static readonly string[] IntCache = BuildIntCache(401);
    private static readonly string[] GearNames = { "R", "N", "D" };
    private static readonly string[] WheelNames = { "FL", "FR", "RL", "RR" };

    private Texture2D white;
    private Texture2D wheelTex;
    private GUIStyle speedStyle, unitStyle, tickStyle, gearStyle, labelStyle, smallStyle;
    private bool stylesReady;

    private Vector2[] arcOffset;
    private float[] arcRotation;
    private Vector2[] tickOffset;
    private float[] tickRotation;
    private bool[] tickMajor;
    private Vector2[] labelOffset;
    private string[] labelText;

    private float vW, vH;
    private Matrix4x4 baseMatrix = Matrix4x4.identity;

    void Awake()
    {
        if (controller == null) controller = GetComponent<Car_control>();
#if UNITY_2023_1_OR_NEWER
        if (controller == null) controller = Object.FindFirstObjectByType<Car_control>();
#else
        if (controller == null) controller = Object.FindObjectOfType<Car_control>();
#endif
        white = MakeSolidTexture();
        wheelTex = MakeSteeringWheelTexture(256);
        BuildGaugeCache();
    }

    void OnDestroy()
    {
        if (white) Destroy(white);
        if (wheelTex) Destroy(wheelTex);
    }

    void Update()
    {
        if (Input.GetKeyDown(debugPanelKey)) showDebugPanel = !showDebugPanel;
    }

    void OnValidate()
    {
        gaugeMaxKmh = Mathf.Max(10f, gaugeMaxKmh);
        minorTickStep = Mathf.Max(1f, minorTickStep);
        majorTickStep = Mathf.Max(minorTickStep, majorTickStep);
        if (Application.isPlaying) BuildGaugeCache();
    }

    static string[] BuildIntCache(int count)
    {
        var a = new string[count];
        for (int i = 0; i < count; i++) a[i] = i.ToString();
        return a;
    }

    static string IntStr(int v) =>
        (uint)v < (uint)IntCache.Length ? IntCache[v] : v.ToString();

    void BuildGaugeCache()
    {
        arcOffset = new Vector2[ArcSegments];
        arcRotation = new float[ArcSegments];
        for (int i = 0; i < ArcSegments; i++)
        {
            float a = StartAngle + Sweep * (i / (float)(ArcSegments - 1));
            arcOffset[i] = Polar(GaugeRadius - 6f, a);
            arcRotation[i] = a + 90f;
        }

        float max = Mathf.Max(gaugeMaxKmh, 1f);
        int minor = Mathf.Max(Mathf.RoundToInt(minorTickStep), 1);
        int majorStep = Mathf.Max(Mathf.RoundToInt(majorTickStep), minor);
        int maxTick = Mathf.RoundToInt(max);
        int count = maxTick / minor + 1;

        tickOffset = new Vector2[count];
        tickRotation = new float[count];
        tickMajor = new bool[count];

        int majors = 0;
        for (int i = 0; i < count; i++)
        {
            int v = i * minor;
            float a = StartAngle + Sweep * (v / max);
            bool major = v % majorStep == 0;

            tickOffset[i] = Polar(GaugeRadius - (major ? 20f : 18f), a);
            tickRotation[i] = a + 90f;
            tickMajor[i] = major;
            if (major) majors++;
        }

        labelOffset = new Vector2[majors];
        labelText = new string[majors];
        int k = 0;
        for (int i = 0; i < count; i++)
        {
            if (!tickMajor[i]) continue;
            int v = i * minor;
            labelOffset[k] = Polar(GaugeRadius - 36f, StartAngle + Sweep * (v / max));
            labelText[k] = IntStr(v);
            k++;
        }
    }

    static Vector2 Polar(float r, float angleDeg)
    {
        float rad = angleDeg * Mathf.Deg2Rad;
        return new Vector2(r * Mathf.Cos(rad), r * Mathf.Sin(rad));
    }

    static Texture2D MakeSolidTexture()
    {
        var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        t.SetPixel(0, 0, Color.white);
        t.wrapMode = TextureWrapMode.Clamp;
        t.Apply();
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    static Texture2D MakeSteeringWheelTexture(int size)
    {
        var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
        t.hideFlags = HideFlags.HideAndDontSave;
        t.wrapMode = TextureWrapMode.Clamp;

        float c = (size - 1) * 0.5f;
        float rOuter = c - 2f;
        float ringT = size * 0.085f;
        float hubR = size * 0.155f;
        float spokeT = size * 0.075f;
        float ringMid = rOuter - ringT * 0.5f;
        float ringHalf = ringT * 0.5f;
        float spokeHalf = spokeT * 0.5f;

        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            float dy = y - c;
            int row = y * size;
            for (int x = 0; x < size; x++)
            {
                float dx = x - c;
                float d = Mathf.Sqrt(dx * dx + dy * dy);

                float a = 1f - Mathf.Clamp01(Mathf.Abs(d - ringMid) - ringHalf);
                a = Mathf.Max(a, 1f - Mathf.Clamp01(d - hubR));

                if (d < rOuter)
                {
                    a = Mathf.Max(a, 1f - Mathf.Clamp01(Mathf.Abs(dy) - spokeHalf));
                    if (dy < 0f) a = Mathf.Max(a, 1f - Mathf.Clamp01(Mathf.Abs(dx) - spokeHalf));
                }

                px[row + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
            }
        }
        t.SetPixels(px);
        t.Apply();
        return t;
    }

    void BuildStyles()
    {
        speedStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 38, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        unitStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 15, alignment = TextAnchor.MiddleCenter };
        tickStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 12, alignment = TextAnchor.MiddleCenter };
        gearStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        labelStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        smallStyle = new GUIStyle(GUI.skin.label)
        { fontSize = 12, alignment = TextAnchor.MiddleCenter };
        stylesReady = true;
    }

    void Box(Rect r, Color col)
    {
        Color prev = GUI.color;
        GUI.color = col;
        GUI.DrawTexture(r, white);
        GUI.color = prev;
    }

    void RoundedPanel(Rect r, Color col)
    {
        Box(new Rect(r.x, r.y + 6f, r.width, r.height - 12f), col);
        Box(new Rect(r.x + 6f, r.y, r.width - 12f, r.height), col);
    }

    static Matrix4x4 RotationAbout(Vector2 pivot, float angleDeg)
    {
        Vector3 p = pivot;
        return Matrix4x4.TRS(p, Quaternion.Euler(0f, 0f, angleDeg), Vector3.one) *
               Matrix4x4.TRS(-p, Quaternion.identity, Vector3.one);
    }

    void RotatedBox(Vector2 pivot, Rect r, Color col, float angleDeg)
    {
        GUI.matrix = baseMatrix * RotationAbout(pivot, angleDeg);
        Box(r, col);
        GUI.matrix = baseMatrix;
    }

    void Text(Rect r, string s, GUIStyle st, Color col)
    {
        Color prev = GUI.contentColor;
        GUI.contentColor = col;
        GUI.Label(r, s, st);
        GUI.contentColor = prev;
    }

    void OnGUI()
    {
        if (controller == null) return;
        if (Event.current.type != EventType.Repaint) return;
        if (!stylesReady) BuildStyles();
        if (arcOffset == null) BuildGaugeCache();

        float scale = Mathf.Clamp(Screen.height / RefHeight, 0.55f, 2.2f) * uiScale;
        Matrix4x4 saved = GUI.matrix;
        baseMatrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        GUI.matrix = baseMatrix;

        vW = Screen.width / scale;
        vH = Screen.height / scale;

        Rect panel = new Rect((vW - PanelW) * 0.5f, vH - PanelH - bottomMargin, PanelW, PanelH);
        RoundedPanel(panel, panelColor);

        DrawSpeedometer(new Vector2(panel.x + 130f, panel.y + PanelH * 0.5f));
        DrawGear(new Rect(panel.x + 248f, panel.y + 46f, 56f, 160f));
        DrawSteeringWheel(new Vector2(panel.x + 400f, panel.y + PanelH * 0.5f - 8f), 66f);
        DrawPedals(new Rect(panel.x + 512f, panel.y + 34f, 80f, 172f));
        DrawPowerAndStatus(new Rect(panel.x + 612f, panel.y + 34f, 88f, 172f));

        if (showDebugPanel) DrawDiagnostics(new Rect(20f, 20f, 330f, 212f));

        GUI.matrix = saved;
    }

    void DrawSpeedometer(Vector2 c)
    {
        float speed = Mathf.Abs(controller.CurrentSpeedKmh);
        float max = Mathf.Max(gaugeMaxKmh, 1f);
        float t = Mathf.Clamp01(speed / max);

        float redStart = controller.TopSpeedKmh * 0.85f;
        float redSpan = Mathf.Max(controller.TopSpeedKmh * 0.15f, 1f);
        Color fill = Color.Lerp(accentColor, brakeColor, Mathf.Clamp01((speed - redStart) / redSpan));
        int filled = Mathf.RoundToInt(t * (ArcSegments - 1));

        for (int i = 0; i < ArcSegments; i++)
        {
            Vector2 p = c + arcOffset[i];
            RotatedBox(p, new Rect(p.x - 1.8f, p.y - 5f, 3.6f, 10f),
                       i <= filled ? fill : dimColor, arcRotation[i]);
        }

        Color majorCol = new Color(1f, 1f, 1f, 0.75f);
        Color minorCol = new Color(1f, 1f, 1f, 0.30f);
        for (int i = 0; i < tickOffset.Length; i++)
        {
            Vector2 p = c + tickOffset[i];
            bool major = tickMajor[i];
            RotatedBox(p, new Rect(p.x - (major ? 1.5f : 1f), p.y - (major ? 7f : 4f),
                                   major ? 3f : 2f, major ? 14f : 8f),
                       major ? majorCol : minorCol, tickRotation[i]);
        }

        Color labelCol = new Color(1f, 1f, 1f, 0.6f);
        for (int i = 0; i < labelOffset.Length; i++)
        {
            Vector2 p = c + labelOffset[i];
            Text(new Rect(p.x - 18f, p.y - 9f, 36f, 18f), labelText[i], tickStyle, labelCol);
        }

        float na = StartAngle + Sweep * t;
        const float tip = GaugeRadius - 14f;
        const float tail = GaugeRadius - 72f;
        RotatedBox(c, new Rect(c.x - 2.2f, c.y - tip, 4.4f, tip - tail),
                   new Color(1f, 0.35f, 0.30f, 1f), na + 90f);

        Text(new Rect(c.x - 58f, c.y - 26f, 116f, 46f), IntStr(Mathf.RoundToInt(speed)), speedStyle, textColor);
        Text(new Rect(c.x - 58f, c.y + 18f, 116f, 16f), "km/h", unitStyle, new Color(1f, 1f, 1f, 0.5f));
    }

    void DrawGear(Rect r)
    {
        string cur = controller.CurrentGearLabel;
        float h = r.height / GearNames.Length;
        Color activeBg = new Color(accentColor.r, accentColor.g, accentColor.b, 0.22f);
        Color idleBg = new Color(1f, 1f, 1f, 0.05f);
        Color idleText = new Color(1f, 1f, 1f, 0.30f);

        for (int i = 0; i < GearNames.Length; i++)
        {
            Rect cell = new Rect(r.x, r.y + i * h, r.width, h - 6f);
            bool active = GearNames[i] == cur;

            Box(cell, active ? activeBg : idleBg);
            if (active) Box(new Rect(cell.x, cell.y, 3f, cell.height), accentColor);
            Text(cell, GearNames[i], gearStyle, active ? accentColor : idleText);
        }

        Text(new Rect(r.x - 6f, r.y - 24f, r.width + 12f, 18f), "GEAR", smallStyle, new Color(1f, 1f, 1f, 0.45f));
    }

    void DrawSteeringWheel(Vector2 c, float radius)
    {
        float norm = Mathf.Clamp(controller.SteerNormalized, -1f, 1f);
        float rot = norm * steeringWheelLockDeg;

        Text(new Rect(c.x - 60f, c.y - radius - 44f, 120f, 16f), "STEERING", smallStyle,
             new Color(1f, 1f, 1f, 0.45f));

        Rect bar = new Rect(c.x - radius - 12f, c.y - radius - 24f, (radius + 12f) * 2f, 6f);
        Box(bar, new Color(1f, 1f, 1f, 0.10f));
        Box(new Rect(bar.center.x - 1f, bar.y - 3f, 2f, bar.height + 6f), new Color(1f, 1f, 1f, 0.35f));
        if (Mathf.Abs(norm) > 0.001f)
        {
            float w = bar.width * 0.5f * Mathf.Abs(norm);
            Box(new Rect(norm > 0f ? bar.center.x : bar.center.x - w, bar.y, w, bar.height), accentColor);
        }

        GUI.matrix = baseMatrix * RotationAbout(c, rot);

        Color prev = GUI.color;
        GUI.color = new Color(0.88f, 0.90f, 0.94f, 0.95f);
        GUI.DrawTexture(new Rect(c.x - radius, c.y - radius, radius * 2f, radius * 2f), wheelTex);
        GUI.color = prev;
        Box(new Rect(c.x - 3f, c.y - radius + 3f, 6f, 13f), accentColor);

        GUI.matrix = baseMatrix;

        Text(new Rect(c.x - 60f, c.y + radius + 6f, 120f, 16f),
             controller.SteerAngleDeg.ToString("+0.0;-0.0;0.0") + "°", smallStyle, new Color(1f, 1f, 1f, 0.65f));
    }

    void DrawPedals(Rect r)
    {
        const float barW = 30f;
        const float gap = 20f;

        DrawPedalBar(new Rect(r.x, r.y, barW, r.height), controller.BrakePedal, brakeColor, "BRK");
        DrawPedalBar(new Rect(r.x + barW + gap, r.y, barW, r.height), controller.ThrottlePedal, throttleColor, "ACC");

        Text(new Rect(r.x - 10f, r.y - 24f, r.width + 20f, 18f), "PEDALS", smallStyle, new Color(1f, 1f, 1f, 0.45f));
    }

    void DrawPedalBar(Rect r, float value01, Color col, string label)
    {
        float v = Mathf.Clamp01(value01);
        float barH = r.height - 34f;

        Box(new Rect(r.x, r.y, r.width, barH), new Color(1f, 1f, 1f, 0.08f));

        Color gridCol = new Color(1f, 1f, 1f, 0.10f);
        for (int i = 1; i < 4; i++)
            Box(new Rect(r.x, r.y + barH * (i * 0.25f), r.width, 1f), gridCol);

        float fh = barH * v;
        if (fh > 0f)
        {
            Box(new Rect(r.x, r.y + barH - fh, r.width, fh), col);
            Box(new Rect(r.x, r.y + barH - fh, r.width, 2f), Color.white);
        }

        Text(new Rect(r.x - 8f, r.y + barH + 2f, r.width + 16f, 16f),
             IntStr(Mathf.RoundToInt(v * 100f)) + "%", smallStyle, col);
        Text(new Rect(r.x - 8f, r.y + barH + 16f, r.width + 16f, 16f), label, smallStyle,
             new Color(1f, 1f, 1f, 0.5f));
    }

    void DrawPowerAndStatus(Rect r)
    {
        float barH = r.height - 60f;
        Rect bar = new Rect(r.x + 14f, r.y, 26f, barH);
        Box(bar, new Color(1f, 1f, 1f, 0.08f));

        float mid = bar.y + barH * 0.45f;
        Box(new Rect(bar.x, mid - 1f, bar.width, 2f), new Color(1f, 1f, 1f, 0.30f));

        float drive = Mathf.Clamp01(controller.DriveLoad01);
        float regen = Mathf.Clamp01(controller.RegenLoad01);

        if (drive > 0.001f)
        {
            float h = (mid - bar.y) * drive;
            Box(new Rect(bar.x, mid - h, bar.width, h), throttleColor);
        }
        if (regen > 0.001f)
            Box(new Rect(bar.x, mid, bar.width, (bar.yMax - mid) * regen), regenColor);

        Text(new Rect(r.x - 6f, r.y - 24f, r.width + 12f, 18f), "POWER", smallStyle, new Color(1f, 1f, 1f, 0.45f));
        Text(new Rect(r.x - 6f, r.y + barH + 2f, r.width + 12f, 16f),
             IntStr(Mathf.RoundToInt(controller.CurrentPowerKW)) + " kW", smallStyle, new Color(1f, 1f, 1f, 0.65f));

        float maxDriveSlip = 0f;
        for (int i = 0; i < 4; i++)
        {
            float s = controller.GetWheelDriveSlip(i);
            if (s > maxDriveSlip) maxDriveSlip = s;
        }

        bool abs = controller.AbsActive;
        bool tc = controller.TractionActive;
        bool spinning = maxDriveSlip > spinWarnSlip && controller.ThrottlePedal > 0.05f;

        string label = abs ? "ABS" : spinning ? "SPIN" : tc ? "TC" : "GRIP";
        Color lampCol = abs ? accentColor : spinning ? warnColor
                      : tc ? regenColor : new Color(1f, 1f, 1f, 0.30f);

        Rect lamp = new Rect(r.x - 4f, r.y + barH + 22f, r.width + 8f, 24f);
        Box(lamp, abs || spinning || tc ? new Color(lampCol.r, lampCol.g, lampCol.b, 0.28f)
                                  : new Color(1f, 1f, 1f, 0.05f));
        Text(lamp, label, labelStyle, lampCol);
    }

    void DrawDiagnostics(Rect r)
    {
        RoundedPanel(r, panelColor);
        Text(new Rect(r.x + 12f, r.y + 6f, r.width - 24f, 18f), "WHEEL DIAGNOSTICS", labelStyle,
             new Color(1f, 1f, 1f, 0.55f));

        float y = r.y + 30f;
        Color headCol = new Color(1f, 1f, 1f, 0.40f);
        Text(new Rect(r.x + 62f, y, 60f, 16f), "접지", smallStyle, headCol);
        Text(new Rect(r.x + 118f, y, 60f, 16f), "하중 N", smallStyle, headCol);
        Text(new Rect(r.x + 196f, y, 60f, 16f), "슬립", smallStyle, headCol);
        Text(new Rect(r.x + 262f, y, 60f, 16f), "ABS", smallStyle, headCol);

        Color nameCol = new Color(1f, 1f, 1f, 0.75f);
        Color offCol = new Color(1f, 1f, 1f, 0.3f);
        Color neutralSlip = new Color(1f, 1f, 1f, 0.5f);
        Color idleAbs = new Color(1f, 1f, 1f, 0.35f);

        for (int i = 0; i < 4; i++)
        {
            y += 20f;
            bool grounded = controller.IsWheelGrounded(i);
            float slip = controller.GetWheelSlipRatio(i);
            float mod = controller.GetAbsModulation(i);

            Text(new Rect(r.x + 14f, y, 60f, 16f), WheelNames[i], smallStyle, nameCol);
            Text(new Rect(r.x + 62f, y, 60f, 16f), grounded ? "●" : "○", smallStyle,
                 grounded ? throttleColor : brakeColor);
            Text(new Rect(r.x + 118f, y, 60f, 16f), IntStr(Mathf.RoundToInt(controller.GetWheelLoad(i))),
                 smallStyle, grounded ? textColor : offCol);
            Text(new Rect(r.x + 196f, y, 60f, 16f), slip.ToString("+0.00;-0.00;0.00"), smallStyle,
                 Mathf.Abs(slip) < 0.1f ? neutralSlip : slip > 0f ? warnColor : brakeColor);
            Text(new Rect(r.x + 262f, y, 60f, 16f), IntStr(Mathf.RoundToInt(mod * 100f)) + "%", smallStyle,
                 mod < 0.99f ? accentColor : idleAbs);
        }

        y += 24f;
        float g = controller.LongitudinalG;
        Text(new Rect(r.x + 14f, y, r.width - 28f, 16f),
             g.ToString("종방향 +0.00;종방향 -0.00;종방향 0.00") + " g     회생 컷 " +
             IntStr(Mathf.RoundToInt(controller.RegenCut * 100f)) + "%",
             smallStyle, Mathf.Abs(g) > 1.2f ? warnColor : new Color(1f, 1f, 1f, 0.6f));

        y += 20f;
        float ratio = controller.GroundSupportRatio;
        bool ok = ratio > 0.85f && ratio < 1.15f;
        Text(new Rect(r.x + 14f, y, r.width - 28f, 16f),
             IntStr(Mathf.RoundToInt(controller.TotalWheelLoadN)) + " / " +
             IntStr(Mathf.RoundToInt(controller.VehicleWeightN)) + " N  =  " + ratio.ToString("0.00"),
             smallStyle, ok ? throttleColor : warnColor);

        y += 18f;
        Text(new Rect(r.x + 14f, y, r.width - 28f, 16f),
             ok ? "접지 정상" : "⚠ 서스펜션이 하중을 못 받치고 있습니다",
             smallStyle, ok ? new Color(1f, 1f, 1f, 0.45f) : warnColor);
    }
}
