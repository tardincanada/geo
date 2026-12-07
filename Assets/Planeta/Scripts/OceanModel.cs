using System;
using System.Threading.Tasks;

namespace Planeta
{
    /// <summary>
    /// Oceano de gravidade reduzida (1,5 camada) na malha de cubo esférico (N = 96, ~0,94°).
    ///
    /// Uma camada superior ativa (termoclina, ~400 m) sobre água profunda parada:
    ///   dv/dt = -f k x v - g' grad h + tau/(rho H0) - r v + A lap(v)
    ///   dh/dt = -div((H0 + h) v) - h/tau   (ou -H0 div(v) no modo linear)   (tau ~5 anos: mistura vertical)
    /// h = deslocamento da termoclina (m, positivo = mais funda), no centro das células.
    /// v = velocidade média da camada, vetor 3D tangente à esfera, nos vértices (como a grade B).
    ///
    /// Tudo vem dos dados do planeta: costas, relevo fino (istmos e estreitos), raio e rotação
    /// (com sinal). Nada é ajustado para bacias específicas da Terra, e não há polos especiais.
    ///
    /// Esquema: avançado-atrasado (h primeiro, depois velocidades com o h novo),
    /// Coriolis Crank-Nicolson (neutro).
    /// </summary>
    public partial class OceanModel
    {
        public const float StepSeconds = 3600f;

        // ---------- Planeta ----------
        public double RadiusM = 6.371e6;
        public double OmegaRadS = 7.292e-5;   // positivo = gira de oeste para leste como a Terra

        // ---------- Constantes ----------
        const float Gp = 0.02f;               // gravidade reduzida (m/s²)
        const float H0 = 400f;                // espessura da camada superior em repouso (m)
        const float Rho = 1025f;
        const float Drag = 1f / (2f * 365f * 86400f);
        /// <summary>Viscosidade lateral (m²/s).</summary>
        public float Visc = 4e4f;
        /// <summary>
        /// Advecção do momento (u·∇)u, a inércia da corrente: deixa um jato forte seguir reto em vez de colar na costa
        /// (separação da corrente de contorno oeste, como a do Golfo em Hatteras). Esquema upwind nos vértices.
        /// </summary>
        public bool MomentumAdvection = false;
        /// <summary>Mistura vertical: a termoclina relaxa para o repouso nesse tempo (anos).</summary>
        public float TauHYears = 20f;
        /// <summary>
        /// Difusão da espessura h entre células vizinhas (m²/s). Na malha B (h nas células, velocidade nos vértices)
        /// um xadrez em h não gera gradiente nos vértices e nunca se desfaz sozinho; este termo apaga esse ruído
        /// de uma célula para outra em ~1 semana e mexe pouco nas feições maiores.
        /// </summary>
        public float HDiff = 1500f;
        /// <summary>
        /// Continuidade não linear: o fluxo de massa usa a espessura local da camada (H0 + h), não H0 fixo.
        /// Onde a camada quente é fina (latitudes altas), a mesma vazão precisa de correntes mais rápidas,
        /// e elas levam mais calor para o norte. Falso = modelo linear antigo.
        /// </summary>
        public bool NonlinearContinuity = false;
        /// <summary>Espessura mínima da camada de cima (m) no modo não linear.</summary>
        public const float MinThick = 50f;
        /// <summary>Espessura mínima usada para espalhar a tensão do vento (m).</summary>
        const float MinWindThick = 100f;
        /// <summary>Profundidade média do fundo em cada célula (m, negativa no mar).</summary>
        public float[] Bed { get; private set; }
        /// <summary>Altitude da superfície (terra ou gelo; 0 no mar), para o caminho dos rios.</summary>
        public float[] SurfaceElev { get; private set; }
        readonly float[] _hDiffW;
        /// <summary>
        /// Subida (positiva) ou descida da água por Ekman na base da camada de mistura (m/s), por célula:
        /// divergência do transporte que o vento empurra para o lado (direita no hemisfério com f > 0).
        /// Só diagnóstico; o clima usa para trazer água fria de baixo (equador, costas leste, Antártica).
        /// </summary>
        public float[] EkmanW { get; private set; }
        readonly float[] _mx, _my, _mz;
        /// <summary>Atrito de Ekman como latitude (graus): M = tau x k f / (rho (f² + r²)), r = 2 Omega sen(lat); some suave no equador.</summary>
        public float EkmanMinLatDeg = 3f;
        /// <summary>Profundidade da termoclina (m) numa célula de oceano.</summary>
        public float ThermoclineDepth(int c) => H0 + Hd[c];

