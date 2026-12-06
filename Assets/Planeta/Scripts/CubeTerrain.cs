using System;

namespace Planeta
{
    /// <summary>
    /// Relevo médio de cada célula do cubo esférico, a partir de uma grade lat-lon qualquer
    /// (linha 0 = norte, coluna 0 = 180° O). Cada pixel de origem cai numa célula e entra na média
    /// com o peso da sua área.
    /// </summary>
    public class CubeTerrain
    {
        public float[] Bed;        // rocha / fundo do mar (m)
        public float[] Ice;        // gelo continental (m)
        public float[] SeaFrac;    // fração da célula abaixo do nível do mar e sem gelo (0..1)

        /// <summary>
        /// Curva de altitudes dentro da célula (hipsometria): Hyps[c * HypsBins + b] é a fração da área da célula
        /// cuja superfície (rocha acima do mar + gelo) cai na faixa HypsEdges[b]..HypsEdges[b+1]. O mar conta como 0 m.
        /// Lida do relevo fino uma vez, ao montar a malha; vale para qualquer planeta.
        /// </summary>
        public float[] Hyps;
        /// <summary>Média e média do quadrado da altitude da superfície dentro da célula (m, m²), do relevo fino; dão o desvio-padrão exato.</summary>
        public double[] ZMean, Z2Mean;
        public static readonly float[] HypsEdges = { 0, 100, 250, 500, 750, 1000, 1250, 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000, 6000, 9000 };
        public static int HypsBins => HypsEdges.Length - 1;

        static int HypsBin(float z)
        {
            int nb = HypsEdges.Length - 1;
            for (int b = 0; b < nb; b++) if (z < HypsEdges[b + 1]) return b;
            return nb - 1;
        }

        /// <summary>Fração da área da célula com superfície acima da altitude z (m), interpolando dentro das faixas.</summary>
        public float FracAbove(int c, float z)
        {
            if (Hyps == null) return z < Surface(c) ? 1f : 0f;
            int nb = HypsBins; float f = 0f;
            for (int b = nb - 1; b >= 0; b--)
            {
                float lo = HypsEdges[b], hi = HypsEdges[b + 1], h = Hyps[c * nb + b];
                if (z <= lo) f += h;
                else if (z < hi) { f += h * (hi - z) / (hi - lo); break; }
                else break;
            }
            return Math.Min(1f, f);
        }

        /// <summary>Desvio-padrão das altitudes dentro da célula (m), pela hipsometria.</summary>
        public float SubgridStd(int c)
        {
            if (ZMean != null) return (float)Math.Sqrt(Math.Max(0.0, Z2Mean[c] - ZMean[c] * ZMean[c]));
            if (Hyps == null) return 0f;
            int nb = HypsBins; double m = 0, m2 = 0;
            for (int b = 0; b < nb; b++)
            {
                double z = 0.5 * (HypsEdges[b] + HypsEdges[b + 1]), h = Hyps[c * nb + b];
                m += h * z; m2 += h * z * z;
            }
            return (float)Math.Sqrt(Math.Max(0.0, m2 - m * m));
        }

        public bool IsOcean(int c) => SeaFrac[c] >= 0.5f && Ice[c] < 100f;
        public float Surface(int c) => Math.Max(Bed[c], 0f) + Ice[c];

        /// <summary>
        /// bed(i) e ice(i) para o pixel i = linha * w + coluna. sea(i), se dado, diz se o pixel é mar
        /// (superfície abaixo do nível do mar); sem ele, vale rocha abaixo de 0 e sem gelo espesso.
        /// Lagos com fundo abaixo do nível do mar (superfície acima) não contam como mar.
        /// </summary>
        public static CubeTerrain FromLatLon(CubeGrid g, int w, int h, Func<int, float> bed, Func<int, float> ice, Func<int, bool> sea = null)
        {
            int n = g.CellCount;
            var sb = new double[n]; var si = new double[n]; var ss = new double[n]; var sw = new double[n];
            int nbH = HypsBins; var hy = new double[n * nbH]; var zm = new double[n]; var z2 = new double[n];
            for (int r = 0; r < h; r++)
            {
                double lat = 90.0 - (r + 0.5) * 180.0 / h;
                double wt = Math.Cos(lat * Math.PI / 180.0);
                for (int c = 0; c < w; c++)
                {
                    double lon = -180.0 + (c + 0.5) * 360.0 / w;
                    int cell = g.LocateLatLon(lat, lon, out _, out _);
                    int i = r * w + c;
                    float b = bed(i), ic = ice(i);
                    sb[cell] += b * wt; si[cell] += ic * wt; sw[cell] += wt;
                    bool isSea = sea != null ? sea(i) : (b < 0f && ic < 100f);
                    if (isSea) ss[cell] += wt;
                    float zs = isSea ? 0f : Math.Max(b, 0f) + ic;
                    hy[cell * nbH + HypsBin(zs)] += wt; zm[cell] += zs * wt; z2[cell] += (double)zs * zs * wt;
                }
            }
            var t = new CubeTerrain { Bed = new float[n], Ice = new float[n], SeaFrac = new float[n], Hyps = new float[n * nbH], ZMean = new double[n], Z2Mean = new double[n] };
            for (int c = 0; c < n; c++)
            {
                if (sw[c] > 0)
                {
                    t.Bed[c] = (float)(sb[c] / sw[c]); t.Ice[c] = (float)(si[c] / sw[c]); t.SeaFrac[c] = (float)(ss[c] / sw[c]);
                    for (int b = 0; b < nbH; b++) t.Hyps[c * nbH + b] = (float)(hy[c * nbH + b] / sw[c]);
                    t.ZMean[c] = zm[c] / sw[c]; t.Z2Mean[c] = z2[c] / sw[c];
                }
                else
                {
                    // célula sem nenhum pixel (origem mais grossa que a malha): amostra o centro
                    int r = Math.Min(h - 1, Math.Max(0, (int)((90.0 - g.Lat[c]) / 180.0 * h)));
                    int col = ((int)Math.Floor((g.Lon[c] + 180.0) / 360.0 * w) % w + w) % w;
                    int i = r * w + col;
                    t.Bed[c] = bed(i); t.Ice[c] = ice(i);
                    t.SeaFrac[c] = (sea != null ? sea(i) : (t.Bed[c] < 0f && t.Ice[c] < 100f)) ? 1f : 0f;
                    float zc = t.SeaFrac[c] > 0.5f ? 0f : t.Surface(c);
                    t.Hyps[c * nbH + HypsBin(zc)] = 1f; t.ZMean[c] = zc; t.Z2Mean[c] = (double)zc * zc;
                }
            }
            return t;
        }

