using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Campos da NOAA gerados por Tools/fetch_noaa.py: cabeçalho "NOAA", int32 W, H, N,
    /// depois N camadas de W*H float32. Linha 0 = 89,5 N, coluna 0 = 179,5 W. NaN = ausente.
    /// </summary>
    public class NoaaField
    {
        public int W, H, N;
        public float[] Data;

        public float this[int layer, int i] => Data[layer * W * H + i];

        public static NoaaField Load(string resourceName)
        {
            var a = Resources.Load<TextAsset>(resourceName);
            if (a == null) return null;
            var b = a.bytes;
            if (b.Length < 16 || b[0] != 'N' || b[1] != 'O' || b[2] != 'A' || b[3] != 'A') return null;
            var f = new NoaaField
            {
                W = BitConverter.ToInt32(b, 4),
                H = BitConverter.ToInt32(b, 8),
                N = BitConverter.ToInt32(b, 12)
            };
            int n = f.W * f.H * f.N;
            if (b.Length < 16 + 4 * n) return null;
            f.Data = new float[n];
            Buffer.BlockCopy(b, 16, f.Data, 0, 4 * n);
            for (int i = 0; i < n; i++) if (float.IsNaN(f.Data[i])) f.Data[i] = 0f;
            Resources.UnloadAsset(a);
            return f;
        }
    }
}
