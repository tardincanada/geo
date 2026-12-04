using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Planeta
{
    /// <summary>
    /// Teste do editor de relevo rodando o jogo de verdade (modo Play) sem ninguém olhar:
    /// liga o modo de edição, esculpe (cordilheira no Atlântico, mar no Saara, planalto aplainado,
    /// suavização), testa desfazer/refazer, mede o tempo de cada pincelada e tira imagens.
    /// Uso (sem -nographics e sem -quit): Unity.exe -batchmode -projectPath ... -executeMethod Planeta.ReliefShot.Run -logFile log.txt
    /// Pasta de saída: variável PLANETA_SHOT_DIR (padrão: Capturas, dentro do projeto).
    /// </summary>
    [InitializeOnLoad]
    public static class ReliefShot
    {
        const string Key = "Planeta.ReliefShot";
        const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static double _start;
        static int _stage, _wait;
        static int _errors;
        static double _t0, _day0;

        static ReliefShot()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        public static void Run()
        {
            SessionState.SetBool(Key, true);
            Environment.SetEnvironmentVariable("PLANETA_RELEVO_LIMPO", "1");   // Terra original, sem gravar edições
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

        static void Check(bool ok, string what)
        {
            if (ok) Debug.Log("[ReliefShot] ok: " + what);
            else { Debug.LogError("[ReliefShot] FALHOU: " + what); _errors++; }
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying) { if (_start == 0) _start = EditorApplication.timeSinceStartup; return; }
            if (_start == 0) _start = EditorApplication.timeSinceStartup;
            if (EditorApplication.timeSinceStartup - _start > 900) { Debug.LogError("[ReliefShot] tempo esgotado"); Finish(1); return; }
            if (_wait > 0) { _wait--; return; }

            var ctrl = UnityEngine.Object.FindFirstObjectByType<SimulationController>();
            if (ctrl == null) return;
            var t = typeof(SimulationController);
            var relief = (ReliefMap)t.GetField("_relief", BF).GetValue(ctrl);
            if (relief == null) { if (EditorApplication.timeSinceStartup - _start > 60) { Debug.LogError("[ReliefShot] sem ReliefMap"); Finish(1); } return; }
            var cam = Camera.main;
            if (cam == null) return;
            cam.aspect = 1600f / 900f;

            void Set(string f, object v) => t.GetField(f, BF).SetValue(ctrl, v);
            void Call(string m, params object[] a) => t.GetMethod(m, BF).Invoke(ctrl, a);
            void Face(float lat, float lon, float dist)
            {
                // câmera olhando para lat/lon (yaw em volta do eixo do planeta, pitch = latitude)
                Set("_camYaw", -lon); Set("_camPitch", lat); Set("_camDist", dist);
            }

            switch (_stage)
            {
                case 0:
                {
                    Call("SetEditMode", true);
                    Check((bool)t.GetField("_editMode", BF).GetValue(ctrl), "modo de edição liga");
                    Check(relief.W == 1440 && relief.H == 720, $"mapa mestre {relief.W}x{relief.H}");
                    Face(10f, -30f, 1.3f);
                    break;
                }
                case 1:
                {
                    // cordilheira no meio do Atlântico: pinceladas ao longo de uma linha
                    var b = new ReliefMap.Brush { Tool = ReliefMap.Tool.Range, RadiusKm = 250f, Strength = 1f, PeakHeight = 4500f };
                    var sw = Stopwatch.StartNew();
                    int n = 0;
                    relief.BeginStroke();
                    for (float s = 0; s <= 1f; s += 0.02f)
                        for (int k = 0; k < 36; k++) { relief.Apply(b, Mathf.Lerp(-10f, 30f, s), Mathf.Lerp(-25f, -40f, s), 0.05f); n++; }
                    relief.EndStroke();
                    double ms = sw.Elapsed.TotalMilliseconds / n;
                    Debug.Log($"[ReliefShot] cordilheira, raio 250 km: {ms:0.00} ms por quadro de pincel");
                    Check(ms < 8.0, "pincel rápido o bastante (< 8 ms por quadro)");
                    int i = relief.IndexAt(10f, -32.5f);
                    Check(relief.Delta[i] > 500f, $"cordilheira subiu ({relief.Delta[i]:0} m no meio)");
                    Check(!relief.IsSea(i), "o meio da cordilheira virou terra");
                    float top = -1e9f;
                    for (float la = -10f; la <= 30f; la += 0.25f) for (float lo = -45f; lo <= -20f; lo += 0.25f) top = Mathf.Max(top, relief.Surface(relief.IndexAt(la, lo)));
                    Check(top < 5200f && top > 3000f, $"picos da cordilheira perto da altura pedida de 4500 m (mais alto: {top:0} m)");
                    break;
                }
                case 2:
                {
                    // mar interior no Saara
                    var b = new ReliefMap.Brush { Tool = ReliefMap.Tool.Lower, RadiusKm = 600f, Strength = 1f, Noise = 0.3f };
                    relief.BeginStroke();
                    for (int k = 0; k < 40; k++) relief.Apply(b, 22f, 12f, 0.05f);
                    relief.EndStroke();
                    Check(relief.IsSea(relief.IndexAt(22f, 12f)), "Saara virou mar");
                    // planalto aplainado na Amazônia, a 1500 m
                    var f = new ReliefMap.Brush { Tool = ReliefMap.Tool.Flatten, RadiusKm = 500f, Strength = 1f, TargetHeight = 1500f };
                    relief.BeginStroke();
                    for (int k = 0; k < 60; k++) relief.Apply(f, -5f, -62f, 0.05f);
                    relief.EndStroke();
                    float hc = relief.Surface(relief.IndexAt(-5f, -62f));
                    Check(Mathf.Abs(hc - 1500f) < 100f, $"planalto aplainado perto de 1500 m ({hc:0} m)");
                    // suavizar os Andes perto de 15° S
                    var sm = new ReliefMap.Brush { Tool = ReliefMap.Tool.Smooth, RadiusKm = 300f, Strength = 1f };
                    float before = relief.Surface(relief.IndexAt(-16f, -69f));
                    var sw = Stopwatch.StartNew();
                    relief.BeginStroke();
                    for (int k = 0; k < 20; k++) relief.Apply(sm, -16f, -69f, 0.05f);
                    relief.EndStroke();
                    Debug.Log($"[ReliefShot] suavizar, raio 300 km: {sw.Elapsed.TotalMilliseconds / 20:0.00} ms por quadro de pincel; Andes {before:0} -> {relief.Surface(relief.IndexAt(-16f, -69f)):0} m");
                    // pincel no polo norte (todas as longitudes)
                    relief.BeginStroke();
                    for (int k = 0; k < 20; k++) relief.Apply(new ReliefMap.Brush { Tool = ReliefMap.Tool.Raise, RadiusKm = 400f, Strength = 1f }, 89f, 0f, 0.05f);
                    relief.EndStroke();
                    Check(relief.Delta[relief.IndexAt(89.9, 179.0)] > 0f && relief.Delta[relief.IndexAt(89.9, -1.0)] > 0f, "pincel no polo cobre todas as longitudes");
                    Face(15f, -20f, 1.3f);
                    _wait = 3;
                    break;
                }
                case 3:
                {
                    // desfazer o polo e o suavizar, refazer o suavizar
                    var sw = Stopwatch.StartNew();
                    relief.Undo(); relief.Undo();
                    Check(relief.Delta[relief.IndexAt(89.9, 179.0)] == 0f, "desfazer tira o pincel do polo");
                    relief.Redo();
                    Check(relief.Delta[relief.IndexAt(89.9, 179.0)] == 0f, "refazer devolve só o suavizar");
                    Debug.Log($"[ReliefShot] desfazer/refazer: {sw.Elapsed.TotalMilliseconds:0.0} ms");
                    var gl = (GlobeRenderer)t.GetField("_globe", BF).GetValue(ctrl);
                    sw.Restart();
                    gl.RefreshRelief(true);
                    Debug.Log($"[ReliefShot] atualizar textura + malha (faixa grande): {sw.Elapsed.TotalMilliseconds:0} ms");
                    Set("_brushPinned", true); Set("_brushOnGlobe", true); Set("_brushLat", 10f); Set("_brushLon", -32f);
                    _wait = 3;
                    break;
                }
                case 4:
                    Capture(cam, Path.Combine(OutDir(), "relevo_1_editando_atlantico.png"));
                    Face(15f, 15f, 1.3f);
                    _wait = 3;
                    break;
                case 5:
                    Capture(cam, Path.Combine(OutDir(), "relevo_2_editando_saara.png"));
                    Face(-10f, -60f, 1.3f);
                    _wait = 3;
                    break;
                case 6:
                    Capture(cam, Path.Combine(OutDir(), "relevo_3_editando_america_sul.png"));
                    // fora do modo de edição: imagem normal com as edições por cima
                    Call("SetEditMode", false);
                    Set("_layer", DataLayer.Natural);
                    Face(15f, -15f, 1.3f);
                    _wait = 3;
                    break;
                case 7:
                    Capture(cam, Path.Combine(OutDir(), "relevo_4_visual_normal.png"));
                    // de perto, na cordilheira, com luz total e depois dia e noite
                    Set("_lightOverride", 2);
                    Face(10f, -32f, 0.75f);
                    _wait = 3;
                    break;
                case 8:
                    Capture(cam, Path.Combine(OutDir(), "relevo_5_cordilheira_perto_luz_total.png"));
                    Set("_lightOverride", -1);
                    Call("SetEditMode", true);
                    Face(10f, -32f, 0.75f);
                    _wait = 3;
                    break;
                case 9:
                    Capture(cam, Path.Combine(OutDir(), "relevo_6_cordilheira_perto_editando.png"));
                    Call("SetEditMode", true);
                    relief.ClearAll();
                    _wait = 3;
                    break;
                case 10:
                    Check(!relief.HasEdits, "relevo original restaurado");
                    relief.Undo();
                    Check(relief.HasEdits, "desfazer o 'relevo original' traz as edições de volta");
                    // etapa 2: sair da edição aplica o relevo à física; o clima segue do estado atual
                    Call("SetEditMode", false);
                    _t0 = EditorApplication.timeSinceStartup;
                    break;
                case 11:
                {
                    var runner = (SimulationRunner)t.GetField("_runner", BF).GetValue(ctrl);
                    if (!runner.Ready || runner.TerrainPending || runner.TerrainApplied < 1) return;   // espera o equilíbrio inicial e a aplicação
                    Debug.Log($"[ReliefShot] relevo aplicado em {EditorApplication.timeSinceStartup - _t0:0.0} s: {runner.TerrainReport}");
                    var og = runner.Ocean.Grid;
                    Check(runner.Ocean.Ocean[og.LocateLatLon(22.0, 12.0, out _, out _)], "física: o Saara é mar no modelo do oceano");
                    Check(!runner.Ocean.Ocean[og.LocateLatLon(10.0, -32.5, out _, out _)], "física: o meio da cordilheira é terra no modelo do oceano");
                    int cs = runner.Climate.Grid.LocateLatLon(22.0, 12.0, out _, out _);
                    Check(runner.Climate.IsOcean(cs), "física: o Saara é mar no clima");
                    Check(runner.Ocean.S[og.LocateLatLon(22.0, 12.0, out _, out _)] > 30f, $"mar novo do Saara com sal dos vizinhos ({runner.Ocean.S[og.LocateLatLon(22.0, 12.0, out _, out _)]:0.0} g/kg)");
                    Check(runner.Climate.T[cs] > -2f && runner.Climate.T[cs] < 40f, $"mar novo com temperatura plausível ({runner.Climate.T[cs]:0.0} °C)");
                    _day0 = runner.Climate.Day;
                    Set("_speedIndex", 6); Set("_paused", false);
                    _t0 = EditorApplication.timeSinceStartup;
                    break;
                }
                case 12:
                {
                    if (EditorApplication.timeSinceStartup - _t0 < 20) return;   // deixa o clima correr com o relevo novo
                    var runner = (SimulationRunner)t.GetField("_runner", BF).GetValue(ctrl);
                    Check(runner.Error == null, "simulação sem erro depois de aplicar o relevo" + (runner.Error != null ? ": " + runner.Error : ""));
                    double days = runner.Climate.Day - _day0;
                    Check(days > 5, $"o tempo andou com o relevo novo ({days:0} dias simulados)");
                    bool finite = true; float vmax = 0f, tmin = 99f, tmax = -99f;
                    foreach (var x in runner.Climate.T) { if (float.IsNaN(x) || float.IsInfinity(x)) finite = false; tmin = Mathf.Min(tmin, x); tmax = Mathf.Max(tmax, x); }
                    for (int v = 0; v < runner.Ocean.Verts; v++)
                    {
                        float q = runner.Ocean.VelX[v] * runner.Ocean.VelX[v] + runner.Ocean.VelY[v] * runner.Ocean.VelY[v] + runner.Ocean.VelZ[v] * runner.Ocean.VelZ[v];
                        if (float.IsNaN(q)) finite = false; vmax = Mathf.Max(vmax, Mathf.Sqrt(q));
                    }
                    Check(finite, "temperaturas e correntes sem NaN");
                    Check(vmax < 3f, $"correntes estáveis (máx {vmax:0.00} m/s)");
                    Debug.Log($"[ReliefShot] temperatura de {tmin:0.0} a {tmax:0.0} °C; Saara-mar {runner.Climate.T[runner.Climate.Grid.LocateLatLon(22.0, 12.0, out _, out _)]:0.0} °C");
                    Set("_paused", true);
                    Set("_layer", DataLayer.Currents);
                    Set("_lightOverride", 2);
                    Face(15f, -15f, 1.3f);
                    _wait = 5;
                    break;
                }
                case 13:
                    Capture(cam, Path.Combine(OutDir(), "relevo_7_correntes_depois.png"));
                    Debug.Log($"[ReliefShot] fim: {_errors} falha(s)");
                    Finish(_errors == 0 ? 0 : 1);
                    return;
            }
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
            Debug.Log("[ReliefShot] " + path);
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
