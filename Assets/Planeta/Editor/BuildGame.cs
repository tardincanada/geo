using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Gera o jogo para Windows (executável), sem abrir o Unity na tela.
    /// Uso: Unity.exe -batchmode -quit -projectPath ... -executeMethod Planeta.BuildGame.Run -logFile build_log.txt
    /// Pasta de saída: variável PLANETA_BUILD_DIR (padrão: Builds/Planeta, dentro do projeto). O executável é Planeta.exe.
    /// O jogo monta a cena sozinho (SimulationController.Boot), então basta uma cena vazia com câmera.
    /// </summary>
    public static class BuildGame
    {
        /// <summary>
        /// Cenários prontos (StreamingAssets/cenarios): grava a impressão digital da física atual (o executável
        /// ignora os prontos de outra física) e avisa quais faltam ou estão velhos. Para refazer todos:
        /// Planeta > Preparar cenários prontos (todos).
        /// </summary>
        static void CheckPresets()
        {
            string dir = SimulationController.PresetsDir;
            Directory.CreateDirectory(dir);
            PhysicsCode.Invalidate();
            string code = PhysicsCode.Current ?? "";
            File.WriteAllText(Path.Combine(dir, PhysicsCode.FileName), code);
            var ok = new System.Collections.Generic.List<string>(); var bad = new System.Collections.Generic.List<string>();
            foreach (var c in BakeScenarios.All)
            {
                var sc = Scenario.FromCode(c);
                string p = SimulationController.PresetPath(sc);
                var h = File.Exists(p) ? SaveData.Read(p, true) : null;
                if (h == null) bad.Add($"{sc.Name} (não existe)");
                else if (h.CodeHash != code) bad.Add($"{sc.Name} (física antiga)");
                else ok.Add(sc.Name);
            }
            if (ok.Count > 0) Debug.Log($"[BuildGame] cenários prontos incluídos: {string.Join(", ", ok)}");
            if (bad.Count > 0)
                Debug.LogWarning($"[BuildGame] SEM cenário pronto válido (o jogo vai calcular o equilíbrio na hora): {string.Join(", ", bad)}. " +
                                 "Refaça com Planeta > Preparar cenários prontos (todos).");
        }

        const string ScenePath = "Assets/Planeta/Build/Planeta.unity";

        [MenuItem("Planeta/Gerar executável (Windows)")]
        public static void Run()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            if (!File.Exists(ScenePath))
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var cam = new GameObject("Main Camera") { tag = "MainCamera" };
                cam.AddComponent<Camera>();
                cam.AddComponent<AudioListener>();
                EditorSceneManager.SaveScene(scene, ScenePath);
            }

            // partidas já calculadas neste PC (equilíbrio do clima) vão junto com o jogo: ele começa pronto
            string cache = Path.Combine(Application.persistentDataPath, "equilibrio");
            string baked = Path.Combine(Application.streamingAssetsPath, "partida");
            if (Directory.Exists(cache))
            {
                Directory.CreateDirectory(baked);
                foreach (var f in Directory.GetFiles(cache, "partida_*.bytes"))
                {
                    File.Copy(f, Path.Combine(baked, Path.GetFileName(f)), true);
                    Debug.Log("[BuildGame] partida incluída: " + Path.GetFileName(f));
                }
            }

            // zonas climáticas do modelo (Terra atual e eras: referência da camada de mudanças), se já calculadas neste PC
            string kDir = Path.Combine(Application.persistentDataPath, "clima");
            if (Directory.Exists(kDir))
                foreach (var f in Directory.GetFiles(kDir, "koppen_*_modelo.bytes"))
                {
                    Directory.CreateDirectory(Path.Combine(Application.streamingAssetsPath, "clima"));
                    File.Copy(f, Path.Combine(Application.streamingAssetsPath, "clima", Path.GetFileName(f)), true);
                    Debug.Log("[BuildGame] zonas de referência incluídas: " + Path.GetFileName(f));
                }

            CheckPresets();

            // VR (OpenXR + controles do Quest), se o pacote estiver instalado; sem óculos o jogo abre no monitor
            var vr = Type.GetType("Planeta.VrSetup, Planeta.VrSetup");
            if (vr != null) vr.GetMethod("Ensure")?.Invoke(null, null);
            else Debug.LogWarning("[BuildGame] pacote OpenXR ausente: executável sem VR");

            string dir = Environment.GetEnvironmentVariable("PLANETA_BUILD_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Directory.GetCurrentDirectory(), "Builds", "Planeta");
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1600;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.runInBackground = true;

            // gera numa pasta nova e só depois troca: escrever por cima de um jogo aberto corrompe os dados
            string final = dir.TrimEnd('\\', '/');
            string tmp = final + ".novo";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            var opts = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(tmp, "Planeta.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(opts);
            var s = report.summary;
            if (s.result == BuildResult.Succeeded)
            {
                try
                {
                    if (Directory.Exists(final)) Directory.Delete(final, true);
                    Directory.Move(tmp, final);
                    opts.locationPathName = Path.Combine(final, "Planeta.exe");
                }
                catch (Exception e)
                {
                    Debug.LogError($"[BuildGame] não deu para trocar a pasta {final} (o jogo está aberto?). O jogo novo ficou em {tmp}. {e.Message}");
                    if (Application.isBatchMode) EditorApplication.Exit(2);
                    return;
                }
            }
            Debug.Log($"[BuildGame] {s.result}: {opts.locationPathName} ({s.totalSize / (1024 * 1024)} MB, {s.totalTime.TotalSeconds:0} s, {s.totalErrors} erros)");
            if (Application.isBatchMode) EditorApplication.Exit(s.result == BuildResult.Succeeded ? 0 : 1);
        }
    }
}
