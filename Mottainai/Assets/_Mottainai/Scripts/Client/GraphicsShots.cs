using System.Collections.Generic;
using System.IO;
using Mottainai.Gameplay;
using Mottainai.Net;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mottainai.Client
{
    /// Deterministic offline shots for before/after comparisons: fixed seed, all-bot local sim, 5 fixed cameras.
    /// Player: Mottainai.exe -gfxshots <dir> [-gfxprefix after] [-gfxtier ultra] [-gfxseed 4242]
    /// Editor: menu Mottainai/Graphics/Capture Shots (writes Temp/gfxshots_request.txt, enters play mode).
    public static class GraphicsShots
    {
        public const string RequestFile = "Temp/gfxshots_request.txt";
        public static bool Done, Failed;
        public static string Dir = "", Prefix = "after", Tier = "", Only = "";
        public static int Seed = 4242, Width = 1920, Height = 1080;
        public static float GifSeconds, BenchSeconds, BenchAt = 20f;
        public static int MsaaOverride; // diagnostics (-gfxmsaa)
        public static bool ShotsOff;

        public static bool TryStart()
        {
            if (!Parse()) return false;
            var go = new GameObject("GfxShots");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<GfxShotRig>();
            return true;
        }

        static bool Parse()
        {
            var a = System.Environment.GetCommandLineArgs();
            bool req = false;
            for (int i = 0; i < a.Length - 1; i++)
            {
                if (a[i] == "-gfxshots") { Dir = a[i + 1]; req = true; }
                if (a[i] == "-gfxprefix") Prefix = a[i + 1];
                if (a[i] == "-gfxtier") Tier = a[i + 1];
                if (a[i] == "-gfxonly") Only = a[i + 1];
                if (a[i] == "-gfxseed") int.TryParse(a[i + 1], out Seed);
                if (a[i] == "-gfxgif") float.TryParse(a[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out GifSeconds);
                if (a[i] == "-gfxbench") float.TryParse(a[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out BenchSeconds);
                if (a[i] == "-gfxbenchat") float.TryParse(a[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out BenchAt);
                if (a[i] == "-gfxnoplanar") PlanarReflection.ForceOff = true; // diagnostics: bench without the mirror pass
                if (a[i] == "-gfxnoshafts") SunShaftsFeature.Enabled = false; // diagnostics: bench without volumetric light
                if (a[i] == "-gfxmsaa") int.TryParse(a[i + 1], out MsaaOverride); // diagnostics: MSAA sample count override
                if (a[i] == "-gfxnoflorashadow") BankTiles.FloraShadows = false; // diagnostics: bench without forest shadow casters
                if (a[i] == "-gfxnoshots") ShotsOff = a[i + 1] == "1";
            }
            if (Application.isEditor && File.Exists(RequestFile))
            {
                // key=value lines written by the editor menu / batch entry point
                foreach (var line in File.ReadAllLines(RequestFile))
                {
                    int k = line.IndexOf('=');
                    if (k <= 0) continue;
                    string key = line.Substring(0, k).Trim(), v = line.Substring(k + 1).Trim();
                    if (key == "dir") { Dir = v; req = true; }
                    else if (key == "prefix") Prefix = v;
                    else if (key == "tier") Tier = v;
                    else if (key == "only") Only = v;
                    else if (key == "seed") int.TryParse(v, out Seed);
                    else if (key == "gif") float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out GifSeconds);
                    else if (key == "bench") float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out BenchSeconds);
                    else if (key == "noshots") ShotsOff = v == "1";
                }
                File.Delete(RequestFile);
            }
            return req && !string.IsNullOrEmpty(Dir);
        }
    }

    /// Never-dying coop mode for the shot rig only (hits bounce the raft, the match runs the full course).
    class ShotMode : IGameMode
    {
        public ModeConfig Config { get; }
        public ShotMode(TuningData t) { Config = new ModeConfig { duration = t.matchDuration, teams = 1, hitsToGameOver = 99 }; }
        public bool OnObstacleHit(MatchSim sim, TeamState team) => false;
        public bool CheckEnd(MatchSim sim, out EndReason reason) { reason = sim.Time >= Config.duration ? EndReason.TimeUp : EndReason.None; return reason != EndReason.None; }
    }

    [DefaultExecutionOrder(10000)]
    public class GfxShotRig : MonoBehaviour
    {
        struct Shot { public string name; public float time; public bool gameplay; public Vector3 cam, look; public float fov; }

        // camera offsets are relative to the raft (x, z) in world axes; river flows +z
        static readonly Shot[] Shots =
        {
            new Shot { name = "01_gameplay", time = 20f, gameplay = true },
            new Shot { name = "02_raft_close", time = 35f, cam = new Vector3(3.4f, 1.7f, 4.6f), look = new Vector3(0f, 0.6f, 0f), fov = 45f },
            new Shot { name = "03_river_wide", time = 55f, cam = new Vector3(-8f, 15f, -16f), look = new Vector3(0f, 0f, 24f), fov = 55f },
            new Shot { name = "04_bank_low", time = 75f, cam = new Vector3(4f, 0.8f, -2f), look = new Vector3(15f, 2.2f, 26f), fov = 55f },
            new Shot { name = "05_lake", time = 112f, cam = new Vector3(0f, 4.5f, -11f), look = new Vector3(0f, 3f, 60f), fov = 55f },
        };

        WorldView world;
        MatchSim sim;
        readonly SnapshotFrame frame = new SnapshotFrame();
        int shot, warm, tierIdx = -1;
        string[] tiers;
        bool benching;
        int msaaRestore;
        readonly List<string> written = new List<string>();
        float startReal;
        // bench: explicit 1080p renders (batchmode) or the player's own frames, profiler counters per tier
        readonly List<float> frameMs = new List<float>(4096);
        int benchLeft, benchSkip;
        float lastReal;
        long dcSum, trisSum, setpassSum, texMax; int statN;
        Unity.Profiling.ProfilerRecorder dcRec, trisRec, setpassRec, texRec, mainRec, renderRec, updRec, lateRec, instRec, camRec;
        double mainSum, renderSum, updSum, lateSum, instSum, camSum;
        RenderTexture benchRt;
        Texture2D syncTex;
        int gifFrame, gifFrames;

        void Start()
        {
            PlanarReflection.Manual = true; // the rig renders the mirror for each capture/bench frame at its exact size
            startReal = Time.realtimeSinceStartup;
            Time.captureDeltaTime = 1f / 60f; // deterministic game time, independent of render speed
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            GraphicsTier.Init();
            tiers = string.IsNullOrEmpty(GraphicsShots.Tier) ? new[] { "" } : GraphicsShots.Tier.Split(',');
            GraphicsTier.ApplyByName(tiers[0]);
            GraphicsShotsHooks.BeforeWorld?.Invoke(tiers[0]);
            world = WorldView.Create(null);
            world.Attract = false;
            Directory.CreateDirectory(GraphicsShots.Dir);
            Debug.Log($"[GFXSHOTS] seed {GraphicsShots.Seed} prefix {GraphicsShots.Prefix} tiers '{GraphicsShots.Tier}' bench {GraphicsShots.BenchSeconds}s gif {GraphicsShots.GifSeconds}s -> {Path.GetFullPath(GraphicsShots.Dir)}");
            NextTier();
        }

        string TierName => tiers[tierIdx];
        string Prefix => string.IsNullOrEmpty(TierName) ? GraphicsShots.Prefix : $"{GraphicsShots.Prefix}_{TierName.ToLowerInvariant()}";

        void NextTier()
        {
            tierIdx++;
            if (tierIdx >= tiers.Length) { Finish(); return; }
            GraphicsTier.ApplyByName(TierName);
            var t = GameTuning.Current;
            sim = new MatchSim(GraphicsShots.Seed, t, new ShotMode(t)); // same course + bots for every tier
            world.Seed = GraphicsShots.Seed;
            world.ResetWorld();
            shot = 0; warm = 0; benching = false;
            gifFrames = Mathf.RoundToInt(GraphicsShots.GifSeconds * 15f); gifFrame = 0;
            if (GraphicsShots.ShotsOff) shot = Shots.Length;
            SkipFiltered();
            if (shot >= Shots.Length) AfterShots();
            Debug.Log($"[GFXSHOTS] tier {GraphicsTier.Current} quality '{QualitySettings.names[QualitySettings.GetQualityLevel()]}' pipeline '{GraphicsTier.Pipeline?.name}'");
        }

        void SkipFiltered() { while (shot < Shots.Length && !Wanted(Shots[shot].name)) shot++; }

        static bool Wanted(string name)
        {
            if (string.IsNullOrEmpty(GraphicsShots.Only)) return true;
            foreach (var o in GraphicsShots.Only.Split(',')) if (o.Length > 0 && name.Contains(o.Trim())) return true; // -gfxonly a,b,c
            return false;
        }

        void AfterShots()
        {
            if (GraphicsShots.BenchSeconds > 0f && !benching) { StartBench(); return; }
            NextTier();
        }

        int TargetTick(float matchTime) => Mathf.RoundToInt((matchTime + GameTuning.Current.countdown) * 60f);

        float CurrentTargetTime
        {
            get
            {
                if (benching) return GraphicsShots.BenchAt; // 20 s river gameplay by default; -gfxbenchat 112 = mirror lake
                var sh = Shots[Mathf.Min(shot, Shots.Length - 1)];
                return gifFrames > 0 && sh.name == "05_lake" ? sh.time - GraphicsShots.GifSeconds : sh.time; // GIF ends on the still
            }
        }

        void Update()
        {
            if (GraphicsShots.Done || tierIdx >= tiers.Length) return;
            if (!benching && shot >= Shots.Length) return;
            int target = TargetTick(CurrentTargetTime);
            if (warm == 0 && sim.Tick > target) { var t = GameTuning.Current; sim = new MatchSim(GraphicsShots.Seed, t, new ShotMode(t)); }
            if (warm == 0 && sim.Tick < target - 50)
            {
                // fast-forward without rendering, then warm the interpolation buffer / wake for 50 real frames
                while (sim.Tick < target - 50 && sim.Phase != MatchPhase.Finished) { sim.Step(1f / 60f); sim.Events.Clear(); }
                world.ResetWorld();
            }
            if (sim.Phase != MatchPhase.Finished) { sim.Step(1f / 60f); sim.Events.Clear(); }
            Feed();
            if (warm++ == 2) world.SnapCamera();
        }

        void Feed()
        {
            var team = sim.Teams[0];
            var r = team.raft;
            var f = frame;
            f.tick = sim.Tick;
            f.matchTime = sim.Time;
            f.phase = sim.Phase;
            f.timeLeft = Mathf.Max(0f, sim.Mode.Config.duration - sim.Time);
            f.score = team.score.catchScore;
            f.raft.x = r.x; f.raft.z = r.z; f.raft.heading = r.heading; f.raft.vx = r.worldVx; f.raft.vz = r.worldVz; f.raft.yawRate = r.yawRate;
            f.raft.shieldLeft = team.shieldActive ? team.shieldUntil - sim.Time : 0f;
            f.originZ = r.z;
            var T = sim.T;
            int n = 0;
            for (int i = sim.LowerBound(r.z - T.snapshotBehind); i < sim.Count && sim.E[i].z < r.z + T.snapshotAhead; i++)
            {
                ref var e = ref sim.E[i];
                if (!e.alive) continue;
                if (n >= f.entities.Length) System.Array.Resize(ref f.entities, f.entities.Length * 2);
                f.entities[n++] = new NetEntity { id = e.id, code = e.Code, flags = e.kind == EntityKind.Obstacle ? e.flags : (byte)0, x = e.x, y = e.y, z = e.z, yaw = e.yaw };
            }
            f.entityCount = n;
            f.flowCount = 0;
            world.OnSnapshot(f);
        }

        void LateUpdate()
        {
            if (GraphicsShots.Done || tierIdx >= tiers.Length || warm < 50) return;
            if (benching) { BenchFrame(); return; }
            if (shot >= Shots.Length) return;
            var s = Shots[shot];
            var cam = world.cam;
            if (!s.gameplay)
            {
                var raft = world.RaftPos;
                cam.transform.position = new Vector3(raft.x, 0f, raft.z) + s.cam;
                cam.transform.rotation = Quaternion.LookRotation(new Vector3(raft.x, 0f, raft.z) + s.look - cam.transform.position);
                cam.fieldOfView = s.fov;
            }
            GraphicsShotsHooks.BeforeCapture?.Invoke(cam);
            if (gifFrames > 0 && s.name == "05_lake")
            {
                // 15 fps frame sequence for the lake GIF (ffmpeg assembles it), 960x540
                string dir = Path.Combine(GraphicsShots.Dir, $"{Prefix}_gif");
                Directory.CreateDirectory(dir);
                if (gifFrame % 4 == 0) Capture(cam, Path.Combine(dir, $"f{gifFrame / 4:000}.png"), 960, 540);
                if (++gifFrame < gifFrames * 4) return;
            }
            string path = Path.Combine(GraphicsShots.Dir, $"{Prefix}_{s.name}.png");
            Capture(cam, path, GraphicsShots.Width, GraphicsShots.Height);
            written.Add(path);
            Debug.Log($"[GFXSHOTS] {path} raft={world.RaftPos} t={sim.Time:F1}s");
            LogWater(s.name, cam);
            shot++;
            warm = 0;
            SkipFiltered();
            if (shot >= Shots.Length) AfterShots();
        }

        void StartBench()
        {
            BankLight.Synchronous = false; // measure the time-sliced device bake
            if (GraphicsShots.MsaaOverride > 0 && GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset rpa)
            { msaaRestore = rpa.msaaSampleCount; rpa.msaaSampleCount = GraphicsShots.MsaaOverride; }
            benching = true; warm = 0;
            frameMs.Clear();
            benchLeft = Mathf.RoundToInt(GraphicsShots.BenchSeconds * 60f);
            benchSkip = 180; // 3 s warm-up: editor shader variant compilation, pools, GC
            dcSum = trisSum = setpassSum = texMax = 0; statN = 0;
            dcRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Draw Calls Count");
            trisRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Triangles Count");
            setpassRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "SetPass Calls Count");
            texRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Memory, "Texture Memory");
            mainRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Internal, "Main Thread", 15);
            renderRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Internal, "Render Thread", 15);
            updRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Scripts, "BehaviourUpdate");
            lateRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Scripts, "LateBehaviourUpdate");
            instRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Scripts, "Mottainai.Instancer");
            camRec = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "UniversalRenderPipeline.RenderSingleCameraInternal: Main Camera");
            mainSum = renderSum = updSum = lateSum = instSum = camSum = 0;
            lastReal = -1f;
        }

        void BenchFrame()
        {
            var cam = world.cam;
            if (Application.isBatchMode)
            {
                // batchmode draws nothing by itself: render the gameplay camera at 1080p and wait for the GPU
                if (benchRt == null) benchRt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                if (syncTex == null) syncTex = new Texture2D(1, 1, TextureFormat.RGB24, false);
                PlanarReflection.Instance?.Render(cam, benchRt.width, benchRt.height);
                var req = new RenderPipeline.StandardRequest { destination = benchRt };
                if (RenderPipeline.SupportsRenderRequest(cam, req)) RenderPipeline.SubmitRenderRequest(cam, req);
                var prev = RenderTexture.active; RenderTexture.active = benchRt;
                syncTex.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); syncTex.Apply(false);
                RenderTexture.active = prev;
            }
            float now = Time.realtimeSinceStartup;
            if (benchSkip > 0) { benchSkip--; lastReal = now; return; }
            if (lastReal > 0f) frameMs.Add((now - lastReal) * 1000f);
            lastReal = now;
            if (dcRec.Valid && dcRec.LastValue > 0)
            {
                dcSum += dcRec.LastValue; trisSum += trisRec.LastValue; setpassSum += setpassRec.LastValue; statN++;
                if (mainRec.Valid) mainSum += mainRec.LastValue * 1e-6; if (renderRec.Valid) renderSum += renderRec.LastValue * 1e-6;
                updSum += updRec.Valid ? updRec.LastValue * 1e-6 : 0; lateSum += lateRec.Valid ? lateRec.LastValue * 1e-6 : 0;
                instSum += instRec.Valid ? instRec.LastValue * 1e-6 : 0; camSum += camRec.Valid ? camRec.LastValue * 1e-6 : 0;
            }
            if (texRec.Valid) texMax = System.Math.Max(texMax, texRec.LastValue);
            if (--benchLeft > 0) return;
            frameMs.Sort();
            float avg = 0f; foreach (var v in frameMs) avg += v;
            avg /= Mathf.Max(1, frameMs.Count);
            int n1 = Mathf.Max(1, frameMs.Count / 100);
            float worst1 = 0f; for (int i = frameMs.Count - n1; i < frameMs.Count; i++) worst1 += frameMs[i];
            worst1 /= n1;
            int k = Mathf.Max(1, statN);
            Debug.Log($"[GFXBENCH] tier {GraphicsTier.Current} frames {frameMs.Count} avg {1000f / avg:F1} fps ({avg:F2} ms) 1%low {1000f / worst1:F1} fps draws {dcSum / k} setpass {setpassSum / k} tris {trisSum / k} texMB {texMax / 1048576f:F0} cpuMain {mainSum / k:F2} ms cpuRender {renderSum / k:F2} ms update {updSum / k:F2} late {lateSum / k:F2} instancer {instSum / k:F3} urpCam {camSum / k:F2} ms {(Application.isBatchMode ? "batchmode-1080p-sync" : "player")} gpu='{SystemInfo.graphicsDeviceName}'");
            dcRec.Dispose(); trisRec.Dispose(); setpassRec.Dispose(); texRec.Dispose(); mainRec.Dispose(); renderRec.Dispose(); updRec.Dispose(); lateRec.Dispose(); instRec.Dispose(); camRec.Dispose();
            LogDrawBreakdown();
            Debug.Log($"[GFXTEX] tier {GraphicsTier.Current} {MaterialLibrary.Report()}");
            LogMaterialCoverage();
            BankLight.Synchronous = Application.isBatchMode;
            if (msaaRestore > 0 && GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset rpb) { rpb.msaaSampleCount = msaaRestore; msaaRestore = 0; }
            benching = false;
            NextTier();
        }

        /// Phase 4 water state per shot; on the lake shot, proves the raft and the garbage are in the planar reflection
        /// (reflection rendered with and without them must differ).
        void LogWater(string shotName, Camera cam)
        {
            var pr = PlanarReflection.Instance;
            var ff = FlowField.Instance;
            var probe = world.Water != null ? world.Water.Probe : null;
            Debug.Log($"[GFXWATER] tier {GraphicsTier.Current} shot {shotName} lakeF {WaterSim.LakeF(world.RaftPos.z):F2} clarity {WaterSim.Clarity:F2} (target {WaterSim.ClarityTarget:F2}, score {WaterSim.Score}) planar {(pr != null && pr.Rendering && pr.Texture != null ? pr.Texture.width + "x" + pr.Texture.height : "off")} lakeProbe {(probe != null && probe.Ready ? "ready" : "off")} flow {(ff != null ? (ff.Baked ? "baked" : "analytic") + " rows " + ff.RowsComposed : "none")} raftY {world.raftView.transform.position.y:F3} waveY {WaterSim.Height(world.RaftPos.x, world.RaftPos.z):F3}");
            if (shotName == "05_lake" && probe != null && probe.Ready) DumpProbe(probe.Cube, Path.Combine(GraphicsShots.Dir, $"{Prefix}_lakeprobe.png"));
            if (shotName == "05_lake")
            {
                // restoration: the same frame with the start-of-match clarity -> the lake must read murkier
                string murky = Path.Combine(GraphicsShots.Dir, $"{Prefix}_05_lake_murky.png");
                WaterSim.OverrideClarity(WaterSim.ClarityBase);
                Capture(cam, murky, GraphicsShots.Width, GraphicsShots.Height);
                WaterSim.OverrideClarity(null);
                float d = ImageDiff(Path.Combine(GraphicsShots.Dir, $"{Prefix}_{shotName}.png"), murky);
                Debug.Log($"[GFXWATER] tier {GraphicsTier.Current} clarity {WaterSim.Clarity:F2} vs {WaterSim.ClarityBase:F2}: lake image diff {d:F4} -> {(d > 0.01f ? "PASS" : "FAIL")}");
            }
            if (shotName != "05_lake" || pr == null || PlanarReflection.Scale(GraphicsTier.Current) <= 0f) return;
            float raftD = ReflectionDiff(cam, on => world.raftView.gameObject.SetActive(on));
            float wasteD = ReflectionDiff(cam, on => world.SetKindVisible(EntityKind.Waste, on));
            bool ok = raftD > 0.002f && wasteD > 0.0002f;
            Debug.Log($"[GFXWATER] tier {GraphicsTier.Current} reflection content: raft diff {raftD:F4}, garbage diff {wasteD:F4} -> {(ok ? "PASS" : "FAIL")}");
        }

        /// Mean absolute RGB difference over the lower half of two captures (the water).
        static float ImageDiff(string a, string b)
        {
            var ta = new Texture2D(2, 2); var tb = new Texture2D(2, 2);
            ta.LoadImage(File.ReadAllBytes(a)); tb.LoadImage(File.ReadAllBytes(b));
            var pa = ta.GetPixels32(); var pb = tb.GetPixels32();
            double s = 0; int n = 0;
            for (int i = 0; i < pa.Length / 2 && i < pb.Length; i += 7) { s += Mathf.Abs(pa[i].r - pb[i].r) + Mathf.Abs(pa[i].g - pb[i].g) + Mathf.Abs(pa[i].b - pb[i].b); n++; }
            Destroy(ta); Destroy(tb);
            return (float)(s / (n * 3.0 * 255.0));
        }

        static void DumpProbe(Texture cube, string path)
        {
            if (!(cube is RenderTexture rt)) return;
            int n = rt.width;
            var strip = new Texture2D(n * 6, n, TextureFormat.RGB24, false);
            var prev = RenderTexture.active;
            for (int f = 0; f < 6; f++)
            {
                Graphics.SetRenderTarget(rt, 0, (CubemapFace)f);
                strip.ReadPixels(new Rect(0, 0, n, n), f * n, 0);
            }
            RenderTexture.active = prev;
            strip.Apply(false);
            File.WriteAllBytes(path, strip.EncodeToPNG());
            Destroy(strip);
        }

        float ReflectionDiff(Camera cam, System.Action<bool> toggle)
        {
            const int W = 480, H = 270;
            var a = ReadReflection(cam, W, H);
            toggle(false); InstancedProxies.MarkDirty();
            var b = ReadReflection(cam, W, H);
            toggle(true); InstancedProxies.MarkDirty();
            PlanarReflection.Instance.Render(cam, GraphicsShots.Width, GraphicsShots.Height);
            double sum = 0;
            for (int i = 0; i < a.Length; i++) sum += Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
            return (float)(sum / (a.Length * 3.0 * 255.0));
        }

        static Color32[] ReadReflection(Camera cam, int w, int h)
        {
            var pr = PlanarReflection.Instance;
            pr.Render(cam, w * 2, h * 2);
            var tmp = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(pr.Texture, tmp);
            var prev = RenderTexture.active;
            RenderTexture.active = tmp;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(tmp);
            var px = tex.GetPixels32();
            Destroy(tex);
            return px;
        }

        /// Renderers inside the gameplay camera frustum, grouped by the first two names under World: where the draw calls go.
        void LogDrawBreakdown()
        {
            var cam = world.cam;
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var groups = new System.Collections.Generic.Dictionary<string, int>();
            int total = 0;
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!r.enabled || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                var t = r.transform; string a = t.name, b = "";
                while (t.parent != null && t.parent != world.transform) { b = a; t = t.parent; a = t.name; }
                string key = b.Length > 0 ? a + "/" + b : a;
                groups.TryGetValue(key, out int n); groups[key] = n + r.sharedMaterials.Length; total += r.sharedMaterials.Length;
            }
            var list = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>(groups);
            list.Sort((x, y) => y.Value.CompareTo(x.Value));
            var sb = new System.Text.StringBuilder($"[GFXBENCH] tier {GraphicsTier.Current} renderer submeshes in view {total}:");
            for (int i = 0; i < Mathf.Min(14, list.Count); i++) sb.Append($" {list[i].Key}={list[i].Value}");
            Debug.Log(sb.ToString());
        }

        /// Phase 3 QA: every opaque world material (GameObjects, pooled proxies, instanced batches) is on a PBR shader with a valid preset.
        void LogMaterialCoverage()
        {
            int pbr = 0, other = 0, badSurf = 0, total = 0;
            var others = new System.Collections.Generic.HashSet<string>();
            void Check(Material m, string where)
            {
                if (m == null) return;
                total++;
                string sh = m.shader != null ? m.shader.name : "null";
                if (sh == "Mottainai/Toon" || sh == "Mottainai/Foliage" || sh == "Mottainai/Terrain")
                {
                    pbr++;
                    if (sh == "Mottainai/Toon") { float sf = m.GetFloat("_Surface"); if (sf < 0f || sf > 23f) badSurf++; }
                }
                else if (sh == "Mottainai/Water" || sh == "Mottainai/Sky" || sh == "Mottainai/Transparent") { }
                else { other++; others.Add(sh + "@" + where); }
            }
            foreach (var r in world.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials) Check(m, r.name);
            foreach (var b in Instancer.All) Check(b.Material, b.Name);
            Debug.Log($"[GFXMAT] tier {GraphicsTier.Current} materials {total} pbr {pbr} nonPbrOpaque {other} badSurface {badSurf} arrays {(MaterialLibrary.HasTextures ? "ok" : "MISSING")} {string.Join(",", others)}");
        }

        void Finish()
        {
            if (GraphicsShots.Done) return;
            Time.captureDeltaTime = 0f;
            Debug.Log($"[GFXSHOTS] DONE {written.Count} shots in {Time.realtimeSinceStartup - startReal:F0} s");
            GraphicsShots.Done = true;
            if (!Application.isEditor) Application.Quit(0);
        }

        public static void Capture(Camera cam, string path, int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            PlanarReflection.Instance?.Render(cam, w, h); // mirror lake for exactly this camera pose / size
            var req = new RenderPipeline.StandardRequest { destination = rt };
            if (RenderPipeline.SupportsRenderRequest(cam, req)) RenderPipeline.SubmitRenderRequest(cam, req);
            else { var old = cam.targetTexture; cam.targetTexture = rt; cam.Render(); cam.targetTexture = old; }
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply(false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Destroy(tex);
        }
    }

    /// Extension points for later graphics phases (tier selection before the world exists, per-shot tweaks).
    public static class GraphicsShotsHooks
    {
        public static System.Action<string> BeforeWorld;
        public static System.Action<Camera> BeforeCapture;
    }
}
