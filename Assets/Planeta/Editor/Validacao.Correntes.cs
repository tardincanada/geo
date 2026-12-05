using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Correntes do oceano contra o ECCO V4r4 (NASA/JPL, reconstrução do oceano 1992-2017; Tools/fetch_ecco.py):
    /// velocidade média dos 400 m de cima mês a mês, transportes através de seções (Golfo, Kuroshio, Drake...),
    /// AMOC por latitude e transporte de calor para o norte.
    /// O modelo tem uma camada só (espessura H0 + h, ~400 m), então a referência das seções é o ECCO de 0 a 400 m.
    /// </summary>
    public static partial class Validacao
    {
        class Correntes
        {
            readonly OceanModel _o; readonly ClimateModel _cl;
            readonly CubeGrid _g, _cg;
            readonly int _O;
            readonly float _h0;
            readonly double[] _ex, _ey, _ez, _nx, _ny, _nz;      // base leste/norte no centro das células do oceano
            public readonly double[][] SumE = new double[12][], SumN = new double[12][];
            public readonly int[] N = new int[12];
            readonly double[] _edgeQ;                            // vazão para fora de cada aresta (m³/s), soma no tempo
            int _nQ;
            // calor: soma no tempo do transporte para o norte por latitude inteira (W)
            public static readonly int[] HeatLats = Enumerable.Range(-70, 151).ToArray();
            readonly double[] _heat = new double[151];
            readonly double[] _vol = new double[151];   // volume líquido para o norte na camada que leva calor (m³/s), soma no tempo
            /// <summary>Temperatura da água funda que volta para fechar a vazão líquida da camada de cima (°C).</summary>
            public const float ReturnT = 2f;
            readonly float[] _carry;
            readonly float _carryDepth;

            public Correntes(OceanModel o, ClimateModel cl, float h0)
            {
                _o = o; _cl = cl; _g = o.Grid; _cg = cl.Grid; _O = o.Cells; _h0 = h0;
                _ex = new double[_O]; _ey = new double[_O]; _ez = new double[_O]; _nx = new double[_O]; _ny = new double[_O]; _nz = new double[_O];
                for (int c = 0; c < _O; c++)
                    CubeGrid.Basis(_g.CX[c], _g.CY[c], _g.CZ[c], out _ex[c], out _ey[c], out _ez[c], out _nx[c], out _ny[c], out _nz[c]);
                for (int m = 0; m < 12; m++) { SumE[m] = new double[_O]; SumN[m] = new double[_O]; }
                _edgeQ = new double[4 * _O];
                // fração da camada que leva calor (limitada pelo fundo), a mesma que o clima usa
                var f = typeof(ClimateModel).GetField("_carryFrac", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                _carry = f?.GetValue(cl) as float[];
                _carryDepth = 60f * Math.Max(1f, cl.OceanHeatFactor);   // MixDepth x OceanHeatFactor
            }

            /// <summary>Uma amostra (uma vez por dia simulado).</summary>
            public void Sample(int month)
            {
                var g = _g; var o = _o; float R = (float)o.RadiusM;
                var se = SumE[month]; var sn = SumN[month];
                for (int c = 0; c < _O; c++)
                {
                    if (!o.Ocean[c]) continue;
                    double ux = 0, uy = 0, uz = 0;
                    for (int k = 0; k < 4; k++) { int v = g.CellVert[4 * c + k]; ux += o.VelX[v]; uy += o.VelY[v]; uz += o.VelZ[v]; }
                    se[c] += 0.25 * (ux * _ex[c] + uy * _ey[c] + uz * _ez[c]);
                    sn[c] += 0.25 * (ux * _nx[c] + uy * _ny[c] + uz * _nz[c]);
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e, j = g.Nb[s];
                        if (!o.Ocean[j]) continue;
                        int va = g.CellVert[s], vb = g.CellVert[4 * c + (e + 1) % 4];
                        float vn = 0.5f * ((o.VelX[va] + o.VelX[vb]) * g.ENx[s] + (o.VelY[va] + o.VelY[vb]) * g.ENy[s] + (o.VelZ[va] + o.VelZ[vb]) * g.ENz[s]);
                        float thick = Math.Max(0f, _h0 + 0.5f * (o.Hd[c] + o.Hd[j]));
                        _edgeQ[s] += vn * g.EdgeLen[s] * R * thick;
                    }
                }
                N[month]++; _nQ++;

                // calor levado pelas correntes no clima: rho cp x camada que leva calor x u x T (a montante), por aresta
                var cg = _cg; var cl = _cl; double Rc = cl.RadiusM;
                for (int c = 0; c < cg.CellCount; c++)
                {
                    if (!cl.IsOcean(c)) continue;
                    float latC = cg.Lat[c];
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e, j = cg.Nb[s];
                        if (!cl.IsOcean(j) || cg.Lat[j] <= latC) continue;
                        int l0 = (int)Math.Floor(latC) + 1, l1 = (int)Math.Floor(cg.Lat[j]);   // latitudes inteiras cruzadas
                        if (l1 < l0 || l1 < -70 || l0 > 80) continue;
                        float un = 0.5f * ((cl.OceanVX[c] + cl.OceanVX[j]) * cg.ENx[s] + (cl.OceanVY[c] + cl.OceanVY[j]) * cg.ENy[s] + (cl.OceanVZ[c] + cl.OceanVZ[j]) * cg.ENz[s]);
                        int up = un > 0 ? c : j;
                        float t = cl.IceThick[up] > 0f ? -1.8f : cl.T[up];
                        float carry = _carryDepth * (_carry != null ? Math.Min(_carry[c], _carry[j]) : 1f);
                        double v = carry * un * cg.EdgeLen[s] * Rc;
                        if (cl.UseEdgeFlux)
                        {
                            // mesma vazão que o clima usa (somada pelas arestas do oceano)
                            v = cl.OceanEdgeQ[s] * carry / 400.0;
                            up = v > 0 ? c : j;
                            t = cl.IceThick[up] > 0f ? -1.8f : cl.T[up];
                        }
                        double q = 4.0e6 * v * t;
                        if (cl.EkmanHeatSplit)
                        {
                            // mesma divisão do clima: Ekman com a água de cima, o resto com a de baixo
                            float me = 0.5f * ((cl.EkmanX[c] + cl.EkmanX[j]) * cg.ENx[s] + (cl.EkmanY[c] + cl.EkmanY[j]) * cg.ENy[s] + (cl.EkmanZ[c] + cl.EkmanZ[j]) * cg.ENz[s]);
                            double ve = me * Math.Min(1f, carry / 60f) * cg.EdgeLen[s] * Rc;
                            int upE = me > 0 ? c : j;
                            float te = cl.IceThick[upE] > 0f ? -1.8f : cl.T[upE];
                            double vg = v - ve;
                            int upG = vg > 0 ? c : j;
                            float tg = cl.SubT(upG, cl.IceThick[upG] > 0f ? -1.8f : cl.T[upG]);
                            q = 4.0e6 * (ve * te + vg * tg);
                        }
                        for (int l = Math.Max(l0, -70); l <= Math.Min(l1, 80); l++) { _heat[l + 70] += q; _vol[l + 70] += v; }
                    }
                }
            }

            double Q(int s) => _nQ > 0 ? _edgeQ[s] / _nQ : 0;

            /// <summary>Para o norte através de uma latitude (Sv), média no tempo; mask = só células de saída na bacia.</summary>
            public float North(float lat, float lon0, float lon1, bool[] mask = null)
            {
                var g = _g; double sum = 0;
                for (int c = 0; c < _O; c++)
                {
                    if (!_o.Ocean[c] || g.Lat[c] >= lat || (mask != null && !mask[c])) continue;
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e, j = g.Nb[s];
                        if (!_o.Ocean[j] || g.Lat[j] < lat) continue;
                        float lon = MidLon(g.Lon[c], g.Lon[j]);
                        if (lon < lon0 || lon > lon1) continue;
                        sum += Q(s);
                    }
                }
                return (float)(sum / 1e6);
            }

            /// <summary>Para o leste através de uma longitude (Sv), entre duas latitudes.</summary>
            public float East(float lon, float lat0, float lat1)
            {
                var g = _g; double sum = 0;
                for (int c = 0; c < _O; c++)
                {
                    if (!_o.Ocean[c]) continue;
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e, j = g.Nb[s];
                        if (!_o.Ocean[j]) continue;
                        float dl = Wrap(g.Lon[j] - g.Lon[c]);
                        if (dl <= 0f) continue;
                        float x = Wrap(lon - g.Lon[c]);
                        if (x <= 0f || x > dl) continue;
                        float la = 0.5f * (g.Lat[c] + g.Lat[j]);
                        if (la < lat0 || la > lat1) continue;
                        sum += Q(s);
                    }
                }
                return (float)(sum / 1e6);
            }

            public float HeatPW(int lat) => _nQ > 0 && lat >= -70 && lat <= 80 ? (float)(_heat[lat + 70] / _nQ / 1e15) : float.NaN;
            /// <summary>Vazão líquida para o norte da camada que leva calor (Sv).</summary>
            public float NetSv(int lat) => _nQ > 0 && lat >= -70 && lat <= 80 ? (float)(_vol[lat + 70] / _nQ / 1e6) : float.NaN;
            /// <summary>Calor com a vazão líquida voltando funda a ReturnT (como numa coluna inteira, que não tem vazão líquida).</summary>
            public float HeatClosedPW(int lat) => _nQ > 0 && lat >= -70 && lat <= 80 ? (float)((_heat[lat + 70] - 4.0e6 * ReturnT * _vol[lat + 70]) / _nQ / 1e15) : float.NaN;

            static float Wrap(float d) { while (d > 180f) d -= 360f; while (d <= -180f) d += 360f; return d; }
            static float MidLon(float a, float b) { float m = a + 0.5f * Wrap(b - a); return Wrap(m); }
        }

        /// <summary>Lê obs_ecco_transportes.txt: chave -> valores.</summary>
        static Dictionary<string, float[]> LoadEccoTransports()
        {
            var a = Resources.Load<TextAsset>("obs_ecco_transportes");
            if (a == null) return null;
            var d = new Dictionary<string, float[]>();
            foreach (var line in a.text.Split('\n'))
            {
                if (line.StartsWith("#")) continue;
                var p = line.Split('\t');
                if (p.Length < 2) continue;
                d[p[0]] = p[1].Split(',').Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN).ToArray();
            }
            Resources.UnloadAsset(a);
            return d;
        }

        static readonly (string key, char kind, float pos, float a0, float a1, string name)[] EccoSections =
        {
            ("Florida", 'n', 27f, -81f, -78f, "Corrente da Flórida a 27N"),
            ("Golfo_70W", 'e', -70f, 33f, 42f, "Corrente do Golfo depois de Hatteras (leste a 70W, 33-42N)"),
            ("Golfo_60W", 'e', -60f, 35f, 43f, "Corrente do Golfo a 60W (35-43N)"),
            ("Deriva_NA", 'e', -35f, 44f, 54f, "Deriva do Atlântico Norte (leste a 35W, 44-54N)"),
            ("Deriva_NA_55N", 'n', 55f, -35f, -5f, "Deriva do Atlântico Norte rumo aos mares nórdicos (norte a 55N, 35W-5W)"),
            ("Kuroshio", 'n', 27f, 120f, 135f, "Kuroshio a 27N (120-135E)"),
            ("Kuroshio_ext", 'e', 145f, 30f, 40f, "Extensão do Kuroshio (leste a 145E, 30-40N)"),
            ("Indonesia", 'n', -9f, 114f, 135f, "Passagem da Indonésia a 9S (negativo = para o Índico)"),
            ("Drake", 'e', -65f, -66f, -54f, "Passagem de Drake (leste a 65W)"),
            ("Agulhas", 'n', -32f, 28f, 34f, "Corrente das Agulhas a 32S (negativo = para o sul)"),
        };
        static readonly int[] AmocCheckLats = { -30, -15, 0, 15, 35, 45, 55 };
        static readonly int[] HeatCheckLats = { -30, -15, 15, 25, 45 };

        /// <summary>
        /// Depois da medida: variáveis de mapa (velocidade), números (seções, AMOC, calor) e o texto da seção do relatório.
        /// </summary>
        static string EccoCompare(Correntes cor, OceanModel ocean, List<Variable> vars,
                                  List<(string key, string name, float model, float obs, float tol, string unit, string src)> scalars,
                                  List<string> missing)
        {
            var ecco = ObsGrid.Load("obs_ecco");
            var tr = LoadEccoTransports();
            if (ecco == null || tr == null) { missing.Add("obs_ecco / obs_ecco_transportes (rode Tools/fetch_ecco.py)"); return null; }
            var og = ocean.Grid; int O = ocean.Cells;
            Func<int, bool> oceanCell = c => ocean.Ocean[c];
            const string Src = "ECCO V4r4 1992-2017";

            // 1) mapas: velocidade (mês a mês) e componente ao longo da direção real (ano)
            var obsE = new float[12][]; var obsN = new float[12][]; var modE = new float[12][]; var modN = new float[12][];
            var obsSp = new float[12][]; var modSp = new float[12][];
            for (int m = 0; m < 12; m++)
            {
                obsE[m] = ObsClimatology.Bin(og, ecco, m, oceanCell);
                obsN[m] = ObsClimatology.Bin(og, ecco, 12 + m, oceanCell);
                modE[m] = new float[O]; modN[m] = new float[O]; obsSp[m] = new float[O]; modSp[m] = new float[O];
                for (int c = 0; c < O; c++)
                {
                    bool ok = ocean.Ocean[c] && cor.N[m] > 0;
                    modE[m][c] = ok ? (float)(cor.SumE[m][c] / cor.N[m]) : float.NaN;
                    modN[m][c] = ok ? (float)(cor.SumN[m][c] / cor.N[m]) : float.NaN;
                    modSp[m][c] = (float)Math.Sqrt(modE[m][c] * modE[m][c] + modN[m][c] * modN[m][c]);
                    obsSp[m][c] = (float)Math.Sqrt(obsE[m][c] * obsE[m][c] + obsN[m][c] * obsN[m][c]);
                }
            }
            var vSp = new Variable { Key = "Corrente", Name = "Velocidade da corrente (média dos 400 m de cima)", Unit = "m/s", Plus = "rápida demais", Minus = "lenta demais", Thr = 0.05f, Grid = og, Fmt = "0.00",
                Note = "ECCO V4r4 (1992-2017), velocidade média de 0 a 400 m, comparada com a velocidade da camada de cima do modelo (espessura H0 + h). Média das velocidades de cada mês." };
            FillSeasons(vSp, modSp, obsSp, x => x);
            vars.Add(vSp);
            var along = new float[O]; var obsAbs = new float[O];
            for (int c = 0; c < O; c++)
            {
                double oe = 0, on = 0, me = 0, mn = 0;
                for (int m = 0; m < 12; m++) { oe += obsE[m][c]; on += obsN[m][c]; me += modE[m][c]; mn += modN[m][c]; }
                oe /= 12; on /= 12; me /= 12; mn /= 12;
                double sp = Math.Sqrt(oe * oe + on * on);
                if (double.IsNaN(sp) || double.IsNaN(me) || sp < 0.03) { along[c] = obsAbs[c] = float.NaN; continue; }
                along[c] = (float)((me * oe + mn * on) / sp); obsAbs[c] = (float)sp;
            }
            var vAl = new Variable { Key = "Corrente_sentido", Name = "Corrente no sentido da real (média do ano)", Unit = "m/s", Plus = "forte demais", Minus = "fraca ou no sentido errado", Thr = 0.05f, Grid = og, Fmt = "0.00",
                Note = "Componente da corrente do modelo ao longo da direção da corrente do ECCO (0-400 m, média do ano), contra a velocidade do ECCO; só onde o ECCO passa de 3 cm/s. Negativo no modelo = corre ao contrário." };
            vAl.Model[4] = along; vAl.Obs[4] = obsAbs; vAl.Err[4] = Sub(along, obsAbs);
            vars.Add(vAl);

            // 2) seções
            var sb = new StringBuilder();
            sb.AppendLine("## Correntes contra o ECCO");
            sb.AppendLine();
            sb.AppendLine("ECCO V4r4 (NASA/JPL), média de 1992-2017. O modelo tem uma camada (H0 + h, perto de 400 m), então a comparação principal é com o ECCO de 0 a 400 m; a coluna inteira fica para referência.");
            sb.AppendLine();
            sb.AppendLine("| Seção | Modelo | ECCO 0-400 m | ECCO coluna inteira |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var s in EccoSections)
            {
                float mv = s.kind == 'n' ? cor.North(s.pos, s.a0, s.a1) : cor.East(s.pos, s.a0, s.a1);
                float o4 = Get(tr, $"sec.{s.key}.400"), ot = Get(tr, $"sec.{s.key}.total");
                sb.AppendLine($"| {s.name} | {mv.ToString("0.0", Inv)} Sv | {o4.ToString("0.0", Inv)} Sv | {ot.ToString("0.0", Inv)} Sv |");
                if (!float.IsNaN(o4)) scalars.Add(($"ECCO_{s.key}", s.name + " (0-400 m)", mv, o4, Math.Max(3f, 0.3f * Math.Abs(o4)), "Sv", Src));
            }
            sb.AppendLine();

            // 3) AMOC por latitude (Atlântico, camada de cima do modelo contra o máximo da função de corrente)
            var atlObs = ObsClimatology.Bin(og, ecco, 36, oceanCell);
            var atl = new bool[O];
            for (int c = 0; c < O; c++) atl[c] = !float.IsNaN(atlObs[c]) && atlObs[c] >= 0.5f;
            // células de mar do modelo que o ECCO tem como terra (costas, estreitos como o da Flórida):
            // herdam a bacia dos vizinhos de mar, em até 3 passos
            for (int it = 0; it < 3; it++)
            {
                var add = new List<int>();
                for (int c = 0; c < O; c++)
                {
                    if (!ocean.Ocean[c] || !float.IsNaN(atlObs[c]) || atl[c] || og.Lat[c] < -34f || og.Lat[c] > 66f) continue;
                    for (int e = 0; e < 4; e++) if (atl[og.Nb[4 * c + e]]) { add.Add(c); break; }
                }
                foreach (int c in add) atl[c] = true;
            }
            var aLat = tr.TryGetValue("amoc.lat", out var al) ? al : new float[0];
            var aMax = tr.TryGetValue("amoc.max", out var am) ? am : new float[0];
            var a400 = tr.TryGetValue("amoc.400", out var a4) ? a4 : new float[0];
            sb.AppendLine("### AMOC por latitude");
            sb.AppendLine();
            sb.AppendLine("Modelo: transporte da camada de cima para o norte no Atlântico (bacia do ECCO). ECCO: máximo da função de corrente (a AMOC) e o transporte só dos 400 m de cima.");
            sb.AppendLine();
            sb.AppendLine("| Latitude | Modelo | ECCO AMOC | ECCO 0-400 m |");
            sb.AppendLine("|---|---|---|---|");
            for (int k = 0; k < aLat.Length; k++)
            {
                int la = (int)aLat[k];
                bool row = la % 5 == 0 || la == 26;
                bool check = AmocCheckLats.Contains(la);
                if (!row && !check) continue;
                float mv = cor.North(la + 0.25f, -180f, 180f, atl);   // mesma latitude da linha do ECCO (la + 0,25)
                if (row) sb.AppendLine($"| {LatName(la)} | {mv.ToString("0.0", Inv)} Sv | {aMax[k].ToString("0.0", Inv)} Sv | {a400[k].ToString("0.0", Inv)} Sv |");
                if (check) scalars.Add(($"AMOC_{la}", $"AMOC a {LatName(la)} (camada de cima no Atlântico)", mv, aMax[k], 3f, "Sv", Src));
            }
            sb.AppendLine();

            // 4) calor
            var hLat = tr.TryGetValue("calor.lat", out var hl) ? hl : new float[0];
            var hG = tr.TryGetValue("calor.global", out var hg) ? hg : new float[0];
            var hA = tr.TryGetValue("calor.atl", out var ha) ? ha : new float[0];
            sb.AppendLine("### Transporte de calor do oceano para o norte");
            sb.AppendLine();
            sb.AppendLine("Modelo: só o calor que as correntes levam no clima (camada que leva calor x velocidade x temperatura da água). A difusão do clima também leva calor, mas mistura ar e oceano e não entra aqui. ECCO: v x theta de cada mês, coluna inteira.");
            sb.AppendLine();
            sb.AppendLine($"Modelo fechado: a vazão líquida da camada (coluna Sv) volta funda a {Correntes.ReturnT:0} °C; é o número comparável ao ECCO de coluna inteira.");
            sb.AppendLine();
            sb.AppendLine("| Latitude | Modelo (correntes) | Vazão líquida | Modelo fechado | ECCO todos os oceanos | ECCO Atlântico |");
            sb.AppendLine("|---|---|---|---|---|---|");
            for (int k = 0; k < hLat.Length; k++)
            {
                int la = (int)hLat[k];
                bool check = HeatCheckLats.Contains(la);
                if (la % 10 != 0 && !check) continue;
                float mv = cor.HeatPW(la);
                sb.AppendLine($"| {LatName(la)} | {mv.ToString("0.00", Inv)} PW | {cor.NetSv(la).ToString("0.0", Inv)} Sv | {cor.HeatClosedPW(la).ToString("0.00", Inv)} PW | {hG[k].ToString("0.00", Inv)} PW | {(float.IsNaN(hA[k]) ? "" : hA[k].ToString("0.00", Inv) + " PW")} |");
                if (check) scalars.Add(($"Calor_{la}", $"Calor levado pelo oceano para o norte a {LatName(la)} (correntes do modelo, vazão líquida fechada a {Correntes.ReturnT:0} °C)", cor.HeatClosedPW(la), hG[k], Math.Max(0.25f, 0.3f * Math.Abs(hG[k])), "PW", Src));
            }
            sb.AppendLine();
            return sb.ToString();
        }

        static float Get(Dictionary<string, float[]> d, string k) => d.TryGetValue(k, out var v) && v.Length > 0 ? v[0] : float.NaN;
        static string LatName(int la) => la == 0 ? "0°" : $"{Math.Abs(la)}°{(la > 0 ? "N" : "S")}";
    }
}