        /// <summary>Média por área para a malha grossa (metade da resolução, células aninhadas).</summary>
        public CubeTerrain Coarsen(CubeGrid fine, CubeGrid coarse)
        {
            int n = coarse.CellCount;
            var sb = new double[n]; var si = new double[n]; var ss = new double[n]; var sw = new double[n];
            int nbH = HypsBins; var hy = new double[n * nbH]; var zm = new double[n]; var z2 = new double[n];
            for (int c = 0; c < fine.CellCount; c++)
            {
                int p = coarse.Parent(fine, c);
                double a = fine.Area[c];
                sb[p] += Bed[c] * a; si[p] += Ice[c] * a; ss[p] += SeaFrac[c] * a; sw[p] += a;
                if (Hyps != null) for (int b = 0; b < nbH; b++) hy[p * nbH + b] += Hyps[c * nbH + b] * a;
                if (ZMean != null) { zm[p] += ZMean[c] * a; z2[p] += Z2Mean[c] * a; }
            }
            var t = new CubeTerrain { Bed = new float[n], Ice = new float[n], SeaFrac = new float[n], Hyps = Hyps != null ? new float[n * nbH] : null,
                                     ZMean = ZMean != null ? new double[n] : null, Z2Mean = ZMean != null ? new double[n] : null };
            for (int c = 0; c < n; c++)
            {
                t.Bed[c] = (float)(sb[c] / sw[c]); t.Ice[c] = (float)(si[c] / sw[c]); t.SeaFrac[c] = (float)(ss[c] / sw[c]);
                if (Hyps != null) for (int b = 0; b < nbH; b++) t.Hyps[c * nbH + b] = (float)(hy[c * nbH + b] / sw[c]);
                if (ZMean != null) { t.ZMean[c] = zm[c] / sw[c]; t.Z2Mean[c] = z2[c] / sw[c]; }
            }
            return t;
        }

        /// <summary>
        /// Relevo da Terra: ETOPO de 1/4° (NOAA; superfície e rocha) se estiver nos Resources,
        /// senão a grade de 1° do LITHO1.0. Num cenário de era, o relevo da época (mesmo formato).
        /// </summary>
        public static CubeTerrain LoadEarth(CubeGrid g, PlanetData fallback, out short[] surfaceHiRes, out int hiW, out int hiH, Scenario scenario = null)
        {
            // relevo da época no cenário de era; ETOPO na Terra atual
            string res = scenario != null ? scenario.ReliefResource : "noaa_etopo";
            surfaceHiRes = NoaaField.LoadInt16Layer(res, 0, out hiW, out hiH);
            var rock = NoaaField.LoadInt16Layer(res, 1, out int rw, out int rh);
            if ((surfaceHiRes == null || rock == null) && res != "noaa_etopo")
                throw new Exception($"Relevo da era não encontrado: Resources/{res}.bytes");
            if (scenario != null && scenario.Rotated && surfaceHiRes != null && rock != null && rw == hiW && rh == hiH)
            {
                // novo polo: a geografia vai para o referencial físico (eixo de rotação = z da malha)
                var idx = scenario.SourceIndex(hiW, hiH);
                surfaceHiRes = Scenario.Remap(surfaceHiRes, idx);
                rock = Scenario.Remap(rock, idx);
            }
            if (surfaceHiRes != null && rock != null && rw == hiW && rh == hiH)
            {
                var s = surfaceHiRes;
                return FromLatLon(g, hiW, hiH, i => rock[i], i => s[i] > 0 && s[i] > rock[i] ? s[i] - Math.Max(rock[i], (short)0) : 0f,
                    i => s[i] < 0 && rock[i] < 0);
            }
            return FromLatLon(g, fallback.Width, fallback.Height, i => fallback.Bed[i], i => fallback.Ice[i]);
        }
    }
}
