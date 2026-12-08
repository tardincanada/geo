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
            var geo = GeometryFor(g, sc, relief);
            for (int r = 0; r < H; r++)
            {
                for (int col = 0; col < W; col++)
                {
                    int k = r * W + col;
                    int cell = geo.Cell[k];
                    float fi = geo.Fi[k], fj = geo.Fj[k];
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
                        int ri = geo.Relief[k];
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
                    o[k] = (byte)KoppenGeiger.Classify(t12, p12);
                }
            }
            return o;
        }

        /// <summary>
        /// Para cada pixel da grade fina: a célula da malha que o contém, a posição dentro dela e o pixel do relevo fino.
        /// Só depende das malhas, do eixo do cenário e do tamanho do relevo, então é calculado uma vez e reaproveitado
        /// a cada mês (antes eram 1 milhão de localizações com seno, cosseno e arco-tangente por mapa). Mesmo resultado.
        /// </summary>
        sealed class Geometry
        {
            public CubeGrid Grid; public double[,] Rotation; public int ReliefW, ReliefH;
            public int[] Cell, Relief; public float[] Fi, Fj;
        }
        static readonly object GeoLock = new object();
        static Geometry _geoA, _geoB;   // as duas últimas (o mapa do cenário e o da referência na Terra)

        static Geometry GeometryFor(CubeGrid g, Scenario sc, ReliefMap relief)
        {
            var rot = sc.Rotated ? sc.Matrix : null;   // sem novo polo a geografia é o referencial físico
            int rw = relief != null ? relief.W : 0, rh = relief != null ? relief.H : 0;
            lock (GeoLock)
            {
                foreach (var x in new[] { _geoA, _geoB })
                    if (x != null && x.Grid == g && x.Rotation == rot && x.ReliefW == rw && x.ReliefH == rh)
                    {
                        if (x == _geoB) { _geoB = _geoA; _geoA = x; }
                        return x;
                    }
            }
            var geo = new Geometry { Grid = g, Rotation = rot, ReliefW = rw, ReliefH = rh, Cell = new int[W * H], Relief = new int[W * H], Fi = new float[W * H], Fj = new float[W * H] };
            for (int r = 0; r < H; r++)
            {
                double lat = -90.0 + (r + 0.5) * 180.0 / H;
                for (int col = 0; col < W; col++)
                {
                    double lon = -180.0 + (col + 0.5) * 360.0 / W;
                    int k = r * W + col;
                    sc.GeoToPhys(lat, lon, out double plat, out double plon);
                    geo.Cell[k] = g.LocateLatLon(plat, plon, out geo.Fi[k], out geo.Fj[k]);
                    geo.Relief[k] = relief != null ? relief.IndexAt(lat, lon) : -1;
                }
            }
            lock (GeoLock) { _geoB = _geoA; _geoA = geo; }
            return geo;
        }

        /// <summary>O mapa real (Beck) na mesma grade, para comparar quando não há a Terra do modelo.</summary>
        public static byte[] FromMap(KoppenGeiger.Map map)
        {
            if (map == null) return null;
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
