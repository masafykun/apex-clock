using System.Collections.Generic;
using UnityEngine;

// APEX CLOCK — low-poly drift-circuit TIME ATTACK built on an OutRun/Sega-Rally COUNTDOWN CLOCK.
// One control: STEER (arrows / A,D / hold-drag pointer & touch). Throttle is automatic.
//
// The distinct core (vs the studio's drift trio — drift-apex = free style-score + self-ghost,
// tandem-drift = rival chase battle, drift-surge = mini-turbo boost economy): here the resource is
// the CLOCK. A countdown timer drains every second and RAMPS each lap. Every corner has a glowing
// APEX GATE pinned to the inside of the bend; DRIFT-CLIP the apex and you BANK time. The closer to
// the apex and the deeper your slip, the bigger the bank (GOOD/GREAT/PERFECT CLIP). Miss an apex and
// you bank nothing while the clock keeps eating — run it to zero and it's TIME UP. Clean clips chain a
// pentatonic CLIP CHAIN multiplier; sustain it to trigger OVERTIME (score x2 + the clock ticks slow +
// gold tint). Two-layer challenge: survive = drive tight lines to keep the clock alive; master = drift
// every apex razor-close for score. Beat your BEST lap and a translucent GHOST of it races you.
//
// Built entirely in code (CreatePrimitive + a couple procedural meshes) so it renders reliably in
// WebGL with engine-code stripping disabled. NO Rigidbody/colliders: the car is pure Transform-driven
// (arcade drift model integrated by hand); all track/apex tests are distance/projection checks against
// a sampled centerline. HUD/glow use Sprites/Default (URP/Unlit strips in WebGL). Coexists with
// Juice (sfx/bgm/particles) & AutoShot.
public class ApexClock : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__ApexClock");
        go.AddComponent<ApexClock>();
        DontDestroyOnLoad(go);
    }

    // ---- scene refs ----
    Transform carT, carVisual, underGlow, ghostT;
    Transform cam; Camera camComp;
    TextMesh hudLap, hudBest, hudSpeed, hudScore, clockText, statusText, chainText, bannerText, dbg;
    Transform barBg, barFill; Renderer barFillR, glowR, tintR;

    // ---- track (sampled closed centerline) ----
    Vector3[] pts;
    Vector3[] leftN;
    float[] cum;
    float trackLen;
    int N;
    Vector3 startPos, startFwd;
    float prevSd;
    const float HALF_W = 7.4f;
    const float SOFT_W = 9.6f;

    // ---- car state ----
    Vector3 pos;
    float heading, velAngle, speed;
    int nearIdx;
    bool halfFlag;
    float steerInput, camYaw, fovPunch;

    // ---- the CLOCK economy (the core) ----
    float timeLeft;
    const float TIME_START = 22f, TIME_MAX = 30f;
    const float DRAIN = 1.15f, LAP_RAMP = 0.13f, OVER_DRAIN = 0.55f;
    int chain;
    bool overtime;
    const int OVERTIME_CHAIN = 4;

    // ---- apex gates ----
    struct Corner { public int idx; public Vector3 apex; public Vector3 fwd; }
    readonly List<Corner> corners = new List<Corner>();
    readonly List<Renderer> gatePylonR = new List<Renderer>();
    readonly List<Renderer> gatePadR = new List<Renderer>();
    float[] gateFlash;                 // per-corner gold flash on a clean clip
    int targetCorner;                  // next apex to clip
    float prevCornerDot;               // signed progress past the target apex plane
    float clipMinDist, clipBestSlip, clipBestSpeed;
    const float APEX_OFF = HALF_W - 3.2f;   // apex marker offset from centerline toward inside

    // ---- scoring / timing ----
    int score, best;
    float comboFlash;
    float lapTime, bestLap;
    int lapCount = 1;
    float bannerTimer, sessionT, smokeT, overOverlay;

    enum St { Playing, Over }
    St state = St.Playing;
    float overTimer;

    // ---- ghost recording ----
    struct Sample { public Vector3 pos; public float yaw; }
    readonly List<Sample> recCur = new List<Sample>();
    List<Sample> ghost;
    float recT; const float REC_DT = 0.045f;

    // ---- decorations ----
    class Cone { public Transform t; public Vector3 p; public bool knocked; }
    readonly List<Cone> cones = new List<Cone>();

    // ---- HUD layout (aspect-adaptive) ----
    float hudScale = 1f, halfH = 2.7f, halfW = 4.6f;
    const float HUD_Z = 6.5f;
    float barW, barH, barCX, barCY;

    // ---- tuning ----
    const float MAX_SPEED = 31f, GRASS_MAX = 13f, ACCEL = 24f, TURN_RATE = 152f;

    bool attract = true;
    bool showDbg;

    static readonly Color C_TIME = new Color(0.3f, 0.85f, 1f);     // cyan clock
    static readonly Color C_OVER = new Color(1f, 0.85f, 0.3f);     // gold overtime
    static readonly Color C_LOW  = new Color(1f, 0.32f, 0.26f);    // red critical
    static readonly Color C_GOOD = new Color(0.8f, 0.92f, 1f);
    static readonly Color C_GREAT= new Color(0.35f, 0.9f, 1f);
    static readonly Color C_PERF = new Color(1f, 0.82f, 0.25f);
    static readonly float[] PENTA = { 523.25f, 587.33f, 659.25f, 783.99f, 880f, 1046.5f, 1174.66f, 1318.5f };

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.scene.IsValid() && mr.name.StartsWith("Cube")) Destroy(mr.gameObject);

        bestLap = PlayerPrefs.GetFloat("apexclock_bestlap", 0f);
        best = PlayerPrefs.GetInt("apexclock_bestscore", 0);

        BuildEnvironment();
        BuildTrack();
        DetectCorners();
        BuildCamera();
        BuildCar();
        BuildGhost();
        BuildGates();
        BuildCones();
        BuildHud();

        ResetRun(true);
        camYaw = heading;
        SyncCar();
        UpdateCamera(0.0001f, true);
    }

    void ResetRun(bool full)
    {
        pos = pts[0];
        heading = velAngle = HeadingFromTo(pts[0], pts[1 % N]);
        speed = 20f;
        nearIdx = 0;
        prevSd = Vector3.Dot(pos - startPos, startFwd);
        halfFlag = false;
        lapTime = 0f; lapCount = 1;
        score = 0; chain = 0; overtime = false;
        timeLeft = TIME_START;
        state = St.Playing; overTimer = 0f;
        recCur.Clear(); recT = 0f;
        // aim at the first apex ahead of the start
        targetCorner = 0;
        for (int i = 0; i < corners.Count; i++) { if (corners[i].idx > 2) { targetCorner = i; break; } }
        clipMinDist = 999f; clipBestSlip = 0f; clipBestSpeed = 0f;
        if (corners.Count > 0) prevCornerDot = Vector3.Dot(pos - corners[targetCorner].apex, corners[targetCorner].fwd);
        RefreshHud();
    }

    // ===================================================================== materials / meshes
    static Material Mat(Color c, float metallic = 0f, float smooth = 0.2f, bool emissive = false)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emissive && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * 0.7f);
        }
        return m;
    }

    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        var m = new Material(sh);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        m.color = c;
        return m;
    }

    static GameObject Prim(PrimitiveType pt, Transform parent, Vector3 lpos, Vector3 lscale, Color c, Material shared = null)
    {
        var g = GameObject.CreatePrimitive(pt);
        var col = g.GetComponent<Collider>(); if (col != null) Destroy(col);
        g.transform.SetParent(parent, false);
        g.transform.localPosition = lpos;
        g.transform.localScale = lscale;
        g.GetComponent<Renderer>().sharedMaterial = shared != null ? shared : Mat(c);
        return g;
    }

    static Mesh _cone;
    static Mesh ConeMesh()
    {
        if (_cone != null) return _cone;
        int seg = 10; var v = new List<Vector3>(); var tri = new List<int>();
        v.Add(new Vector3(0, 1f, 0));
        for (int i = 0; i < seg; i++)
        {
            float a = i * Mathf.PI * 2f / seg;
            v.Add(new Vector3(Mathf.Cos(a) * 0.5f, 0f, Mathf.Sin(a) * 0.5f));
        }
        int baseC = v.Count; v.Add(Vector3.zero);
        for (int i = 0; i < seg; i++)
        {
            int a = 1 + i, b = 1 + (i + 1) % seg;
            tri.Add(0); tri.Add(b); tri.Add(a);
            tri.Add(baseC); tri.Add(a); tri.Add(b);
        }
        _cone = new Mesh(); _cone.SetVertices(v); _cone.SetTriangles(tri, 0);
        _cone.RecalculateNormals(); _cone.RecalculateBounds();
        return _cone;
    }

    GameObject MeshObj(Mesh m, Transform parent, Vector3 lpos, Vector3 lscale, Color c, Material shared = null)
    {
        var g = new GameObject("m");
        g.transform.SetParent(parent, false);
        g.transform.localPosition = lpos; g.transform.localScale = lscale;
        g.AddComponent<MeshFilter>().sharedMesh = m;
        g.AddComponent<MeshRenderer>().sharedMaterial = shared != null ? shared : Mat(c);
        return g;
    }

    // ===================================================================== world
    Material asphaltMat, lineMat, grassMat, bodyMat, ghostMat, coneMat, treeMat, trunkMat, tireMat;

    void BuildEnvironment()
    {
        asphaltMat = Mat(new Color(0.13f, 0.14f, 0.17f), 0.05f, 0.35f);
        lineMat    = Mat(new Color(0.95f, 0.95f, 0.98f), 0f, 0.1f);
        grassMat   = Mat(new Color(0.09f, 0.19f, 0.25f), 0f, 0.05f);
        bodyMat    = Mat(new Color(0.95f, 0.28f, 0.22f), 0.35f, 0.72f);   // vivid red racer
        ghostMat   = Mat(new Color(0.5f, 0.9f, 1f), 0f, 0.4f, true);
        coneMat    = Mat(new Color(1f, 0.5f, 0.08f), 0f, 0.3f, true);
        treeMat    = Mat(new Color(0.14f, 0.42f, 0.5f), 0f, 0.05f);
        trunkMat   = Mat(new Color(0.2f, 0.22f, 0.28f), 0f, 0.05f);
        tireMat    = Mat(new Color(0.06f, 0.06f, 0.07f), 0f, 0.2f);

        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.85f, 0.9f, 1f);
        sun.intensity = 1.15f;
        sun.transform.rotation = Quaternion.Euler(52f, 40f, 0f);
        sun.shadows = LightShadows.Soft;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.35f, 0.45f, 0.72f);
        RenderSettings.ambientEquatorColor = new Color(0.28f, 0.35f, 0.46f);
        RenderSettings.ambientGroundColor  = new Color(0.10f, 0.14f, 0.18f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.16f, 0.22f, 0.34f);
        RenderSettings.fogStartDistance = 130f;
        RenderSettings.fogEndDistance = 360f;

        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var gc = g.GetComponent<Collider>(); if (gc != null) Destroy(gc);
        g.name = "Ground";
        g.transform.localScale = new Vector3(900f, 1f, 900f);
        g.transform.position = new Vector3(0, -0.55f, 0);
        g.GetComponent<Renderer>().sharedMaterial = grassMat;
    }

    void BuildTrack()
    {
        float[] var12 = { 0.05f, -0.17f, 0.14f, -0.21f, 0.12f, -0.08f, 0.22f, -0.22f, 0.08f, 0.18f, -0.14f, -0.02f };
        int K = var12.Length;
        float baseR = 76f;
        var cp = new Vector3[K];
        for (int i = 0; i < K; i++)
        {
            float a = i * Mathf.PI * 2f / K;
            float r = baseR * (1f + var12[i]);
            cp[i] = new Vector3(Mathf.Cos(a) * r * 1.16f, 0f, Mathf.Sin(a) * r * 0.9f);
        }

        const int SEG = 16;
        N = K * SEG;
        pts = new Vector3[N];
        int idx = 0;
        for (int s = 0; s < K; s++)
        {
            Vector3 p0 = cp[(s - 1 + K) % K], p1 = cp[s], p2 = cp[(s + 1) % K], p3 = cp[(s + 2) % K];
            for (int j = 0; j < SEG; j++)
            {
                float t = (float)j / SEG;
                pts[idx++] = CatmullRom(p0, p1, p2, p3, t);
            }
        }

        leftN = new Vector3[N];
        cum = new float[N];
        float acc = 0f;
        for (int i = 0; i < N; i++)
        {
            Vector3 fwd = (pts[(i + 1) % N] - pts[(i - 1 + N) % N]); fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();
            leftN[i] = new Vector3(-fwd.z, 0f, fwd.x);
            cum[i] = acc;
            acc += (pts[(i + 1) % N] - pts[i]).magnitude;
        }
        trackLen = acc;
        startPos = pts[0];
        startFwd = (pts[1 % N] - pts[0]); startFwd.y = 0f; startFwd.Normalize();

        BuildRoadMesh();
        BuildStartLine();
    }

    static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    Vector3 FwdAt(int i)
    {
        Vector3 f = (pts[(i + 1) % N] - pts[(i - 1 + N) % N]); f.y = 0f;
        if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
        return f.normalized;
    }

    // Find the sharp bends: sample curvature (chord-midpoint offset), take spaced local maxima.
    void DetectCorners()
    {
        int W = 8;
        float[] curv = new float[N];
        float maxC = 0f;
        for (int i = 0; i < N; i++)
        {
            Vector3 a = pts[(i - W + N) % N], b = pts[(i + W) % N];
            Vector3 mid = (a + b) * 0.5f;
            float off = (pts[i] - mid).magnitude;      // how far the apex bulges from the chord
            curv[i] = off;
            if (off > maxC) maxC = off;
        }
        float thresh = maxC * 0.35f;
        int minGap = 14, last = -999;
        // find local maxima above threshold, spaced apart (wrap-aware second pass merges the seam)
        var raw = new List<int>();
        for (int i = 0; i < N; i++)
        {
            float c = curv[i];
            if (c < thresh) continue;
            bool peak = c >= curv[(i - 3 + N) % N] && c >= curv[(i + 3) % N] && c >= curv[(i - 6 + N) % N] && c >= curv[(i + 6) % N];
            if (peak && i - last >= minGap) { raw.Add(i); last = i; }
        }
        // ensure a healthy count even on a mild track
        if (raw.Count < 5)
        {
            raw.Clear();
            for (int i = 0; i < N; i += 12) raw.Add(i);
        }
        foreach (int i in raw)
        {
            Vector3 fwd = FwdAt(i);
            // inside = the side the centerline curves toward (chord midpoint side)
            Vector3 mid = (pts[(i - W + N) % N] + pts[(i + W) % N]) * 0.5f;
            float insideSign = Mathf.Sign(Vector3.Dot((mid - pts[i]), leftN[i]));
            if (insideSign == 0f) insideSign = 1f;
            Vector3 apex = pts[i] + leftN[i] * insideSign * APEX_OFF;
            corners.Add(new Corner { idx = i, apex = apex, fwd = fwd });
        }
        gateFlash = new float[corners.Count];
    }

    void BuildRoadMesh()
    {
        var rv = new Vector3[N * 2];
        var rt = new int[N * 6];
        for (int i = 0; i < N; i++)
        {
            rv[i * 2 + 0] = pts[i] + leftN[i] * HALF_W;
            rv[i * 2 + 1] = pts[i] - leftN[i] * HALF_W;
        }
        for (int i = 0; i < N; i++)
        {
            int a = i * 2, b = i * 2 + 1, c = ((i + 1) % N) * 2, d = ((i + 1) % N) * 2 + 1;
            int o = i * 6;
            rt[o + 0] = a; rt[o + 1] = c; rt[o + 2] = b;
            rt[o + 3] = b; rt[o + 4] = c; rt[o + 5] = d;
        }
        var road = new Mesh { name = "road" }; road.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        road.vertices = rv; road.triangles = rt; road.RecalculateNormals(); road.RecalculateBounds();
        var rgo = new GameObject("Road");
        rgo.transform.position = new Vector3(0, 0.02f, 0);
        rgo.AddComponent<MeshFilter>().sharedMesh = road;
        rgo.AddComponent<MeshRenderer>().sharedMaterial = asphaltMat;

        var rumble = Mat(new Color(0.2f, 0.85f, 1f), 0f, 0.3f, true);
        BuildEdgeRibbon(HALF_W - 0.3f, 0.34f, rumble, 0.035f);
        BuildEdgeRibbon(-(HALF_W - 0.3f), 0.34f, rumble, 0.035f);
        BuildDashedCenter();
    }

    void BuildEdgeRibbon(float offset, float width, Material mat, float y)
    {
        var rv = new Vector3[N * 2];
        var rt = new int[N * 6];
        for (int i = 0; i < N; i++)
        {
            rv[i * 2 + 0] = pts[i] + leftN[i] * (offset + width * 0.5f);
            rv[i * 2 + 1] = pts[i] + leftN[i] * (offset - width * 0.5f);
        }
        for (int i = 0; i < N; i++)
        {
            int a = i * 2, b = i * 2 + 1, c = ((i + 1) % N) * 2, d = ((i + 1) % N) * 2 + 1;
            int o = i * 6;
            rt[o + 0] = a; rt[o + 1] = c; rt[o + 2] = b;
            rt[o + 3] = b; rt[o + 4] = c; rt[o + 5] = d;
        }
        var m = new Mesh { name = "edge" }; m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        m.vertices = rv; m.triangles = rt; m.RecalculateNormals(); m.RecalculateBounds();
        var go = new GameObject("Edge");
        go.transform.position = new Vector3(0, y, 0);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    void BuildDashedCenter()
    {
        var dashMat = Mat(new Color(0.8f, 0.75f, 0.3f), 0f, 0.1f);
        for (int i = 0; i < N; i += 6)
        {
            Vector3 fwd = (pts[(i + 1) % N] - pts[i]); fwd.y = 0; fwd.Normalize();
            var q = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var col = q.GetComponent<Collider>(); if (col) Destroy(col);
            q.transform.position = pts[i] + Vector3.up * 0.04f;
            q.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
            q.transform.localScale = new Vector3(0.22f, 0.02f, 2.2f);
            q.GetComponent<Renderer>().sharedMaterial = dashMat;
        }
    }

    void BuildStartLine()
    {
        Vector3 fwd = (pts[1 % N] - pts[0]); fwd.y = 0; fwd.Normalize();
        var black = Mat(new Color(0.05f, 0.05f, 0.05f), 0f, 0.1f);
        int cells = 8;
        for (int c = 0; c < cells; c++)
        {
            float f = (c / (float)cells - 0.5f) * 2f;
            for (int row = 0; row < 2; row++)
            {
                var q = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var col = q.GetComponent<Collider>(); if (col) Destroy(col);
                q.transform.position = pts[0] + leftN[0] * (f * HALF_W) + fwd * (row * 0.9f - 0.45f) + Vector3.up * 0.05f;
                q.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                q.transform.localScale = new Vector3(HALF_W * 2f / cells, 0.02f, 0.9f);
                q.GetComponent<Renderer>().sharedMaterial = ((c + row) % 2 == 0) ? lineMat : black;
            }
        }
        for (int side = -1; side <= 1; side += 2)
        {
            var p = new GameObject("post");
            p.transform.position = pts[0] + leftN[0] * (side * (HALF_W + 1.4f));
            Prim(PrimitiveType.Cylinder, p.transform, new Vector3(0, 3f, 0), new Vector3(0.4f, 3f, 0.4f), new Color(0.85f, 0.9f, 0.95f));
            Prim(PrimitiveType.Cube, p.transform, new Vector3(side * -1.6f, 6.2f, 0), new Vector3(3.4f, 1f, 0.3f), new Color(0.2f, 0.85f, 1f), Mat(new Color(0.2f, 0.85f, 1f), 0, 0.4f, true));
        }
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.09f, 0.12f, 0.2f);
        camComp.fieldOfView = 60f;
        camComp.farClipPlane = 600f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
    }

    void BuildCar()
    {
        carT = new GameObject("Car").transform;
        carVisual = new GameObject("CarVisual").transform;
        carVisual.SetParent(carT, false);
        BuildCarBody(carVisual, bodyMat);

        var gq = GameObject.CreatePrimitive(PrimitiveType.Quad);
        var col = gq.GetComponent<Collider>(); if (col) Destroy(col);
        gq.name = "underglow";
        gq.transform.SetParent(carVisual, false);
        gq.transform.localPosition = new Vector3(0, 0.06f, -0.1f);
        gq.transform.localRotation = Quaternion.Euler(90f, 0, 0);
        gq.transform.localScale = new Vector3(3.4f, 5.2f, 1f);
        glowR = gq.GetComponent<Renderer>();
        glowR.material = MatUnlit(new Color(0.3f, 0.85f, 1f, 0f));
        underGlow = gq.transform;
    }

    void BuildGhost()
    {
        ghostT = new GameObject("Ghost").transform;
        var gv = new GameObject("GhostVisual").transform;
        gv.SetParent(ghostT, false);
        BuildCarBody(gv, ghostMat);
        ghostT.gameObject.SetActive(false);
    }

    void BuildCarBody(Transform root, Material body)
    {
        Prim(PrimitiveType.Cube, root, new Vector3(0, 0.55f, 0.1f), new Vector3(1.9f, 0.6f, 4.0f), default, body);
        Prim(PrimitiveType.Cube, root, new Vector3(0, 1.05f, -0.25f), new Vector3(1.6f, 0.55f, 2.1f), default, body);
        Prim(PrimitiveType.Cube, root, new Vector3(0, 1.07f, 0.85f), new Vector3(1.45f, 0.5f, 0.12f), new Color(0.1f, 0.13f, 0.18f));
        Prim(PrimitiveType.Cube, root, new Vector3(0, 1.07f, -1.32f), new Vector3(1.45f, 0.5f, 0.12f), new Color(0.1f, 0.13f, 0.18f));
        Prim(PrimitiveType.Cube, root, new Vector3(0, 1.18f, -2.0f), new Vector3(1.8f, 0.12f, 0.5f), default, body);
        Prim(PrimitiveType.Cube, root, new Vector3(0.65f, 0.98f, -1.95f), new Vector3(0.12f, 0.4f, 0.2f), default, body);
        Prim(PrimitiveType.Cube, root, new Vector3(-0.65f, 0.98f, -1.95f), new Vector3(0.12f, 0.4f, 0.2f), default, body);
        Prim(PrimitiveType.Cube, root, new Vector3(0.55f, 0.6f, 2.02f), new Vector3(0.5f, 0.28f, 0.06f), default, Mat(new Color(1f, 0.95f, 0.7f), 0, 0.5f, true));
        Prim(PrimitiveType.Cube, root, new Vector3(-0.55f, 0.6f, 2.02f), new Vector3(0.5f, 0.28f, 0.06f), default, Mat(new Color(1f, 0.95f, 0.7f), 0, 0.5f, true));
        Prim(PrimitiveType.Cube, root, new Vector3(0.55f, 0.6f, -2.02f), new Vector3(0.5f, 0.24f, 0.06f), default, Mat(new Color(1f, 0.2f, 0.15f), 0, 0.5f, true));
        Prim(PrimitiveType.Cube, root, new Vector3(-0.55f, 0.6f, -2.02f), new Vector3(0.5f, 0.24f, 0.06f), default, Mat(new Color(1f, 0.2f, 0.15f), 0, 0.5f, true));
        float wx = 1.02f, wz = 1.35f, wy = 0.38f;
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                var w = Prim(PrimitiveType.Cylinder, root, new Vector3(sx * wx, wy, sz * wz), new Vector3(0.42f, 0.16f, 0.42f), default, tireMat);
                w.transform.localRotation = Quaternion.Euler(0, 0, 90f);
            }
    }

    // Apex gate: a glowing ground pad + tall pylon on the inside of each corner. The next target
    // pulses bright; others sit dim; a clean clip flashes it gold.
    void BuildGates()
    {
        for (int c = 0; c < corners.Count; c++)
        {
            var cr = corners[c];
            var go = new GameObject("gate");
            go.transform.position = cr.apex + Vector3.up * 0.03f;

            // flat glow pad (unlit, WebGL-safe)
            var pad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var pc = pad.GetComponent<Collider>(); if (pc) Destroy(pc);
            pad.transform.SetParent(go.transform, false);
            pad.transform.localRotation = Quaternion.Euler(90f, 0, 0);
            pad.transform.localScale = new Vector3(5.2f, 5.2f, 1f);
            var padR = pad.GetComponent<Renderer>();
            padR.material = MatUnlit(new Color(C_TIME.r, C_TIME.g, C_TIME.b, 0.28f));
            gatePadR.Add(padR);

            // tall apex pylon (emissive)
            var pylon = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            var yc = pylon.GetComponent<Collider>(); if (yc) Destroy(yc);
            pylon.transform.SetParent(go.transform, false);
            pylon.transform.localPosition = new Vector3(0, 1.5f, 0);
            pylon.transform.localScale = new Vector3(0.32f, 1.5f, 0.32f);
            var pyR = pylon.GetComponent<Renderer>();
            pyR.material = Mat(C_TIME, 0f, 0.5f, true);
            gatePylonR.Add(pyR);

            // a floating ring cap for readability
            Prim(PrimitiveType.Cube, pylon.transform, new Vector3(0, 1.05f, 0), new Vector3(1.1f, 0.12f, 1.1f), C_TIME, Mat(C_TIME, 0, 0.5f, true));
        }
    }

    void BuildCones()
    {
        for (int i = 0; i < N; i += 13)
        {
            float side = ((i / 13) % 2 == 0) ? 1f : -1f;
            Vector3 p = pts[i] + leftN[i] * side * (HALF_W - 1.1f);
            var go = new GameObject("cone");
            go.transform.position = p;
            MeshObj(ConeMesh(), go.transform, Vector3.zero, new Vector3(0.5f, 0.85f, 0.5f), default, coneMat);
            MeshObj(ConeMesh(), go.transform, new Vector3(0, 0.18f, 0), new Vector3(0.7f, 0.12f, 0.7f), Color.white);
            cones.Add(new Cone { t = go.transform, p = p });
        }
        for (int i = 0; i < N; i += 9)
        {
            Vector3 p = pts[i] + leftN[i] * ((i % 18 == 0) ? 1f : -1f) * Random.Range(16f, 34f);
            var go = new GameObject("tree");
            go.transform.position = p;
            Prim(PrimitiveType.Cylinder, go.transform, new Vector3(0, 1f, 0), new Vector3(0.5f, 1f, 0.5f), default, trunkMat);
            MeshObj(ConeMesh(), go.transform, new Vector3(0, 1.5f, 0), new Vector3(3.2f, 3.2f, 3.2f), default, treeMat);
            MeshObj(ConeMesh(), go.transform, new Vector3(0, 3.2f, 0), new Vector3(2.4f, 2.6f, 2.4f), default, treeMat);
        }
    }

    // ===================================================================== HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor;
        t.alignment = TextAlignment.Center;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    Transform HudQuad(Color c, out Renderer r)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        var col = q.GetComponent<Collider>(); if (col) Destroy(col);
        q.transform.SetParent(cam, false);
        r = q.GetComponent<Renderer>();
        r.material = MatUnlit(c);
        return q.transform;
    }

    void BuildHud()
    {
        Renderer rb;
        barBg   = HudQuad(new Color(0.05f, 0.08f, 0.14f, 0.7f), out rb);
        barFill = HudQuad(C_TIME, out barFillR);
        HudQuad(new Color(1f, 0.8f, 0.2f, 0f), out tintR);   // full-screen tint (overtime gold / low red)

        clockText = MakeText(0.16f, C_TIME, TextAnchor.UpperCenter);
        hudLap   = MakeText(0.07f, Color.white, TextAnchor.UpperLeft);
        hudScore = MakeText(0.062f, new Color(1f, 0.85f, 0.3f), TextAnchor.UpperLeft);
        hudBest  = MakeText(0.05f, new Color(0.7f, 0.9f, 1f), TextAnchor.UpperRight);
        hudSpeed = MakeText(0.06f, new Color(0.9f, 0.95f, 1f), TextAnchor.LowerRight);
        statusText = MakeText(0.06f, Color.white, TextAnchor.MiddleCenter);
        chainText= MakeText(0.09f, new Color(1f, 0.85f, 0.3f), TextAnchor.MiddleCenter);
        bannerText=MakeText(0.14f, Color.white, TextAnchor.MiddleCenter);
        dbg = MakeText(0.04f, new Color(0.6f, 1f, 0.7f), TextAnchor.LowerLeft);
        dbg.gameObject.SetActive(false);
        statusText.text = ""; chainText.text = ""; bannerText.text = "";
        AdjustHud();
        RefreshHud();
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        float aspect = Mathf.Max(0.3f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        const float REF_HALFW = 6.0f;
        hudScale = Mathf.Clamp(halfW / REF_HALFW, 0.16f, 1.3f);
        float ix = halfW * 0.95f;

        // TIME bar: centered strip near the top, the star of the HUD
        barW = halfW * 1.15f;
        barH = 0.32f * hudScale;
        barCX = 0f; barCY = halfH * 0.995f;
        barBg.localPosition = new Vector3(barCX, barCY, HUD_Z);
        barBg.localScale = new Vector3(barW + 0.1f, barH + 0.08f, 1f);

        clockText.transform.localPosition = new Vector3(0f, halfH * 0.995f - barH * 0.5f - 0.02f, HUD_Z);
        clockText.characterSize = 0.15f * hudScale;

        float iy = halfH * 0.66f;
        hudLap.transform.localPosition   = new Vector3(-ix, iy, HUD_Z); hudLap.characterSize  = 0.066f * hudScale;
        hudScore.transform.localPosition = new Vector3(-ix, iy - 0.58f * hudScale, HUD_Z); hudScore.characterSize = 0.06f * hudScale;
        hudBest.transform.localPosition  = new Vector3( ix, iy, HUD_Z); hudBest.characterSize  = 0.048f * hudScale;
        hudSpeed.transform.localPosition = new Vector3( ix, -halfH * 0.9f, HUD_Z); hudSpeed.characterSize = 0.058f * hudScale;
        dbg.transform.localPosition      = new Vector3(-ix, -halfH * 0.45f, HUD_Z); dbg.characterSize = 0.04f * hudScale;
        statusText.transform.localPosition = new Vector3(0, -halfH * 0.62f, HUD_Z);
        statusText.characterSize = 0.05f * hudScale;
        chainText.transform.localPosition = new Vector3(0, -halfH * 0.28f, HUD_Z);
        if (comboFlash <= 0f) chainText.characterSize = 0.075f * hudScale;
        tintR.transform.localPosition = new Vector3(0, 0, HUD_Z + 0.5f);
        tintR.transform.localScale = new Vector3(halfW * 2.4f, halfH * 2.4f, 1f);
    }

    void UpdateClockBar()
    {
        float frac = Mathf.Clamp01(timeLeft / TIME_MAX);
        float fillW = Mathf.Max(0.0001f, barW * frac);
        barFill.localPosition = new Vector3(-barW * 0.5f + fillW * 0.5f, barCY, HUD_Z + 0.02f);
        barFill.localScale = new Vector3(fillW, barH * 0.62f, 1f);
        Color tc = timeLeft < 5f ? C_LOW : overtime ? C_OVER : C_TIME;
        float pulse = timeLeft < 6f ? 1f + 0.4f * Mathf.Sin(sessionT * 12f) : 1f;
        barFillR.material.color = tc * pulse;
        // during TIME UP the banner owns the center — hide the clock readout to avoid overlap
        clockText.text = state == St.Over ? "" : timeLeft.ToString("0.0");
        clockText.color = tc;
    }

    void RefreshHud()
    {
        if (hudLap)   hudLap.text   = "LAP " + lapCount + "   " + Fmt(lapTime);
        if (hudScore) hudScore.text = "SCORE  " + score;
        if (hudBest)  hudBest.text  = "BEST  " + best + (bestLap > 0f ? "\nLAP  " + Fmt(bestLap) : "");
        if (hudSpeed) hudSpeed.text = Mathf.RoundToInt(speed * 3.6f) + " km/h";
    }
    static string Fmt(float t) { int m = (int)(t / 60f); float s = t - m * 60f; return string.Format("{0}:{1:00.00}", m, s); }

    // ===================================================================== input
    void GatherInput()
    {
        float key = Input.GetAxisRaw("Horizontal");
        float pointer = 0f; bool pressed = false; float px = 0f;
        if (Input.touchCount > 0) { pressed = true; px = Input.GetTouch(0).position.x; }
        else if (Input.GetMouseButton(0)) { pressed = true; px = Input.mousePosition.x; }
        if (pressed)
        {
            float n = (px / Mathf.Max(1f, Screen.width)) * 2f - 1f;
            pointer = Mathf.Clamp(n * 1.7f, -1f, 1f);
        }
        float raw = Mathf.Abs(key) > 0.01f ? key : pointer;
        if (Mathf.Abs(raw) > 0.01f || Input.GetMouseButton(0) || Input.touchCount > 0) attract = false;
        if (attract) raw = AutoSteer();
        steerInput = Mathf.Clamp(raw, -1f, 1f);
    }

    float AutoSteer()
    {
        int look = (nearIdx + 6) % N;
        int look2 = (nearIdx + 13) % N;
        float want = HeadingFromTo(pos, pts[look]);
        float diff = Mathf.DeltaAngle(heading, want);
        float bend = Mathf.DeltaAngle(want, HeadingFromTo(pts[look], pts[look2]));
        return Mathf.Clamp((diff + bend * 0.4f) / 17f, -1f, 1f);
    }

    // ===================================================================== main loop
    void Update()
    {
        float dt = Time.deltaTime;
        if (dt > 0.05f) dt = 0.05f;
        sessionT += dt;

        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        if (state == St.Over) { UpdateOver(dt); return; }

        GatherInput();

        UpdateTrackPosition();
        float lateral = Vector3.Dot(pos - pts[nearIdx], leftN[nearIdx]);
        float absLat = Mathf.Abs(lateral);
        bool onRoad = absLat < HALF_W;
        float grassFactor = Mathf.Clamp01((absLat - HALF_W) / (SOFT_W - HALF_W));

        if (nearIdx > (int)(N * 0.35f) && nearIdx < (int)(N * 0.65f)) halfFlag = true;
        float sd = Vector3.Dot(pos - startPos, startFwd);
        float slat = Vector3.Dot(pos - startPos, leftN[0]);
        if (halfFlag && prevSd < 0f && sd >= 0f && Mathf.Abs(slat) < HALF_W * 1.6f)
            CompleteLap();
        prevSd = sd;

        lapTime += dt;

        // ---- the clock drains, ramps each lap, slows in OVERTIME ----
        float drain = DRAIN * (1f + LAP_RAMP * (lapCount - 1));
        if (overtime) drain *= OVER_DRAIN;
        timeLeft -= drain * dt;
        if (timeLeft <= 0f) { timeLeft = 0f; GameOver(); return; }

        // ================= arcade drift model =================
        float driftAngle = Mathf.DeltaAngle(velAngle, heading);
        float absDrift = Mathf.Abs(driftAngle);

        float cap = Mathf.Lerp(MAX_SPEED, GRASS_MAX, grassFactor);
        cap *= 1f - Mathf.Clamp01(absDrift / 70f) * 0.32f;
        if (speed < cap) speed = Mathf.MoveTowards(speed, cap, ACCEL * dt);
        else             speed = Mathf.MoveTowards(speed, cap, ACCEL * 1.5f * dt);

        float spAuth = Mathf.Clamp01(speed / 7f) * Mathf.Lerp(1f, 0.78f, Mathf.Clamp01((speed - 18f) / 18f));
        heading += steerInput * TURN_RATE * spAuth * dt;
        heading = Norm(heading);

        float grip = Mathf.Lerp(230f, 66f, Mathf.Abs(steerInput));
        grip *= Mathf.Lerp(1f, 0.6f, grassFactor);
        velAngle = Mathf.MoveTowardsAngle(velAngle, heading, grip * dt);
        driftAngle = Mathf.DeltaAngle(velAngle, heading);
        bool spunHard = Mathf.Abs(driftAngle) > 44f;
        if (spunHard) velAngle = Norm(heading - Mathf.Sign(driftAngle) * 44f);

        Vector3 dir = Dir(velAngle);
        pos += dir * speed * dt;
        pos.y = 0f;

        float distO = Mathf.Sqrt(pos.x * pos.x + pos.z * pos.z);
        bool hitWall = distO > 150f;
        if (hitWall)
        {
            pos *= 150f / distO;
            float inwardAng = HeadingFromTo(pos, Vector3.zero);
            velAngle = Mathf.MoveTowardsAngle(velAngle, inwardAng, 260f * dt);
            heading  = Mathf.MoveTowardsAngle(heading,  inwardAng, 260f * dt);
            if (speed > GRASS_MAX) speed = GRASS_MAX;
        }

        SyncCar();
        UpdateCornerClips(driftAngle, dt);
        UpdateGates(dt);
        UpdateDriftFx(driftAngle, onRoad, dt);
        UpdateCones();
        UpdateGhost();
        RecordGhost(dt);
        UpdateCamera(dt, false);
        TickHud(dt);
        UpdateClockBar();
        UpdateTint(dt);
        if (showDbg) UpdateDbg(lateral, driftAngle, grassFactor);
    }

    void UpdateTrackPosition()
    {
        float bestD = float.MaxValue; int bi = nearIdx;
        for (int k = -2; k <= 14; k++)
        {
            int i = ((nearIdx + k) % N + N) % N;
            float d = (pos - pts[i]).sqrMagnitude;
            if (d < bestD) { bestD = d; bi = i; }
        }
        nearIdx = bi;
    }

    void SyncCar()
    {
        carT.position = pos;
        carT.rotation = Quaternion.Euler(0, heading, 0);
        float driftA = Mathf.DeltaAngle(velAngle, heading);
        float roll = Mathf.Clamp(-steerInput * 7f - driftA * 0.12f, -16f, 16f);
        float pitch = -Mathf.Clamp01(speed / MAX_SPEED) * 2.5f;
        carVisual.localRotation = Quaternion.Slerp(carVisual.localRotation, Quaternion.Euler(pitch, 0, roll), 1f - Mathf.Exp(-10f * Time.deltaTime));
    }

    // ===================================================================== the core: apex clips
    void UpdateCornerClips(float driftAngle, float dt)
    {
        if (corners.Count == 0) return;
        var c = corners[targetCorner];
        float dot = Vector3.Dot(pos - c.apex, c.fwd);
        float hd = HorizDist(pos, c.apex);

        // record closest approach while near the apex plane
        if (dot > -60f && dot < 30f && hd < clipMinDist)
        {
            clipMinDist = hd; clipBestSlip = Mathf.Abs(driftAngle); clipBestSpeed = speed;
        }

        // fire when we cross the apex plane going forward
        if (prevCornerDot < 0f && dot >= 0f)
        {
            FinalizeClip(targetCorner);
            targetCorner = (targetCorner + 1) % corners.Count;
            clipMinDist = 999f; clipBestSlip = 0f; clipBestSpeed = 0f;
            prevCornerDot = Vector3.Dot(pos - corners[targetCorner].apex, corners[targetCorner].fwd);
            return;
        }
        prevCornerDot = dot;
    }

    void FinalizeClip(int ci)
    {
        var c = corners[ci];
        float d = clipMinDist;
        bool drift = clipBestSlip > 15f && clipBestSpeed > 11f;
        int tier = d < 2.2f ? 3 : d < 4.2f ? 2 : d < 6.8f ? 1 : 0;

        if (tier == 0) { MissApex(ci); return; }

        chain++;
        int chainI = Mathf.Min(chain, 6);
        float chainMult = 1f + (chainI - 1) * 0.25f;   // x1 .. x2.25

        float bankT = tier == 3 ? 2.2f : tier == 2 ? 1.4f : 0.8f;
        if (drift) bankT += 0.4f;
        timeLeft = Mathf.Min(TIME_MAX, timeLeft + bankT);

        int gained = Mathf.RoundToInt((tier == 3 ? 60 : tier == 2 ? 35 : 20) * chainMult * (1f + clipBestSlip * 0.02f) * (overtime ? 2f : 1f));
        score += gained;
        comboFlash = 1f;

        gateFlash[ci] = 1f;
        string tn = tier == 3 ? "PERFECT" : tier == 2 ? "GREAT" : "CLIP";
        Color tc = tier == 3 ? C_PERF : tier == 2 ? C_GREAT : C_GOOD;
        FloatText(tn + "  +" + bankT.ToString("0.0") + "s   +" + gained, tc);
        Juice.Score(c.apex + Vector3.up * 1.2f);
        Juice.Pop(c.apex + Vector3.up * 0.6f, tc, tier * 3 + 3);
        Juice.Shake(0.08f + tier * 0.04f);
        fovPunch = Mathf.Max(fovPunch, 3f + tier * 2f);
        int noteIx = Mathf.Clamp(tier - 1 + Mathf.Min(chain - 1, 5), 0, PENTA.Length - 1);
        Juice.Blip(PENTA[noteIx], 0.09f, 0.45f);
        Juice.Blip(PENTA[noteIx] * 1.5f, 0.06f, 0.22f);

        if (!overtime && chain >= OVERTIME_CHAIN)
        {
            overtime = true;
            Banner("OVERTIME!\nSCORE x2  ·  CLOCK SLOW", C_OVER, 1.6f);
            Juice.Blip(1046.5f, 0.12f, 0.5f);
            fovPunch = Mathf.Max(fovPunch, 8f);
        }

        if (score > best) { best = score; PlayerPrefs.SetInt("apexclock_bestscore", best); PlayerPrefs.Save(); }
        RefreshHud();
    }

    void MissApex(int ci)
    {
        bool had = overtime || chain >= 2;
        chain = 0;
        if (overtime) overtime = false;
        if (had)
        {
            FloatText("MISSED APEX", new Color(1f, 0.45f, 0.4f));
            Juice.Blip(150f, 0.18f, 0.4f);
        }
    }

    void UpdateGates(float dt)
    {
        for (int c = 0; c < corners.Count; c++)
        {
            if (gateFlash[c] > 0f) gateFlash[c] = Mathf.MoveTowards(gateFlash[c], 0f, dt * 2.2f);
            bool isTarget = c == targetCorner;
            Color baseC = overtime ? C_OVER : C_TIME;
            Color col = Color.Lerp(baseC, C_PERF, gateFlash[c]);
            float pulse = isTarget ? 1f + 0.5f * Mathf.Sin(sessionT * 7f) : 0.4f;
            pulse = Mathf.Max(pulse, gateFlash[c] * 1.8f);
            if (c < gatePylonR.Count && gatePylonR[c]) SetEmis(gatePylonR[c], col * pulse);
            if (c < gatePadR.Count && gatePadR[c])
            {
                var pc = col; pc.a = (isTarget ? 0.42f : 0.2f) + gateFlash[c] * 0.4f;
                gatePadR[c].material.color = pc;
            }
        }
    }

    static void SetEmis(Renderer r, Color c)
    {
        var m = r.material;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", c * 0.8f);
    }

    void UpdateDriftFx(float driftAngle, bool onRoad, float dt)
    {
        float absDrift = Mathf.Abs(driftAngle);
        bool sliding = onRoad && speed > 11f && absDrift > 12f;
        if (sliding)
        {
            smokeT -= dt;
            if (smokeT <= 0f)
            {
                smokeT = 0.03f;
                Color sc = overtime ? C_OVER : new Color(0.85f, 0.9f, 1f);
                sc.a = 0.9f;
                Vector3 rear = pos - Dir(heading) * 1.6f + Vector3.up * 0.3f;
                Juice.Pop(rear, sc, 4);
            }
            Juice.Shake(Mathf.Min(0.02f + absDrift * 0.0012f, 0.1f));
        }
        // underglow tint by state
        Color glow = timeLeft < 5f ? C_LOW : overtime ? C_OVER : C_TIME;
        float glowA = (sliding ? 0.6f : 0.28f) + (overtime ? 0.2f : 0f);
        if (glowR) { var gc = glow; gc.a = glowA; glowR.material.color = gc; }
    }

    // ===================================================================== laps
    void CompleteLap()
    {
        halfFlag = false;
        float t = lapTime;
        bool nb = bestLap <= 0f || t < bestLap;
        if (nb)
        {
            bestLap = t;
            PlayerPrefs.SetFloat("apexclock_bestlap", bestLap); PlayerPrefs.Save();
            ghost = new List<Sample>(recCur);
            ghostT.gameObject.SetActive(ghost.Count > 1);
        }
        lapCount++;
        lapTime = 0f;
        recCur.Clear(); recT = 0f;
        Juice.Score(pos + Vector3.up * 1.5f);
        Juice.Blip(900f, 0.09f, 0.45f); Juice.Blip(1350f, 0.08f, 0.35f);
        Juice.Shake(0.2f);
        fovPunch = Mathf.Max(fovPunch, 6f);
        Banner((nb ? "NEW BEST LAP!\n" : "LAP " + (lapCount - 1) + "\n") + Fmt(t), nb ? C_OVER : Color.white, 1.9f);
        RefreshHud();
    }

    // ===================================================================== game over / restart
    void GameOver()
    {
        if (state == St.Over) return;
        state = St.Over; overTimer = 0f;
        overtime = false;
        Juice.Lose();
        fovPunch = Mathf.Max(fovPunch, 7f);
        bool nb = score >= best;
        Banner("TIME UP\nSCORE " + score + (nb && score > 0 ? "   NEW BEST!" : "") + "\nTAP / R  TO RETRY", C_LOW, 999f);
        statusText.text = ""; chainText.text = "";
        if (score > best) { best = score; PlayerPrefs.SetInt("apexclock_bestscore", best); PlayerPrefs.Save(); }
        RefreshHud();
    }

    void UpdateOver(float dt)
    {
        overTimer += dt;
        // coast to a stop
        speed = Mathf.MoveTowards(speed, 0f, 26f * dt);
        pos += Dir(velAngle) * speed * dt; pos.y = 0f;
        SyncCar();
        UpdateCamera(dt, false);
        AdjustHud();
        UpdateClockBar();
        UpdateTint(dt);

        bool restart = Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space)
                       || Input.GetMouseButtonDown(0) || Input.touchCount > 0
                       || (attract && overTimer > 2.6f);
        if (restart && overTimer > 0.35f)
        {
            bannerText.text = ""; bannerText.color = Color.white; bannerTimer = 0f;
            ResetRun(false);
            Juice.Blip(660f, 0.08f, 0.4f);
        }
    }

    // ===================================================================== ghost
    void RecordGhost(float dt)
    {
        recT += dt;
        if (recT >= REC_DT)
        {
            recT = 0f;
            if (recCur.Count < 4000) recCur.Add(new Sample { pos = pos, yaw = heading });
        }
    }

    void UpdateGhost()
    {
        if (ghost == null || ghost.Count < 2) { if (ghostT.gameObject.activeSelf) ghostT.gameObject.SetActive(false); return; }
        if (!ghostT.gameObject.activeSelf) ghostT.gameObject.SetActive(true);
        float f = lapTime / REC_DT;
        int i = Mathf.Clamp((int)f, 0, ghost.Count - 2);
        float frac = Mathf.Clamp01(f - i);
        Vector3 gp = Vector3.Lerp(ghost[i].pos, ghost[i + 1].pos, frac);
        float gy = Mathf.LerpAngle(ghost[i].yaw, ghost[i + 1].yaw, frac);
        ghostT.position = gp;
        ghostT.rotation = Quaternion.Euler(0, gy, 0);
    }

    // ===================================================================== cones
    void UpdateCones()
    {
        for (int i = 0; i < cones.Count; i++)
        {
            var c = cones[i];
            if (c.knocked || c.t == null) continue;
            Vector3 d = c.p - pos; d.y = 0f;
            if (d.sqrMagnitude < 2.4f * 2.4f && speed > 8f)
            {
                c.knocked = true;
                var fl = c.t.gameObject.AddComponent<Flyer>();
                Vector3 push = (d.sqrMagnitude > 0.01f ? d.normalized : Dir(velAngle));
                fl.Init(push * (3f + speed * 0.15f) + Vector3.up * 4f + Dir(velAngle) * speed * 0.2f);
                Juice.Blip(220f, 0.08f, 0.3f);
                Juice.Pop(c.p + Vector3.up * 0.4f, new Color(1f, 0.6f, 0.1f), 6);
                score += 25; comboFlash = 0.6f;
                if (score > best) { best = score; PlayerPrefs.SetInt("apexclock_bestscore", best); PlayerPrefs.Save(); }
                RefreshHud();
            }
        }
    }

    // ===================================================================== camera / hud tick
    void UpdateCamera(float dt, bool snap)
    {
        if (cam == null) return;
        float targetYaw = velAngle;
        camYaw = snap ? targetYaw : Mathf.LerpAngle(camYaw, targetYaw, 1f - Mathf.Exp(-6f * dt));
        Vector3 back = Dir(camYaw);
        float dist = 10.5f + Mathf.Clamp01(speed / MAX_SPEED) * 2.5f;
        Vector3 want = pos - back * dist + Vector3.up * 4.8f;
        cam.position = snap ? want : Vector3.Lerp(cam.position, want, 1f - Mathf.Exp(-8f * dt));
        Vector3 look = pos + back * 6f + Vector3.up * 1.0f;
        Quaternion q = Quaternion.LookRotation(look - cam.position, Vector3.up);
        cam.rotation = snap ? q : Quaternion.Slerp(cam.rotation, q, 1f - Mathf.Exp(-9f * dt));

        fovPunch = Mathf.Lerp(fovPunch, 0f, 5f * dt);
        float baseFov = 58f + Mathf.Clamp01(speed / MAX_SPEED) * 14f;
        camComp.fieldOfView = Mathf.Clamp(baseFov + fovPunch, 50f, 90f);
        AdjustHud();
    }

    void TickHud(float dt)
    {
        if (comboFlash > 0f)
        {
            comboFlash -= dt * 2.0f;
            float s = 0.075f * hudScale * (1f + Mathf.Max(0f, comboFlash) * 0.5f);
            if (chainText) chainText.characterSize = s;
        }
        if (bannerTimer > 0f && bannerTimer < 900f)
        {
            bannerTimer -= dt;
            if (bannerTimer <= 0f) { bannerText.text = ""; bannerText.color = Color.white; }
        }
        // chain / next-apex status
        if (chain >= 2)
        {
            chainText.text = "CHAIN x" + chain + (overtime ? "   OVERTIME" : "");
            chainText.color = overtime ? C_OVER : new Color(0.7f, 0.9f, 1f);
        }
        else chainText.text = "";
        // brief onboarding hint: only early, only before the first chain, kept low & faint
        if (lapCount == 1 && sessionT < 11f && chain < 2)
        {
            statusText.text = "DRIFT THROUGH THE GLOWING APEX";
            statusText.color = new Color(0.8f, 0.9f, 1f, 0.55f + 0.2f * Mathf.Sin(sessionT * 3f));
        }
        else statusText.text = "";
        hudLap.text = "LAP " + lapCount + "   " + Fmt(lapTime);
        hudSpeed.text = Mathf.RoundToInt(speed * 3.6f) + " km/h";
    }

    void UpdateTint(float dt)
    {
        if (!tintR) return;
        float target = 0f; Color tcol = C_OVER;
        if (state != St.Over && timeLeft < 5f) { target = 0.12f + 0.06f * Mathf.Sin(sessionT * 10f); tcol = C_LOW; }
        else if (overtime) { target = 0.09f + 0.04f * Mathf.Sin(sessionT * 6f); tcol = C_OVER; }
        else if (state == St.Over) { target = 0.16f; tcol = C_LOW; }
        var c = tintR.material.color;
        c.r = tcol.r; c.g = tcol.g; c.b = tcol.b;
        c.a = Mathf.Lerp(c.a, target, 6f * dt);
        tintR.material.color = c;
    }

    // shrink text so its widest line always fits the viewport (no clipping in portrait)
    float FitSize(string s, float desired, float availFrac)
    {
        int longest = 1;
        foreach (var line in s.Split('\n')) if (line.Length > longest) longest = line.Length;
        float avail = halfW * availFrac;
        float cap = avail / (longest * 5.5f);
        return Mathf.Min(desired * hudScale, cap);
    }

    void FloatText(string s, Color c)
    {
        bannerText.transform.localPosition = new Vector3(0f, -halfH * 0.5f, HUD_Z);
        bannerText.characterSize = FitSize(s, 0.066f, 1.85f);
        bannerText.text = s; bannerText.color = c; bannerTimer = 1.0f;
    }

    void Banner(string s, Color c, float dur)
    {
        bannerText.transform.localPosition = new Vector3(0f, halfH * 0.28f, HUD_Z);
        bannerText.characterSize = FitSize(s, 0.125f, 1.85f);
        bannerText.text = s; bannerText.color = c; bannerTimer = dur;
    }

    void UpdateDbg(float lateral, float driftAngle, float grass)
    {
        dbg.text = string.Format(
            "spd {0:0.0} steer {1:0.00} drift {2:0.0}\nhead {3:0.0} vel {4:0.0} idx {5}/{6}\nlat {7:0.0} grass {8:0.00}\ntime {9:0.0} chain {10} over {11}\ntgt {12} minD {13:0.0} slip {14:0.0}\nlap {15} t {16:0.00} best {17:0.00}\nscore {18} attract {19} fps {20:0}",
            speed, steerInput, driftAngle, heading, velAngle, nearIdx, N, lateral, grass,
            timeLeft, chain, overtime, targetCorner, clipMinDist, clipBestSlip,
            lapCount, lapTime, bestLap, score, attract, 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime));
    }

    // ===================================================================== math helpers
    static float HorizDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }
    static float Norm(float deg) { deg %= 360f; if (deg > 180f) deg -= 360f; else if (deg < -180f) deg += 360f; return deg; }
    static Vector3 Dir(float deg) { float r = deg * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r)); }
    static float HeadingFromTo(Vector3 a, Vector3 b) { Vector3 d = b - a; return Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg; }
}

// short-lived tumbling object (knocked cone) — pure transform, self-destructs.
public class Flyer : MonoBehaviour
{
    Vector3 vel; Vector3 spin; float age, life = 1.6f;
    public void Init(Vector3 v) { vel = v; spin = new Vector3(Random.Range(-400f, 400f), Random.Range(-400f, 400f), Random.Range(-400f, 400f)); }
    void Update()
    {
        float dt = Time.deltaTime; age += dt;
        vel.y -= 16f * dt;
        transform.position += vel * dt;
        transform.Rotate(spin * dt, Space.World);
        if (transform.position.y < 0f && vel.y < 0f) { vel.y = -vel.y * 0.4f; vel.x *= 0.6f; vel.z *= 0.6f; }
        if (age >= life) Destroy(gameObject);
    }
}
