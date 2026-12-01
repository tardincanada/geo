using System;
using System.Collections.Generic;

namespace Planeta
{
    /// <summary>
    /// Malha de cubo esférico equiangular: um cubo "inflado" até virar esfera, 6 faces de N x N
    /// células quase do mesmo tamanho (a maior tem ~1,3x a área da menor). Não há polos especiais:
    /// a física enxerga só células, arestas e vértices, então serve para qualquer planeta.
    ///
    /// Coordenadas na esfera unitária com Z = polo norte, X = (lat 0, lon 0), Y = (lat 0, lon 90 L).
    /// Células: índice = (face * N + j) * N + i. Vértices (cantos) são compartilhados entre faces.
    /// Cada célula tem 4 arestas, na ordem: 0 = (i,j)-(i+1,j), 1 = (i+1,j)-(i+1,j+1),
    /// 2 = (i+1,j+1)-(i,j+1), 3 = (i,j+1)-(i,j).
    /// Medidas na esfera unitária (radianos, esterradianos); multiplique pelo raio para metros.
    /// </summary>
    public class CubeGrid
    {
        public readonly int N;
        public readonly int CellCount, VertexCount;

        // células
        public readonly double[] CX, CY, CZ;      // centro (vetor unitário)
        public readonly float[] Lat, Lon;         // graus
        public readonly double[] Area;            // esterradianos
        public readonly int[] CellVert;           // 4 por célula: (i,j), (i+1,j), (i+1,j+1), (i,j+1)
        public readonly int[] Nb;                 // 4 por célula: vizinho do outro lado de cada aresta
        public readonly double[] EdgeLen;         // 4 por célula: comprimento da aresta (rad)
        public readonly double[] EdgeDist;        // 4 por célula: distância centro a centro (rad)
        public readonly float[] ENx, ENy, ENz;    // 4 por célula: normal da aresta, para fora, tangente à esfera

        // vértices
        public readonly double[] VX, VY, VZ;
        public readonly float[] VLat, VLon;
        public readonly int[] VCells;             // até 4 por vértice (-1 = não existe; cantos do cubo têm 3)
        public readonly int[] VNb;                // até 4 vértices vizinhos (-1 = não existe)
        public readonly double[] VNbDist;         // distância a cada vizinho (rad)
        public readonly float[] GWx, GWy, GWz;    // gradiente no vértice: soma de GW[k] * campo[VCells[k]] (por radiano)
        public readonly double[] VArea;           // área da célula dual em volta do vértice (sr)
        readonly int[] _vertAt;                   // (face, i, j) com i,j em 0..N -> vértice

        // eixos das faces: centro, direção de i, direção de j
        static readonly double[,] FaceC = { { 1, 0, 0 }, { 0, 1, 0 }, { -1, 0, 0 }, { 0, -1, 0 }, { 0, 0, 1 }, { 0, 0, -1 } };
        static readonly double[,] FaceU = { { 0, 1, 0 }, { -1, 0, 0 }, { 0, -1, 0 }, { 1, 0, 0 }, { 0, 1, 0 }, { 0, 1, 0 } };
        static readonly double[,] FaceV = { { 0, 0, 1 }, { 0, 0, 1 }, { 0, 0, 1 }, { 0, 0, 1 }, { -1, 0, 0 }, { 1, 0, 0 } };

        public int Cell(int face, int i, int j) => (face * N + j) * N + i;
        public int VertexAt(int face, int i, int j) => _vertAt[(face * (N + 1) + j) * (N + 1) + i];

        public CubeGrid(int n)
        {
            N = n;
            CellCount = 6 * n * n;
            int np = n + 1;

            // ----- vértices (sem repetição entre faces) -----
            var vx = new List<double>(); var vy = new List<double>(); var vz = new List<double>();
            var map = new Dictionary<(long, long, long), int>();
            _vertAt = new int[6 * np * np];
            for (int f = 0; f < 6; f++)
            for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                FacePoint(f, -Math.PI / 4 + i * Math.PI / 2 / n, -Math.PI / 4 + j * Math.PI / 2 / n, out double x, out double y, out double z);
                var key = ((long)Math.Round(x * 1e7), (long)Math.Round(y * 1e7), (long)Math.Round(z * 1e7));
                if (!map.TryGetValue(key, out int id))
                {
                    id = vx.Count; map[key] = id;
                    vx.Add(x); vy.Add(y); vz.Add(z);
                }
                _vertAt[(f * np + j) * np + i] = id;
            }
            VertexCount = vx.Count;
            VX = vx.ToArray(); VY = vy.ToArray(); VZ = vz.ToArray();
            VLat = new float[VertexCount]; VLon = new float[VertexCount];
            for (int k = 0; k < VertexCount; k++) ToLatLon(VX[k], VY[k], VZ[k], out VLat[k], out VLon[k]);

