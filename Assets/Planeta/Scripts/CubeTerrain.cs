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
                    if (sea != null ? sea(i) : (b < 0f && ic < 100f)) ss[cell] += wt;
                }
            }
            var t = new CubeTerrain { Bed = new float[n], Ice = new float[n], SeaFrac = new float[n] };
            for (int c = 0; c < n; c++)
            {
                if (sw[c] > 0)
                {
                    t.Bed[c] = (float)(sb[c] / sw[c]); t.Ice[c] = (float)(si[c] / sw[c]); t.SeaFrac[c] = (float)(ss[c] / sw[c]);
                }
                else
                {
                    // célula sem nenhum pixel (origem mais grossa que a malha): amostra o centro
                    int r = Math.Min(h - 1, Math.Max(0, (int)((90.0 - g.Lat[c]) / 180.0 * h)));
                    int col = ((int)Math.Floor((g.Lon[c] + 180.0) / 360.0 * w) % w + w) % w;
                    int i = r * w + col;
                    t.Bed[c] = bed(i); t.Ice[c] = ice(i);
                    t.SeaFrac[c] = (sea != null ? sea(i) : (t.Bed[c] < 0f && t.Ice[c] < 100f)) ? 1f : 0f;
                }
            }
            return t;
        }

        /// <summary>Média por área para a malha grossa (metade da resolução, células aninhadas).</summary>
        public CubeTerrain Coarsen(CubeGrid fine, CubeGrid coarse)
        {
            int n = coarse.CellCount;
            var sb = new double[n]; var si = new double[n]; var ss = new double[n]; var sw = new double[n];
            for (int c = 0; c < fine.CellCount; c++)
            {
                int p = coarse.Parent(fine, c);
                double a = fine.Area[c];
                sb[p] += Bed[c] * a; si[p] += Ice[c] * a; ss[p] += SeaFrac[c] * a; sw[p] += a;
            }
            var t = new CubeTerrain { Bed = new float[n], Ice = new float[n], SeaFrac = new float[n] };
            for (int c = 0; c < n; c++)
            {
                t.Bed[c] = (float)(sb[c] / sw[c]); t.Ice[c] = (float)(si[c] / sw[c]); t.SeaFrac[c] = (float)(ss[c] / sw[c]);
            }
            return t;
        }

        /// <summary>
        /// Relevo da Terra: ETOPO de 1/4° (NOAA; superfície e rocha) se estiver nos Resources,
        /// senão a grade de 1° do LITHO1.0.
        /// </summary>
        public static CubeTerrain LoadEarth(CubeGrid g, PlanetData fallback, out short[] surfaceHiRes, out int hiW, out int hiH)
        {
            surfaceHiRes = NoaaField.LoadInt16Layer("noaa_etopo", 0, out hiW, out hiH);
            var rock = NoaaField.LoadInt16Layer("noaa_etopo", 1, out int rw, out int rh);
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
