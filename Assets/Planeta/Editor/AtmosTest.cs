using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Teste da dinâmica da atmosfera na placa de vídeo (forçamento de Held-Suarez, relevo da Terra).
    /// Precisa da GPU, então roda em batchmode SEM -nographics:
    ///   Unity.exe -batchmode -projectPath ... -executeMethod Planeta.AtmosTest.Run -quit -logFile log.txt
    /// PLANETA_ATMOS_DAYS: dias por caso (padrão 400; a média usa a segunda metade).
    /// PLANETA_ATMOS_ROT: 1 (Terra), -1 (rotação invertida) ou "ambos" (padrão).
    /// PLANETA_ATMOS_DT: passo em segundos (padrão 240). PLANETA_ATMOS_FLAT=1: sem relevo.
    /// </summary>
    public static class AtmosTest
    {
        public static void Run()
        {
            try { RunInner(); }
            catch (Exception e) { Log("ERRO: " + e); }
        }

        static void RunInner()
        {
            Log($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}), compute: {SystemInfo.supportsComputeShaders}");
            if (!AtmosphereModel.Supported) { Log("sem compute shaders (rodou com -nographics?)"); return; }
            float days = 400f;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_ATMOS_DAYS"), NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d > 0) days = d;
            string rot = Environment.GetEnvironmentVariable("PLANETA_ATMOS_ROT") ?? "ambos";
            float dt = 240f;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_ATMOS_DT"), NumberStyles.Float, CultureInfo.InvariantCulture, out float dd) && dd > 0) dt = dd;
            bool flat = Environment.GetEnvironmentVariable("PLANETA_ATMOS_FLAT") == "1";

            var earth = PlanetData.LoadEarth();
            var grids = PlanetGrids.Earth(earth);
            if (rot != "-1") Case(grids, +1, days, dt, flat);
            if (rot != "1") Case(grids, -1, days, dt, flat);
        }

        static void Case(PlanetGrids grids, int sign, float days, float dt, bool flat)
        {
            var g = grids.ClimateGrid;
            using var atm = new AtmosphereModel(g, flat ? null : grids.ClimateTerrain);
            atm.OmegaRadS = sign * 7.292e-5; atm.StepSeconds = dt;
            atm.Setup();
            atm.ResetRest();
            atm.ReadBack();
            double mass0 = atm.TotalMass();
            Log($"--- rotação {(sign > 0 ? "normal" : "INVERTIDA")}, {days} dias, passo {dt} s, {g.CellCount} células, {AtmosphereModel.Layers} camadas, relevo {(flat ? "não" : "sim")} ---");

            int L = AtmosphereModel.Layers;
            const int nb = 18;
            var accU = new double[L, nb]; var accV = new double[nb]; var accT = new double[L, nb]; var cntV = new int[nb]; var cntC = new int[nb];
            int samples = 0;
            int stepsPerDay = Mathf.RoundToInt(86400f / dt);
            int total = Mathf.RoundToInt(days * stepsPerDay);
            var sw = Stopwatch.StartNew();
            float maxWind = 0f;
            for (int n = 1; n <= total; n++)
            {
                atm.Step();
                if (n % stepsPerDay != 0) continue;
                int day = n / stepsPerDay;
                atm.ReadBack();
                float vmax = 0f; bool bad = false;
                foreach (var v in atm.Vel) { float m = v.magnitude; if (float.IsNaN(m) || float.IsInfinity(m)) bad = true; else if (m > vmax) vmax = m; }
                if (bad) { Log($"EXPLODIU no dia {day}"); return; }
                maxWind = Mathf.Max(maxWind, vmax);
                if (day % 20 == 0)
                {
                    float pmin = float.MaxValue, pmax = 0f;
                    foreach (var p in atm.Ps) { pmin = Mathf.Min(pmin, p); pmax = Mathf.Max(pmax, p); }
                    Log($"dia {day,4}: vento máx {vmax,5:0.0} m/s, ps {pmin / 100f:0} a {pmax / 100f:0} hPa, massa {(atm.TotalMass() / mass0 - 1) * 100:+0.0000;-0.0000}%, " +
                        $"{sw.Elapsed.TotalSeconds / day * 365:0} s por ano simulado");
                }
                if (day > days / 2)
                {
                    samples++;
                    for (int v = 0; v < atm.NV; v++)
                    {
                        int b = Band(g.VLat[v]);
                        for (int k = 0; k < L; k++) { atm.WindEN(k, v, out float e, out float no); accU[k, b] += e; if (k == L - 1) accV[b] += no; }
                        cntV[b]++;
                    }
                    for (int c = 0; c < atm.NC; c++)
                    {
                        int b = Band(g.Lat[c]);
                        for (int k = 0; k < L; k++) accT[k, b] += atm.Temperature(k, c);
                        cntC[b]++;
                    }
                }
            }
            Log($"tempo: {sw.Elapsed.TotalSeconds:0.0} s para {days} dias ({sw.Elapsed.TotalSeconds / days * 365:0} s por ano); vento máximo {maxWind:0.0} m/s");

            var sb = new StringBuilder();
            sb.AppendLine("média zonal do vento leste (m/s), segunda metade. Colunas: camadas de cima (sigma 0,025) ao chão (0,95); v norte no chão");
            sb.Append("  lat ");
            for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
            sb.AppendLine("   v_chão   T_chão  T_200hPa");
            for (int b = 0; b < nb; b++)
            {
                sb.Append($"{-85 + 10 * b,+5} ");
                for (int k = 0; k < L; k++) sb.Append($"{accU[k, b] / Math.Max(1, cntV[b]),7:0.0}");
                sb.Append($"  {accV[b] / Math.Max(1, cntV[b]),7:0.00}  {accT[L - 1, b] / Math.Max(1, cntC[b]) - 273.15,7:0.0}  {accT[2, b] / Math.Max(1, cntC[b]) - 273.15,7:0.0}");
                sb.AppendLine();
            }
            Log(sb.ToString());
            Log("esperado (Held-Suarez, rotação normal): jatos de oeste de ~30 m/s perto de 45° em cima, ventos de leste no chão nos trópicos, " +
                "v_chão rumo ao equador nos trópicos. Com a rotação invertida os ventos leste/oeste trocam de sinal.");
        }

        static int Band(float lat) => Mathf.Clamp((int)((lat + 90f) / 10f), 0, 17);

        static void Log(string s) => UnityEngine.Debug.Log("[AtmosTest] " + s);
    }
}
