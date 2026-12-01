using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Observações (NOAA) para comparar com o modelo, levadas para as células da malha de cubo.
    /// Diferente de NoaaField.Load, aqui NaN continua NaN (= sem dado), para não comparar com zeros.
    /// Arquivos (Tools/fetch_noaa.py e Tools/fetch_validacao.py), grade de 1 grau, linha 0 = 89,5 N:
    ///   obs_t2m_terra : 12 meses, ar sobre a terra reduzido ao nível do mar (GHCN-M), camada 12 = nº de estações
    ///   noaa_sst      : 12 meses, temperatura do mar (OISST)
    ///   obs_gelo      : 12 meses, concentração de gelo marinho 0..1 (OISST)
    ///   noaa_woa_salt / noaa_woa_temp : 12 meses x 8 profundidades (WOA23), camada = mês * 8 + nível
    /// </summary>
    public class ObsGrid
    {
        public int W, H, N;
        public float[] Data;
        public float Get(int layer, int pixel) => Data[layer * W * H + pixel];

        public static ObsGrid Load(string resourceName)
        {
            var a = Resources.Load<TextAsset>(resourceName);
            if (a == null) return null;
            var b = a.bytes;
            if (b.Length < 16 || b[0] != 'N' || b[1] != 'O' || b[2] != 'A' || b[3] != 'A') return null;
            var f = new ObsGrid { W = BitConverter.ToInt32(b, 4), H = BitConverter.ToInt32(b, 8), N = BitConverter.ToInt32(b, 12) };
            int n = f.W * f.H * f.N;
            if (b.Length < 16 + 4 * n) return null;
            f.Data = new float[n];
            Buffer.BlockCopy(b, 16, f.Data, 0, 4 * n);
            Resources.UnloadAsset(a);
            return f;
        }

        /// <summary>Uma camada nova com a média de várias camadas (NaN se alguma faltar).</summary>
        public float[] MeanOfLayers(int[] layers)
        {
            int n = W * H;
            var o = new float[n];
            for (int p = 0; p < n; p++)
            {
                double s = 0; bool ok = true;
                foreach (int l in layers) { float v = Get(l, p); if (float.IsNaN(v)) { ok = false; break; } s += v; }
                o[p] = ok ? (float)(s / layers.Length) : float.NaN;
            }
            return o;
        }
    }

    public static class ObsClimatology
    {
        /// <summary>
        /// Média (ponderada pela área) dos pixels de 1 grau cujo centro cai em cada célula.
        /// Células sem pixel dentro (malha mais fina que 1 grau) usam o pixel do centro.
        /// Fica NaN onde não há dado ou onde use(c) é falso.
        /// </summary>
        public static float[] Bin(CubeGrid g, int w, int h, Func<int, float> pixel, Func<int, bool> use = null)
        {
            var sum = new double[g.CellCount]; var wt = new double[g.CellCount];
            for (int r = 0; r < h; r++)
            {
                double lat = 90.0 - (r + 0.5) * 180.0 / h;
                double cw = Math.Cos(lat * Math.PI / 180.0);
                for (int c = 0; c < w; c++)
                {
                    int p = r * w + c;
                    float v = pixel(p);
                    if (float.IsNaN(v)) continue;
                    double lon = -180.0 + (c + 0.5) * 360.0 / w;
                    int cell = g.LocateLatLon(lat, lon, out _, out _);
                    sum[cell] += v * cw; wt[cell] += cw;
                }
            }
            var o = new float[g.CellCount];
            for (int i = 0; i < o.Length; i++)
            {
                if (use != null && !use(i)) { o[i] = float.NaN; continue; }
                if (wt[i] > 0) { o[i] = (float)(sum[i] / wt[i]); continue; }
                int r = Mathf.Clamp((int)Math.Floor((90.0 - g.Lat[i]) * h / 180.0), 0, h - 1);
                int c = (((int)Math.Floor((g.Lon[i] + 180.0) * w / 360.0)) % w + w) % w;
                o[i] = pixel(r * w + c);
            }
            return o;
        }

        public static float[] Bin(CubeGrid g, ObsGrid f, int layer, Func<int, bool> use = null) =>
            Bin(g, f.W, f.H, p => f.Get(layer, p), use);

        public static float[] Bin(CubeGrid g, ObsGrid f, float[] layer, Func<int, bool> use = null) =>
            Bin(g, f.W, f.H, p => layer[p], use);

        /// <summary>Profundidade (m) da isoterma de 20 °C num perfil do WOA (NaN se a superfície for mais fria ou faltar dado).</summary>
        public static float DepthOfIsotherm(ObsGrid woaTemp, int month, int pixel, float iso, int[] depths)
        {
            int nz = depths.Length;
            float t0 = woaTemp.Get(month * nz, pixel);
            if (float.IsNaN(t0) || t0 < iso) return float.NaN;
            for (int k = 1; k < nz; k++)
            {
                float t1 = woaTemp.Get(month * nz + k, pixel);
                if (float.IsNaN(t1)) return float.NaN;
                if (t1 < iso)
                {
                    float tp = woaTemp.Get(month * nz + k - 1, pixel);
                    return depths[k - 1] + (tp - iso) / (tp - t1) * (depths[k] - depths[k - 1]);
                }
            }
            return float.NaN;
        }

        public static readonly int[] WoaDepths = { 0, 50, 100, 200, 500, 1000, 2000, 3000 };
    }
}
