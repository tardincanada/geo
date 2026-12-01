using System;
using System.Diagnostics;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Teste sem janela da física (oceano + clima), para comparar com os protótipos em Python.
    /// Uso: Unity.exe -batchmode -nographics -projectPath ... -executeMethod Planeta.SimTest.Run -quit -logFile log.txt
    /// Anos simulados: variável de ambiente PLANETA_TEST_YEARS (padrão 2).
    /// Parte do oceano equilibrado (12 anos, calculado e guardado na primeira vez); PLANETA_TEST_COLD=1 parte do repouso.
    /// </summary>
    public static class SimTest
    {
        public static void Run()
        {
            int years = 2;
            int.TryParse(Environment.GetEnvironmentVariable("PLANETA_TEST_YEARS"), out var y);
            if (y > 0) years = y;

            var earth = PlanetData.LoadEarth();
            var climate = new ClimateModel(earth);
            var ocean = new OceanModel(earth);
            ocean.SetObservedWind(NoaaField.Load("noaa_taux"), NoaaField.Load("noaa_tauy"));
            var etopo = NoaaField.LoadInt16Layer("noaa_etopo", 0, out int ew, out int eh);
            ocean.SetHighResElevation(etopo, ew, eh);
            int wetN = 0; foreach (var w in ocean.Wet) if (w) wetN++;
            Log($"vento observado: {ocean.UsingObservedWind}, pontos molhados {wetN}");
            if (Environment.GetEnvironmentVariable("PLANETA_TEST_COLD") != "1")
            {
                // mesmo equilíbrio que o jogo usa (calcula e guarda na primeira vez)
                var swE = Stopwatch.StartNew();
                string cache = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
                SimulationRunner.EquilibrateOcean(ocean, climate, cache, 12);
                Log($"oceano equilibrado em {swE.Elapsed.TotalSeconds:0.0} s (chave {ocean.StateKey():x8}, pasta {cache})");
            }

            int stepsPerYear = (int)(ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            var swO = new Stopwatch(); var swC = new Stopwatch();
            for (int yr = 0; yr < years; yr++)
            {
                for (int s = 0; s < stepsPerYear; s++)
                {
                    double doy = climate.DayOfYear - 25.0;
                    if (doy < 0) doy += ClimateModel.DaysPerYear;
                    climate.SunPosition(doy, out double dec, out _);
                    swO.Start(); ocean.Step((float)(dec * 180.0 / Math.PI), climate.DayOfYear); swO.Stop();
                    for (int r = 0; r < ClimateModel.H; r++)
                    for (int c = 0; c < ClimateModel.W; c++)
                    {
                        int k = (2 * r) * OceanModel.W + 2 * c;
                        climate.OceanU[r * ClimateModel.W + c] = ocean.U[k];
                        climate.OceanV[r * ClimateModel.W + c] = ocean.V[k];
                    }
                    swC.Start(); climate.Step(); swC.Stop();
                }
                climate.UpdateDiagnostics();
                float hMin = float.MaxValue, hMax = float.MinValue, uMax = 0, gulf = 0;
                for (int i = 0; i < ocean.Hd.Length; i++)
                {
                    if (!ocean.Ocean[i]) continue;
                    hMin = Mathf.Min(hMin, ocean.Hd[i]); hMax = Mathf.Max(hMax, ocean.Hd[i]);
                    float sp = Mathf.Sqrt(ocean.U[i] * ocean.U[i] + ocean.V[i] * ocean.V[i]);
                    uMax = Mathf.Max(uMax, sp);
                    int r = i / OceanModel.W, c = i % OceanModel.W;
                    if (r >= 89 - 45 && r < 89 - 30 && c >= 100 && c < 130) gulf = Mathf.Max(gulf, sp);
                }
                bool finite = !float.IsNaN(hMin) && !float.IsInfinity(hMax);
                Log($"ano {yr + 1}: h {hMin:0.0}..{hMax:0.0} m, vel max {uMax:0.000} m/s, Golfo {gulf:0.000} m/s, " +
                    $"T global {climate.GlobalMean(climate.SurfaceT):0.0} C, finito {finite}");
            }
            double perStepO = swO.Elapsed.TotalMilliseconds / (years * stepsPerYear);
            double perStepC = swC.Elapsed.TotalMilliseconds / (years * stepsPerYear);
            Log($"tempo por passo de 1 h: oceano {perStepO:0.00} ms, clima {perStepC:0.00} ms");
            Log($"velocidade máxima estimada: {1000.0 / ((perStepO + perStepC) * 24.0):0.0} dias simulados por segundo");
            Log($"Europa W (50N,0E) {At(climate, 50, 0):0.0} C   Labrador (54N,60W) {At(climate, 54, -60):0.0} C");
            Log("SimTest concluído");
        }

        static float At(ClimateModel m, float lat, float lon)
        {
            int r = Mathf.Clamp((int)((89f - lat) / 2f), 0, ClimateModel.H - 1);
            int c = Mathf.Clamp((int)((lon + 179f) / 2f), 0, ClimateModel.W - 1);
            return m.SurfaceT[r * ClimateModel.W + c];
        }

        static void Log(string s) => UnityEngine.Debug.Log("[SimTest] " + s);
    }
}
