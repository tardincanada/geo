using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Calcula a partida inicial da Terra (oceano + clima equilibrados) e a guarda em
    /// Assets/StreamingAssets/partida, para o jogo começar na hora em qualquer PC.
    /// Só precisa rodar de novo quando a física ou os parâmetros da Terra mudarem.
    /// Menu: Planeta > Preparar partida da Terra; ou em lote:
    /// Unity.exe -batchmode -nographics -projectPath ... -executeMethod Planeta.BakeStart.Run -quit -logFile log.txt
    /// </summary>
    public static class BakeStart
    {
        [MenuItem("Planeta/Preparar partida da Terra")]
        public static void Run()
        {
            var sw = Stopwatch.StartNew();
            var runner = SimulationRunner.ForEarth(PlanetData.LoadEarth(), SimulationController.DefaultSpinupYears);
            runner.CacheDir = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
            string dir = System.IO.Path.Combine(Application.dataPath, "StreamingAssets", "partida");
            runner.PrepareBlocking(dir);
            UnityEngine.Debug.Log($"[BakeStart] partida {runner.StartKey():x8} pronta em {dir} ({sw.Elapsed.TotalSeconds:0} s)");
            AssetDatabase.Refresh();
        }
    }
}
