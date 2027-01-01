using UnityEngine;

namespace Mottainai.Client
{
    /// v3 visual-only motion for floating waste/obstacles: bob, yaw drift, roll/tilt/spin, ring pulse. Root transform is untouched.
    public class WasteFloat : MonoBehaviour
    {
        public Transform vis, ring;
        public float bobAmp = 0.08f, bobHz = 0.8f, pulseHz = 1.2f, yawDrift = 10f, spin, roll, tilt;
        float phase, yaw;
        Vector3 ringScale;

        void OnEnable()
        {
            phase = Random.value * 10f;
            yaw = Random.value * 360f;

        }

        float flowTimer, swirl;
        Quaternion ringRot = Quaternion.identity;
        Vector2 dev;

        void Update()
        {
            float t = Time.time + phase, dt = Time.deltaTime;
            var wp = transform.position;
            // phase 4: float on the shared Gerstner surface, drift/spin with the flow map (visual child only)
            float h = WaterSim.Height(wp.x, wp.z, out var n);
            if ((flowTimer -= dt) <= 0f)
            {
                flowTimer = 0.25f + 0.1f * Mathf.Repeat(phase, 1f);
                var f = WaterSim.Flow(wp.x, wp.z) / Mathf.Max(0.1f, WaterSim.Current);
                swirl = f.x;
                dev = new Vector2(f.x, f.y - 1f);
            }
            yaw += (yawDrift + spin + swirl * 30f) * dt;
            float bob = h + Mathf.Sin(t * bobHz * 6.2832f) * bobAmp * 0.35f;
            var drift = transform.InverseTransformDirection(new Vector3(dev.x, 0f, dev.y) * (0.12f * Mathf.Sin(t * 0.7f)));
            var tiltQ = Quaternion.FromToRotation(Vector3.up, transform.InverseTransformDirection(n));
            if (vis != null)
            {
                vis.localPosition = new Vector3(drift.x, bob, drift.z);
                vis.localRotation = tiltQ * Quaternion.Euler(Mathf.Sin(t * 1.3f) * roll, yaw, Mathf.Sin(t * 0.9f) * tilt);
            }
            if (ring != null && ringScale == Vector3.zero) { ringScale = ring.localScale; ringRot = ring.localRotation; }
            if (ring != null)
            {
                ring.localPosition = new Vector3(drift.x, 0.14f + h, drift.z); // above the local wave crest
                ring.localRotation = tiltQ * ringRot;
                float p = 1f + 0.04f + 0.04f * Mathf.Sin(t * pulseHz * 6.2832f);
                ring.localScale = ringScale * p;
            }
        }
    }
}
