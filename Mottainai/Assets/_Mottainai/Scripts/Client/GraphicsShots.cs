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
        public static float GifSeconds;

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
        int shot, warm;
        float lastCapture = -1f;
        readonly List<string> written = new List<string>();
        float startReal;

        void Start()
        {
            startReal = Time.realtimeSinceStartup;
            Time.captureDeltaTime = 1f / 60f; // deterministic game time, independent of render speed
            Application.targetFrameRate = -1;
            GraphicsTier.Init();
            GraphicsTier.ApplyByName(GraphicsShots.Tier);
            GraphicsShotsHooks.BeforeWorld?.Invoke(GraphicsShots.Tier);
            world = WorldView.Create(null);
            world.Attract = false;
            var t = GameTuning.Current;
            sim = new MatchSim(GraphicsShots.Seed, t, new ShotMode(t));
            Directory.CreateDirectory(GraphicsShots.Dir);
            Debug.Log($"[GFXSHOTS] seed {GraphicsShots.Seed} prefix {GraphicsShots.Prefix} tier '{GraphicsShots.Tier}' -> {Path.GetFullPath(GraphicsShots.Dir)}");
        }

        int TargetTick(float matchTime) => Mathf.RoundToInt((matchTime + GameTuning.Current.countdown) * 60f);

        void Update()
        {
            if (shot >= Shots.Length) return;
            while (shot < Shots.Length && !string.IsNullOrEmpty(GraphicsShots.Only) && !Shots[shot].name.Contains(GraphicsShots.Only)) shot++;
            if (shot >= Shots.Length) { Finish(); return; }
            int target = TargetTick(Shots[shot].time);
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
            if (shot >= Shots.Length || warm < 50) return;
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
            string path = Path.Combine(GraphicsShots.Dir, $"{GraphicsShots.Prefix}_{s.name}.png");
            Capture(cam, path, GraphicsShots.Width, GraphicsShots.Height);
            written.Add(path);
            Debug.Log($"[GFXSHOTS] {path} raft={world.RaftPos} t={sim.Time:F1}s");
            shot++;
            warm = 0;
            if (shot >= Shots.Length) Finish();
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
