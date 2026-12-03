using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Zonas climáticas de Köppen-Geiger: códigos, nomes, cores e a regra de classificação.
    ///
    /// A mesma tabela serve para dois usos:
    ///  - o mapa real fixo (Beck et al. 2023, 1991-2020), carregado de Resources/koppen_beck.bytes;
    ///  - no futuro, o mapa calculado do próprio modelo (Classify, a partir de 12 médias mensais de
    ///    temperatura e chuva), que muda com o clima simulado e usa as mesmas cores e legenda.
    /// Os números das classes (1 a 30) seguem a legenda de Beck et al.; 0 = mar ou sem dado.
    /// </summary>
    public static class KoppenGeiger
    {
        public const int ClassCount = 30;

        public static readonly string[] Codes =
        {
            "", "Af", "Am", "Aw", "BWh", "BWk", "BSh", "BSk", "Csa", "Csb", "Csc", "Cwa", "Cwb", "Cwc", "Cfa", "Cfb", "Cfc",
            "Dsa", "Dsb", "Dsc", "Dsd", "Dwa", "Dwb", "Dwc", "Dwd", "Dfa", "Dfb", "Dfc", "Dfd", "ET", "EF",
        };

        public static readonly string[] Names =
        {
            "Mar ou sem dado",
            "Tropical úmido (floresta equatorial)", "Tropical de monção", "Tropical de savana (inverno seco)",
            "Desértico quente", "Desértico frio", "Semiárido quente (estepe)", "Semiárido frio (estepe)",
            "Mediterrâneo, verão quente", "Mediterrâneo, verão ameno", "Mediterrâneo, verão frio",
            "Subtropical de inverno seco, verão quente", "Subtropical de altitude, inverno seco", "Subtropical de altitude, inverno seco e verão frio",
            "Subtropical úmido", "Temperado oceânico", "Subpolar oceânico",
            "Continental de verão seco e quente", "Continental de verão seco e ameno", "Continental de verão seco e frio", "Continental de verão seco, inverno extremo",
            "Continental de inverno seco, verão quente", "Continental de inverno seco, verão ameno", "Subártico de inverno seco", "Subártico de inverno seco extremo",
            "Continental úmido, verão quente", "Continental úmido, verão ameno", "Subártico (taiga)", "Subártico de inverno extremo",
            "Tundra", "Gelo permanente",
        };

        /// <summary>Cores da legenda oficial de Beck et al. (RGB 0-255).</summary>
        static readonly byte[,] Rgb =
        {
            { 0, 0, 0 },
            { 0, 0, 255 }, { 0, 120, 255 }, { 70, 170, 250 },
            { 255, 0, 0 }, { 255, 150, 150 }, { 245, 165, 0 }, { 255, 220, 100 },
            { 255, 255, 0 }, { 200, 200, 0 }, { 150, 150, 0 },
            { 150, 255, 150 }, { 100, 200, 100 }, { 50, 150, 50 },
            { 200, 255, 80 }, { 100, 255, 80 }, { 50, 200, 0 },
            { 255, 0, 255 }, { 200, 0, 200 }, { 150, 50, 150 }, { 150, 100, 150 },
            { 170, 175, 255 }, { 90, 120, 220 }, { 75, 80, 180 }, { 50, 0, 135 },
            { 0, 255, 255 }, { 55, 200, 255 }, { 0, 125, 125 }, { 0, 70, 95 },
            { 178, 178, 178 }, { 102, 102, 102 },
        };

        public static Color32 Color(int cls)
        {
            if (cls <= 0 || cls > ClassCount) return new Color32(0, 0, 0, 0);
            return new Color32(Rgb[cls, 0], Rgb[cls, 1], Rgb[cls, 2], 255);
        }

        /// <summary>Grupos principais (A..E) para a legenda: primeira e última classe de cada um.</summary>
        public static readonly (string name, int first, int last)[] Groups =
        {
            ("A  tropical", 1, 3), ("B  seco", 4, 7), ("C  temperado", 8, 16), ("D  continental", 17, 28), ("E  polar", 29, 30),
        };

        /// <summary>
        /// Classifica um lugar a partir de 12 médias mensais: temperatura do ar (°C) e chuva (mm no mês).
        /// Regras de Beck et al. (2018, 2023), que seguem Peel et al. (2007). "Verão" é a metade do ano
        /// (out-mar ou abr-set) mais quente, então vale nos dois hemisférios e em qualquer planeta com
        /// ano dividido em 12 partes iguais; nada aqui depende da Terra.
        /// </summary>
        public static int Classify(float[] t, float[] p)
        {
            if (t == null || p == null || t.Length != 12 || p.Length != 12) return 0;
            float mat = 0f, map = 0f, tCold = float.MaxValue, tHot = float.MinValue, pDry = float.MaxValue;
            int warmMonths = 0;
            for (int m = 0; m < 12; m++)
            {
                mat += t[m] / 12f; map += p[m];
                tCold = Mathf.Min(tCold, t[m]); tHot = Mathf.Max(tHot, t[m]); pDry = Mathf.Min(pDry, p[m]);
                if (t[m] > 10f) warmMonths++;
            }

            // metades do ano: abr-set (índices 3..8) e out-mar
            float tAs = 0f, tOm = 0f;
            for (int m = 0; m < 12; m++) { if (m >= 3 && m <= 8) tAs += t[m]; else tOm += t[m]; }
            bool summerAs = tAs >= tOm;
            float pSum = 0f, pWin = 0f, psDry = float.MaxValue, psWet = 0f, pwDry = float.MaxValue, pwWet = 0f;
            for (int m = 0; m < 12; m++)
            {
                bool summer = (m >= 3 && m <= 8) == summerAs;
                if (summer) { pSum += p[m]; psDry = Mathf.Min(psDry, p[m]); psWet = Mathf.Max(psWet, p[m]); }
                else { pWin += p[m]; pwDry = Mathf.Min(pwDry, p[m]); pwWet = Mathf.Max(pwWet, p[m]); }
            }

            float pTh = pWin >= 0.7f * map ? 2f * mat : pSum >= 0.7f * map ? 2f * mat + 28f : 2f * mat + 14f;

            // E: polar (mês mais quente abaixo de 10 °C)
            if (tHot < 10f) return tHot > 0f ? 29 : 30;

            // B: seco
            if (map < 10f * pTh)
            {
                bool desert = map < 5f * pTh, hot = mat >= 18f;
                return desert ? (hot ? 4 : 5) : (hot ? 6 : 7);
            }

            // A: tropical
            if (tCold >= 18f)
            {
                if (pDry >= 60f) return 1;
                if (pDry >= 100f - map / 25f) return 2;
                return 3;
            }

            // C e D: segunda letra (s = verão seco, w = inverno seco, f = sem estação seca)
            bool s = psDry < 40f && psDry < pwWet / 3f;
            bool w = pwDry < psWet / 10f;
            if (s && w) { if (pSum > pWin) s = false; else w = false; }
            int second = s ? 0 : w ? 1 : 2;   // ordem das classes: s, w, f

            // terceira letra: a = verão quente, b = ameno, c = frio, d = inverno extremo (só D)
            int third = tHot >= 22f ? 0 : warmMonths >= 4 ? 1 : 2;

            if (tCold > 0f)
            {
                // C: 8 Csa, 11 Cwa, 14 Cfa (3 classes por segunda letra)
                return 8 + second * 3 + third;
            }
            if (third == 2 && tCold < -38f) third = 3;
            // D: 17 Dsa, 21 Dwa, 25 Dfa (4 classes por segunda letra)
            return 17 + second * 4 + third;
        }

        // ---------- Mapa real (Beck et al. 2023) ----------

        /// <summary>Mapa lat-lon de classes: linha 0 no norte, coluna 0 em 180° O.</summary>
        public sealed class Map
        {
            public int Width, Height;
            public byte[] Classes;

            public int Sample(float latDeg, float lonDeg)
            {
                int r = Mathf.Clamp((int)((90f - latDeg) / 180f * Height), 0, Height - 1);
                float x = (lonDeg + 180f) / 360f;
                x -= Mathf.Floor(x);
                int c = Mathf.Clamp((int)(x * Width), 0, Width - 1);
                return Classes[r * Width + c];
            }

            /// <summary>Textura de cores (sul em v = 0, como a do relevo); alfa 0 = mar ou sem dado.</summary>
            public Texture2D ToTexture()
            {
                var px = new Color32[Width * Height];
                var pal = new Color32[ClassCount + 1];
                for (int k = 0; k <= ClassCount; k++) pal[k] = Color(k);
                for (int r = 0; r < Height; r++)
                {
                    int src = r * Width, dst = (Height - 1 - r) * Width;
                    for (int c = 0; c < Width; c++)
                    {
                        int k = Classes[src + c];
                        px[dst + c] = k <= ClassCount ? pal[k] : pal[0];
                    }
                }
                var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, true);
                tex.SetPixels32(px);
                tex.wrapModeU = TextureWrapMode.Repeat;
                tex.wrapModeV = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Trilinear;
                tex.anisoLevel = 4;
                tex.Apply(true, true);
                return tex;
            }
        }

        static Map _observed;
        static bool _observedTried;

        /// <summary>
        /// Mapa real de Beck et al. (2023), período 1991-2020, ~9 km (licença CC BY 4.0).
        /// Gerado por Tools/fetch_camadas_reais.py. Nulo se o arquivo não estiver no projeto.
        /// Formato: gzip de "KG01", largura e altura (int32) e um byte de classe por pixel, norte primeiro.
        /// </summary>
        public static Map Observed
        {
            get
            {
                if (_observedTried) return _observed;
                _observedTried = true;
                var asset = Resources.Load<TextAsset>("koppen_beck");
                if (asset == null) { Debug.LogWarning("[Köppen] Resources/koppen_beck.bytes não encontrado (rode Tools/fetch_camadas_reais.py)."); return null; }
                try
                {
                    using var gz = new GZipStream(new MemoryStream(asset.bytes), CompressionMode.Decompress);
                    using var ms = new MemoryStream();
                    gz.CopyTo(ms);
                    var b = ms.ToArray();
                    if (b.Length < 12 || b[0] != 'K' || b[1] != 'G' || b[2] != '0' || b[3] != '1') throw new InvalidDataException("cabeçalho");
                    int w = BitConverter.ToInt32(b, 4), h = BitConverter.ToInt32(b, 8);
                    if (w <= 0 || h <= 0 || b.Length != 12 + w * h) throw new InvalidDataException("tamanho");
                    var cls = new byte[w * h];
                    Buffer.BlockCopy(b, 12, cls, 0, cls.Length);
                    _observed = new Map { Width = w, Height = h, Classes = cls };
                }
                catch (Exception e) { Debug.LogError("[Köppen] arquivo inválido: " + e.Message); }
                Resources.UnloadAsset(asset);
                return _observed;
            }
        }
    }
}
