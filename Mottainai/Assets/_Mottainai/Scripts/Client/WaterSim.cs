using UnityEngine;

namespace Mottainai.Client
{
    /// gfx v3 phase 4: one water model for GPU and CPU. Mirrors Shaders/Include/MottainaiWater.hlsl: 4 Gerstner waves riding
    /// the current, damped in the shallows and x0.2 on the mirror lake; the lake widening of the banks (visual only, the
    /// 24 m playable river is unchanged); restoration clarity from the team score. Raft/waste bobbing and leaves use it.
    public static class WaterSim
    {
        public const int WaveCount = 4;
        // heading (deg from +z toward +x), wavelength (m), steepness k*A, choppiness Q, phase (rad)
        static readonly float[,] Spec =
        {
            {  12f, 7.0f, 0.070f, 0.9f, 0.0f },
            { -38f, 4.3f, 0.080f, 0.8f, 1.7f },
            {  58f, 2.9f, 0.070f, 0.7f, 4.1f },
            { -71f, 2.1f, 0.060f, 0.6f, 2.6f },
        };
        public const float LakeDamp = 0.2f, LakeFlow = 0.25f, LakeRamp = 90f, LakeWiden = 30f, LakeKnee = 10f;
        public const float ClarityBase = 0.12f, ClarityFullScore = 1500f;

        struct Wave { public float dx, dz, k, a, w, q, ph; }
        static readonly Wave[] waves = BuildWaves();
        static readonly Vector4[] gA = new Vector4[WaveCount], gB = new Vector4[WaveCount];
        static readonly int WaveId = Shader.PropertyToID("_MN_Wave"), WaveBId = Shader.PropertyToID("_MN_WaveB"),
            WaterPId = Shader.PropertyToID("_MN_WaterP"), LakeId = Shader.PropertyToID("_MN_Lake"), LakeBId = Shader.PropertyToID("_MN_LakeB");

        public static float Time { get; private set; }
        /// Uniform advection of waves/normals along +z (m): integrated at the raft's local current, so it never shears.
        public static float Offset { get; private set; }
        public static float BaseRate { get; private set; }
        public static float Clarity { get; private set; } = ClarityBase;
        public static float ClarityTarget { get; private set; } = ClarityBase;
        public static bool PlanarOn, LakeCubeOn;
        static float refZ;
        static int frame = -1;

        static Wave[] BuildWaves()
        {
            var w = new Wave[WaveCount];
            for (int i = 0; i < WaveCount; i++)
            {
                float h = Spec[i, 0] * Mathf.Deg2Rad, k = 2f * Mathf.PI / Spec[i, 1];
                w[i] = new Wave { dx = Mathf.Sin(h), dz = Mathf.Cos(h), k = k, a = Spec[i, 2] / k, w = Mathf.Sqrt(9.81f * k), q = Spec[i, 3], ph = Spec[i, 4] };
            }
            return w;
        }

        public static float Current => GameTuning.Current != null ? GameTuning.Current.currentSpeed : 2.5f;
        public static float LakeStart => (GameTuning.Current != null ? GameTuning.Current.courseLength : 650f) * 0.8f;
        public static float AmplitudeSum { get { float s = 0f; foreach (var w in waves) s += w.a; return s; } }

        public static float LakeF(float z)
        {
            float t = Mathf.Clamp01((z - LakeStart) / LakeRamp);
            return t * t * (3f - 2f * t);
        }

        public static float Widen(float x, float z)
        {
            float w = LakeWiden * LakeF(z), ax = Mathf.Abs(x);
            float nx = ax < LakeKnee ? ax * (1f + w / LakeKnee) : ax + w;
            return x < 0f ? -nx : nx;
        }

        public static float Unwiden(float x, float z)
        {
            float w = LakeWiden * LakeF(z), ax = Mathf.Abs(x);
            float nx = ax < LakeKnee + w ? ax / (1f + w / LakeKnee) : ax - w;
            return x < 0f ? -nx : nx;
        }

        public static Vector3 Widen(Vector3 p) { p.x = Widen(p.x, p.z); return p; }

        /// Half width of open water at z (the lake shore), metres from the centre line.
        public static float OpenHalfWidth(float z) => GameTuning.Current.riverWidth * 0.5f + LakeWiden * LakeF(z);

        public static float WaveDamp(float depth, float z) => Mathf.Clamp01(depth / 0.7f) * Mathf.Lerp(1f, LakeDamp, LakeF(z));

