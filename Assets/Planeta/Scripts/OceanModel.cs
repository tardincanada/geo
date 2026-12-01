using System;
using System.Threading.Tasks;

namespace Planeta
{
    /// <summary>
    /// Oceano de gravidade reduzida (1,5 camada) em grade B de 1 grau.
    ///
    /// Uma camada superior ativa (termoclina, ~400 m) sobre água profunda parada:
    ///   du/dt =  f v - g' dh/dx + tau_x/(rho H0) - r u + A lap(u)
    ///   dv/dt = -f u - g' dh/dy + tau_y/(rho H0) - r v + A lap(v)
    ///   dh/dt = -H0 div(u) - h/tau   (tau ~5 anos: mistura vertical)
    /// h = deslocamento da termoclina (m, positivo = mais funda). u, v = velocidade média da camada.
    ///
    /// Tudo vem dos dados do planeta: costas (máscara de mar), raio e rotação (com sinal).
    /// Nada é ajustado para bacias específicas da Terra. Linhas acima de 80° ficam fora
    /// (a grade lat-lon fica estreita demais perto dos polos); a grade da M2 resolve isso.
    ///
    /// Esquema: avançado-atrasado (h primeiro, depois velocidades com o h novo),
    /// Coriolis Crank-Nicolson. Neutramente estável para c dt/dx menor que 1.
    /// Mesmo esquema e constantes do protótipo Tools/ocean_prototype.py.
    /// </summary>
    public class OceanModel
    {
        public const int W = 360, H = 180;
        public const float StepSeconds = 3600f;
        const double D = Math.PI / 180.0;

        // ---------- Planeta (editável no futuro) ----------
        public double RadiusM = 6.371e6;
        public double OmegaRadS = 7.292e-5;   // positivo = gira de oeste para leste como a Terra
        public float MaxAbsLat = 80f;

        // ---------- Constantes ----------
        const float Gp = 0.02f;               // gravidade reduzida (m/s²)
        const float H0 = 400f;                // espessura da camada superior em repouso (m)
        const float Rho = 1025f;
        const float Drag = 1f / (2f * 365f * 86400f);
        const float Visc0 = 4e4f;             // viscosidade lateral no equador (m²/s), cai com cos²(lat)
        const float TauH = 5f * 365f * 86400f; // mistura vertical: a termoclina relaxa para o repouso em ~5 anos

        // ---------- Estado ----------
        public float[] Hd = new float[W * H];   // deslocamento da termoclina (m), centros
        public float[] U = new float[W * H];    // m/s, nos cantos (canto sudeste da célula)
        public float[] V = new float[W * H];
        public bool[] Ocean = new bool[W * H];
        public bool[] Wet = new bool[W * H];

        readonly float[] _hN = new float[W * H], _uN = new float[W * H], _vN = new float[W * H];
        readonly float[] _cosC = new float[H], _cosV = new float[H], _cosN = new float[H], _cosS = new float[H];
        readonly float[] _f = new float[H], _a = new float[H], _dxV = new float[H], _area = new float[H];
        readonly float[] _latV = new float[H];
        readonly float[] _tx = new float[H], _ty = new float[H];

        // vento observado (NOAA/NCEP, 12 meses) nos pontos de velocidade; null = vento aproximado
        float[][] _obsTx, _obsTy;
        readonly float[] _curTx = new float[W * H], _curTy = new float[W * H];
        public bool UsingObservedWind => _obsTx != null;
        float _dy;

        public OceanModel(PlanetData d)
        {
            if (d.Width != W || d.Height != H) throw new ArgumentException("O oceano espera uma grade de 1 grau (360x180).");
            Setup(d);
        }

        public void Setup(PlanetData d)
        {
            double R = RadiusM;
            _dy = (float)(R * D);
            for (int r = 0; r < H; r++)
            {
                double latC = 89.5 - r, latV = 89.0 - r;
                _cosC[r] = (float)Math.Cos(latC * D);
                _cosV[r] = (float)Math.Cos(latV * D);
                _cosN[r] = (float)Math.Cos((latC + 0.5) * D);
                _cosS[r] = (float)Math.Cos((latC - 0.5) * D);
                _latV[r] = (float)latV;
                _f[r] = (float)(2.0 * OmegaRadS * Math.Sin(latV * D));
                _a[r] = Visc0 * _cosV[r] * _cosV[r];
                _dxV[r] = (float)(R * _cosV[r] * D);
                _area[r] = (float)(R * R * _cosC[r] * D * D);
            }
            for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
            {
                int i = r * W + c;
                Ocean[i] = d.Bed[i] < 0f && d.Ice[i] < 100f && Math.Abs(89.5f - r) < MaxAbsLat;
            }
            ComputeWet();
            Array.Clear(Hd, 0, Hd.Length); Array.Clear(U, 0, U.Length); Array.Clear(V, 0, V.Length);
        }

