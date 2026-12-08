using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Teste das partidas salvas (aba Partidas), no jogo de verdade (modo Play, atmosfera na placa):
    ///  1. abre a Terra pelo cenário pronto, roda 10 dias e salva como o botão "Salvar partida" (nome automático);
    ///  2. roda mais 20 dias (referência) e faz o salvamento automático de quando o jogo fecha;
    ///  3. troca para outro cenário (rotação invertida) e roda 5 dias;
    ///  4. abre a partida salva: confere que entrou dela (cenário, dia, atmosfera gravada, temperatura) e roda 20 dias,
    ///     comparando com a referência do passo 2 (mesmo caminho, deve dar quase igual);
    ///  5. abre o salvamento automático;
    ///  6. lista da aba, arquivo estragado (aparece na lista e não derruba o jogo ao abrir), apagar.
    /// O automatico.plsav que já existia no PC é guardado antes e devolvido no fim.
    /// Em lote (SEM -nographics e SEM -quit, sai sozinho):
    ///   Unity.exe -batchmode -projectPath ... -executeMethod Planeta.SaveGameTest.Run -logFile partidas_log.txt
    /// Relatório em partidas_teste.txt (raiz do projeto). Código de saída 0 se tudo passou.
    /// </summary>
    [InitializeOnLoad]
    public static class SaveGameTest
    {
        const string Key = "Planeta.SaveGameTest";
        enum Stage { Init, WaitStart, Run10, Save, RunRef, Other, OtherRun, Load, LoadRun, LoadAuto, Listing, Done }

        static Stage _stage;
        static double _t0, _stageT0, _lastLog, _dayMark;
        static SaveData _save, _auto;
        static double _refDay; static float _refT;
        static string _autoBackup;
        static readonly StringBuilder _report = new StringBuilder();
        static int _fail;

        static SaveGameTest()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        [MenuItem("Planeta/Testar partidas salvas")]
        public static void Run()
        {
            Environment.SetEnvironmentVariable("PLANETA_ATMOSPHERE", "1");
            Environment.SetEnvironmentVariable("PLANETA_RELEVO_LIMPO", "1");
            Environment.SetEnvironmentVariable("PLANETA_SEM_CENARIO_PRONTO", "0");
            SessionState.SetBool(Key, true);
            EditorApplication.update += Tick;
            EditorApplication.EnterPlaymode();
        }

        static void Log(string s) { Debug.Log("[Partidas] " + s); }
        static void Line(string s) { Log(s); _report.AppendLine(s); }
        static void Check(bool ok, string what)
        {
            string s = (ok ? "ok    " : "FALHOU ") + what;
            if (!ok) { _fail++; Debug.LogError("[Partidas] " + s); } else Log(s);
            _report.AppendLine(s);
        }

        static void Next(Stage s) { _stage = s; _stageT0 = EditorApplication.timeSinceStartup; }

        static void Tick()
        {
            if (!EditorApplication.isPlaying) return;
            var ctrl = UnityEngine.Object.FindFirstObjectByType<SimulationController>();
            if (ctrl == null || ctrl.ToolRunner == null) return;
            var runner = ctrl.ToolRunner;
            var snap = ctrl.ToolSnapshot;
            double now = EditorApplication.timeSinceStartup;
            bool ready = ctrl.ToolReady && ctrl.ToolAtmosphereCoupled && snap != null;

            if (_stage != Stage.Init && _stage != Stage.Done)
            {
                if (runner.Error != null) { Check(false, "erro na simulação: " + runner.Error); Finish(); return; }
                if (now - _stageT0 > 15 * 60) { Check(false, $"tempo esgotado na etapa {_stage}"); Finish(); return; }
                if (now - _lastLog > 30)
                {
                    _lastLog = now;
                    Log($"{_stage} · {now - _stageT0:0} s · " + (snap != null ? $"dia {snap.Day:0.0} · T {snap.GlobalMeanT:0.00} °C · {runner.MeasuredDaysPerSecond:0.0} dias/s" : runner.Status));
                }
            }

            if (snap == null && _stage != Stage.Init) return;

            switch (_stage)
            {
                case Stage.Init:
                    _t0 = now;
                    _report.AppendLine($"Teste das partidas salvas · física {PhysicsCode.Current} · {DateTime.Now:yyyy-MM-dd HH:mm}");
                    _report.AppendLine($"pasta das partidas: {SimulationController.ToolSavesDir}");
                    // guarda o salvamento automático verdadeiro do jogador
                    string ap = SimulationController.ToolAutoSavePath;
                    if (File.Exists(ap)) { _autoBackup = ap + ".antes_do_teste"; File.Copy(ap, _autoBackup, true); }
                    ctrl.ToolPause(false);
                    ctrl.ToolApplyScenario("terra", true);
                    ctrl.ToolSetSpeed(7);
                    Next(Stage.WaitStart);
                    break;

                case Stage.WaitStart:
                    if (!ready) return;
                    Check(runner.LoadedSave != null && runner.LoadedSave.IsPreset, $"Terra abriu do cenário pronto em {now - _stageT0:0.0} s (atmosfera {(ctrl.AtmosphereFromSave ? "gravada" : "aquecida")})");
                    _dayMark = snap.Day;
                    Next(Stage.Run10);
                    break;

                case Stage.Run10:
                    if (snap.Day - _dayMark < 10) return;
                    Next(Stage.Save);
                    break;

                case Stage.Save:
                {
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    var s = ctrl.ToolSaveNew();
                    if (s == null) return;   // simulação não parou neste quadro: tenta de novo
                    bool exists = File.Exists(s.Path ?? "");
                    Check(exists, $"salvar partida: \"{s.Name}\" · {(exists ? new FileInfo(s.Path).Length / 1048576.0 : 0):0.0} MB · {t.Elapsed.TotalSeconds:0.0} s · dia {s.Day:0.0} · T {s.GlobalT:0.00} °C");
                    var back = exists ? SaveData.Read(s.Path) : null;
                    Check(back != null, "o arquivo salvo é lido de volta");
                    if (back != null)
                    {
                        foreach (var sec in new[] { "clima", "oceano", "zonas", "atmosfera", "controle" })
                            Check(back.Has(sec), $"seção {sec} gravada");
                        Check(!back.IsPreset && back.ScenarioCode == "terra" && Math.Abs(back.Day - s.Day) < 1e-6, $"cabeçalho: cenário {back.ScenarioCode}, dia {back.Day:0.0}, física {back.CodeHash}");
                    }
                    _save = back ?? s;
                    _dayMark = snap.Day;
                    Next(Stage.RunRef);
                    break;
                }

                case Stage.RunRef:
                    if (snap.Day - _save.Day < 20) return;
                    _refDay = snap.Day; _refT = snap.GlobalMeanT;
                    Line($"referência: dia {_refDay:0.0} · T {_refT:0.00} °C (20 dias depois de salvar)");
                    _auto = ctrl.ToolAutoSave();
                    if (_auto == null) return;
                    Check(File.Exists(SimulationController.ToolAutoSavePath), $"salvamento automático: \"{_auto.Name}\" · dia {_auto.Day:0.0}");
                    ctrl.ToolApplyScenario("invertida", true);
                    ctrl.ToolSetSpeed(7);
                    Next(Stage.Other);
                    break;

                case Stage.Other:
                    if (!ready || runner.LoadedSave == null || !runner.LoadedSave.Path.EndsWith("invertida" + SaveData.Extension)) return;
                    Line($"outro cenário aberto (rotação invertida) em {now - _stageT0:0.0} s");
                    _dayMark = snap.Day;
                    Next(Stage.OtherRun);
                    break;

                case Stage.OtherRun:
                    if (snap.Day - _dayMark < 5) return;
                    ctrl.ToolLoad(_save.Path);
                    ctrl.ToolSetSpeed(7);
                    Next(Stage.Load);
                    break;

                case Stage.Load:
                {
                    if (!ready || runner.LoadedSave == null || runner.LoadedSave.Path != _save.Path) return;
                    Check(true, $"abrir partida: pronta em {now - _stageT0:0.0} s · mensagem \"{ctrl.ToolSaveMessage}\"");
                    Check(ctrl.ToolScenario.Code == "terra", $"cenário da partida: {ctrl.ToolScenario.Code}");
                    Check(Math.Abs(snap.Day - _save.Day) < 1.0, $"dia ao abrir {snap.Day:0.00} (gravado {_save.Day:0.00})");
                    Check(ctrl.AtmosphereFromSave, "atmosfera veio da partida (sem aquecer)");
                    Check(Math.Abs(snap.GlobalMeanT - _save.GlobalT) < 1.0f, $"T ao abrir {snap.GlobalMeanT:0.00} °C (gravada {_save.GlobalT:0.00})");
                    Next(Stage.LoadRun);
                    break;
                }

                case Stage.LoadRun:
                    if (snap.Day < _refDay) return;
                    float d = snap.GlobalMeanT - _refT;
                    Check(Math.Abs(d) < 0.3f, $"20 dias depois de abrir: dia {snap.Day:0.0} · T {snap.GlobalMeanT:0.00} °C · referência {_refT:0.00} (diferença {d:+0.00;-0.00})");
                    ctrl.ToolLoad(SimulationController.ToolAutoSavePath);
                    ctrl.ToolSetSpeed(7);
                    Next(Stage.LoadAuto);
                    break;

                case Stage.LoadAuto:
                    if (!ready || runner.LoadedSave == null || runner.LoadedSave.Path != SimulationController.ToolAutoSavePath) return;
                    Check(Math.Abs(snap.Day - _auto.Day) < 1.0 && ctrl.AtmosphereFromSave,
                        $"abrir o salvamento automático: pronta em {now - _stageT0:0.0} s · dia {snap.Day:0.0} (gravado {_auto.Day:0.0}) · atmosfera {(ctrl.AtmosphereFromSave ? "gravada" : "AQUECIDA")}");
                    Next(Stage.Listing);
                    break;

                case Stage.Listing:
                {
                    string dir = SimulationController.ToolSavesDir;
                    string junk = Path.Combine(dir, "teste_estragado" + SaveData.Extension);
                    File.WriteAllBytes(junk, Encoding.ASCII.GetBytes("isto nao e uma partida"));
                    var list = ctrl.ToolListSaves();
                    Check(list.Exists(x => x.Path == _save.Path), $"lista da aba Partidas mostra a partida salva ({list.Count} itens)");
                    Check(list.Exists(x => x.Path == SimulationController.ToolAutoSavePath), "lista mostra o salvamento automático");
                    Check(list.Exists(x => x.Path == junk), "lista mostra o arquivo estragado (como item ilegível)");
                    ctrl.ToolLoad(junk);
                    Check(ctrl.ToolReady && runner.LoadedSave != null && runner.LoadedSave.Path == SimulationController.ToolAutoSavePath,
                        $"abrir arquivo estragado não troca a partida · mensagem \"{ctrl.ToolSaveMessage}\"");
                    Check(ctrl.ToolDelete(_save.Path) && !File.Exists(_save.Path), "apagar a partida salva");
                    Check(ctrl.ToolDelete(junk) && !File.Exists(junk), "apagar o arquivo estragado");
                    list = ctrl.ToolListSaves();
                    Check(!list.Exists(x => x.Path == _save.Path || x.Path == junk), $"lista depois de apagar ({list.Count} itens)");
                    Finish();
                    break;
                }
            }
        }

        static void Finish()
        {
            _stage = Stage.Done;
            try
            {
                string ap = SimulationController.ToolAutoSavePath;
                if (_autoBackup != null && File.Exists(_autoBackup)) { File.Copy(_autoBackup, ap, true); File.Delete(_autoBackup); _report.AppendLine("salvamento automático do jogador devolvido"); }
                else if (File.Exists(ap)) { File.Delete(ap); _report.AppendLine("salvamento automático do teste apagado (não havia um antes)"); }
            }
            catch (Exception e) { _report.AppendLine("não deu para devolver o salvamento automático: " + e.Message); }
            Line($"fim: {(_fail == 0 ? "tudo ok" : _fail + " falha(s)")} em {(EditorApplication.timeSinceStartup - _t0) / 60:0.0} min");
            try { File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "partidas_teste.txt"), _report.ToString()); } catch (Exception) { }
            SessionState.SetBool(Key, false);
            EditorApplication.update -= Tick;
            EditorApplication.ExitPlaymode();
            if (Application.isBatchMode) EditorApplication.Exit(_fail == 0 ? 0 : 1);
        }
    }
}
