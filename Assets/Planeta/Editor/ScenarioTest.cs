using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Testa um cenário "E se...?" rodando o jogo de verdade (modo Play, com a atmosfera na placa) até sair o
    /// mapa de zonas climáticas calculado, e tira imagens do globo (zonas, mudanças, temperatura) e da aba Cenários.
    /// Uso (sem -nographics e sem -quit):
    /// Unity.exe -batchmode -projectPath ... -executeMethod Planeta.ScenarioTest.Run -logFile log.txt
    /// Variáveis: PLANETA_CENARIO (invertida | polo:lat,lon[,S]; vazio = Terra), PLANETA_TESTE_MIN (limite, padrão 40),
    /// PLANETA_SHOT_DIR (pasta das imagens). Liga PLANETA_ATMOSPHERE=1 sozinho.
    /// </summary>
    [InitializeOnLoad]
    public static class ScenarioTest
    {
        const string Key = "Planeta.ScenarioTest";
        static double _start, _readyAt = -1, _lastLog;
        static int _stage = -1;
        static double _readyDay = -1;

        static ScenarioTest()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        public static void Run()
        {
            Environment.SetEnvironmentVariable("PLANETA_ATMOSPHERE", "1");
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
            double limit = 60.0 * (double.TryParse(Environment.GetEnvironmentVariable("PLANETA_TESTE_MIN"), out double m) ? m : 40.0);

            var ctrl = UnityEngine.Object.FindFirstObjectByType<SimulationController>();
            if (ctrl == null) return;
            var t = typeof(SimulationController);
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var runner = (SimulationRunner)t.GetField("_runner", bf).GetValue(ctrl);
            if (runner == null) return;
            if (runner.Error != null) { Debug.LogError("[ScenarioTest] erro na simulação: " + runner.Error); Finish(1); return; }
            var sc = (Scenario)t.GetField("_scenario", bf).GetValue(ctrl);
            var snap = (Snapshot)t.GetField("_snap", bf).GetValue(ctrl);

            if (now - _lastLog > 30)
            {
                _lastLog = now;
                string st = runner.Ready && snap != null
                    ? $"dia {snap.Day:0} · {runner.MeasuredDaysPerSecond:0.0} dias/s · T global {snap.GlobalMeanT:0.00} °C · gelo N {100 * snap.FrozenN:0}% S {100 * snap.FrozenS:0}% · atmosfera {(runner.AtmosphereActive ? "acoplada" : "não")} · meses Köppen {runner.KoppenMonthsReady} · mantos {100 * snap.IceVolumeFrac:0.0}% do início" + IceSites(runner, sc)
                    : runner.Status;
                Debug.Log($"[ScenarioTest] {now - _start:0} s · {sc.Name} · {st}");
            }
            if (now - _start > limit) { Debug.LogError("[ScenarioTest] tempo esgotado"); Shots(ctrl, t, bf, true); Finish(1); return; }
            if (!runner.Ready || snap == null) return;
            if (_readyAt < 0)
            {
                _readyAt = now;
                t.GetField("_speedIndex", bf).SetValue(ctrl, 7);   // o mais rápido possível (a placa limita)
                _readyDay = snap.Day;
                // PLANETA_GELO_X: aceleração do tempo dos mantos de gelo (1, 10, 100, 1000)
                if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_GELO_X"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float gx))
                    runner.Climate.IceSpeedup = gx;
                Debug.Log($"[ScenarioTest] {sc.Name}: simulação pronta em {now - _start:0} s (partida: {(string.IsNullOrEmpty(runner.LoadedStartFrom) ? "calculada agora" : runner.LoadedStartFrom)})");
            }
            if (runner.TakeKoppen(out _) == null) return;
            // PLANETA_TESTE_ANOS: anos simulados mínimos depois da partida (para ver os mantos mudarem)
            if (double.TryParse(Environment.GetEnvironmentVariable("PLANETA_TESTE_ANOS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double anos)
                && snap.Day - _readyDay < anos * ClimateModel.DaysPerYear) return;
            if (_stage < 0)
            {
                // espera o controlador entregar o mapa ao globo (senão a fração de mudança ainda é -1)
                var gl = (GlobeRenderer)t.GetField("_globe", bf).GetValue(ctrl);
                if (!gl.HasKoppenModel) return;
                Debug.Log($"[ScenarioTest] mapa de zonas pronto em {now - _start:0} s, dia {snap.Day:0}");
                LogKoppen(runner, ctrl, t, bf);
                _stage = 0;
            }
            if (Shots(ctrl, t, bf, false)) Finish(0);
        }

        static readonly (string, float, float)[] IceSiteList =
        {
            ("Antártida leste", -80f, 90f), ("Antártida oeste", -80f, -110f), ("Groenlândia", 72f, -40f), ("Brasília", -15.8f, -47.9f),
            ("Canadá (Hudson)", 60f, -90f), ("Sibéria", 65f, 100f), ("Escandinávia", 65f, 18f), ("Himalaia/Tibete", 33f, 85f),
            ("Alpes", 46f, 10f), ("Andes (Peru)", -13f, -72f), ("Andes (Chile)", -33f, -70f), ("Rochosas", 40f, -106f),
        };

        static string IceSites(SimulationRunner runner, Scenario sc)
        {
            var c = runner.Climate; var g = c.Grid;
            var sb = new System.Text.StringBuilder(" · gelo (m):");
            foreach (var (name, la, lo) in IceSiteList)
            {
                sc.GeoToPhys(la, lo, out double pla, out double plo);
                int i = g.LocateLatLon(pla, plo, out _, out _);
                sb.Append($" {name} {c.IceH[i]:0} ({c.IceSmbYear[i]:+0.00;-0.00}/ano, cobre {100f * c.IceCover[i]:0}%);");
            }
            // área com geleira/manto (km²): células de manto inteiras e as frações cobertas das outras
            double sheet = 0, glac = 0, R2 = c.RadiusM * c.RadiusM / 1e6;
            for (int i = 0; i < g.CellCount; i++)
            {
                double a = g.Area[i] * R2;
                if (c.IceH[i] > ClimateModel.SheetMinM) sheet += a; else glac += c.IceCover[i] * a;
            }
            sb.Append($" · área de mantos {sheet / 1e6:0.00} milhões km², geleiras fora deles {glac / 1e6:0.00} milhões km²");
            return sb.ToString();
        }

        static void LogKoppen(SimulationRunner runner, SimulationController ctrl, Type t, BindingFlags bf)
        {
            var sc0 = (Scenario)t.GetField("_scenario", bf).GetValue(ctrl);
            var cells = runner.TakeKoppen(out _);
            var counts = new int[KoppenGeiger.ClassCount + 1];
            var g = runner.Climate.Grid;
            var area = new double[6];   // A B C D E
            double land = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] == 0) continue;
                counts[cells[i]]++;
                int grp = cells[i] <= 3 ? 0 : cells[i] <= 7 ? 1 : cells[i] <= 16 ? 2 : cells[i] <= 28 ? 3 : 4;
                area[grp] += g.Area[i]; land += g.Area[i];
            }
            Debug.Log($"[ScenarioTest] zonas (área da terra): A {100 * area[0] / land:0}% · B {100 * area[1] / land:0}% · C {100 * area[2] / land:0}% · D {100 * area[3] / land:0}% · E {100 * area[4] / land:0}%");
            var globe = (GlobeRenderer)t.GetField("_globe", bf).GetValue(ctrl);
            var baseline = t.GetField("_koppenBaseT", bf).GetValue(ctrl);
            Debug.Log($"[ScenarioTest] terra com zona diferente da referência ({(baseline != null ? "Terra no modelo" : "mapa real")}): {100 * globe.KoppenChangedFraction:0}%");

            // médias do ano por faixa de latitude no referencial do eixo (terra e mar)
            var c = runner.Climate;
            var sb = new System.Text.StringBuilder("[ScenarioTest] T média do ano por latitude (eixo):");
            for (int b0 = -90; b0 < 90; b0 += 15)
            {
                double sT = 0, sA = 0, sL = 0;
                for (int i = 0; i < c.Count; i++)
                {
                    if (g.Lat[i] < b0 || g.Lat[i] >= b0 + 15) continue;
                    sT += c.AnnualMean[i] * g.Area[i]; sA += g.Area[i]; if (!c.IsOcean(i)) sL += g.Area[i];
                }
                if (sA > 0) sb.Append($" {b0}..{b0 + 15}: {sT / sA:0.0} °C ({100 * sL / sA:0}% terra);");
            }
            Debug.Log(sb.ToString());
            // lugares (geografia) e onde caem no eixo do cenário
            var sites = new (string, float, float)[]
            {
                ("Austrália central", -25f, 134f), ("Norte da Austrália", -15f, 133f), ("Antártida", -80f, 0f), ("Brasília", -15.8f, -47.9f),
                ("Amazônia", -3f, -60f), ("Saara", 23f, 10f), ("Paris", 48.9f, 2.3f), ("Sibéria", 62f, 130f), ("Índia", 22f, 78f), ("EUA centro", 39f, -98f),
            };
            foreach (var (name, la, lo) in sites)
            {
                sc0.GeoToPhys(la, lo, out double pla, out double plo);
                int i = g.LocateLatLon(pla, plo, out _, out _);
                int k = cells[i];
                Debug.Log($"[ScenarioTest] {name}: latitude no eixo {pla:0}°, {(c.IsOcean(i) ? "mar" : "terra")}, T do ano {c.AnnualMean[i]:0.0} °C, zona {(k > 0 && k <= KoppenGeiger.ClassCount ? KoppenGeiger.Codes[k] : "-")}");
            }
        }

        static readonly (string name, DataLayer layer, bool scenTab, float pitch)[] Plan =
        {
            ("zonas", DataLayer.KoppenModel, true, 10f), ("mudancas", DataLayer.KoppenChange, false, 10f), ("temperatura_ano", DataLayer.AnnualTemperature, false, 10f),
            ("gelo_norte", DataLayer.Natural, false, 65f), ("gelo_sul", DataLayer.Natural, false, -65f), ("zonas_norte", DataLayer.KoppenModel, false, 65f),
        };

        /// <summary>Uma imagem por chamada (o painel precisa de um quadro para redesenhar). true quando acabou.</summary>
        static bool Shots(SimulationController ctrl, Type t, BindingFlags bf, bool all)
        {
            var cam = Camera.main;
            if (cam == null) return true;
            cam.aspect = 1600f / 900f;
            if (all) _stage = Math.Max(_stage, 0);
            while (true)
            {
                int k = _stage / 2;
                if (k >= Plan.Length) return true;
                var p = Plan[k];
                if (_stage % 2 == 0)
                {
                    t.GetField("_layer", bf).SetValue(ctrl, p.layer);
                    t.GetField("_camPitch", bf).SetValue(ctrl, p.pitch);
                    t.GetField("_lightOverride", bf).SetValue(ctrl, 2);   // luz total: o lado da noite também aparece
                    var tabField = t.GetField("_tab", bf);
                    tabField.SetValue(ctrl, Enum.Parse(tabField.FieldType, p.scenTab ? "Scenarios" : "Layers"));
                    _stage++;
                    if (!all) return false;
                }
                Capture(cam, Path.Combine(OutDir(), $"cenario_{p.name}.png"));
                _stage++;
                if (!all) return false;
            }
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
            Debug.Log("[ScenarioTest] " + path);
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
