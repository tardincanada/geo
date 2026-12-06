using System;

namespace Planeta
{
    /// <summary>
    /// Zonas de Köppen calculadas numa grade fina (1/4°) a partir das médias mensais por célula: os valores
    /// vão das células para os vértices (média) e são interpolados dentro de cada célula, a temperatura desce
    /// pela altitude do relevo fino (6,5 K/km) e a costa vem do relevo fino. Esconde a malha e dá zonas próprias
    /// às montanhas. Roda fora da thread do Unity. Grade: linha 0 no sul (como as texturas), coluna 0 em 180° O.
    /// </summary>
    public static class KoppenRaster
    {
        public const int W = 1440, H = 720;

        /// <summary>
        /// tSea: T ao nível do mar (°C) por mês e célula (referencial da simulação); p: chuva (mm/mês).
        /// iceMelt: fração do gelo do início que derreteu (tira essa fração do gelo do relevo fino); iceGrow: metros de
        /// gelo novo acima do início. Ambos interpolados pelos vértices (sem degraus na borda das células); podem ser null.
        /// isSea: mar por célula (só sem o relevo fino). relief: relevo fino na geografia (null = só as células).
        /// </summary>
        public static byte[] Classify(CubeGrid g, Scenario sc, float[][] tSea, float[][] p, float[] iceMelt, float[] iceGrow, bool[] isSea, ReliefMap relief)
        {
            int nv = g.VertexCount;
            var vt = new float[12][]; var vp = new float[12][];
            for (int m = 0; m < 12; m++)
            {
                vt[m] = new float[nv]; vp[m] = new float[nv];
                for (int v = 0; v < nv; v++)
                {
                    float st = 0f, sp = 0f; int k = 0;
                    for (int q = 0; q < 4; q++)
                    {
                        int c = g.VCells[4 * v + q];
                        if (c < 0) continue;
                        st += tSea[m][c]; sp += p[m][c]; k++;
                    }
                    if (k > 0) { vt[m][v] = st / k; vp[m][v] = sp / k; }
                }
            }
            float[] vMelt = null, vGrow = null;
            if (iceMelt != null && iceGrow != null)
            {
                vMelt = new float[nv]; vGrow = new float[nv];
                for (int v = 0; v < nv; v++)
                {
                    float sm = 0f, sg = 0f; int k = 0;
                    for (int q = 0; q < 4; q++) { int c = g.VCells[4 * v + q]; if (c < 0) continue; sm += iceMelt[c]; sg += iceGrow[c]; k++; }
                    if (k > 0) { vMelt[v] = sm / k; vGrow[v] = sg / k; }
                }
            }
            var o = new byte[W * H];
            var t12 = new float[12]; var p12 = new float[12];
            for (int r = 0; r < H; r++)
            {
                double lat = -90.0 + (r + 0.5) * 180.0 / H;
                for (int col = 0; col < W; col++)
                {
                    double lon = -180.0 + (col + 0.5) * 360.0 / W;
                    sc.GeoToPhys(lat, lon, out double plat, out double plon);
                    int cell = g.LocateLatLon(plat, plon, out float fi, out float fj);
                    int v0 = g.CellVert[4 * cell], v1 = g.CellVert[4 * cell + 1], v2 = g.CellVert[4 * cell + 2], v3 = g.CellVert[4 * cell + 3];
                    float w0 = (1 - fi) * (1 - fj), w1 = fi * (1 - fj), w2 = fi * fj, w3 = (1 - fi) * fj;
                    float melt = 0f, grow = 0f;
                    if (vMelt != null)
                    {
                        melt = w0 * vMelt[v0] + w1 * vMelt[v1] + w2 * vMelt[v2] + w3 * vMelt[v3];
                        grow = w0 * vGrow[v0] + w1 * vGrow[v1] + w2 * vGrow[v2] + w3 * vGrow[v3];
                    }
                    float elev;
                    if (relief != null)
                    {
                        int ri = relief.IndexAt(lat, lon);
                        if (relief.IsSea(ri)) continue;
                        elev = Math.Max(0f, relief.Surface(ri) - relief.SeaLevel - melt * relief.Ice(ri) + grow);
                    }
                    else
                    {
                        if (isSea != null && isSea[cell]) continue;
                        elev = grow;
                    }
                    float dz = ClimateModel.LapseRate * elev;
                    for (int m = 0; m < 12; m++)
                    {
                        var a = vt[m]; var b = vp[m];
                        t12[m] = w0 * a[v0] + w1 * a[v1] + w2 * a[v2] + w3 * a[v3] - dz;
                        p12[m] = Math.Max(0f, w0 * b[v0] + w1 * b[v1] + w2 * b[v2] + w3 * b[v3]);
                    }
                    o[r * W + col] = (byte)KoppenGeiger.Classify(t12, p12);
                }
            }
            return o;
        }

        /// <summary>O mapa real (Beck) na mesma grade, para comparar quando não há a Terra do modelo.</summary>
        public static byte[] FromMap(KoppenGeiger.Map map)
        {
            if (map == null) return null;
            float[] vMelt = null, vGrow = null;
            if (iceMelt != null && iceGrow != null)
            {
                vMelt = new float[nv]; vGrow = new float[nv];
                for (int v = 0; v < nv; v++)
                {
                    float sm = 0f, sg = 0f; int k = 0;
                    for (int q = 0; q < 4; q++) { int c = g.VCells[4 * v + q]; if (c < 0) continue; sm += iceMelt[c]; sg += iceGrow[c]; k++; }
                    if (k > 0) { vMelt[v] = sm / k; vGrow[v] = sg / k; }
                }
            }
            var o = new byte[W * H];
            for (int r = 0; r < H; r++)
            {
                float lat = -90f + (r + 0.5f) * 180f / H;
                for (int c = 0; c < W; c++) o[r * W + c] = (byte)map.Sample(lat, -180f + (c + 0.5f) * 360f / W);
            }
            return o;
        }
    }
}