        // relevo de alta resolução (opcional): true = abaixo do nível do mar
        bool[] _hiSea;
        int _hiW, _hiH;

        /// <summary>
        /// Usa um relevo mais fino que a grade (ex.: ETOPO a 1/4 de grau) para respeitar barreiras
        /// estreitas, como istmos e cadeias de ilhas, que a grade de 1° não enxerga. Vale para
        /// qualquer planeta: só depende do relevo, nada é escrito à mão para a Terra.
        /// </summary>
        public void SetHighResElevation(short[] surface, int width, int height)
        {
            if (surface == null || width % W != 0 || height % H != 0 || width / W != height / H) { _hiSea = null; return; }
            _hiW = width; _hiH = height;
            _hiSea = new bool[surface.Length];
            for (int i = 0; i < surface.Length; i++) _hiSea[i] = surface[i] < 0;
            ComputeWet();
        }

        /// <summary>
        /// Um ponto de velocidade (canto de 4 células) só é molhado se as 4 células forem oceano e,
        /// no relevo fino, a água das 4 se ligar por dentro desse bloco 2x2 (vizinhança de 4 lados).
        /// Assim um istmo que corta o bloco fecha a passagem mesmo sendo mais fino que uma célula.
        /// </summary>
        void ComputeWet()
        {
            int k = _hiSea != null ? _hiW / W : 0;
            int n = 2 * k;
            var win = k > 0 ? new bool[n * n] : null;
            var seen = k > 0 ? new bool[n * n] : null;
            var stack = k > 0 ? new int[n * n] : null;
            for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
            {
                int c1 = c == W - 1 ? 0 : c + 1;
                bool wet = r < H - 1 && Ocean[r * W + c] && Ocean[r * W + c1]
                           && Ocean[(r + 1) * W + c] && Ocean[(r + 1) * W + c1];
                if (wet && k > 0)
                {
                    for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        int hc = (c * k + x) % _hiW;
                        win[y * n + x] = _hiSea[(r * k + y) * _hiW + hc];
                        seen[y * n + x] = false;
                    }
                    int start = -1;
                    for (int y = 0; y < k && start < 0; y++)
                    for (int x = 0; x < k; x++) if (win[y * n + x]) { start = y * n + x; break; }
                    if (start < 0) wet = false;
                    else
                    {
                        int sp = 0;
                        stack[sp++] = start; seen[start] = true;
                        while (sp > 0)
                        {
                            int q = stack[--sp], y = q / n, x = q % n;
                            if (x > 0 && win[q - 1] && !seen[q - 1]) { seen[q - 1] = true; stack[sp++] = q - 1; }
                            if (x < n - 1 && win[q + 1] && !seen[q + 1]) { seen[q + 1] = true; stack[sp++] = q + 1; }
                            if (y > 0 && win[q - n] && !seen[q - n]) { seen[q - n] = true; stack[sp++] = q - n; }
                            if (y < n - 1 && win[q + n] && !seen[q + n]) { seen[q + n] = true; stack[sp++] = q + n; }
                        }
                        for (int qy = 0; qy < 2 && wet; qy++)
                        for (int qx = 0; qx < 2 && wet; qx++)
                        {
                            bool any = false;
                            for (int y = qy * k; y < (qy + 1) * k && !any; y++)
                            for (int x = qx * k; x < (qx + 1) * k; x++) if (seen[y * n + x]) { any = true; break; }
                            wet = any;
                        }
                    }
                }
                Wet[r * W + c] = wet;
                if (!wet) { U[r * W + c] = 0f; V[r * W + c] = 0f; }
            }
        }

        /// <summary>
        /// Impressão digital da configuração que define o estado de equilíbrio: pontos molhados
        /// (costas, barreiras), sentido da rotação e tipo de vento. Muda se o planeta for editado.
        /// FNV-1a de 32 bits.
        /// </summary>
        public uint StateKey()
        {
            uint h = 2166136261u;
            void Add(byte x) { h ^= x; h *= 16777619u; }
            for (int i = 0; i < Wet.Length; i++) Add(Wet[i] ? (byte)1 : (byte)0);
            Add(OmegaRadS >= 0 ? (byte)1 : (byte)0);
            Add(UsingObservedWind ? (byte)1 : (byte)0);
            return h;
        }