            // ----- células -----
            CX = new double[CellCount]; CY = new double[CellCount]; CZ = new double[CellCount];
            Lat = new float[CellCount]; Lon = new float[CellCount];
            Area = new double[CellCount];
            CellVert = new int[4 * CellCount];
            for (int f = 0; f < 6; f++)
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int c = Cell(f, i, j);
                FacePoint(f, -Math.PI / 4 + (i + 0.5) * Math.PI / 2 / n, -Math.PI / 4 + (j + 0.5) * Math.PI / 2 / n, out CX[c], out CY[c], out CZ[c]);
                ToLatLon(CX[c], CY[c], CZ[c], out Lat[c], out Lon[c]);
                int a = VertexAt(f, i, j), b = VertexAt(f, i + 1, j), d = VertexAt(f, i + 1, j + 1), e = VertexAt(f, i, j + 1);
                CellVert[4 * c] = a; CellVert[4 * c + 1] = b; CellVert[4 * c + 2] = d; CellVert[4 * c + 3] = e;
                Area[c] = TriArea(a, b, d) + TriArea(a, d, e);
            }

            // ----- arestas e vizinhos -----
            Nb = new int[4 * CellCount];
            EdgeLen = new double[4 * CellCount]; EdgeDist = new double[4 * CellCount];
            ENx = new float[4 * CellCount]; ENy = new float[4 * CellCount]; ENz = new float[4 * CellCount];
            var edgeOwner = new Dictionary<(int, int), int>();
            for (int c = 0; c < CellCount; c++)
            for (int e = 0; e < 4; e++)
            {
                int va = CellVert[4 * c + e], vb = CellVert[4 * c + (e + 1) % 4];
                var key = va < vb ? (va, vb) : (vb, va);
                if (edgeOwner.TryGetValue(key, out int slot))
                {
                    int other = slot / 4;
                    Nb[4 * c + e] = other; Nb[slot] = c;
                }
                else edgeOwner[key] = 4 * c + e;
            }
            for (int c = 0; c < CellCount; c++)
            for (int e = 0; e < 4; e++)
            {
                int s = 4 * c + e;
                int va = CellVert[s], vb = CellVert[4 * c + (e + 1) % 4];
                EdgeLen[s] = Arc(VX[va], VY[va], VZ[va], VX[vb], VY[vb], VZ[vb]);
                int o = Nb[s];
                EdgeDist[s] = Arc(CX[c], CY[c], CZ[c], CX[o], CY[o], CZ[o]);
                // normal: perpendicular ao grande círculo da aresta, apontando para longe do centro da célula
                double mx = VX[va] + VX[vb], my = VY[va] + VY[vb], mz = VZ[va] + VZ[vb];
                double nx = VY[va] * VZ[vb] - VZ[va] * VY[vb];
                double ny = VZ[va] * VX[vb] - VX[va] * VZ[vb];
                double nz = VX[va] * VY[vb] - VY[va] * VX[vb];
                // tira a componente radial no ponto médio
                double ml = Math.Sqrt(mx * mx + my * my + mz * mz); mx /= ml; my /= ml; mz /= ml;
                double dr = nx * mx + ny * my + nz * mz; nx -= dr * mx; ny -= dr * my; nz -= dr * mz;
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz); nx /= nl; ny /= nl; nz /= nl;
                if (nx * (mx - CX[c]) + ny * (my - CY[c]) + nz * (mz - CZ[c]) < 0) { nx = -nx; ny = -ny; nz = -nz; }
                ENx[s] = (float)nx; ENy[s] = (float)ny; ENz[s] = (float)nz;
            }

            // ----- vértices: células em volta, vizinhos, área dual, pesos do gradiente -----
            VCells = new int[4 * VertexCount]; VNb = new int[4 * VertexCount]; VNbDist = new double[4 * VertexCount];
            for (int k = 0; k < VCells.Length; k++) { VCells[k] = -1; VNb[k] = -1; }
            var nC = new int[VertexCount]; var nN = new int[VertexCount];
            VArea = new double[VertexCount];
            for (int c = 0; c < CellCount; c++)
            for (int e = 0; e < 4; e++)
            {
                int v = CellVert[4 * c + e];
                if (nC[v] < 4) VCells[4 * v + nC[v]++] = c;
                VArea[v] += Area[c] / 4.0;
                int w = CellVert[4 * c + (e + 1) % 4];
                AddNb(v, w, nN); AddNb(w, v, nN);
            }
            GWx = new float[4 * VertexCount]; GWy = new float[4 * VertexCount]; GWz = new float[4 * VertexCount];
            for (int v = 0; v < VertexCount; v++) GradientWeights(v);
        }

        void AddNb(int v, int w, int[] count)
        {
            for (int k = 0; k < count[v]; k++) if (VNb[4 * v + k] == w) return;
            if (count[v] >= 4) return;
            VNb[4 * v + count[v]] = w;
            VNbDist[4 * v + count[v]] = Arc(VX[v], VY[v], VZ[v], VX[w], VY[w], VZ[w]);
            count[v]++;
        }

        /// <summary>
        /// Mínimos quadrados no plano tangente: campo ~ h0 + g . d, d = posição do centro da célula
        /// vista do vértice (projeção gnomônica). Guarda pesos para g = soma(peso_k * campo_k).
        /// </summary>
        void GradientWeights(int v)
        {
            double px = VX[v], py = VY[v], pz = VZ[v];
            Basis(px, py, pz, out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
            int m = 0;
            var dx = new double[4]; var dy = new double[4];
            for (int k = 0; k < 4; k++)
            {
                int c = VCells[4 * v + k];
                if (c < 0) break;
                double dot = CX[c] * px + CY[c] * py + CZ[c] * pz;
                double qx = CX[c] / dot - px, qy = CY[c] / dot - py, qz = CZ[c] / dot - pz;
                dx[k] = qx * ex + qy * ey + qz * ez;
                dy[k] = qx * nx + qy * ny + qz * nz;
                m++;
            }
            // matriz normal 3x3 para (h0, gx, gy)
            double s1 = m, sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            for (int k = 0; k < m; k++) { sx += dx[k]; sy += dy[k]; sxx += dx[k] * dx[k]; sxy += dx[k] * dy[k]; syy += dy[k] * dy[k]; }
            var M = new double[3, 3] { { s1, sx, sy }, { sx, sxx, sxy }, { sy, sxy, syy } };
            var inv = Invert3(M);
            for (int k = 0; k < m; k++)
            {
                // linha do campo k na equação normal: (1, dx, dy)
                double gx = inv[1, 0] + inv[1, 1] * dx[k] + inv[1, 2] * dy[k];
                double gy = inv[2, 0] + inv[2, 1] * dx[k] + inv[2, 2] * dy[k];
                GWx[4 * v + k] = (float)(gx * ex + gy * nx);
                GWy[4 * v + k] = (float)(gx * ey + gy * ny);
                GWz[4 * v + k] = (float)(gx * ez + gy * nz);
            }
        }

        static double[,] Invert3(double[,] a)
        {
            double det = a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1])
                       - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0])
                       + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
            var r = new double[3, 3];
            r[0, 0] = (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) / det;
            r[0, 1] = (a[0, 2] * a[2, 1] - a[0, 1] * a[2, 2]) / det;
            r[0, 2] = (a[0, 1] * a[1, 2] - a[0, 2] * a[1, 1]) / det;
            r[1, 0] = (a[1, 2] * a[2, 0] - a[1, 0] * a[2, 2]) / det;
            r[1, 1] = (a[0, 0] * a[2, 2] - a[0, 2] * a[2, 0]) / det;
            r[1, 2] = (a[0, 2] * a[1, 0] - a[0, 0] * a[1, 2]) / det;
            r[2, 0] = (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]) / det;
            r[2, 1] = (a[0, 1] * a[2, 0] - a[0, 0] * a[2, 1]) / det;
            r[2, 2] = (a[0, 0] * a[1, 1] - a[0, 1] * a[1, 0]) / det;
            return r;
        }

        // ---------- Geometria ----------

        static void FacePoint(int f, double alpha, double beta, out double x, out double y, out double z)
        {
            double ta = Math.Tan(alpha), tb = Math.Tan(beta);
            x = FaceC[f, 0] + ta * FaceU[f, 0] + tb * FaceV[f, 0];
            y = FaceC[f, 1] + ta * FaceU[f, 1] + tb * FaceV[f, 1];
            z = FaceC[f, 2] + ta * FaceU[f, 2] + tb * FaceV[f, 2];
            double l = Math.Sqrt(x * x + y * y + z * z);
            x /= l; y /= l; z /= l;
        }

        public static void ToLatLon(double x, double y, double z, out float lat, out float lon)
        {
            lat = (float)(Math.Asin(Math.Max(-1.0, Math.Min(1.0, z))) * 180.0 / Math.PI);
            lon = (float)(Math.Atan2(y, x) * 180.0 / Math.PI);
        }

        public static void FromLatLon(double latDeg, double lonDeg, out double x, out double y, out double z)
        {
            double la = latDeg * Math.PI / 180.0, lo = lonDeg * Math.PI / 180.0;
            x = Math.Cos(la) * Math.Cos(lo); y = Math.Cos(la) * Math.Sin(lo); z = Math.Sin(la);
        }

        /// <summary>Base local leste/norte num ponto (no polo, leste = +Y).</summary>
        public static void Basis(double x, double y, double z, out double ex, out double ey, out double ez,
                                 out double nx, out double ny, out double nz)
        {
            double h = Math.Sqrt(x * x + y * y);
            if (h < 1e-9) { ex = 0; ey = 1; ez = 0; }
            else { ex = -y / h; ey = x / h; ez = 0; }
            // norte = p x leste
            nx = y * ez - z * ey; ny = z * ex - x * ez; nz = x * ey - y * ex;
        }

        static double Arc(double ax, double ay, double az, double bx, double by, double bz)
        {
            double cx = ay * bz - az * by, cy = az * bx - ax * bz, cz = ax * by - ay * bx;
            return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), ax * bx + ay * by + az * bz);
        }

        double TriArea(int a, int b, int c)
        {
            // fórmula de Van Oosterom e Strackee
            double ax = VX[a], ay = VY[a], az = VZ[a], bx = VX[b], by = VY[b], bz = VZ[b], cx = VX[c], cy = VY[c], cz = VZ[c];
            double triple = ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
            double den = 1 + (ax * bx + ay * by + az * bz) + (bx * cx + by * cy + bz * cz) + (cx * ax + cy * ay + cz * az);
            return Math.Abs(2.0 * Math.Atan2(triple, den));
        }

        // ---------- Localizar um ponto ----------

        /// <summary>
        /// Célula que contém o ponto, e a posição dentro dela (fi, fj em 0..1, no sentido de i e j).
        /// Os 4 cantos, para interpolar, são CellVert[4c+0..3] com pesos
        /// (1-fi)(1-fj), fi(1-fj), fi fj, (1-fi) fj.
        /// </summary>
        public int Locate(double x, double y, double z, out float fi, out float fj)
        {
            int f;
            double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
            if (ax >= ay && ax >= az) f = x > 0 ? 0 : 2;
            else if (ay >= az) f = y > 0 ? 1 : 3;
            else f = z > 0 ? 4 : 5;
            double dc = x * FaceC[f, 0] + y * FaceC[f, 1] + z * FaceC[f, 2];
            double du = x * FaceU[f, 0] + y * FaceU[f, 1] + z * FaceU[f, 2];
            double dv = x * FaceV[f, 0] + y * FaceV[f, 1] + z * FaceV[f, 2];
            double a = (Math.Atan(du / dc) + Math.PI / 4) / (Math.PI / 2) * N;
            double b = (Math.Atan(dv / dc) + Math.PI / 4) / (Math.PI / 2) * N;
            int i = (int)Math.Floor(a), j = (int)Math.Floor(b);
            if (i < 0) i = 0; else if (i > N - 1) i = N - 1;
            if (j < 0) j = 0; else if (j > N - 1) j = N - 1;
            fi = (float)Math.Max(0.0, Math.Min(1.0, a - i));
            fj = (float)Math.Max(0.0, Math.Min(1.0, b - j));
            return Cell(f, i, j);
        }

        public int LocateLatLon(double latDeg, double lonDeg, out float fi, out float fj)
        {
            FromLatLon(latDeg, lonDeg, out double x, out double y, out double z);
            return Locate(x, y, z, out fi, out fj);
        }

        /// <summary>Para uma malha com o dobro de resolução (fina = 2N): a célula grossa que contém a fina.</summary>
        public int Parent(CubeGrid fine, int fineCell)
        {
            int n = fine.N;
            int f = fineCell / (n * n), rem = fineCell % (n * n), j = rem / n, i = rem % n;
            return Cell(f, i / 2, j / 2);
        }

        /// <summary>Na malha fina (2N), o vértice que fica no centro da célula grossa (f, I, J).</summary>
        public int CenterVertexIn(CubeGrid fine, int coarseCell)
        {
            int f = coarseCell / (N * N), rem = coarseCell % (N * N), j = rem / N, i = rem % N;
            return fine.VertexAt(f, 2 * i + 1, 2 * j + 1);
        }
    }
}
