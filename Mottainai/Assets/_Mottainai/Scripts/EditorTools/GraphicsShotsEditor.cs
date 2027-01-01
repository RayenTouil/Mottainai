using System;
using System.IO;
using Mottainai.Client;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Mottainai.EditorTools
{
    /// Before/after graphics shots in editor play mode (fixed seed, 5 fixed cameras, offline sim).
    /// Batchmode (no -quit): Unity -batchmode -projectPath Mottainai -executeMethod Mottainai.EditorTools.GraphicsShotsEditor.CaptureBatch
    ///   -gfxprefix before|after [-gfxtier low|high|ultra] [-gfxdir ../docs/graphics_v3] [-gfxonly 05_lake] [-gfxgif 10]
    [InitializeOnLoad]
    public static class GraphicsShotsEditor
    {
        public const string DefaultDir = "../docs/graphics_v3";
        const string BatchKey = "Mottainai.GfxShots.Batch", StartKey = "Mottainai.GfxShots.Start";

        static GraphicsShotsEditor() { EditorApplication.update += Poll; }

        [MenuItem("Mottainai/Graphics/Capture Shots (before)", priority = 40)] static void MenuBefore() => Begin("before", "", "", 0f, false);
        [MenuItem("Mottainai/Graphics/Capture Shots (after, current tier)", priority = 41)] static void MenuAfter() => Begin("after", "", "", 0f, false);
        [MenuItem("Mottainai/Graphics/Capture Shots (after, all tiers)", priority = 42)] static void MenuAfterTiers() => Begin("after", "low,high,ultra", "", 0f, false);
        [MenuItem("Mottainai/Graphics/Bench All Tiers (10 s each)", priority = 43)] static void MenuBench() => Begin("bench", "low,high,ultra", "", 0f, false, DefaultDir, "10", "1");

        public static void CaptureBatch()
        {
            string Arg(string n, string d) { var a = Environment.GetCommandLineArgs(); int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : d; }
            float.TryParse(Arg("-gfxgif", "0"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float gif);
            Begin(Arg("-gfxprefix", "after"), Arg("-gfxtier", ""), Arg("-gfxonly", ""), gif, true, Arg("-gfxdir", DefaultDir), Arg("-gfxbench", "0"), Arg("-gfxnoshots", "0"));
        }

        static void Begin(string prefix, string tier, string only, float gif, bool batch, string dir = DefaultDir, string bench = "0", string noShots = "0")
        {
            Directory.CreateDirectory("Temp");
            File.WriteAllLines(GraphicsShots.RequestFile, new[] { "dir=" + Path.GetFullPath(dir), "prefix=" + prefix, "tier=" + tier, "only=" + only, "seed=4242", "gif=" + gif.ToString(System.Globalization.CultureInfo.InvariantCulture), "bench=" + bench, "noshots=" + noShots });
            SessionState.SetBool(BatchKey, batch);
            SessionState.SetFloat(StartKey, (float)EditorApplication.timeSinceStartup);
            EditorSceneManager.OpenScene("Assets/_Mottainai/Scenes/Bootstrap.unity");
            EditorApplication.EnterPlaymode();
        }

        static void Poll()
        {
            if (!SessionState.GetBool(BatchKey, false) && !EditorApplication.isPlaying) return;
            bool batch = SessionState.GetBool(BatchKey, false);
            double t0 = SessionState.GetFloat(StartKey, 0f);
            if (EditorApplication.isPlaying && GraphicsShots.Done)
            {
                SessionState.SetBool(BatchKey, false);
                if (batch) EditorApplication.Exit(GraphicsShots.Failed ? 2 : 0);
                else EditorApplication.ExitPlaymode();
            }
            else if (batch && EditorApplication.timeSinceStartup - t0 > 900)
            {
                Debug.LogError("[GFXSHOTS] timeout");
                EditorApplication.Exit(3);
            }
        }
    }
}
