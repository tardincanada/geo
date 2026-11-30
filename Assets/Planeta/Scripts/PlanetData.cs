using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Relevo, batimetria e espessura de gelo da Terra numa grade de 1 grau.
    /// Linha 0 = 89,5 N; coluna 0 = 179,5 W. Valores em metros.
    /// Fonte: modelo LITHO1.0 (Pasyanos et al., 2014), reamostrado.
    /// </summary>
    public class PlanetData
    {
        public int Width;
        public int Height;
        public float[] Bed;   // superfície da rocha / fundo do mar (m, negativo = abaixo do nível do mar)
        public float[] Ice;   // espessura de gelo continental (m)

        public static PlanetData LoadEarth()
        {
            var asset = Resources.Load<TextAsset>("earth_1deg");
            if (asset == null) throw new Exception("Arquivo Resources/earth_1deg.bytes não encontrado.");
            return FromBytes(asset.bytes);
        }

        public static PlanetData FromBytes(byte[] b)
        {
            if (b.Length < 12 || b[0] != 'P' || b[1] != 'L' || b[2] != 'N' || b[3] != 'T')
                throw new Exception("Formato de planeta inválido.");
            var d = new PlanetData();
            d.Width = BitConverter.ToInt32(b, 4);
            d.Height = BitConverter.ToInt32(b, 8);
            int n = d.Width * d.Height;
            d.Bed = new float[n];
            d.Ice = new float[n];
            int o = 12;
            for (int i = 0; i < n; i++, o += 2) d.Bed[i] = BitConverter.ToInt16(b, o);
            for (int i = 0; i < n; i++, o += 2) d.Ice[i] = BitConverter.ToInt16(b, o);
            return d;
        }

        public bool IsOcean(int i) => Bed[i] < 0f && Ice[i] < 100f;

        /// <summary>Altura da superfície visível (água no nível 0, gelo por cima da rocha).</summary>
        public float Surface(int i) => Mathf.Max(Bed[i], 0f) + Ice[i];

        public int Index(int row, int col)
        {
            row = Mathf.Clamp(row, 0, Height - 1);
            col = ((col % Width) + Width) % Width;
            return row * Width + col;
        }
    }
}
