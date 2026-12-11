using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Prepara os cenários prontos que vão dentro do executável: para cada cenário, roda o jogo de verdade (modo Play,
    /// atmosfera na placa) do jeito que um jogador sem cenário pronto rodaria: equilíbrio do oceano e do clima, atmosfera
    /// aquecida e acoplada, e mais alguns anos acoplados (PLANETA_PRESET_ANOS, padrão 3). Grava o estado em
    /// Assets/StreamingAssets/cenarios/&lt;cenário&gt;.plsav e confere em seguida que ele abre na hora (atmosfera sem
    /// aquecer, temperatura igual à gravada).
    ///
    /// Refazer TODOS de uma vez depois de qualquer mudança na física (o jogo ignora os que foram calculados com outra
    /// física e avisa no log; o BuildGame também avisa):
    ///   Menu Planeta > Preparar cenários prontos (todos), ou em lote (SEM -nographics e SEM -quit, sai sozinho):
    ///   Unity.exe -batchmode -projectPath ... -executeMethod Planeta.BakeScenarios.Run -logFile cenarios_log.txt
    /// Variáveis: PLANETA_CENARIOS (lista separada por ";" de terra | invertida | era:id | polo:lat,lon[,s]; padrão: todos
    /// os fixos), PLANETA_PRESET_ANOS (anos acoplados, padrão 3), PLANETA_PAUSA_S (pausa entre cenários, padrão 60),
    /// PLANETA_TESTE_MIN (limite por cenário, padrão 120), PLANETA_SO_CONFERIR=1 (só abre e confere os que existem),
    /// PLANETA_ATM_HORAS (horas de atmosfera por quadro; padrão o do jogo).
    /// </summary>
    [InitializeOnLoad]
    public static class BakeScenarios
    {
        const string Key = "Planeta.BakeScenarios";
        public static readonly string[] All = { "terra", "invertida", "era:pangeia", "era:cretaceo", "era:eoceno", "era:glacial", "era:oceano", "era:terras" };

        enum Stage { Start, WaitCoupled, Run, Verify, VerifyRun, Pause }

        static string[] _list;
        static int _idx;
        static Stage _stage;
        static double _t0, _stageT0, _lastLog;
        static double _coupledDay, _lastYearLogged;
        static float _savedT;
        static double _savedDay;
        static readonly StringBuilder _report = new StringBuilder();
        static int _failures;
        static bool _onlyVerify;

        static BakeScenarios()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        [MenuItem("Planeta/Preparar cenários prontos (todos)")]
        public static void Run()
        {
            Environment.SetEnvironmentVariable("PLANETA_ATMOSPHERE", "1");
            Environment.SetEnvironmentVariable("PLANETA_RELEVO_LIMPO", "1");      // planeta original, sem as edições do relevo deste PC
            Environment.SetEnvironmentVariable("PLANETA_SEM_CENARIO_PRONTO", "1");
            SessionState.SetBool(Key, true);
            EditorApplication.update += Tick;
            EditorApplication.EnterPlaymode();
        }

        static float Env(string name, float def) =>
            float.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        static void Log(string s) => Debug.Log("[Cenarios] " + s);

        static void Tick()
        {
            if (!EditorApplication.isPlaying) return;
            var ctrl = UnityEngine.Object.FindFirstObjectByType<SimulationController>();
            if (ctrl == null || ctrl.ToolRunner == null) return;
            double now = EditorApplication.timeSinceStartup;
            if (_list == null)
            {
                string env = Environment.GetEnvironmentVariable("PLANETA_CENARIOS");
                _list = string.IsNullOrWhiteSpace(env) ? All : env.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                _onlyVerify = Environment.GetEnvironmentVariable("PLANETA_SO_CONFERIR") == "1";
                _idx = 0; _stage = _onlyVerify ? Stage.Verify : Stage.Start; _t0 = _stageT0 = now;
                string code = PhysicsCode.Current;
                Log($"{_list.Length} cenários; física {code}; {(_onlyVerify ? "só conferir" : $"{Env("PLANETA_PRESET_ANOS", 3f)} anos acoplados cada")}; GPU {SystemInfo.graphicsDeviceName}");
                _report.AppendLine($"Cenários prontos · física {code} · {DateTime.Now:yyyy-MM-dd HH:mm}");
                int h = Mathf.RoundToInt(Env("PLANETA_ATM_HORAS", 0f));
                if (h > 0) ctrl.AtmosphereHoursPerFrame = h;
            }
            if (_idx >= _list.Length) { Finish(ctrl); return; }

            string sc = _list[_idx].Trim();
            var runner = ctrl.ToolRunner;
            if (runner.Error != null) { Fail(sc, "erro na simulação: " + runner.Error); return; }
            double limit = 60.0 * Env("PLANETA_TESTE_MIN", 120f);
            if (_stage != Stage.Pause && now - _stageT0 > limit) { Fail(sc, "tempo esgotado"); return; }
            var snap = ctrl.ToolSnapshot;

            if (now - _lastLog > 30 && _stage != Stage.Pause)
            {
                _lastLog = now;
                Log($"{sc} · {_stage} · {now - _stageT0:0} s · " + (ctrl.ToolReady && snap != null
                    ? $"dia {snap.Day:0} · {runner.MeasuredDaysPerSecond:0.0} dias/s · T {snap.GlobalMeanT:0.00} °C · atmosfera {(ctrl.ToolAtmosphereCoupled ? "acoplada" : "não")}"
                    : runner.Status));
            }

            switch (_stage)
            {
                case Stage.Start:
                    Environment.SetEnvironmentVariable("PLANETA_SEM_CENARIO_PRONTO", "1");
                    ctrl.ToolPause(false);
                    if (!ctrl.ToolApplyScenario(sc, true)) { Fail(sc, "cenário desconhecido"); return; }
                    ctrl.ToolSetSpeed(7);
                    _stage = Stage.WaitCoupled; _stageT0 = now;
                    Log($"{sc}: começando (equilíbrio calculado)");
                    break;

                case Stage.WaitCoupled:
                    if (!ctrl.ToolReady || !ctrl.ToolAtmosphereCoupled || snap == null) return;
                    ctrl.ToolSetSpeed(7);
                    _coupledDay = snap.Day; _lastYearLogged = 0;
                    Log($"{sc}: pronto e acoplado em {now - _stageT0:0} s (dia {snap.Day:0}; partida {(string.IsNullOrEmpty(runner.LoadedStartFrom) ? "calculada agora" : runner.LoadedStartFrom)})");
                    _stage = Stage.Run;
                    break;

                case Stage.Run:
                {
                    if (snap == null) return;
                    double years = Env("PLANETA_PRESET_ANOS", 3f);
                    double done = (snap.Day - _coupledDay) / ClimateModel.DaysPerYear;
                    if (Math.Floor(done) > _lastYearLogged)
                    {
                        _lastYearLogged = Math.Floor(done);
                        var c = runner.Climate;
                        Log($"{sc}: ano acoplado {_lastYearLogged:0}: T média do último ano {c.GlobalMean(c.AnnualMean):0.00} °C · gelo N {100 * snap.FrozenN:0}% S {100 * snap.FrozenS:0}% · AMOC {snap.AmocSv:0.0} Sv · zonas {runner.KoppenMonthsReady} meses");
                    }
                    if (done < years) return;
                    string path = SimulationController.PresetPath(ctrl.ToolScenario);
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    var s = ctrl.ToolSave(path, ctrl.ToolScenario.Name, true);
                    if (s == null || !File.Exists(path)) return;   // tenta de novo no próximo quadro (ex.: a simulação não parou)
                    _savedT = s.GlobalT; _savedDay = s.Day;
                    string line = $"{sc}: gravado {Path.GetFileName(path)} ({new FileInfo(path).Length / 1048576.0:0.0} MB, {t.Elapsed.TotalSeconds:0.0} s) · dia {s.Day:0} · T {s.GlobalT:0.00} °C · {now - _stageT0:0} s acoplado";
                    Log(line); _report.AppendLine(line);
                    _stage = Stage.Verify; _stageT0 = now;
                    break;
                }

                case Stage.Verify:
                {
                    // abre como o jogador abriria (com os cenários prontos ligados) e confere que começou na hora
                    Environment.SetEnvironmentVariable("PLANETA_SEM_CENARIO_PRONTO", "0");
                    if (_onlyVerify)
                    {
                        var h = SaveData.Read(SimulationController.PresetPath(Scenario.FromCode(sc) ?? new Scenario()), true);
                        if (h == null) { Fail(sc, "não existe cenário pronto para conferir"); return; }
                        _savedT = h.GlobalT; _savedDay = h.Day;
                    }
                    ctrl.ToolPause(false);
                    if (!ctrl.ToolApplyScenario(sc, true)) { Fail(sc, "cenário desconhecido"); return; }
                    ctrl.ToolSetSpeed(7);
                    _stage = Stage.VerifyRun; _stageT0 = now; _coupledDay = -1;
                    break;
                }

                case Stage.VerifyRun:
                {
                    if (!ctrl.ToolReady || snap == null) return;
                    if (_coupledDay < 0)
                    {
                        if (!ctrl.ToolAtmosphereCoupled) { if (now - _stageT0 > 60) { Fail(sc, "a atmosfera não acoplou em 1 min"); } return; }
                        _coupledDay = snap.Day;
                        bool fromPreset = runner.LoadedSave != null && runner.LoadedSave.IsPreset;
                        string line = $"{sc}: conferência: pronto em {now - _stageT0:0.0} s · partida {(fromPreset ? "do cenário pronto" : "CALCULADA (o pronto não entrou: " + runner.LoadProblem + ")")} · " +
                                      $"atmosfera {(ctrl.AtmosphereFromSave ? "gravada" : "AQUECIDA DO REPOUSO")} · zonas {runner.KoppenMonthsReady} meses · T {snap.GlobalMeanT:0.00} (gravada {_savedT:0.00}) · dia {snap.Day:0} (gravado {_savedDay:0})";
                        Log(line); _report.AppendLine(line);
                        if (!fromPreset || !ctrl.AtmosphereFromSave) _failures++;
                        return;
                    }
                    if (snap.Day - _coupledDay < 30) return;
                    string l2 = $"{sc}: 30 dias depois de abrir: T {snap.GlobalMeanT:0.00} °C · {runner.MeasuredDaysPerSecond:0.0} dias/s";
                    Log(l2); _report.AppendLine(l2);
                    _idx++;
                    _stage = _onlyVerify ? Stage.Verify : Stage.Pause; _stageT0 = now;
                    if (_idx < _list.Length && !_onlyVerify) Log($"pausa de {Env("PLANETA_PAUSA_S", 60f):0} s antes do próximo cenário");
                    break;
                }

                case Stage.Pause:
                    ctrl.ToolPause(true);   // PC esfria entre um cenário e outro
                    if (now - _stageT0 < Env("PLANETA_PAUSA_S", 60f)) return;
                    _stage = Stage.Start; _stageT0 = now;
                    break;
            }
        }

        static void Fail(string sc, string why)
        {
            Debug.LogError($"[Cenarios] {sc}: FALHOU: {why}");
            _report.AppendLine($"{sc}: FALHOU: {why}");
            _failures++;
            _idx++;
            _stage = _onlyVerify ? Stage.Verify : Stage.Pause;
            _stageT0 = EditorApplication.timeSinceStartup;
        }

        static void Finish(SimulationController ctrl)
        {
            try
            {
                Directory.CreateDirectory(SimulationController.PresetsDir);
                File.WriteAllText(Path.Combine(SimulationController.PresetsDir, "relatorio.txt"), _report.ToString());
            }
            catch (Exception) { }
            Log($"fim: {_list.Length - _failures} de {_list.Length} ok em {(EditorApplication.timeSinceStartup - _t0) / 60:0} min");
            SessionState.SetBool(Key, false);
            EditorApplication.update -= Tick;
            AssetDatabase.Refresh();
            EditorApplication.ExitPlaymode();
            if (Application.isBatchMode) EditorApplication.Exit(_failures == 0 ? 0 : 1);
        }
    }
}
