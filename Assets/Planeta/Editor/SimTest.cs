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

            var swSetup = Stopwatch.StartNew();
            var earth = PlanetData.LoadEarth();
            var grids = PlanetGrids.Earth(earth);
            Log($"malhas: clima {grids.ClimateGrid.CellCount} células, oceano {grids.OceanGrid.CellCount} células e {grids.OceanGrid.VertexCount} vértices; " +
                $"relevo fino {grids.HiW}x{grids.HiH}; montagem {swSetup.Elapsed.TotalSeconds:0.0} s");
            var climate = new ClimateModel(grids.ClimateGrid, grids.ClimateTerrain);
            var ocean = new OceanModel(grids.OceanGrid, grids.OceanTerrain);
            ocean.SetObservedWind(NoaaField.Load("noaa_taux"), NoaaField.Load("noaa_tauy"));
            var swWet = Stopwatch.StartNew();
            ocean.SetHighResElevation(grids.HiResSurface, grids.HiW, grids.HiH);
            ocean.SetSaltData(NoaaField.Load("noaa_evap"), NoaaField.Load("noaa_precip"), NoaaField.Load("noaa_woa_salt"));
            SimulationRunner.CoupleOceanToClimate(ocean, climate, grids);
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_DEEP_SIGMA"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ds)) ocean.DeepSigma = ds;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_STRAIT_SPEED"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ss)) ocean.StraitSpeed = ss;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_H_DIFF"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float hd)) ocean.HDiff = hd;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_SINK_MAX"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sm)) ocean.SinkMax = sm;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_TAU_H"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float th)) ocean.TauHYears = th;
            if (Environment.GetEnvironmentVariable("PLANETA_UPWELL") == "0") ocean.UniformUpwelling = false;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_SALT_RESTORE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sry)) ocean.SaltRestoreYears = sry;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_BASIN_SILL"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float bsl)) { climate.BasinSillM = bsl; climate.ResetBasins(); }
            if (Environment.GetEnvironmentVariable("PLANETA_MOM_ADV") == "1") ocean.MomentumAdvection = true;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_VISC"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vsc)) ocean.Visc = vsc;
            if (Environment.GetEnvironmentVariable("PLANETA_NONLIN") == "1") ocean.NonlinearContinuity = true;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_CONV_DOME"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cdm)) ocean.ConvDomeM = cdm;
            Log($"convecção só com termoclina levantada: {ocean.ConvDomeM} m");
            Log($"continuidade não linear: {ocean.NonlinearContinuity}");
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_SALT_MIN_THICK"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float smt)) ocean.MinThickForSalt = smt;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_WIND"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float wu)) climate.WindSpeed = wu;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_OHT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float oht)) climate.OceanHeatFactor = oht;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_EKMAN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ekf)) climate.UpwellFactor = ekf;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_EKMAN_T"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ekt)) climate.UpwellT = ekt;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_EKMAN_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ekb)) climate.UpwellScaleM = ekb;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_INVERSION"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float inv)) climate.InversionDecoupling = inv;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_SURF_INV"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sinv)) climate.SurfaceInversionK = sinv;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_INV_SUN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float isun)) climate.InversionSunWm2 = isun;
            if (Environment.GetEnvironmentVariable("PLANETA_ADV_CONS") == "1") climate.ConservativeAdvection = true;
            if (Environment.GetEnvironmentVariable("PLANETA_EK_SPLIT") == "1") climate.EkmanHeatSplit = true;
            if (Environment.GetEnvironmentVariable("PLANETA_EDGE_FLUX") == "1") climate.UseEdgeFlux = true;
            if (Environment.GetEnvironmentVariable("PLANETA_MLD") == "1") climate.SeasonalMixedLayer = true;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_MLD_MIN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mldm)) climate.MldMinFrac = mldm;
            if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_COAST"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float coast)) climate.CoastDiffFactor = coast;
            Log($"difusão terra-mar x{climate.CoastDiffFactor}");
            Log($"inversão: sol que a desfaz {climate.InversionSunWm2} W/m²");
            Log($"inversão: isolamento nas arestas {climate.InversionDecoupling}, ar junto ao chão até {climate.SurfaceInversionK} K mais frio");
            Log($"subida de Ekman no calor x{climate.UpwellFactor}, água de baixo {climate.UpwellT} C, escala da termoclina {climate.UpwellScaleM} m");
            if (Environment.GetEnvironmentVariable("PLANETA_OBS_START") != "0")
                Log($"partida observada (janeiro NOAA): {SimulationRunner.UseObservedStart(climate)}");
            else Log("partida inventada (curva por latitude, sem gelo)");
            climate.ResetTemperature();
            Log($"T global na partida {climate.GlobalMean(climate.T):0.0} C");
            var map = new int[climate.Count];
            for (int c = 0; c < climate.Count; c++) map[c] = grids.ClimateGrid.CenterVertexIn(grids.OceanGrid, c);
            Log($"vento dominante {climate.WindSpeed} m/s, calor das correntes x{climate.OceanHeatFactor}, TauH {ocean.TauHYears} anos, subida uniforme {ocean.UniformUpwelling}, HDiff {ocean.HDiff} m²/s, SinkMax {ocean.SinkMax}, DeepSigma {ocean.DeepSigma}, StraitSpeed {ocean.StraitSpeed}, dados de sal: {ocean.HasSaltData}");
            Log($"rios: {ocean.RiverTotalSv:0.00} Sv no total (Terra ~1,2), {ocean.RiverArcticSv:0.000} Sv ao norte de 65N (Terra ~0,1)");
            Log($"estreitos achados: {ocean.StraitCount}");
            int wetN = 0; foreach (var w in ocean.Wet) if (w) wetN++;
            int oceanN = 0; foreach (var o in ocean.Ocean) if (o) oceanN++;
            Log($"vento observado: {ocean.UsingObservedWind}, células de oceano {oceanN}, vértices molhados {wetN}, estreitos em {swWet.Elapsed.TotalSeconds:0.0} s");

            // mapa das bacias em volta do estreito de Bering (uma letra por bacia, '.' = terra)
            {
                var ids = new System.Collections.Generic.Dictionary<int, char>();
                for (float la = 68f; la >= 62.5f; la -= 0.5f)
                {
                    var row = new System.Text.StringBuilder();
                    for (float lo = -176f; lo <= -160f; lo += 0.5f)
                    {
                        int c = ocean.Grid.LocateLatLon(la, lo, out _, out _);
                        int b = ocean.BasinOf(c);
                        if (b < 0) { row.Append('.'); continue; }
                        if (!ids.TryGetValue(b, out char ch)) ids[b] = ch = (char)('A' + ids.Count % 26);
                        row.Append(ch);
                    }
                    Log($"  Bering {la,5:0.0}N  {row}");
                }
                Log("  (colunas de 176W a 160W, a cada 0,5 grau)");
            }
            Log("passagens (true = a água passa): " +
                $"Panamá {Connected(ocean, 15.5, -75.5, 4.5, -85.5, -2, 25, -100, -65)}, " +
                $"Suez {Connected(ocean, 33.5, 30.5, 25.5, 35.5, 20, 40, 20, 45)}, " +
                $"Malásia {Connected(ocean, 6.0, 95.5, 5.5, 105.5, -2, 15, 92, 110)}, " +
                $"Gibraltar {Connected(ocean, 36.5, -10.5, 37.5, 4.0, 30, 45, -15, 8)}, " +
                $"Bering {Connected(ocean, 60.0, -178.0, 70.0, -166.0, 55, 75, -195, -155)}, " +
                $"Drake {Connected(ocean, -58, -75, -58, -50, -66, -50, -85, -40)}");

            if (Environment.GetEnvironmentVariable("PLANETA_TEST_COLD") != "1")
            {
                // mesmo equilíbrio que o jogo usa (calcula e guarda na primeira vez)
                var swE = Stopwatch.StartNew();
                string cache = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
                int eqYears = 10;
                int.TryParse(Environment.GetEnvironmentVariable("PLANETA_EQ_YEARS"), out var ey);
                if (ey > 0) eqYears = ey;
                SimulationRunner.EquilibrateOcean(ocean, climate, map, cache, eqYears,
                    p => { Log($"  equilibrando {p}% (dia {climate.Day:0}): AMOC {ocean.NorthwardTransportSv(26.5f, -82f, -12f):0.0} Sv, afunda N {ocean.SinkNorthSv:0.0} S {ocean.SinkSouthSv:0.0} Sv, T global {climate.GlobalMean(climate.T):0.00} C, mar {SeaMean(climate):0.00} C, gelo N {IceArea(climate, true):0.0} S {IceArea(climate, false):0.0} Mkm²"); });
                Log($"oceano equilibrado em {swE.Elapsed.TotalSeconds:0.0} s (chave {ocean.StateKey():x8}, pasta {cache})");
                // como no jogo: o clima recomeça e se ajusta 4 anos com as correntes paradas no estado equilibrado
                // (assim o resultado é o mesmo vindo do cache ou calculado agora)
                climate.ResetTemperature();
                SimulationRunner.SampleOcean(ocean, climate, map);
                int warm = (int)(SimulationController.DefaultSpinupYears * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
                for (int s = 0; s < warm; s++) climate.Step();
                Log($"clima ajustado {SimulationController.DefaultSpinupYears} anos: T global {climate.GlobalMean(climate.T):0.0} C");
            }

            int stepsPerYear = (int)(ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            var swO = new Stopwatch(); var swC = new Stopwatch();
            // janeiro e julho em cidades (Terra, médias 1991-2020 aproximadas)
            var cities = new (string name, float lat, float lon, float jan, float jul)[]
            {
                ("Reykjavik", 64.1f, -21.9f, -0.5f, 11.5f), ("Islândia centro", 64.9f, -18.6f, -6f, 8f), ("Bergen", 60.4f, 5.3f, 1.5f, 15f),
                ("Londres", 51.5f, -0.1f, 5.5f, 19f), ("Moscou", 55.8f, 37.6f, -6.5f, 19f), ("Yakutsk", 62.0f, 129.7f, -38f, 19.5f),
                ("Winnipeg", 49.9f, -97.1f, -16f, 20f), ("Labrador (Goose Bay)", 53.3f, -60.4f, -17f, 16f), ("Vancouver", 49.3f, -123.1f, 4f, 18f),
                ("Ontário norte (Moosonee)", 51.3f, -80.6f, -20f, 15.5f), ("Thunder Bay", 48.4f, -89.2f, -14.5f, 17.5f), ("Fairbanks", 64.8f, -147.7f, -22f, 17f),
                ("Baía de Hudson (centro)", 60f, -86f, -26f, 8f),
            };
            var janSum = new double[cities.Length]; var julSum = new double[cities.Length]; int janN = 0, julN = 0;
            // balanço de calor por termo em pontos do Atlântico Norte e da Baía de Hudson (W/m², DJF / JJA / ano)
            var probes = new (string name, float lat, float lon)[]
            {
                ("Baía de Hudson", 60f, -86f), ("Mar do Labrador", 57f, -55f), ("Baía de Baffin", 68f, -62f), ("Irminger", 63f, -25f),
                ("Atlântico N 45N30W", 45f, -30f), ("Mar da Noruega", 68f, 5f), ("Corrente do Golfo", 38f, -65f),
                ("Mediterrâneo oeste 39N5E", 39f, 5f), ("Mar Jônico 36N18E", 36f, 18f), ("Levante 34N28E", 34f, 28f),
            };
            climate.RecordTerms = true;
            var pc = new int[probes.Length];
            for (int k = 0; k < probes.Length; k++) pc[k] = climate.Grid.LocateLatLon(probes[k].lat, probes[k].lon, out _, out _);
            var pSum = new double[probes.Length, 3, 9]; var pN = new int[3];
            // médias anuais: transporte do Atlântico inteiro por latitude e afundamento por região
            var trLat = new float[] { -30f, -10f, 10f, 26.5f, 35f, 45f, 55f, 65f };
            var trSum = new double[trLat.Length + 3]; int trN = 0;
            var sinkBoxes = new (string name, float la0, float la1, float lo0, float lo1)[]
            {
                ("Labrador", 50f, 66f, -66f, -45f), ("Irminger/Islândia", 55f, 68f, -45f, -13f), ("Nórdicos", 62f, 80f, -13f, 25f),
                ("Ártico", 80f, 90f, -180f, 180f), ("Mediterrâneo", 30f, 46f, -6f, 37f), ("Mar Vermelho", 12f, 30f, 32f, 44f),
                ("Costa leste EUA", 30f, 45f, -80f, -60f), ("Atlântico N 35-50N", 35f, 50f, -80f, -6f),
            };
            var sinkSum = new double[sinkBoxes.Length + 1];
            // por célula (35-50N, 80-6W): afundamento, T do mar, sal, densidade e termoclina médios do ano, para achar a causa
            var cSink = new double[ocean.Cells]; var cT = new double[ocean.Cells]; var cS = new double[ocean.Cells]; var cSig = new double[ocean.Cells]; var cHd = new double[ocean.Cells];
            var cTmin = new float[ocean.Cells];
            for (int yr = 0; yr < years; yr++)
            {
                Array.Clear(pSum, 0, pSum.Length); Array.Clear(pN, 0, 3);
                Array.Clear(trSum, 0, trSum.Length); Array.Clear(sinkSum, 0, sinkSum.Length); trN = 0;
                Array.Clear(cSink, 0, cSink.Length); Array.Clear(cT, 0, cT.Length); Array.Clear(cS, 0, cS.Length); Array.Clear(cSig, 0, cSig.Length); Array.Clear(cHd, 0, cHd.Length);
                for (int c = 0; c < cTmin.Length; c++) cTmin[c] = 99f;
                Array.Clear(janSum, 0, janSum.Length); Array.Clear(julSum, 0, julSum.Length); janN = julN = 0;
                double iceNmax = 0, iceNmin = 1e9, iceSmax = 0, iceSmin = 1e9; float drakeSep = 0;
                for (int s = 0; s < stepsPerYear; s++)
                {
                    if (s % 24 == 12)
                    {
                        // área de gelo marinho por hemisfério (milhões de km²), máximos e mínimos do ano
                        climate.UpdateDiagnostics();
                        double iceN = 0, iceS = 0, R2 = 6.371e6 * 6.371e6 / 1e12;
                        for (int c = 0; c < climate.Count; c++)
                        {
                            if (!climate.IsOcean(c)) continue;
                            double a = climate.IceSea[c] * climate.Grid.Area[c] * R2;
                            if (climate.Grid.Lat[c] >= 0) iceN += a; else iceS += a;
                        }
                        iceNmax = Math.Max(iceNmax, iceN); iceNmin = Math.Min(iceNmin, iceN);
                        iceSmax = Math.Max(iceSmax, iceS); iceSmin = Math.Min(iceSmin, iceS);
                        {
                            // Atlântico de costa a costa (o cálculo só conta água; terra fora)
                            for (int q = 0; q < trLat.Length; q++) trSum[q] += ocean.NorthwardTransportSv(trLat[q], -100f, 20f);
                            trSum[trLat.Length] += ocean.NorthwardTransportSv(27f, -81f, -78f);
                            trSum[trLat.Length + 1] += ocean.NorthwardTransportSv(27f, -81f, -70f);
                            trSum[trLat.Length + 2] += ocean.NorthwardTransportSv(45f, -40f, -5f);
                            double R2s = ocean.RadiusM * ocean.RadiusM / 1e6;
                            for (int c = 0; c < ocean.Cells; c++)
                            {
                                if (ocean.Ocean[c] && ocean.Grid.Lat[c] >= 35f && ocean.Grid.Lat[c] < 50f && ocean.Grid.Lon[c] >= -80f && ocean.Grid.Lon[c] < -6f)
                                {
                                    float tc = ocean.ClimateT != null ? Math.Max(-1.8f, ocean.ClimateT[ocean.ClimateCell[c]]) : 10f;
                                    cSink[c] += ocean.Sink[c] * ocean.Grid.Area[c] * R2s; cT[c] += tc; cS[c] += ocean.S[c]; cSig[c] += ocean.Sigma[c]; cHd[c] += ocean.Hd[c];
                                    if (tc < cTmin[c]) cTmin[c] = tc;
                                }
                                if (!ocean.Ocean[c] || ocean.Sink[c] <= 0f) continue;
                                double sv = ocean.Sink[c] * ocean.Grid.Area[c] * R2s;
                                float la = ocean.Grid.Lat[c], lo = ocean.Grid.Lon[c];
                                int box = sinkBoxes.Length;
                                for (int q = 0; q < sinkBoxes.Length; q++)
                                    if (la >= sinkBoxes[q].la0 && la < sinkBoxes[q].la1 && lo >= sinkBoxes[q].lo0 && lo < sinkBoxes[q].lo1) { box = q; break; }
                                if (la > 0f) sinkSum[box] += sv;
                            }
                            trN++;
                        }
                        {
                            double dq = climate.DayOfYear;
                            int season = (dq < 59 || dq >= 334) ? 0 : (dq >= 152 && dq < 244) ? 1 : -1;
                            for (int q = 0; q < 2; q++)
                            {
                                int b = q == 0 ? 2 : season;
                                if (b < 0) continue;
                                pN[b]++;
                                for (int k = 0; k < probes.Length; k++)
                                {
                                    int c = pc[k];
                                    OceanModel.SampleVelocity(ocean.Grid, ocean.VelX, ocean.VelY, ocean.VelZ, probes[k].lat, probes[k].lon, out float ue, out float vn);
                                    pSum[k, b, 0] += climate.QRad[c]; pSum[k, b, 1] += climate.QDiff[c]; pSum[k, b, 2] += climate.QAir[c];
                                    pSum[k, b, 3] += climate.QCurr[c]; pSum[k, b, 4] += climate.QUp[c];
                                    pSum[k, b, 5] += climate.T[c]; pSum[k, b, 6] += climate.IceSea[c]; pSum[k, b, 7] += ue; pSum[k, b, 8] += vn;
                                }
                            }
                        }
                        double dd = climate.DayOfYear;
                        if (dd >= 244 && dd < 274) drakeSep = Math.Max(drakeSep, climate.At(climate.IceSea, -58f, -65f));
                        double d = climate.DayOfYear;
                        bool jan = d < 31, jul = d >= 181 && d < 212;
                        if (jan || jul)
                        {
                            climate.UpdateDiagnostics();
                            for (int k = 0; k < cities.Length; k++)
                            {
                                float v = climate.At(climate.SurfaceT, cities[k].lat, cities[k].lon);
                                if (jan) janSum[k] += v; else julSum[k] += v;
                            }
                            if (jan) janN++; else julN++;
                        }
                    }
                    double doy = climate.DayOfYear - 25.0;
                    if (doy < 0) doy += ClimateModel.DaysPerYear;
                    climate.SunPosition(doy, out double dec, out _);
                    swO.Start(); ocean.Step((float)(dec * 180.0 / Math.PI), climate.DayOfYear); swO.Stop();
                    SimulationRunner.SampleOcean(ocean, climate, map);
                    swC.Start(); climate.Step(); swC.Stop();
                }
                climate.UpdateDiagnostics();
                float hMin = float.MaxValue, hMax = float.MinValue, uMax = 0, gulf = 0;
                var g = ocean.Grid;
                for (int i = 0; i < ocean.Cells; i++)
                {
                    if (!ocean.Ocean[i]) continue;
                    hMin = Mathf.Min(hMin, ocean.Hd[i]); hMax = Mathf.Max(hMax, ocean.Hd[i]);
                }
                for (int v = 0; v < ocean.Verts; v++)
                {
                    float sp = Mathf.Sqrt(ocean.VelX[v] * ocean.VelX[v] + ocean.VelY[v] * ocean.VelY[v] + ocean.VelZ[v] * ocean.VelZ[v]);
                    uMax = Mathf.Max(uMax, sp);
                    if (g.VLat[v] >= 30 && g.VLat[v] < 45 && g.VLon[v] >= -80 && g.VLon[v] < -50) gulf = Mathf.Max(gulf, sp);
                }
                ocean.UpdateDiagnostics();
                Log($"  gelo marinho (milhões de km²): norte {iceNmin:0.0}..{iceNmax:0.0} (Terra ~4,5..15), sul {iceSmin:0.0}..{iceSmax:0.0} (Terra ~3..18); gelo no Drake 58S65W em setembro {drakeSep:0.00} (Terra ~0)");
                var cs = new System.Text.StringBuilder("  jan/jul modelo (real):");
                for (int k = 0; k < cities.Length; k++)
                    cs.Append($" {cities[k].name} {janSum[k] / Math.Max(1, janN):0}/{julSum[k] / Math.Max(1, julN):0} ({cities[k].jan:0}/{cities[k].jul:0});");
                Log(cs.ToString());
                Log($"  AMOC 26,5N {ocean.Amoc26Sv:0.0} Sv; afundamento N {ocean.SinkNorthSv:0.0} Sv, S {ocean.SinkSouthSv:0.0} Sv; onde mais afunda: {TopSinks(ocean)}");
                Log($"  sal (modelo/WOA): Atl N 60N30W {SaltAt(ocean, 60, -30)}, Atl subtrop 26N50W {SaltAt(ocean, 26.5f, -50)}, Pac N 50N160W {SaltAt(ocean, 50, -160)}, Mediterrâneo 35N18E {SaltAt(ocean, 35, 18)}, Austral 60S0E {SaltAt(ocean, -60, 0)}, Ártico 84N45E {SaltAt(ocean, 84, 45)}, Groenlândia 75N5W {SaltAt(ocean, 75, -5)}");
                Log($"  gelo perene (0..1) e T média anual: Ártico 84N45E {IceAt(ocean, climate, 84, 45)}, 82N16E {IceAt(ocean, climate, 82, 16)}, Groenlândia 75N5W {IceAt(ocean, climate, 75, -5)}, Noruega 69N14E {IceAt(ocean, climate, 69, 14)}, Labrador 58N52W {IceAt(ocean, climate, 58, -52)}");
                Log($"  subida de Ekman (m/dia) e T anual: Pacífico equatorial 0N110W {EkAt(ocean, climate, 0, -110)}, Peru 15S77W {EkAt(ocean, climate, -15, -77)}, Benguela 25S14E {EkAt(ocean, climate, -25, 14)}, Califórnia 35N122W {EkAt(ocean, climate, 35, -122)}, Austral 62S0E {EkAt(ocean, climate, -62, 0)}, Ross 70S180W {EkAt(ocean, climate, -70, -180)}, giro subtropical 30S120W {EkAt(ocean, climate, -30, -120)}");
                Log($"  transporte para o norte (Sv) a 27N: 81-78W {ocean.NorthwardTransportSv(27f, -81f, -78f):0.0}, 78-74W {ocean.NorthwardTransportSv(27f, -78f, -74f):0.0}, 74-70W {ocean.NorthwardTransportSv(27f, -74f, -70f):0.0}, 70-60W {ocean.NorthwardTransportSv(27f, -70f, -60f):0.0}, interior 60-15W {ocean.NorthwardTransportSv(27f, -60f, -15f):0.0}; " +
                    $"a 35N: 80-70W {ocean.NorthwardTransportSv(35f, -80f, -70f):0.0}, 70-10W {ocean.NorthwardTransportSv(35f, -70f, -10f):0.0}; a 45N: 65-40W {ocean.NorthwardTransportSv(45f, -65f, -40f):0.0}, 40-5W {ocean.NorthwardTransportSv(45f, -40f, -5f):0.0}; " +
                    $"Kuroshio 27N 120-135E {ocean.NorthwardTransportSv(27f, 120f, 135f):0.0}, Pacífico interior 27N 135E-115W {ocean.NorthwardTransportSv(27f, 135f, 180f) + ocean.NorthwardTransportSv(27f, -180f, -115f):0.0}");
                {
                    double n = Math.Max(1, trN);
                    var st = new System.Text.StringBuilder("  média do ano, transporte do Atlântico para o norte (Sv, camada de cima):");
                    for (int q = 0; q < trLat.Length; q++) st.Append($" {trLat[q]:0.#}N {trSum[q] / n:0.0}");
                    st.Append($"; Flórida 81-78W {trSum[trLat.Length] / n:0.0}, contorno oeste 81-70W {trSum[trLat.Length + 1] / n:0.0}, Deriva 45N 40-5W {trSum[trLat.Length + 2] / n:0.0}");
                    Log(st.ToString());
                    var sk = new System.Text.StringBuilder("  média do ano, afundamento no hemisfério norte (Sv):");
                    for (int q = 0; q < sinkBoxes.Length; q++) sk.Append($" {sinkBoxes[q].name} {sinkSum[q] / n:0.0};");
                    sk.Append($" resto {sinkSum[sinkBoxes.Length] / n:0.0}");
                    Log(sk.ToString());
                    if (climate.BasinSillM > 0f) Log("  bacias: " + climate.BasinReport());
                    var top = new System.Collections.Generic.List<int>();
                    for (int c = 0; c < ocean.Cells; c++) if (cSink[c] > 0) top.Add(c);
                    top.Sort((a, b) => cSink[b].CompareTo(cSink[a]));
                    var tp = new System.Text.StringBuilder("  maiores afundamentos 35-50N 80-6W (Sv; T média/mín °C; sal modelo/WOA; sigma; Hd m; fundo m):");
                    for (int i = 0; i < Math.Min(8, top.Count); i++)
                    {
                        int c = top[i];
                        tp.Append($" [{ocean.Grid.Lat[c]:0.0}N {-ocean.Grid.Lon[c]:0.0}W {cSink[c] / n:0.00}; {cT[c] / n:0.0}/{cTmin[c]:0.0}; {cS[c] / n:0.00}/{ocean.ObservedSalt(c):0.00}; {cSig[c] / n:0.00}; {cHd[c] / n:0}; {(ocean.Bed != null ? -ocean.Bed[c] : 0):0}{(climate.IsOcean(ocean.ClimateCell[c]) ? "" : "; clima=TERRA")}]");
                    }
                    Log(tp.ToString());
                    int landPar = 0, landParBox = 0, oc = 0;
                    for (int c = 0; c < ocean.Cells; c++)
                    {
                        if (!ocean.Ocean[c]) continue; oc++;
                        if (climate.IsOcean(ocean.ClimateCell[c])) continue;
                        landPar++;
                        if (ocean.Sink[c] > 0f || cSink[c] > 0) landParBox++;
                    }
                    Log($"  células do oceano que leem T de célula de TERRA do clima: {landPar} de {oc}; com afundamento no ano (35-50N): {landParBox}");
                }
                Log("  balanço de calor (W/m²: radiação, difusão, vento, correntes, água que sobe; T °C; gelo 0..1; corrente leste/norte cm/s) em DJF | JJA | ano:");
                for (int k = 0; k < probes.Length; k++)
                {
                    var sbp = new System.Text.StringBuilder($"    {probes[k].name} ({(climate.IsOcean(pc[k]) ? "mar" : "TERRA")}):");
                    for (int b = 0; b < 3; b++)
                    {
                        double n = Math.Max(1, pN[b]);
                        sbp.Append($" {pSum[k, b, 0] / n:0}/{pSum[k, b, 1] / n:0}/{pSum[k, b, 2] / n:0}/{pSum[k, b, 3] / n:0}/{pSum[k, b, 4] / n:0} T {pSum[k, b, 5] / n:0.0} gelo {pSum[k, b, 6] / n:0.00} u {100 * pSum[k, b, 7] / n:0.0} v {100 * pSum[k, b, 8] / n:0.0}");
                        if (b < 2) sbp.Append(" |");
                    }
                    Log(sbp.ToString());
                }
                Log($"  Bering: {ocean.StraitFlowSv(64.5f, 67.5f, -172f, -164f):0.00} Sv nos estreitos (Terra ~0,8); h no Ártico 84N45E {HAt(ocean, 84, 45):0} m, Groenlândia 75N5W {HAt(ocean, 75, -5):0} m");
                Log($"  ruído de célula em h (média |h - média dos vizinhos|, m): Atlântico {Rough(ocean, -40, 60, -70, 10):0.00}, Pacífico {Rough(ocean, -40, 60, 150, 280):0.00}, Índico {Rough(ocean, -40, 25, 40, 110):0.00}");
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

        /// <summary>Rugosidade de h na escala da célula numa caixa lat/lon (lon pode passar de 180).</summary>
        static float Rough(OceanModel o, float lat0, float lat1, float lon0, float lon1)
        {
            var g = o.Grid; double sum = 0; int n = 0;
            for (int c = 0; c < o.Cells; c++)
            {
                if (!o.Ocean[c] || g.Lat[c] < lat0 || g.Lat[c] > lat1) continue;
                float lon = g.Lon[c]; if (lon < lon0) lon += 360f;
                if (lon > lon1) continue;
                float m = 0; int k = 0; bool ok = true;
                for (int e = 0; e < 4; e++) { int nb = g.Nb[4 * c + e]; if (!o.Ocean[nb]) { ok = false; break; } m += o.Hd[nb]; k++; }
                if (!ok) continue;
                sum += Math.Abs(o.Hd[c] - m / k); n++;
            }
            return n > 0 ? (float)(sum / n) : 0f;
        }

        static float At(ClimateModel m, float lat, float lon) => m.At(m.SurfaceT, lat, lon);

        static string SaltAt(OceanModel o, float lat, float lon)
        {
            int c = o.Grid.LocateLatLon(lat, lon, out _, out _);
            return o.Ocean[c] ? $"{o.S[c]:0.00}/{o.ObservedSalt(c):0.00} sigma {o.Sigma[c]:0.00}" : "terra";
        }

        static double IceArea(ClimateModel m, bool north)
        {
            double a = 0, R2 = 6.371e6 * 6.371e6 / 1e12;
            for (int c = 0; c < m.Count; c++)
                if (m.IsOcean(c) && (m.Grid.Lat[c] >= 0) == north) a += Math.Min(1f, m.IceThick[c] / 0.5f) * m.Grid.Area[c] * R2;
            return a;
        }

        static double SeaMean(ClimateModel m)
        {
            double s = 0, w = 0;
            for (int c = 0; c < m.Count; c++) if (m.IsOcean(c)) { s += m.T[c] * m.Grid.Area[c]; w += m.Grid.Area[c]; }
            return w > 0 ? s / w : 0;
        }

        static string EkAt(OceanModel o, ClimateModel m, float lat, float lon)
        {
            int c = o.Grid.LocateLatLon(lat, lon, out _, out _);
            return o.Ocean[c] ? $"{o.EkmanW[c] * 86400f:0.00} D={o.ThermoclineDepth(c):0} ({m.At(m.AnnualMean, lat, lon):0.0} C)" : "terra";
        }

        static float HAt(OceanModel o, float lat, float lon) => o.Hd[o.Grid.LocateLatLon(lat, lon, out _, out _)];

        static string IceAt(OceanModel o, ClimateModel m, float lat, float lon)
        {
            int c = o.Grid.LocateLatLon(lat, lon, out _, out _);
            return $"{o.PerennialIce(c):0.00} ({m.At(m.AnnualMean, lat, lon):0.0} C)";
        }

        static string TopSinks(OceanModel o)
        {
            var idx = new System.Collections.Generic.List<int>();
            for (int c = 0; c < o.Cells; c++) if (o.Sink[c] > 0f) idx.Add(c);
            idx.Sort((a, b) => o.Sink[b].CompareTo(o.Sink[a]));
            var sb = new System.Text.StringBuilder();
            // agrupa por regiões de ~10°
            var used = new System.Collections.Generic.List<(float, float)>();
            foreach (int c in idx)
            {
                float la = o.Grid.Lat[c], lo = o.Grid.Lon[c];
                bool near = false;
                foreach (var (ula, ulo) in used) if (Math.Abs(ula - la) < 10 && Math.Abs(Mathf.DeltaAngle(ulo, lo)) < 15) { near = true; break; }
                if (near) continue;
                used.Add((la, lo));
                sb.Append($"({la:0},{lo:0}) ");
                if (used.Count >= 6) break;
            }
            return sb.ToString();
        }

        /// <summary>A água vai do ponto A ao ponto B sem sair da caixa? (arestas com algum vértice molhado, ou estreitos)</summary>
        static string Connected(OceanModel o, double latA, double lonA, double latB, double lonB, double lat0, double lat1, double lon0, double lon1)
        {
            var g = o.Grid;
            int a = g.LocateLatLon(latA, lonA, out _, out _), b = g.LocateLatLon(latB, lonB, out _, out _);
            if (!o.Ocean[a]) return "ponto A em terra";
            if (!o.Ocean[b]) return "ponto B em terra";
            var extra = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>>();
            foreach (var (sa, sb) in o.StraitCells())
            {
                if (!extra.TryGetValue(sa, out var la)) extra[sa] = la = new System.Collections.Generic.List<int>();
                if (!extra.TryGetValue(sb, out var lb)) extra[sb] = lb = new System.Collections.Generic.List<int>();
                la.Add(sb); lb.Add(sa);
            }
            var seen = new bool[g.CellCount];
            var q = new System.Collections.Generic.Queue<int>();
            q.Enqueue(a); seen[a] = true;
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                if (c == b) return "True";
                for (int e = 0; e < 4; e++)
                {
                    int n = g.Nb[4 * c + e];
                    if (seen[n] || !o.Ocean[n]) continue;
                    float ln = g.Lon[n]; if (ln > lon1) ln -= 360f;   // caixas que passam de -180 (ex.: mar de Bering)
                    if (g.Lat[n] < lat0 || g.Lat[n] > lat1 || ln < lon0 || ln > lon1) continue;
                    int va = g.CellVert[4 * c + e], vb = g.CellVert[4 * c + (e + 1) % 4];
                    if (!o.Wet[va] && !o.Wet[vb]) continue;
                    seen[n] = true; q.Enqueue(n);
                }
                if (extra.TryGetValue(c, out var links))
                    foreach (int n in links)
                        if (!seen[n]) { seen[n] = true; q.Enqueue(n); }   // estreito mais fino que a malha
            }
            // diagnóstico: estreitos dentro da caixa e se cada ponta é alcançada saindo de A
            var diag = new System.Text.StringBuilder("False (");
            int reached = 0; for (int i = 0; i < seen.Length; i++) if (seen[i]) reached++;
            diag.Append($"{reached} células alcançadas de A; estreitos na caixa:");
            foreach (var (da, db) in o.StraitCells())
            {
                bool inA = g.Lat[da] >= lat0 && g.Lat[da] <= lat1 && g.Lon[da] >= lon0 && g.Lon[da] <= lon1;
                bool inB = g.Lat[db] >= lat0 && g.Lat[db] <= lat1 && g.Lon[db] >= lon0 && g.Lon[db] <= lon1;
                if (!inA && !inB) continue;
                diag.Append($" [{g.Lat[da]:0.0},{g.Lon[da]:0.0}{(seen[da] ? "*" : "")} - {g.Lat[db]:0.0},{g.Lon[db]:0.0}{(seen[db] ? "*" : "")}]");
            }
            return diag.Append(")").ToString();
        }

        static void Log(string s) => UnityEngine.Debug.Log("[SimTest] " + s);
    }
}
