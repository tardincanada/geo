using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Tira imagens do painel em cada aba, rodando o jogo de verdade (modo Play) sem ninguém olhar.
    /// Uso (sem -nographics e sem -quit): Unity.exe -batchmode -projectPath ... -executeMethod Planeta.PanelShot.Run -logFile log.txt
    /// Pasta de saída: variável PLANETA_SHOT_DIR (padrão: Capturas, dentro do projeto).
    /// </summary>
    [InitializeOnLoad]
    public static class PanelShot
    {
        const string Key = "Planeta.PanelShot";
        static double _start, _readyAt = -1;
        static int _stage;

        static PanelShot()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        public static void Run()
        {
            SessionState.SetBool(Key, true);
            EditorApplication.update += Tick;
            EditorApplication.EnterPlaymode();
        }

        static string OutDir()
        {
            var d = Environment.GetEnvironmentVariable("PLANETA_SHOT_DIR");
            if (string.IsNullOrEmpty(d)) d = Path.Combine(Directory.GetCurrentDirectory(), "Capturas");
            Directory.CreateDirectory(d);
            return d;
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying) { if (_start == 0) _start = EditorApplication.timeSinceStartup; return; }
            if (_start == 0) _start = EditorApplication.timeSinceStartup;
            double now = EditorApplication.timeSinceStartup;
            if (now - _start > 300) { Debug.LogError("[PanelShot] tempo esgotado"); Finish(1); return; }

            var ctrl = UnityEngine.Object.FindFirstObjectByType<SimulationController>();
            if (ctrl == null) return;
            var t = typeof(SimulationController);
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var runner = (SimulationRunner)t.GetField("_runner", bf).GetValue(ctrl);
            if (runner == null) return;
            if (!runner.Ready) return;
            if (_readyAt < 0)
            {
                _readyAt = now;
                t.GetField("_speedIndex", bf).SetValue(ctrl, 6);
                Debug.Log($"[PanelShot] simulação pronta em {now - _start:0} s");
            }
            if (now - _readyAt < 12) return;   // junta dados para os gráficos
            // camada "Terra vista do espaço": espera as 12 imagens carregarem (no máximo 60 s)
            var img = (SurfaceImagery)t.GetField("_imagery", bf).GetValue(ctrl);
            if (_stage <= 1 && img != null && img.Available && img.Loaded < SurfaceImagery.Months && !img.Failed && now - _readyAt < 60)
            {
                var ls0 = Environment.GetEnvironmentVariable("PLANETA_SHOT_LAYER");
                if (!string.IsNullOrEmpty(ls0) && Enum.TryParse(ls0, true, out DataLayer l0) && l0 == DataLayer.RealEarth)
                {
                    t.GetField("_layer", bf).SetValue(ctrl, DataLayer.RealEarth);
                    return;
                }
            }

            var cam = Camera.main;
            if (cam == null) return;
            cam.aspect = 1600f / 900f;
            var tabField = t.GetField("_tab", bf);
            var tabType = tabField.FieldType;
            string[] names = { "camadas", "tempo", "parametros", "dados", "ponto", "telescopica" };
            int tab = _stage / 2;
            if (tab >= names.Length) { Finish(0); return; }
            if (_stage % 2 == 0)
            {
                // escolhe a aba e espera um quadro para o painel se redesenhar
                tabField.SetValue(ctrl, Enum.ToObject(tabType, tab == 5 ? 1 : tab));
                if (tab == 5)
                {
                    // vista paralela, equador de frente: os dois polos na borda
                    t.GetField("_parallelView", bf).SetValue(ctrl, true);
                    t.GetField("_camPitch", bf).SetValue(ctrl, 0f);
                    t.GetField("_hasPick", bf).SetValue(ctrl, false);
                    t.GetField("_layer", bf).SetValue(ctrl, DataLayer.Temperature);
                }
                if (tab == 4)
                {
                    t.GetField("_hasPick", bf).SetValue(ctrl, true);
                    t.GetField("_pickLat", bf).SetValue(ctrl, -5f);
                    t.GetField("_pickLon", bf).SetValue(ctrl, -5f);
                }
                if (tab == 0)
                {
                    // PLANETA_SHOT_LAYER: número ou nome da camada (padrão: correntes)
                    var ls = Environment.GetEnvironmentVariable("PLANETA_SHOT_LAYER");
                    var layer = DataLayer.Currents;
                    if (!string.IsNullOrEmpty(ls) && Enum.TryParse(ls, true, out DataLayer pl)) layer = pl;
                    t.GetField("_layer", bf).SetValue(ctrl, layer);
                }
                _stage++;
                return;
            }
            Capture(cam, Path.Combine(OutDir(), $"painel_{tab + 1}_{names[tab]}.png"));
            _stage++;
        }

        static void Capture(Camera cam, string path)
        {
            const int w = 1600, h = 900;
            var rt = new RenderTexture(w, h, 24);
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = prev;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            Debug.Log("[PanelShot] " + path);
        }

        static void Finish(int code)
        {
            SessionState.SetBool(Key, false);
            EditorApplication.update -= Tick;
            EditorApplication.ExitPlaymode();
            EditorApplication.Exit(code);
        }
    }
}