        /// Advance time/advection once per frame (lazy: the first caller of the frame does it).
        static void Tick()
        {
            if (UnityEngine.Time.frameCount == frame) return;
            frame = UnityEngine.Time.frameCount;
            float dt = Mathf.Min(UnityEngine.Time.deltaTime, 0.1f);
            Time = UnityEngine.Time.time;
            BaseRate = Current * Mathf.Lerp(1f, LakeFlow, LakeF(refZ));
            Offset += BaseRate * dt;
            Clarity = Mathf.MoveTowards(Clarity, ClarityTarget, dt * 0.35f);
        }

        /// Team catch score -> lake clarity (restoration theme).
        public static int Score { get; private set; }
        public static void SetScore(int catchScore) { Score = catchScore; ClarityTarget = Mathf.Lerp(ClarityBase, 1f, Mathf.Clamp01(catchScore / ClarityFullScore)); }
        public static void SnapClarity() => Clarity = ClarityTarget;
        /// QA / capture: render with a given clarity (null = back to the score-driven value).
        public static void OverrideClarity(float? c)
        {
            if (c.HasValue) { saved = Clarity; Clarity = c.Value; } else Clarity = saved;
            PushFlags();
        }
        static float saved;

        /// Called by the water view once per frame before rendering.
        public static void Push(float raftZ)
        {
            refZ = raftZ;
            Tick();
            for (int i = 0; i < WaveCount; i++)
            {
                var w = waves[i];
                gA[i] = new Vector4(w.dx, w.dz, w.k, w.a);
                gB[i] = new Vector4(w.w, w.q, w.ph, 0f);
            }
            Shader.SetGlobalVectorArray(WaveId, gA);
            Shader.SetGlobalVectorArray(WaveBId, gB);
            Shader.SetGlobalVector(WaterPId, new Vector4(Time, Offset, Clarity, PlanarOn ? 1f : 0f));
            Shader.SetGlobalVector(LakeId, new Vector4(LakeStart, 1f / LakeRamp, LakeWiden, LakeKnee));
            Shader.SetGlobalVector(LakeBId, new Vector4(LakeDamp, LakeFlow, Current, LakeCubeOn ? 1f : 0f));
            Shader.SetGlobalVector(FlowRectId, new Vector4(FlowField.X0, 1f / FlowField.SpanX, 1f / FlowField.Period, BaseRate));
        }
        static readonly int FlowRectId = Shader.PropertyToID("_MN_FlowRect");

        /// Re-send the reflection availability flags (planar camera / lake probe changed after Push this frame).
        public static void PushFlags()
        {
            Shader.SetGlobalVector(WaterPId, new Vector4(Time, Offset, Clarity, PlanarOn ? 1f : 0f));
            Shader.SetGlobalVector(LakeBId, new Vector4(LakeDamp, LakeFlow, Current, LakeCubeOn ? 1f : 0f));
        }

        /// Gerstner displacement of rest point (x, z); identical to MN_Gerstner.
        public static Vector3 Displace(float x, float z, float damp, out Vector3 normal)
        {
            Tick();
            float qz = z - Offset;
            Vector3 d = Vector3.zero, g = new Vector3(0f, 1f, 0f);
            for (int i = 0; i < WaveCount; i++)
            {
                var w = waves[i];
                float a = w.a * damp;
                float th = w.k * (w.dx * x + w.dz * qz) - w.w * Time + w.ph;
                float s = Mathf.Sin(th), c = Mathf.Cos(th);
                d.x += w.q * a * w.dx * c;
                d.z += w.q * a * w.dz * c;
                d.y += a * s;
                float ka = w.k * a;
                g.x -= w.dx * ka * c;
                g.z -= w.dz * ka * c;
                g.y -= w.q * ka * s;
            }
            normal = g.normalized;
            return d;
        }

        /// Water surface height and normal at world (x, z): inverts the horizontal Gerstner motion (3 fixed-point steps).
        public static float Height(float x, float z, out Vector3 normal)
        {
            float depth = FlowField.Depth(Unwiden(x, z), z);
            float damp = WaveDamp(depth, z);
            float px = x, pz = z;
            Vector3 d = Vector3.zero;
            for (int it = 0; it < 3; it++)
            {
                d = Displace(px, pz, damp, out _);
                px = x - d.x; pz = z - d.z;
            }
            d = Displace(px, pz, damp, out normal);
            return d.y;
        }

        public static float Height(float x, float z) => Height(x, z, out _);

        /// Surface current at world (x, z) in m/s (flow map, calmer on the lake).
        public static Vector2 Flow(float x, float z)
        {
            var f = FlowField.Sample(Unwiden(x, z), z);
            float s = Current * Mathf.Lerp(1f, LakeFlow, LakeF(z));
            return new Vector2(f.x * s, f.y * s);
        }
    }
}