        public readonly CubeGrid Grid;
        public readonly int Cells, Verts;

        // ---------- Estado ----------
        public float[] Hd;                    // deslocamento da termoclina (m), por célula
        public float[] VelX, VelY, VelZ;      // m/s, por vértice
        public bool[] Ocean;                  // por célula
        public bool[] Wet;                    // por vértice

        readonly float[] _hN, _vxN, _vyN, _vzN;
        readonly float[] _f;                  // Coriolis por vértice
        readonly float[] _lapW;               // 4 por vértice
        readonly float[] _tx, _ty, _tz;       // tensão do vento atual por vértice (N/m², 3D)
        readonly float[] _ex, _ey, _ez, _nx, _ny, _nz;   // base leste/norte por vértice
        float[][] _obsE, _obsN;               // vento observado (12 meses) por vértice, leste/norte; null = aproximado
        public bool UsingObservedWind => _obsE != null;
        /// <summary>Vento e água doce vindos da atmosfera (AtmosphereModel) em vez dos dados fixos.</summary>
        public bool AtmosphereCoupled;
        bool _atmStressSet;

        // relevo de alta resolução (opcional): true = abaixo do nível do mar
        bool[] _hiSea;
        int _hiW, _hiH;

        public OceanModel(CubeGrid grid, CubeTerrain terrain)
        {
            Grid = grid; Cells = grid.CellCount; Verts = grid.VertexCount;
            Hd = new float[Cells]; _hN = new float[Cells]; Ocean = new bool[Cells];
            _hDiffW = new float[4 * Cells];
            S = new float[Cells]; _sN = new float[Cells]; Sigma = new float[Cells]; Sink = new float[Cells];
            VelX = new float[Verts]; VelY = new float[Verts]; VelZ = new float[Verts]; Wet = new bool[Verts];
            _vxN = new float[Verts]; _vyN = new float[Verts]; _vzN = new float[Verts];
            _f = new float[Verts]; _lapW = new float[4 * Verts];
            _tx = new float[Verts]; _ty = new float[Verts]; _tz = new float[Verts];
            _mx = new float[Verts]; _my = new float[Verts]; _mz = new float[Verts]; EkmanW = new float[Cells];
            _ex = new float[Verts]; _ey = new float[Verts]; _ez = new float[Verts];
            _nx = new float[Verts]; _ny = new float[Verts]; _nz = new float[Verts];
            for (int v = 0; v < Verts; v++)
            {
                CubeGrid.Basis(grid.VX[v], grid.VY[v], grid.VZ[v], out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
                _ex[v] = (float)ex; _ey[v] = (float)ey; _ez[v] = (float)ez;
                _nx[v] = (float)nx; _ny[v] = (float)ny; _nz[v] = (float)nz;
            }
            Setup(terrain);
        }

        public void Setup(CubeTerrain terrain)
        {
            double R = RadiusM;
            for (int v = 0; v < Verts; v++)
            {
                _f[v] = (float)(2.0 * OmegaRadS * Grid.VZ[v]);
                int n = 0;
                for (int k = 0; k < 4; k++) if (Grid.VNb[4 * v + k] >= 0) n++;
                for (int k = 0; k < 4; k++)
                {
                    int s = 4 * v + k;
                    _lapW[s] = Grid.VNb[s] < 0 ? 0f : (float)(4.0 / n / (Grid.VNbDist[s] * R * Grid.VNbDist[s] * R));
                }
            }
            for (int s = 0; s < 4 * Cells; s++)
                _hDiffW[s] = (float)(Grid.EdgeLen[s] / (Grid.EdgeDist[s] * Grid.Area[s / 4] * R * R));
            Bed = terrain.Bed;
            SurfaceElev = new float[Cells];
            for (int c = 0; c < Cells; c++) SurfaceElev[c] = terrain.Surface(c);
            for (int c = 0; c < Cells; c++) Ocean[c] = terrain.IsOcean(c);
            _oceanMaskVersion++;   // costas novas: refaz o que depende delas (fozes dos rios)
            ComputeWet();
            ResetSalt();
            Array.Clear(Hd, 0, Hd.Length);
            Array.Clear(VelX, 0, Verts); Array.Clear(VelY, 0, Verts); Array.Clear(VelZ, 0, Verts);
        }

        /// <summary>
        /// Usa um relevo mais fino que a malha (ex.: ETOPO a 1/4 de grau, linha 0 = norte) para
        /// respeitar barreiras estreitas, como istmos e cadeias de ilhas. Vale para qualquer planeta.
        /// </summary>
        public void SetHighResElevation(short[] surface, int width, int height)
        {
            if (surface == null || width <= 0 || height <= 0) { _hiSea = null; return; }
            _hiW = width; _hiH = height;
            _hiSea = new bool[surface.Length];
            for (int i = 0; i < surface.Length; i++) _hiSea[i] = surface[i] < 0;
            ComputeWet();
        }

        bool HiSea(double x, double y, double z)
        {
            CubeGrid.ToLatLon(x, y, z, out float lat, out float lon);
            int r = (int)((90f - lat) / 180f * _hiH); if (r < 0) r = 0; else if (r >= _hiH) r = _hiH - 1;
            int c = (int)Math.Floor((lon + 180f) / 360f * _hiW); c = ((c % _hiW) + _hiW) % _hiW;
            return _hiSea[r * _hiW + c];
        }

        /// <summary>
        /// Um vértice só é molhado se todas as células em volta forem oceano e, no relevo fino,
        /// a água delas se ligar por dentro desse pedaço (vizinhança de 4 lados). Assim um istmo
        /// mais fino que uma célula fecha a passagem.
        /// </summary>
        void ComputeWet()
        {
            const int S = 12;
            Parallel.For(0, Verts, SimParallel.Options, () => (new bool[S * S], new int[S * S], new int[S * S]), (v, _, buf) =>
            {
                var (sea, label, stack) = buf;
                bool wet = true;
                int m = 0;
                for (int k = 0; k < 4; k++)
                {
                    int c = Grid.VCells[4 * v + k];
                    if (c < 0) break;
                    m++;
                    if (!Ocean[c]) wet = false;
                }
                if (wet && _hiSea != null)
                {
                    double px = Grid.VX[v], py = Grid.VY[v], pz = Grid.VZ[v];
                    double ex = _ex[v], ey = _ey[v], ez = _ez[v], nx = _nx[v], ny = _ny[v], nz = _nz[v];
                    double ext = 0;
                    for (int k = 0; k < m; k++)
                    {
                        int c = Grid.VCells[4 * v + k];
                        double dot = Grid.CX[c] * px + Grid.CY[c] * py + Grid.CZ[c] * pz;
                        double qx = Grid.CX[c] / dot - px, qy = Grid.CY[c] / dot - py, qz = Grid.CZ[c] / dot - pz;
                        ext = Math.Max(ext, Math.Max(Math.Abs(qx * ex + qy * ey + qz * ez), Math.Abs(qx * nx + qy * ny + qz * nz)));
                    }
                    for (int yy = 0; yy < S; yy++)
                    for (int xx = 0; xx < S; xx++)
                    {
                        double a = (-1.0 + (xx + 0.5) * 2.0 / S) * ext, b = (-1.0 + (yy + 0.5) * 2.0 / S) * ext;
                        double qx = px + a * ex + b * nx, qy = py + a * ey + b * ny, qz = pz + a * ez + b * nz;
                        double l = Math.Sqrt(qx * qx + qy * qy + qz * qz); qx /= l; qy /= l; qz /= l;
                        int q = yy * S + xx;
                        sea[q] = HiSea(qx, qy, qz);
                        int best = 0; double bd = -2;
                        for (int k = 0; k < m; k++)
                        {
                            int c = Grid.VCells[4 * v + k];
                            double d = Grid.CX[c] * qx + Grid.CY[c] * qy + Grid.CZ[c] * qz;
                            if (d > bd) { bd = d; best = k; }
                        }
                        label[q] = best;
                    }
                    // inunda a partir da água da primeira célula
                    int start = -1;
                    for (int q = 0; q < S * S; q++) if (sea[q] && label[q] == 0) { start = q; break; }
                    if (start < 0) wet = false;
                    else
                    {
                        int reached = 0, sp = 0;
                        stack[sp++] = start; sea[start] = false; reached |= 1 << label[start];
                        while (sp > 0)
                        {
                            int q = stack[--sp], y = q / S, x = q % S;
                            if (x > 0 && sea[q - 1]) { sea[q - 1] = false; reached |= 1 << label[q - 1]; stack[sp++] = q - 1; }
                            if (x < S - 1 && sea[q + 1]) { sea[q + 1] = false; reached |= 1 << label[q + 1]; stack[sp++] = q + 1; }
                            if (y > 0 && sea[q - S]) { sea[q - S] = false; reached |= 1 << label[q - S]; stack[sp++] = q - S; }
                            if (y < S - 1 && sea[q + S]) { sea[q + S] = false; reached |= 1 << label[q + S]; stack[sp++] = q + S; }
                        }
                        wet = reached == (1 << m) - 1;
                    }
                }
                Wet[v] = wet;
                if (!wet) { VelX[v] = VelY[v] = VelZ[v] = 0f; }
                return buf;
            }, _ => { });
            FindStraits();
        }

        // ---------- Estado salvo ----------

        /// <summary>
        /// Impressão digital da configuração que define o equilíbrio: malha, pontos molhados
        /// (costas, barreiras), sentido da rotação e tipo de vento. Muda se o planeta for editado.
        /// </summary>
        public uint StateKey()
        {
            uint h = 2166136261u;
            void Add(byte x) { h ^= x; h *= 16777619u; }
            Add((byte)Grid.N); Add(11);   // 11 = continuidade não linear (opcional)
            Add(NonlinearContinuity ? (byte)1 : (byte)0);  // 9 = versão do oceano (estreitos dos dois lados de bolsões, rios, gelo perene, difusão de h)
            foreach (var b in BitConverter.GetBytes(PerennialIceStartC)) Add(b);
            foreach (var b in BitConverter.GetBytes(RunoffFraction)) Add(b);
            foreach (var b in BitConverter.GetBytes(HDiff)) Add(b);
            foreach (var b in BitConverter.GetBytes(StraitSpeed)) Add(b);
            foreach (var b in BitConverter.GetBytes(MinThickForSalt)) Add(b);
            foreach (var b in BitConverter.GetBytes(SinkDepthRange)) Add(b);
            foreach (var b in BitConverter.GetBytes(SinkMax)) Add(b);
            foreach (var b in BitConverter.GetBytes(TauHYears)) Add(b);
            foreach (var b in BitConverter.GetBytes(UniformUpwelling ? 1f : 0f)) Add(b);
            for (int i = 0; i < Wet.Length; i++) Add(Wet[i] ? (byte)1 : (byte)0);
            Add(OmegaRadS >= 0 ? (byte)1 : (byte)0);
            if (Math.Abs(Math.Abs(OmegaRadS) - 7.292e-5) > 1e-8) foreach (var b in BitConverter.GetBytes((float)Math.Abs(OmegaRadS))) Add(b);   // outra duração do dia (só na chave quando muda)
            Add(UsingObservedWind ? (byte)1 : (byte)0);
            if (AtmosphereCoupled) Add((byte)7);   // só entra na chave quando ligado
            if (MomentumAdvection) Add((byte)13);
            if (Visc != 4e4f) foreach (var b in BitConverter.GetBytes(Visc)) Add(b);
            Add(HasSaltData ? (byte)1 : (byte)0);
            foreach (var b in BitConverter.GetBytes(DeepSigma)) Add(b);
            foreach (var b in BitConverter.GetBytes(SaltRestoreYears)) Add(b);
            foreach (var b in BitConverter.GetBytes(ConvDomeM)) Add(b);
            return h;
        }

        /// <summary>"OCC1", N, chave, depois h (células), vx, vy, vz (vértices) e sal (células) em float32.</summary>
        public bool LoadState(byte[] b)
        {
            if (b == null || b.Length < 12 || b[0] != 'O' || b[1] != 'C' || b[2] != 'C' || b[3] != '1') return false;
            if (BitConverter.ToInt32(b, 4) != Grid.N || BitConverter.ToUInt32(b, 8) != StateKey()) return false;
            if (b.Length < 12 + 4 * (2 * Cells + 3 * Verts)) return false;
            int o = 12;
            Buffer.BlockCopy(b, o, Hd, 0, 4 * Cells); o += 4 * Cells;
            Buffer.BlockCopy(b, o, VelX, 0, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(b, o, VelY, 0, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(b, o, VelZ, 0, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(b, o, S, 0, 4 * Cells);
            for (int c = 0; c < Cells; c++) if (!Ocean[c]) Hd[c] = 0f;
            for (int v = 0; v < Verts; v++) if (!Wet[v]) VelX[v] = VelY[v] = VelZ[v] = 0f;
            return true;
        }

        public byte[] SaveState()
        {
            var b = new byte[12 + 4 * (2 * Cells + 3 * Verts)];
            b[0] = (byte)'O'; b[1] = (byte)'C'; b[2] = (byte)'C'; b[3] = (byte)'1';
            Buffer.BlockCopy(BitConverter.GetBytes(Grid.N), 0, b, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(StateKey()), 0, b, 8, 4);
            int o = 12;
            Buffer.BlockCopy(Hd, 0, b, o, 4 * Cells); o += 4 * Cells;
            Buffer.BlockCopy(VelX, 0, b, o, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(VelY, 0, b, o, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(VelZ, 0, b, o, 4 * Verts); o += 4 * Verts;
            Buffer.BlockCopy(S, 0, b, o, 4 * Cells);
            return b;
        }

        /// <summary>Estado para as partidas salvas (SaveData), sem a chave: termoclina, correntes e sal.</summary>
        public void WriteFullState(System.IO.BinaryWriter w)
        {
            w.Write(1); w.Write(Grid.N);
            StateIO.Floats(w, Hd); StateIO.Floats(w, VelX); StateIO.Floats(w, VelY); StateIO.Floats(w, VelZ); StateIO.Floats(w, S);
        }

        public bool ReadFullState(System.IO.BinaryReader r)
        {
            try
            {
                if (r.ReadInt32() != 1 || r.ReadInt32() != Grid.N) return false;
                bool ok = StateIO.Floats(r, Hd) & StateIO.Floats(r, VelX) & StateIO.Floats(r, VelY) & StateIO.Floats(r, VelZ) & StateIO.Floats(r, S);
                for (int c = 0; c < Cells; c++) if (!Ocean[c]) Hd[c] = 0f;
                for (int v = 0; v < Verts; v++) if (!Wet[v]) VelX[v] = VelY[v] = VelZ[v] = 0f;
                return ok;
            }
            catch (Exception) { return false; }
        }

        // ---------- Vento ----------

        /// <summary>
        /// Ventos prescritos até a atmosfera chegar (M2): alísios, ventos de oeste e polares,
        /// migrando com o Sol (declinação com ~25 dias de atraso). O sentido dos ventos zonais
        /// segue o sentido da rotação do planeta.
        /// </summary>
        void ComputeWind(float lagDeclinationDeg)
        {
            float shift = 0.21f * lagDeclinationDeg;
            float sgn = OmegaRadS >= 0 ? 1f : -1f;
            for (int v = 0; v < Verts; v++)
            {
                float phi = Grid.VLat[v] - shift;
                float a = Math.Abs(phi);
                float west = phi > 0 ? 0.10f : 0.17f;
                float te = sgn * (-0.07f * G((a - 12f) / 12f) + west * G((a - 47f) / 11f) - 0.03f * G((a - 72f) / 8f));
                float tn = -0.02f * Math.Sign(phi) * G((a - 15f) / 10f);
                _tx[v] = te * _ex[v] + tn * _nx[v];
                _ty[v] = te * _ey[v] + tn * _ny[v];
                _tz[v] = te * _ez[v] + tn * _nz[v];
            }
        }

        static float G(float x) => (float)Math.Exp(-x * x);

        /// <summary>Tensão do vento mensal observada (N/m², grade lat-lon de 1°, linha 0 = 89,5 N, coluna 0 = 179,5 O).</summary>
        public void SetObservedWind(NoaaField taux, NoaaField tauy)
        {
            if (taux == null || tauy == null || taux.N != 12 || tauy.N != 12 || taux.W != tauy.W || taux.H != tauy.H) { _obsE = _obsN = null; return; }
            _obsE = new float[12][]; _obsN = new float[12][];
            int w = taux.W, h = taux.H;
            for (int m = 0; m < 12; m++) { _obsE[m] = new float[Verts]; _obsN[m] = new float[Verts]; }
            for (int v = 0; v < Verts; v++)
            {
                // bilinear nos centros das células de origem
                double fr = (90.0 - Grid.VLat[v]) / 180.0 * h - 0.5, fc = (Grid.VLon[v] + 180.0) / 360.0 * w - 0.5;
                int r0 = (int)Math.Floor(fr), c0 = (int)Math.Floor(fc);
                float tr = (float)(fr - r0), tc = (float)(fc - c0);
                int ra = Math.Max(0, Math.Min(h - 1, r0)), rb = Math.Max(0, Math.Min(h - 1, r0 + 1));
                int ca = ((c0 % w) + w) % w, cb = (ca + 1) % w;
                for (int m = 0; m < 12; m++)
                {
                    _obsE[m][v] = Bilinear(taux, m, w, ra, rb, ca, cb, tr, tc);
                    _obsN[m][v] = Bilinear(tauy, m, w, ra, rb, ca, cb, tr, tc);
                }
            }
        }

        static float Bilinear(NoaaField f, int m, int w, int ra, int rb, int ca, int cb, float tr, float tc)
        {
            float a = f[m, ra * w + ca], b = f[m, ra * w + cb], c = f[m, rb * w + ca], d = f[m, rb * w + cb];
            return (a + (b - a) * tc) * (1 - tr) + (c + (d - c) * tc) * tr;
        }

        void InterpolateObservedWind(double dayOfYear)
        {
            double m = (dayOfYear - 15.2) / 30.44;
            int m0 = (((int)Math.Floor(m)) % 12 + 12) % 12, m1 = (m0 + 1) % 12;
            float t = (float)(m - Math.Floor(m));
            float[] e0 = _obsE[m0], e1 = _obsE[m1], n0 = _obsN[m0], n1 = _obsN[m1];
            for (int v = 0; v < Verts; v++)
            {
                float te = e0[v] + t * (e1[v] - e0[v]), tn = n0[v] + t * (n1[v] - n0[v]);
                _tx[v] = te * _ex[v] + tn * _nx[v];
                _ty[v] = te * _ey[v] + tn * _ny[v];
                _tz[v] = te * _ez[v] + tn * _nz[v];
            }
        }

        /// <summary>Tensão do vento na superfície (leste, norte; N/m²) por vértice, vinda da atmosfera.</summary>
        public void SetWindStress(float[] east, float[] north)
        {
            for (int v = 0; v < Verts; v++)
            {
                float te = east[v], tn = north[v];
                _tx[v] = te * _ex[v] + tn * _nx[v];
                _ty[v] = te * _ey[v] + tn * _ny[v];
                _tz[v] = te * _ez[v] + tn * _nz[v];
            }
            _atmStressSet = true;
        }

        // ---------- Passo de tempo ----------

        public void Step(float lagDeclinationDeg, double dayOfYear) => Step(lagDeclinationDeg, dayOfYear, StepSeconds);

        /// <summary>
        /// Um passo de dtSeconds (o normal é StepSeconds, 1 hora). Passos de 2-3 h são estáveis (onda de gravidade e
        /// viscosidade aguentam bem mais) e servem para o equilíbrio inicial, onde só importa chegar perto do equilíbrio.
        /// </summary>
        public void Step(float lagDeclinationDeg, double dayOfYear, float dtSeconds)
        {
            if (AtmosphereCoupled && _atmStressSet) { /* _tx.._tz já vieram de SetWindStress */ }
            else if (_obsE != null) InterpolateObservedWind(dayOfYear); else ComputeWind(lagDeclinationDeg);
            ComputeEkman();
            UpdateDensityAndSinking();
            float dt = dtSeconds;
            float R = (float)RadiusM;
            var g = Grid;

            // 1) continuidade, por célula
            float invTauH = TauHYears > 0f ? 1f / (TauHYears * 365f * 86400f) : 0f;
            SimParallel.For(Cells, (lo, hi) =>
            {
                // vetores em variáveis locais: o Mono do Unity relê campos a cada uso (mesma conta, mesmo resultado)
                bool[] ocean = Ocean, wet = Wet; float[] hN = _hN, hd = Hd, velX = VelX, velY = VelY, velZ = VelZ, sink = Sink, hDiffW = _hDiffW;
                int[] cellVert = g.CellVert, nb = g.Nb; float[] enx = g.ENx, eny = g.ENy, enz = g.ENz; double[] edgeLen = g.EdgeLen, area = g.Area;
                bool nl = NonlinearContinuity; float hDiff = HDiff, upwell = Upwell;
                for (int c = lo; c < hi; c++)
                {
                    if (!ocean[c]) { hN[c] = 0f; continue; }
                    float div = 0f;
                    float hc = nl ? Math.Max(MinThick, H0 + hd[c]) : H0;
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e;
                        int va = cellVert[s], vb = cellVert[4 * c + (e + 1) % 4];
                        float vn = 0.5f * ((velX[va] + velX[vb]) * enx[s] + (velY[va] + velY[vb]) * eny[s] + (velZ[va] + velZ[vb]) * enz[s]);
                        // fluxo de massa pela aresta: espessura de onde a água vem (upwind), para a camada nunca ficar negativa
                        float he = H0;
                        if (nl)
                        {
                            int n = nb[s];
                            he = vn >= 0f || !ocean[n] ? hc : Math.Max(MinThick, H0 + hd[n]);
                        }
                        div += vn * he * (float)edgeLen[s];
                    }
                    div /= (float)area[c] * R;
                    // difusão de h só entre células ligadas por água (aresta com algum vértice molhado)
                    float lap = 0f;
                    if (hDiff > 0f)
                        for (int e = 0; e < 4; e++)
                        {
                            int s = 4 * c + e, n = nb[s];
                            if (!ocean[n]) continue;
                            if (!wet[cellVert[s]] && !wet[cellVert[4 * c + (e + 1) % 4]]) continue;
                            lap += hDiffW[s] * (hd[n] - hd[c]);
                        }
                    // a água que afunda volta à camada de cima espalhada por todo o oceano (subida lenta);
                    // assim o retorno precisa vir de longe, e não só da mistura local
                    hN[c] = hd[c] - dt * div + dt * hDiff * lap - dt * hd[c] * invTauH - dt * sink[c] + dt * upwell;
                }
            });
            if (NonlinearContinuity)
                for (int c = 0; c < Cells; c++) if (Ocean[c] && _hN[c] < MinThick - H0) _hN[c] = MinThick - H0;
            Array.Copy(_hN, Hd, Cells);
            StepStraits(dt);

            // 2) momento com o h novo, por vértice
            SimParallel.For(Verts, (lo, hi) =>
            {
                bool[] wet = Wet; float[] hd = Hd, velX = VelX, velY = VelY, velZ = VelZ, vxN = _vxN, vyN = _vyN, vzN = _vzN;
                float[] lapW = _lapW, tx = _tx, ty = _ty, tz = _tz, fv = _f;
                int[] vCells = g.VCells, vNb = g.VNb; float[] gwx = g.GWx, gwy = g.GWy, gwz = g.GWz;
                double[] vxs = g.VX, vys = g.VY, vzs = g.VZ, vNbDist = g.VNbDist;
                bool nl = NonlinearContinuity, momAdv = MomentumAdvection; float visc = Visc;
                for (int v = lo; v < hi; v++)
                {
                    if (!wet[v]) { vxN[v] = vyN[v] = vzN[v] = 0f; continue; }
                    float gx = 0f, gy = 0f, gz = 0f, hv = 0f; int nh = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int c = vCells[4 * v + k];
                        if (c < 0) break;
                        float h = hd[c];
                        gx += gwx[4 * v + k] * h; gy += gwy[4 * v + k] * h; gz += gwz[4 * v + k] * h;
                        hv += h; nh++;
                    }
                    // o vento acelera a camada inteira: camada fina acelera mais
                    float invRhoH = nl && nh > 0 ? 1f / (Rho * Math.Max(MinWindThick, H0 + hv / nh)) : 1f / (Rho * H0);
                    float invR = 1f / R;
                    float ux = velX[v], uy = velY[v], uz = velZ[v];
                    float lx = 0f, ly = 0f, lz = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        int w = vNb[4 * v + k];
                        if (w < 0) break;
                        float lw = lapW[4 * v + k];
                        lx += lw * (velX[w] - ux); ly += lw * (velY[w] - uy); lz += lw * (velZ[w] - uz);
                    }
                    float ax = 0f, ay = 0f, az = 0f;
                    if (momAdv)
                    {
                        // (u·∇)u upwind: para cada vizinho de onde a água vem, |u·d|/dist * (u - u_vizinho)
                        float qx = (float)vxs[v], qy = (float)vys[v], qz = (float)vzs[v];
                        for (int k = 0; k < 4; k++)
                        {
                            int w = vNb[4 * v + k];
                            if (w < 0) break;
                            if (!wet[w]) continue;
                            float dx = (float)vxs[w] - qx, dy = (float)vys[w] - qy, dz = (float)vzs[w] - qz;
                            float dl = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                            if (dl <= 0f) continue;
                            float ud = (ux * dx + uy * dy + uz * dz) / dl;
                            if (ud >= 0f) continue;
                            float c0 = -ud / ((float)vNbDist[4 * v + k] * R);
                            ax += c0 * (ux - velX[w]); ay += c0 * (uy - velY[w]); az += c0 * (uz - velZ[w]);
                        }
                    }
                    float fx = -Gp * gx * invR + tx[v] * invRhoH - Drag * ux + visc * lx - ax;
                    float fy = -Gp * gy * invR + ty[v] * invRhoH - Drag * uy + visc * ly - ay;
                    float fz = -Gp * gz * invR + tz[v] * invRhoH - Drag * uz + visc * lz - az;

                    // Crank-Nicolson para Coriolis: v' + a k x v' = v - a k x v + dt F
                    float px = (float)vxs[v], py = (float)vys[v], pz = (float)vzs[v];
                    float a = 0.5f * fv[v] * dt;
                    float kxux = py * uz - pz * uy, kxuy = pz * ux - px * uz, kxuz = px * uy - py * ux;
                    float rx = ux - a * kxux + dt * fx, ry = uy - a * kxuy + dt * fy, rz = uz - a * kxuz + dt * fz;
                    // tira a parte radial antes de resolver
                    float rd = rx * px + ry * py + rz * pz; rx -= rd * px; ry -= rd * py; rz -= rd * pz;
                    float kxrx = py * rz - pz * ry, kxry = pz * rx - px * rz, kxrz = px * ry - py * rx;
                    float den = 1f + a * a;
                    vxN[v] = (rx - a * kxrx) / den;
                    vyN[v] = (ry - a * kxry) / den;
                    vzN[v] = (rz - a * kxrz) / den;
                }
            });
            Array.Copy(_vxN, VelX, Verts); Array.Copy(_vyN, VelY, Verts); Array.Copy(_vzN, VelZ, Verts);

            // 3) sal: transporte pelas correntes, chuva e evaporação
            StepSalt(dt, dayOfYear);
        }

        /// <summary>Transporte de Ekman M = tau x k / (rho f) nos vértices molhados e sua divergência por célula.</summary>
        void ComputeEkman()
        {
            var g = Grid;
            float R = (float)RadiusM;
            float fMin = (float)(2.0 * Math.Abs(OmegaRadS) * Math.Sin(EkmanMinLatDeg * Math.PI / 180.0));
            SimParallel.For(Verts, (lo, hi) =>
            {
                // vetores em variáveis locais: o Mono do Unity não guarda campos em registradores (mesma conta)
                bool[] wet = Wet; float[] fv = _f, tx = _tx, ty = _ty, tz = _tz, mx = _mx, my = _my, mz = _mz;
                double[] vx = g.VX, vy = g.VY, vz = g.VZ;
                float rho = Rho;
                for (int v = lo; v < hi; v++)
                {
                    if (!wet[v] || fMin <= 0f) { mx[v] = my[v] = mz[v] = 0f; continue; }
                    float f = fv[v];
                    float px = (float)vx[v], py = (float)vy[v], pz = (float)vz[v];
                    float k = f / (rho * (f * f + fMin * fMin));
                    mx[v] = (ty[v] * pz - tz[v] * py) * k;
                    my[v] = (tz[v] * px - tx[v] * pz) * k;
                    mz[v] = (tx[v] * py - ty[v] * px) * k;
                }
            });
            const float WMax = 3e-5f;   // ~2,6 m/dia
            SimParallel.For(Cells, (lo, hi) =>
            {
                bool[] ocean = Ocean; float[] mx = _mx, my = _my, mz = _mz, ekW = EkmanW;
                int[] cellVert = g.CellVert; float[] enx = g.ENx, eny = g.ENy, enz = g.ENz; double[] edgeLen = g.EdgeLen, area = g.Area;
                for (int c = lo; c < hi; c++)
                {
                    if (!ocean[c]) { ekW[c] = 0f; continue; }
                    float div = 0f;
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e;
                        int va = cellVert[s], vb = cellVert[4 * c + (e + 1) % 4];
                        float mn = 0.5f * ((mx[va] + mx[vb]) * enx[s] + (my[va] + my[vb]) * eny[s] + (mz[va] + mz[vb]) * enz[s]);
                        div += mn * (float)edgeLen[s];
                    }
                    float w = div / ((float)area[c] * R);
                    ekW[c] = w > WMax ? WMax : (w < -WMax ? -WMax : w);
                }
            });
        }

        // ---------- Consultas ----------

        /// <summary>Velocidade (leste, norte) num ponto, interpolando os 4 vértices da célula.</summary>
        public static bool SampleVelocity(CubeGrid g, float[] vx, float[] vy, float[] vz, double lat, double lon, out float east, out float north)
        {
            CubeGrid.FromLatLon(lat, lon, out double x, out double y, out double z);
            int c = g.Locate(x, y, z, out float fi, out float fj);
            float w0 = (1 - fi) * (1 - fj), w1 = fi * (1 - fj), w2 = fi * fj, w3 = (1 - fi) * fj;
            int a = g.CellVert[4 * c], b = g.CellVert[4 * c + 1], d = g.CellVert[4 * c + 2], e = g.CellVert[4 * c + 3];
            float ux = w0 * vx[a] + w1 * vx[b] + w2 * vx[d] + w3 * vx[e];
            float uy = w0 * vy[a] + w1 * vy[b] + w2 * vy[d] + w3 * vy[e];
            float uz = w0 * vz[a] + w1 * vz[b] + w2 * vz[d] + w3 * vz[e];
            CubeGrid.Basis(x, y, z, out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
            east = (float)(ux * ex + uy * ey + uz * ez);
            north = (float)(ux * nx + uy * ny + uz * nz);
            return true;
        }
    }
}
