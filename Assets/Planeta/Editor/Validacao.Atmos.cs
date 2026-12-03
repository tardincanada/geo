using System;
using System.Collections.Generic;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Parte da validação que só vale com a atmosfera nova (PLANETA_VAL_ATMOS=1): pressão ao nível do mar,
    /// temperatura, vento, umidade e altura geopotencial em 850, 500 e 200 hPa, comparadas com a
    /// climatologia mensal do ERA5 1991-2020 (Tools/fetch_era5.py -> obs_era5_sup e obs_era5_niveis).
    /// </summary>
    public static partial class Validacao
    {
        static readonly float[] Era5Levels = { 85000f, 50000f, 20000f };
        const int Era5SupVars = 6, Era5NivVars = 5;

        /// <summary>Somas mensais dos campos da atmosfera, tiradas a cada 6 horas simuladas.</summary>
        class AtmosAccum
        {
            public readonly int C;
            public readonly double[][] Slp = new double[12][];
            public readonly double[][,] Lev = new double[12][,];   // [nível * 5 + var, célula]
            public readonly int[][,] LevN = new int[12][,];
            public readonly int[] N = new int[12];
            readonly float[] _ue, _un;

            public AtmosAccum(int c)
            {
                C = c;
                for (int m = 0; m < 12; m++) { Slp[m] = new double[c]; Lev[m] = new double[Era5Levels.Length * Era5NivVars, c]; LevN[m] = new int[Era5Levels.Length * Era5NivVars, c]; }
                _ue = new float[AtmosphereModel.Layers]; _un = new float[AtmosphereModel.Layers];
            }

            public void Sample(AtmosphereModel atm, int month)
            {
                atm.ReadBack();
                var g = atm.Grid; int L = AtmosphereModel.Layers;
                float gr = atm.Gravity, Rd = atm.Rd, lapse = 0.0065f, expo = gr / (Rd * lapse);
                var p = new float[L]; var T = new float[L]; var q = new float[L];
                for (int c = 0; c < C; c++)
                {
                    float ps = atm.Ps[c], zs = atm.SurfaceElevM[c], t2 = atm.SfcDiag[c].w;
                    Slp[month][c] += ps * Math.Pow(1.0 + lapse * zs / Math.Max(t2, 150f), expo) / 100.0;
                    for (int k = 0; k < L; k++)
                    {
                        p[k] = AtmosphereModel.SigmaMid(k) * ps;
                        T[k] = atm.Temperature(k, c);
                        q[k] = atm.PQ[k * atm.NC + c] / ps;
                        // vento na célula: média dos 4 vértices, depois leste/norte no centro
                        Vector3 v = Vector3.zero;
                        for (int i = 0; i < 4; i++) v += atm.Vel[k * atm.NV + g.CellVert[4 * c + i]];
                        v *= 0.25f;
                        CubeGrid.Basis(g.CX[c], g.CY[c], g.CZ[c], out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
                        _ue[k] = (float)(v.x * ex + v.y * ey + v.z * ez);
                        _un[k] = (float)(v.x * nx + v.y * ny + v.z * nz);
                    }
                    for (int l = 0; l < Era5Levels.Length; l++)
                    {
                        float P = Era5Levels[l];
                        if (P > ps) continue;   // abaixo do chão
                        float lp = Mathf.Log(P);
                        float tv, uv, vv, qv;
                        if (P >= p[L - 1])
                        {
                            // entre a camada de baixo e o chão: T entre a camada e o ar a 2 m; vento e umidade da camada
                            float a = (lp - Mathf.Log(p[L - 1])) / Mathf.Max(1e-6f, Mathf.Log(ps) - Mathf.Log(p[L - 1]));
                            tv = Mathf.Lerp(T[L - 1], t2, a); uv = _ue[L - 1]; vv = _un[L - 1]; qv = q[L - 1];
                        }
                        else
                        {
                            int k = 0;
                            while (k < L - 2 && p[k + 1] < P) k++;
                            float a = Mathf.Clamp01((lp - Mathf.Log(p[k])) / (Mathf.Log(p[k + 1]) - Mathf.Log(p[k])));
                            tv = Mathf.Lerp(T[k], T[k + 1], a); uv = Mathf.Lerp(_ue[k], _ue[k + 1], a);
                            vv = Mathf.Lerp(_un[k], _un[k + 1], a); qv = Mathf.Lerp(q[k], q[k + 1], a);
                        }
                        // altura geopotencial: hipsométrica do chão até P, com temperatura virtual
                        double z = zs, lpPrev = Math.Log(ps), tvPrev = t2 * (1 + 0.608 * q[L - 1]);
                        bool done = false;
                        for (int k = L - 1; k >= 0 && !done; k--)
                        {
                            double lpk = Math.Log(p[k]), tvk = T[k] * (1 + 0.608 * q[k]);
                            if (lpk <= lp)
                            {
                                double f = (lpPrev - lp) / Math.Max(1e-9, lpPrev - lpk);
                                double tEnd = tvPrev + (tvk - tvPrev) * f;
                                z += Rd / gr * 0.5 * (tvPrev + tEnd) * (lpPrev - lp);
                                done = true;
                            }
                            else { z += Rd / gr * 0.5 * (tvPrev + tvk) * (lpPrev - lpk); lpPrev = lpk; tvPrev = tvk; }
                        }
                        if (!done) z += Rd / gr * tvPrev * (lpPrev - lp);   // acima da camada do topo: isotérmico
                        int b = l * Era5NivVars;
                        var acc = Lev[month]; var n = LevN[month];
                        acc[b + 0, c] += tv - 273.15; acc[b + 1, c] += uv; acc[b + 2, c] += vv; acc[b + 3, c] += qv * 1000.0; acc[b + 4, c] += z;
                        for (int i = 0; i < Era5NivVars; i++) n[b + i, c]++;
                    }
                }
                N[month]++;
            }

            public float[][] SlpMonthly()
            {
                var o = new float[12][];
                for (int m = 0; m < 12; m++) { o[m] = new float[C]; for (int c = 0; c < C; c++) o[m][c] = N[m] > 0 ? (float)(Slp[m][c] / N[m]) : float.NaN; }
                return o;
            }

            /// <summary>Média do mês; NaN onde o nível ficou abaixo do chão em mais de 20% das amostras.</summary>
            public float[][] LevMonthly(int level, int var)
            {
                int i = level * Era5NivVars + var;
                var o = new float[12][];
                for (int m = 0; m < 12; m++)
                {
                    o[m] = new float[C];
                    for (int c = 0; c < C; c++) { int n = LevN[m][i, c]; o[m][c] = N[m] > 0 && n >= 0.8f * N[m] ? (float)(Lev[m][i, c] / n) : float.NaN; }
                }
                return o;
            }
        }

        /// <summary>Variáveis e números da atmosfera contra o ERA5. Não faz nada se os arquivos faltarem.</summary>
        static void AddAtmosVariables(AtmosAccum acc, CubeGrid cg, List<Variable> vars,
            List<(string key, string name, float model, float obs, float tol, string unit, string src)> scalars, List<string> missing)
        {
            var sup = ObsGrid.Load("obs_era5_sup");
            var niv = ObsGrid.Load("obs_era5_niveis");
            if (sup == null || niv == null) { missing.Add("obs_era5_sup / obs_era5_niveis (rode Tools/fetch_era5.py)"); return; }
            const string src = "ERA5 1991-2020";

            float[][] ObsSup(int k) { var o = new float[12][]; for (int m = 0; m < 12; m++) o[m] = ObsClimatology.Bin(cg, sup, m * Era5SupVars + k); return o; }
            float[][] ObsNiv(int l, int k) { var o = new float[12][]; for (int m = 0; m < 12; m++) o[m] = ObsClimatology.Bin(cg, niv, (m * Era5Levels.Length + l) * Era5NivVars + k); return o; }

            var slpM = acc.SlpMonthly(); var slpO = ObsSup(0);
            {
                var v = new Variable { Key = "PNM", Name = "Pressão ao nível do mar", Unit = "hPa", Plus = "alta demais", Minus = "baixa demais", Thr = 4f, Grid = cg,
                    Note = "ERA5 1991-2020 (msl). No modelo, a pressão na superfície levada ao nível do mar com 6,5 K/km a partir do ar a 2 m. Sobre montanhas altas as duas reduções são convenção, compare com cuidado." };
                FillSeasons(v, slpM, slpO, x => x);
                vars.Add(v);
            }
            var defs = new (string key, string name, int level, int var, float thr, string plus, string minus, string fmt)[]
            {
                ("T850", "Temperatura em 850 hPa", 0, 0, 3f, "quente demais", "fria demais", "0.0"),
                ("Q850", "Umidade específica em 850 hPa", 0, 3, 1.5f, "úmida demais", "seca demais", "0.0"),
                ("U850", "Vento para leste em 850 hPa (alísios, monções)", 0, 1, 4f, "de oeste demais", "de leste demais", "0.0"),
                ("V850", "Vento para norte em 850 hPa (monções, ar frio vindo do norte)", 0, 2, 3f, "para o norte demais", "para o sul demais", "0.0"),
                ("Z500", "Altura de 500 hPa (cristas e cavados)", 1, 4, 60f, "alta demais", "baixa demais", "0"),
                ("T500", "Temperatura em 500 hPa", 1, 0, 3f, "quente demais", "fria demais", "0.0"),
                ("U200", "Vento para leste em 200 hPa (jato)", 2, 1, 8f, "de oeste demais", "de leste demais", "0.0"),
            };
            var model = new Dictionary<string, float[][]>(); var obs = new Dictionary<string, float[][]>();
            foreach (var d in defs)
            {
                var mo = acc.LevMonthly(d.level, d.var); var ob = ObsNiv(d.level, d.var);
                model[d.key] = mo; obs[d.key] = ob;
                var v = new Variable { Key = d.key, Name = d.name, Unit = d.var == 3 ? "g/kg" : d.var == 4 ? "m" : d.var == 0 ? "°C" : "m/s", Plus = d.plus, Minus = d.minus, Thr = d.thr, Grid = cg, Fmt = d.fmt,
                    Note = "ERA5 1991-2020 em níveis de pressão. No modelo, interpolado das 8 camadas sigma em ln(p); fica de fora onde o nível está abaixo do chão." };
                FillSeasons(v, mo, ob, x => x);
                vars.Add(v);
            }

            // centros de ação: o máximo (ou mínimo) da pressão numa caixa, no mês típico
            var centers = new (string key, string name, float la0, float la1, float lo0, float lo1, int month, bool max)[]
            {
                ("Alta_Siberia_jan", "Alta da Sibéria em jan (máximo da pressão ao nível do mar)", 40, 60, 80, 120, 0, true),
                ("Alta_Canada_jan", "Alta do Canadá/Yukon em jan", 50, 70, -140, -90, 0, true),
                ("Alta_Acores_jul", "Alta dos Açores/Bermudas em jul", 25, 45, -70, -15, 6, true),
                ("Alta_Pacifico_N_jul", "Alta do Pacífico Norte em jul", 25, 45, -170, -125, 6, true),
                ("Baixa_Islandia_jan", "Baixa da Islândia em jan (mínimo)", 55, 70, -45, -10, 0, false),
                ("Baixa_Aleutas_jan", "Baixa das Aleutas em jan", 45, 62, 165, -145, 0, false),
                ("Baixa_Asia_jul", "Baixa térmica da Ásia em jul", 20, 40, 50, 90, 6, false),
                ("Alta_Pacifico_S_jul", "Alta do Pacífico Sul em jul", -40, -20, -120, -75, 6, true),
                ("Alta_Atlantico_S_jul", "Alta do Atlântico Sul em jul", -40, -20, -30, 10, 6, true),
            };
            foreach (var ce in centers)
            {
                bool In(int c)
                {
                    float la = cg.Lat[c], lo = cg.Lon[c];
                    if (la < ce.la0 || la > ce.la1) return false;
                    return ce.lo0 <= ce.lo1 ? lo >= ce.lo0 && lo <= ce.lo1 : lo >= ce.lo0 || lo <= ce.lo1;
                }
                float Ext(float[] f)
                {
                    float best = float.NaN;
                    for (int c = 0; c < f.Length; c++)
                    {
                        if (!In(c) || float.IsNaN(f[c])) continue;
                        if (float.IsNaN(best) || (ce.max ? f[c] > best : f[c] < best)) best = f[c];
                    }
                    return best;
                }
                scalars.Add((ce.key, ce.name, Ext(slpM[ce.month]), Ext(slpO[ce.month]), 4f, "hPa", src + ", mesma malha"));
            }

            // jato: máximo da média zonal de u em 200 hPa e a latitude dele
            foreach (var (season, north) in new[] { (0, true), (2, false), (2, true), (0, false) })
            {
                var mo = SeasonMean(model["U200"], SeasonMonths[season], cg.CellCount);
                var ob = SeasonMean(obs["U200"], SeasonMonths[season], cg.CellCount);
                ZonalMax(cg, mo, north, out float um, out float lm);
                ZonalMax(cg, ob, north, out float uo, out float lo);
                string hs = north ? "N" : "S", sn = SeasonName[season];
                scalars.Add(($"Jato_{hs}_{sn}_u", $"Jato {(north ? "norte" : "sul")} em {sn}: máximo da média zonal de u em 200 hPa", um, uo, 6f, "m/s", src));
                scalars.Add(($"Jato_{hs}_{sn}_lat", $"Jato {(north ? "norte" : "sul")} em {sn}: latitude do máximo", lm, lo, 5f, "graus", src));
            }
        }

        static float[] SeasonMean(float[][] monthly, int[] months, int n)
        {
            var o = new float[n];
            for (int c = 0; c < n; c++)
            {
                double s = 0; bool ok = true;
                foreach (int m in months) { float x = monthly[m][c]; if (float.IsNaN(x)) { ok = false; break; } s += x; }
                o[c] = ok ? (float)(s / months.Length) : float.NaN;
            }
            return o;
        }

        /// <summary>Média zonal em faixas de 2 graus; devolve o máximo e a latitude dele num hemisfério.</summary>
        static void ZonalMax(CubeGrid g, float[] f, bool north, out float best, out float lat)
        {
            var s = new double[90]; var w = new double[90];
            for (int c = 0; c < f.Length; c++)
            {
                if (float.IsNaN(f[c])) continue;
                int b = Mathf.Clamp((int)((g.Lat[c] + 90f) / 2f), 0, 89);
                s[b] += f[c] * g.Area[c]; w[b] += g.Area[c];
            }
            best = float.NaN; lat = float.NaN;
            for (int b = 0; b < 90; b++)
            {
                float la = -89f + 2f * b;
                if (w[b] <= 0 || (north ? la <= 5f : la >= -5f)) continue;
                float u = (float)(s[b] / w[b]);
                if (float.IsNaN(best) || u > best) { best = u; lat = la; }
            }
        }
    }
}