        /// <summary>
        /// Carrega um estado já equilibrado: "OCN2", W, H, chave (uint32), depois h, u, v em float32.
        /// Recusa o arquivo se a chave não bater com a configuração atual (ex.: planeta editado).
        /// </summary>
        public bool LoadState(byte[] b)
        {
            if (b == null || b.Length < 12 || b[0] != 'O' || b[1] != 'C' || b[2] != 'N') return false;
            const int off = 16;
            if (b[3] != '2' || b.Length < 16 || BitConverter.ToUInt32(b, 12) != StateKey()) return false;
            if (BitConverter.ToInt32(b, 4) != W || BitConverter.ToInt32(b, 8) != H) return false;
            int n = W * H;
            if (b.Length < off + 12 * n) return false;
            Buffer.BlockCopy(b, off, Hd, 0, 4 * n);
            Buffer.BlockCopy(b, off + 4 * n, U, 0, 4 * n);
            Buffer.BlockCopy(b, off + 8 * n, V, 0, 4 * n);
            for (int i = 0; i < n; i++)
            {
                if (!Ocean[i]) Hd[i] = 0f;
                if (!Wet[i]) { U[i] = 0f; V[i] = 0f; }
            }
            return true;
        }

        public byte[] SaveState()
        {
            int n = W * H;
            var b = new byte[16 + 12 * n];
            b[0] = (byte)'O'; b[1] = (byte)'C'; b[2] = (byte)'N'; b[3] = (byte)'2';
            Buffer.BlockCopy(BitConverter.GetBytes(W), 0, b, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(H), 0, b, 8, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(StateKey()), 0, b, 12, 4);
            Buffer.BlockCopy(Hd, 0, b, 16, 4 * n);
            Buffer.BlockCopy(U, 0, b, 16 + 4 * n, 4 * n);
            Buffer.BlockCopy(V, 0, b, 16 + 8 * n, 4 * n);
            return b;
        }

        /// <summary>
        /// Ventos prescritos até a atmosfera chegar (M2): alísios, ventos de oeste e polares,
        /// migrando com o Sol (declinação com ~25 dias de atraso). O sentido dos ventos zonais
        /// segue o sentido da rotação do planeta.
        /// </summary>
        void ComputeWind(float lagDeclinationDeg)
        {
            float shift = 0.21f * lagDeclinationDeg;
            float sgn = OmegaRadS >= 0 ? 1f : -1f;
            for (int r = 0; r < H; r++)
            {
                float phi = _latV[r] - shift;
                float a = Math.Abs(phi);
                float west = phi > 0 ? 0.10f : 0.17f;
                float tx = -0.07f * G((a - 12f) / 12f) + west * G((a - 47f) / 11f) - 0.03f * G((a - 72f) / 8f);
                float ty = -0.02f * Math.Sign(phi) * G((a - 15f) / 10f);
                _tx[r] = sgn * tx;
                _ty[r] = ty;
            }
        }

        static float G(float x) => (float)Math.Exp(-x * x);

        /// <summary>Usa a tensão do vento mensal observada (N/m², centros de célula de 1°).</summary>
        public void SetObservedWind(NoaaField taux, NoaaField tauy)
        {
            if (taux == null || tauy == null || taux.W != W || taux.H != H || taux.N != 12 || tauy.N != 12) { _obsTx = _obsTy = null; return; }
            _obsTx = new float[12][]; _obsTy = new float[12][];
            for (int m = 0; m < 12; m++)
            {
                _obsTx[m] = new float[W * H]; _obsTy[m] = new float[W * H];
                for (int r = 0; r < H; r++)
                for (int c = 0; c < W; c++)
                {
                    // média das 4 células em volta do canto (r,c)-(r+1,c+1)
                    int r1 = r < H - 1 ? r + 1 : r, c1 = c == W - 1 ? 0 : c + 1;
                    int a = r * W + c, b = r * W + c1, d = r1 * W + c, e = r1 * W + c1;
                    _obsTx[m][a] = 0.25f * (taux[m, a] + taux[m, b] + taux[m, d] + taux[m, e]);
                    _obsTy[m][a] = 0.25f * (tauy[m, a] + tauy[m, b] + tauy[m, d] + tauy[m, e]);
                }
            }
        }

        void InterpolateObservedWind(double dayOfYear)
        {
            double m = (dayOfYear - 15.2) / 30.44;
            int m0 = (((int)Math.Floor(m)) % 12 + 12) % 12, m1 = (m0 + 1) % 12;
            float t = (float)(m - Math.Floor(m));
            float[] x0 = _obsTx[m0], x1 = _obsTx[m1], y0 = _obsTy[m0], y1 = _obsTy[m1];
            for (int i = 0; i < W * H; i++)
            {
                _curTx[i] = x0[i] + t * (x1[i] - x0[i]);
                _curTy[i] = y0[i] + t * (y1[i] - y0[i]);
            }
        }

        public void Step(float lagDeclinationDeg, double dayOfYear)
        {
            bool obs = _obsTx != null;
            if (obs) InterpolateObservedWind(dayOfYear); else ComputeWind(lagDeclinationDeg);
            float dt = StepSeconds;

            // 1) continuidade
            Parallel.For(0, H, r =>
            {
                float R = (float)RadiusM;
                float lenN = R * _cosN[r] * (float)D, lenS = R * _cosS[r] * (float)D;
                for (int c = 0; c < W; c++)
                {
                    int i = r * W + c;
                    if (!Ocean[i]) { _hN[i] = 0f; continue; }
                    int cw = c == 0 ? W - 1 : c - 1;
                    float uNE = 0, vNE = 0, uNW = 0, vNW = 0;
                    if (r > 0) { uNE = U[(r - 1) * W + c]; vNE = V[(r - 1) * W + c]; uNW = U[(r - 1) * W + cw]; vNW = V[(r - 1) * W + cw]; }
                    float uSE = U[i], vSE = V[i], uSW = U[r * W + cw], vSW = V[r * W + cw];
                    float fe = 0.5f * (uNE + uSE) * _dy, fw = 0.5f * (uNW + uSW) * _dy;
                    float fn = 0.5f * (vNE + vNW) * lenN, fs = 0.5f * (vSE + vSW) * lenS;
                    _hN[i] = Hd[i] - dt * H0 * (fe - fw + fn - fs) / _area[r] - dt * Hd[i] / TauH;
                }
            });
            Array.Copy(_hN, Hd, Hd.Length);

            // 2) momento com o h novo, Coriolis Crank-Nicolson
            Parallel.For(0, H, r =>
            {
                float dx = _dxV[r], dy = _dy;
                float invDx2 = 1f / (dx * dx), invDy2 = 1f / (dy * dy);
                float A = _a[r];
                float a = 0.5f * _f[r] * dt, den = 1f + a * a;
                float forceX = _tx[r] / (Rho * H0), forceY = _ty[r] / (Rho * H0);
                int rn = r > 0 ? r - 1 : r, rs = r < H - 1 ? r + 1 : r;
                for (int c = 0; c < W; c++)
                {
                    int i = r * W + c;
                    if (!Wet[i]) { _uN[i] = 0f; _vN[i] = 0f; continue; }
                    int ce = c == W - 1 ? 0 : c + 1, cw = c == 0 ? W - 1 : c - 1;
                    float h00 = Hd[i], h01 = Hd[r * W + ce], h10 = Hd[(r + 1) * W + c], h11 = Hd[(r + 1) * W + ce];
                    float dhdx = 0.5f * ((h01 + h11) - (h00 + h10)) / dx;
                    float dhdy = 0.5f * ((h00 + h01) - (h10 + h11)) / dy;

                    float u = U[i], v = V[i];
                    float lapU = (U[r * W + ce] + U[r * W + cw] - 2f * u) * invDx2 + (U[rn * W + c] + U[rs * W + c] - 2f * u) * invDy2;
                    float lapV = (V[r * W + ce] + V[r * W + cw] - 2f * v) * invDx2 + (V[rn * W + c] + V[rs * W + c] - 2f * v) * invDy2;

                    float fx = obs ? _curTx[i] / (Rho * H0) : forceX;
                    float fy = obs ? _curTy[i] / (Rho * H0) : forceY;
                    float fu = -Gp * dhdx + fx - Drag * u + A * lapU;
                    float fv = -Gp * dhdy + fy - Drag * v + A * lapV;
                    float ru = u + a * v + dt * fu;
                    float rv = v - a * u + dt * fv;
                    _uN[i] = (ru + a * rv) / den;
                    _vN[i] = (rv - a * ru) / den;
                }
            });
            Array.Copy(_uN, U, U.Length);
            Array.Copy(_vN, V, V.Length);
        }

        /// <summary>Velocidade no centro de uma célula de 1 grau (média dos 4 cantos).</summary>
        public void CellVelocity(int r, int c, out float u, out float v)
        {
            int cw = c == 0 ? W - 1 : c - 1;
            int i0 = r * W + c, i1 = r * W + cw;
            float un = 0, vn = 0;
            if (r > 0) { un = U[(r - 1) * W + c] + U[(r - 1) * W + cw]; vn = V[(r - 1) * W + c] + V[(r - 1) * W + cw]; }
            u = 0.25f * (un + U[i0] + U[i1]);
            v = 0.25f * (vn + V[i0] + V[i1]);
        }
    }
}
