using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Atmosfera na placa de vídeo: equações primitivas hidrostáticas em coordenada sigma,
    /// 8 camadas, na malha de cubo esférico (grade B: pressão e temperatura nas células,
    /// vento nos vértices). O cálculo fica no compute shader Resources/AtmosphereDynamics.
    ///
    /// Tudo vem dos parâmetros do planeta: raio, rotação (com sinal: negativo = gira ao contrário),
    /// gravidade, gás (R, cp) e relevo. Nada é específico da Terra.
    ///
    /// Física (etapa 2): sol diário pela órbita, radiação cinza no infravermelho (CO2 e um vapor
    /// provisório que segue a temperatura), calor sensível, temperatura da terra e do gelo, atrito,
    /// ajuste convectivo. HeldSuarez = true troca isso pelo teste padrão de núcleos dinâmicos.
    /// Próximas etapas: acoplamento com o oceano, umidade, chuva e nuvens.
    /// </summary>
    public class AtmosphereModel : IDisposable
    {
        // ---------- Planeta ----------
        public double RadiusM = 6.371e6;
        public double OmegaRadS = 7.292e-5;   // positivo = gira de oeste para leste como a Terra
        public float Gravity = 9.81f;
        public float Rd = 287.04f;            // constante do gás (J/kg/K)
        public float Cp = 1004.6f;
        public float P0 = 1e5f;               // pressão de referência da temperatura potencial (Pa)

        // ---------- Numérica ----------
        public float StepSeconds = 240f;
        public float Visc = 1e5f;             // viscosidade do vento (m²/s)
        public float DiffT = 5e4f;            // difusão de theta (m²/s)
        public float DiffPs = 5e4f;           // difusão da pressão reduzida (m²/s)
        public float TrefPs = 260f;

        // ---------- Sol e órbita (como no ClimateModel) ----------
        public float SolarConstant = 1361f;
        public float ObliquityDeg = 23.44f, Eccentricity = 0.0167f, PerihelionLonDeg = 282.9f;
        public float Co2Ppm = 420f;

        // ---------- Radiação, superfície, convecção ----------
        public float RefAtm = 0.20f;          // sol refletido pelo ar e nuvens (provisório até as nuvens)
        public float AbsSw = 0.20f;           // sol absorvido no ar
        public float TauLw0 = 0.6f;           // infravermelho sem vapor, com CO2 de 280 ppm
        public float TauCo2PerLn = 0.2f;      // acréscimo por ln(CO2/280)
        public float TauVap = 1.8f;           // vapor d'água a 15 °C (cresce ~3%/K, até 3x)
        public float TauLinFrac = 0.2f;
        public float LapseKPerM = 0.0065f;    // limite do gradiente na convecção (provisório até a convecção úmida)
        public float CdSea = 1.3e-3f, CdLand = 3e-3f, Gust = 1f;
        public float CLand = 1e6f, CIce = 2e6f;
        public float AlbSea = 0.07f, AlbSeaIce = 0.55f, AlbLand = 0.22f, AlbSnow = 0.6f, AlbSheet = 0.75f;
        public float SeaIceT = 271.35f;
        public float PblSigma = 0.7f, PblRatePerDay = 4f;

        /// <summary>true = forçamento de teste de Held-Suarez; false = radiação e superfície.</summary>
        public bool HeldSuarez = false;

        // ---------- Held-Suarez ----------
        public float HsT0 = 315f, HsDTy = 60f, HsDThz = 10f, HsSigmaB = 0.7f;
        public float HsKaPerDay = 1f / 40f, HsKsPerDay = 1f / 4f, HsKfPerDay = 1f;

        /// <summary>Interfaces sigma, do topo (0) ao chão (1); 8 camadas, como no SPEEDY.</summary>
        public static readonly float[] SigmaInt = { 0f, 0.05f, 0.14f, 0.26f, 0.42f, 0.60f, 0.77f, 0.90f, 1f };
        public const int Layers = 8;
        public static float SigmaMid(int k) => 0.5f * (SigmaInt[k] + SigmaInt[k + 1]);

        public readonly CubeGrid Grid;
        public readonly int NC, NV;
        public readonly float[] SurfaceElevM;
        public double Day;

        // estado lido da placa (ReadBack)
        public readonly float[] Ps;           // Pa, por célula
        public readonly float[] PT;           // ps * theta, camada * NC + célula
        public readonly Vector3[] Vel;        // m/s, camada * NV + vértice
        public readonly Vector4[] SfcDiag;    // por célula: Ts (K), radiação que sai no topo (W/m²), albedo da superfície, calor sensível (W/m²)
        public readonly Vector4[] SfcDiag2;   // sol absorvido na superfície, infravermelho líquido, fluxo líquido para a superfície, sol refletido ao espaço
        public readonly Vector3[] Stress;     // tensão do vento na superfície (N/m²) por vértice
        public readonly float[] InsolationTop;  // W/m², média do dia, por célula
        public readonly float[] SeaTempK;       // temperatura do mar usada (K) por célula
        public readonly float[] SurfaceKind;    // 0 mar, 1 terra, 2 manto de gelo
        double _insolDay = -1;
        float[][] _sstMonths;

        readonly ComputeShader _cs;
        readonly int _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV;
        readonly int _gC, _gV;

        // estados: 0 = início do passo, A e B = estágios, C = fim (troca com 0)
        ComputeBuffer _ps0, _psA, _psB, _psC, _pt0, _ptA, _ptB, _ptC, _v0, _vA, _vB, _vC;
        ComputeBuffer _dps, _dpt, _diag, _sdot, _dv;
        ComputeBuffer _cellVert, _cellNb, _edgeLen, _diffW, _edgeN, _edgeT, _area, _phiS, _cellPos;
        ComputeBuffer _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig, _sigInt;
        ComputeBuffer _insol, _kind, _sst, _ts, _sfcDiag, _sfcDiag2, _stress;

        public static bool Supported => SystemInfo.supportsComputeShaders;

        public AtmosphereModel(CubeGrid grid, CubeTerrain terrain, ComputeShader shader = null)
        {
            Grid = grid; NC = grid.CellCount; NV = grid.VertexCount;
            _cs = shader != null ? shader : Resources.Load<ComputeShader>("AtmosphereDynamics");
            if (_cs == null) throw new Exception("compute shader AtmosphereDynamics não encontrado");
            _kCell = _cs.FindKernel("CellColumn"); _kVert = _cs.FindKernel("VertexMomentum");
            _kUpdC = _cs.FindKernel("UpdateCells"); _kUpdV = _cs.FindKernel("UpdateVerts");
            _kHsC = _cs.FindKernel("HeldSuarezCells"); _kHsV = _cs.FindKernel("HeldSuarezVerts");
            _kPhC = _cs.FindKernel("PhysicsCells"); _kPhV = _cs.FindKernel("PhysicsVerts");
            _gC = (NC + 63) / 64; _gV = (NV + 63) / 64;
            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV })
                if (!_cs.IsSupported(k)) throw new Exception("o compute shader AtmosphereDynamics não compilou nesta placa (veja os erros de shader no log)");

            SurfaceElevM = new float[NC];
            for (int c = 0; c < NC; c++) SurfaceElevM[c] = terrain != null ? terrain.Surface(c) : 0f;
            Ps = new float[NC]; PT = new float[Layers * NC]; Vel = new Vector3[Layers * NV];
            SfcDiag = new Vector4[NC]; SfcDiag2 = new Vector4[NC]; Stress = new Vector3[NV];
            InsolationTop = new float[NC]; SeaTempK = new float[NC]; SurfaceKind = new float[NC];
            for (int c = 0; c < NC; c++)
            {
                SurfaceKind[c] = terrain == null || terrain.IsOcean(c) ? 0f : (terrain.Ice[c] > 100f ? 2f : 1f);
                SeaTempK[c] = 273.15f + 28f - 30f * (float)(grid.CZ[c] * grid.CZ[c]);
            }

            int L = Layers;
            ComputeBuffer F(int n) => new ComputeBuffer(n, 4);
            ComputeBuffer F3(int n) => new ComputeBuffer(n, 12);
            _ps0 = F(NC); _psA = F(NC); _psB = F(NC); _psC = F(NC);
            _pt0 = F(L * NC); _ptA = F(L * NC); _ptB = F(L * NC); _ptC = F(L * NC);
            _v0 = F3(L * NV); _vA = F3(L * NV); _vB = F3(L * NV); _vC = F3(L * NV);
            _dps = F(NC); _dpt = F(L * NC); _diag = new ComputeBuffer(L * NC, 16); _sdot = F((L - 1) * NC); _dv = F3(L * NV);
            _cellVert = new ComputeBuffer(NC, 16); _cellNb = new ComputeBuffer(NC, 16);
            _edgeLen = new ComputeBuffer(NC, 16); _diffW = new ComputeBuffer(NC, 16);
            _edgeN = F3(4 * NC); _edgeT = F3(4 * NC); _area = F(NC); _phiS = F(NC); _cellPos = F3(NC);
            _vertCells = new ComputeBuffer(NV, 16); _vertNb = new ComputeBuffer(NV, 16);
            _gw = F3(4 * NV); _lapW = new ComputeBuffer(NV, 16); _vertPos = F3(NV); _cor = F(NV);
            _sigMid = F(L); _dSig = F(L); _sigInt = F(L + 1);
            _insol = F(NC); _kind = F(NC); _sst = F(NC); _ts = F(NC);
            _sfcDiag = new ComputeBuffer(NC, 16); _sfcDiag2 = new ComputeBuffer(NC, 16); _stress = F3(NV);
            Setup();
        }

        /// <summary>Envia a geometria em metros (depende do raio, da rotação e da gravidade). Chame de novo se mudarem.</summary>
        public void Setup()
        {
            var g = Grid;
            double R = RadiusM;
            _cellVert.SetData(g.CellVert);
            _cellNb.SetData(g.Nb);
            var len = new float[4 * NC]; var dw = new float[4 * NC];
            var en = new Vector3[4 * NC]; var et = new Vector3[4 * NC];
            var area = new float[NC]; var phis = new float[NC]; var cpos = new Vector3[NC];
            for (int c = 0; c < NC; c++)
            {
                area[c] = (float)(g.Area[c] * R * R);
                phis[c] = Gravity * Math.Max(SurfaceElevM[c], 0f);
                cpos[c] = new Vector3((float)g.CX[c], (float)g.CY[c], (float)g.CZ[c]);
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    len[s] = (float)(g.EdgeLen[s] * R);
                    dw[s] = (float)(g.EdgeLen[s] / (g.EdgeDist[s] * g.Area[c] * R * R));
                    var n = new Vector3(g.ENx[s], g.ENy[s], g.ENz[s]);
                    int va = g.CellVert[s], vb = g.CellVert[4 * c + (e + 1) % 4];
                    var mid = new Vector3((float)(g.VX[va] + g.VX[vb]), (float)(g.VY[va] + g.VY[vb]), (float)(g.VZ[va] + g.VZ[vb])).normalized;
                    en[s] = n;
                    et[s] = Vector3.Cross(mid, n).normalized;   // anti-horária vista de fora
                }
            }
            _edgeLen.SetData(len); _diffW.SetData(dw); _edgeN.SetData(en); _edgeT.SetData(et);
            _area.SetData(area); _phiS.SetData(phis); _cellPos.SetData(cpos);

            _vertCells.SetData(g.VCells); _vertNb.SetData(g.VNb);
            var gw = new Vector3[4 * NV]; var lap = new float[4 * NV]; var vpos = new Vector3[NV]; var cor = new float[NV];
            for (int v = 0; v < NV; v++)
            {
                vpos[v] = new Vector3((float)g.VX[v], (float)g.VY[v], (float)g.VZ[v]);
                cor[v] = (float)(2.0 * OmegaRadS * g.VZ[v]);
                int n = 0;
                for (int k = 0; k < 4; k++) if (g.VNb[4 * v + k] >= 0) n++;
                for (int k = 0; k < 4; k++)
                {
                    int s = 4 * v + k;
                    gw[s] = new Vector3((float)(g.GWx[s] / R), (float)(g.GWy[s] / R), (float)(g.GWz[s] / R));
                    lap[s] = g.VNb[s] < 0 ? 0f : (float)(4.0 / n / (g.VNbDist[s] * R * g.VNbDist[s] * R));
                }
            }
            _gw.SetData(gw); _lapW.SetData(lap); _vertPos.SetData(vpos); _cor.SetData(cor);
            var sm = new float[Layers]; var ds = new float[Layers];
            for (int k = 0; k < Layers; k++) { sm[k] = SigmaMid(k); ds[k] = SigmaInt[k + 1] - SigmaInt[k]; }
            _sigMid.SetData(sm); _dSig.SetData(ds); _sigInt.SetData(SigmaInt);
            _kind.SetData(SurfaceKind); _sst.SetData(SeaTempK);

            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV })
            {
                _cs.SetBuffer(k, "SigmaMid", _sigMid); _cs.SetBuffer(k, "DSigma", _dSig); _cs.SetBuffer(k, "SigmaInt", _sigInt);
            }
            Bind(_kPhC, "CellVert", _cellVert, "Insol", _insol, "SfcKind", _kind, "SstIn", _sst, "TsRW", _ts,
                 "SfcDiagW", _sfcDiag, "SfcDiag2W", _sfcDiag2);
            Bind(_kPhV, "VertCells", _vertCells, "SfcKind", _kind, "SstIn", _sst, "StressW", _stress);
            Bind(_kCell, "CellVert", _cellVert, "CellNb", _cellNb, "EdgeLenM", _edgeLen, "DiffW", _diffW,
                 "EdgeN", _edgeN, "EdgeT", _edgeT, "AreaM", _area, "PhiS", _phiS,
                 "DPsW", _dps, "DPTW", _dpt, "CellDiagW", _diag, "SdotW", _sdot);
            Bind(_kVert, "VertCells", _vertCells, "VertNb", _vertNb, "GW", _gw, "LapW", _lapW, "VertPos", _vertPos, "Cor", _cor,
                 "CellDiagR", _diag, "SdotR", _sdot, "DVW", _dv);
            Bind(_kUpdC, "DPsR", _dps, "DPTR", _dpt);
            Bind(_kUpdV, "DVR", _dv, "VertPos", _vertPos);
            Bind(_kHsC, "CellPos", _cellPos);
        }

        void Bind(int kernel, params object[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2) _cs.SetBuffer(kernel, (string)pairs[i], (ComputeBuffer)pairs[i + 1]);
        }

        /// <summary>
        /// Estado inicial em repouso, com a temperatura de equilíbrio de Held-Suarez e a pressão
        /// em equilíbrio com o relevo, mais um ruído pequeno (determinístico) para quebrar a simetria.
        /// </summary>
        public void ResetRest(int seed = 1)
        {
            float kappa = Rd / Cp;
            var rnd = new System.Random(seed);
            for (int c = 0; c < NC; c++)
            {
                float ps = P0 * Mathf.Exp(-Gravity * Math.Max(SurfaceElevM[c], 0f) / (Rd * 280f));
                Ps[c] = ps;
                float s = (float)Grid.CZ[c], c2 = 1 - s * s;
                for (int k = 0; k < Layers; k++)
                {
                    float pr = SigmaMid(k) * ps / P0, ex = Mathf.Pow(pr, kappa);
                    float teq = Mathf.Max(200f, (HsT0 - HsDTy * s * s - HsDThz * Mathf.Log(pr) * c2) * ex);
                    if (k == Layers - 1) teq += 0.1f * (float)(rnd.NextDouble() - 0.5);
                    PT[k * NC + c] = ps * teq / ex;
                }
            }
            Array.Clear(Vel, 0, Vel.Length);
            _ps0.SetData(Ps); _pt0.SetData(PT); _v0.SetData(Vel);
            var ts = new float[NC];
            for (int c = 0; c < NC; c++)
                ts[c] = SurfaceKind[c] < 0.5f ? SeaTempK[c] : 273.15f + 25f - 50f * (float)(Grid.CZ[c] * Grid.CZ[c]) - 0.0065f * SurfaceElevM[c];
            _ts.SetData(ts);
            Day = 0; _insolDay = -1;
        }

        /// <summary>Um passo de tempo (StepSeconds): 3 estágios de Runge-Kutta e depois o forçamento.</summary>
        public void Step()
        {
            float dt = StepSeconds;
            _cs.SetInt("NC", NC); _cs.SetInt("NV", NV);
            _cs.SetFloat("Rd", Rd); _cs.SetFloat("Kappa", Rd / Cp); _cs.SetFloat("P0", P0);
            _cs.SetFloat("Visc", Visc); _cs.SetFloat("DiffT", DiffT); _cs.SetFloat("DiffPs", DiffPs); _cs.SetFloat("TrefPs", TrefPs);
            _cs.SetFloat("Dt", dt);

            Stage(_ps0, _pt0, _v0, _psA, _ptA, _vA, dt / 3f);
            Stage(_psA, _ptA, _vA, _psB, _ptB, _vB, dt / 2f);
            Stage(_psB, _ptB, _vB, _psC, _ptC, _vC, dt);
            (_ps0, _psC) = (_psC, _ps0); (_pt0, _ptC) = (_ptC, _pt0); (_v0, _vC) = (_vC, _v0);

            if (!HeldSuarez)
            {
                UpdateBoundary();
                const float day = 86400f;
                _cs.SetFloat("Grav", Gravity); _cs.SetFloat("Cpd", Cp); _cs.SetFloat("SigmaSB", 5.670374e-8f);
                _cs.SetFloat("RefAtm", RefAtm); _cs.SetFloat("AbsSw", AbsSw);
                _cs.SetFloat("TauLw0", TauLw0 + TauCo2PerLn * Mathf.Log(Mathf.Max(Co2Ppm, 1f) / 280f));
                _cs.SetFloat("TauVap", TauVap); _cs.SetFloat("TauLinFrac", TauLinFrac); _cs.SetFloat("Lapse", LapseKPerM);
                _cs.SetFloat("CdSea", CdSea); _cs.SetFloat("CdLand", CdLand); _cs.SetFloat("Gust", Gust);
                _cs.SetFloat("CLand", CLand); _cs.SetFloat("CIce", CIce);
                _cs.SetFloat("AlbSea", AlbSea); _cs.SetFloat("AlbSeaIce", AlbSeaIce); _cs.SetFloat("AlbLand", AlbLand);
                _cs.SetFloat("AlbSnow", AlbSnow); _cs.SetFloat("AlbSheet", AlbSheet); _cs.SetFloat("SeaIceT", SeaIceT);
                _cs.SetFloat("PblSigma", PblSigma); _cs.SetFloat("PblRate", PblRatePerDay / day);
                _cs.SetBuffer(_kPhC, "PsIn", _ps0); _cs.SetBuffer(_kPhC, "PTRW", _pt0); _cs.SetBuffer(_kPhC, "VIn", _v0);
                _cs.Dispatch(_kPhC, _gC, 1, 1);
                _cs.SetBuffer(_kPhV, "PsIn", _ps0); _cs.SetBuffer(_kPhV, "VRW", _v0);
                _cs.Dispatch(_kPhV, _gV, 1, 1);
            }
            else
            {
                const float day = 86400f;
                _cs.SetFloat("HsT0", HsT0); _cs.SetFloat("HsDTy", HsDTy); _cs.SetFloat("HsDThz", HsDThz);
                _cs.SetFloat("HsKa", HsKaPerDay / day); _cs.SetFloat("HsKs", HsKsPerDay / day); _cs.SetFloat("HsKf", HsKfPerDay / day);
                _cs.SetFloat("HsSigmaB", HsSigmaB);
                _cs.SetBuffer(_kHsC, "PsIn", _ps0); _cs.SetBuffer(_kHsC, "PTRW", _pt0);
                _cs.Dispatch(_kHsC, _gC, 1, 1);
                _cs.SetBuffer(_kHsV, "VRW", _v0);
                _cs.Dispatch(_kHsV, _gV, 1, 1);
            }
            Day += dt / 86400.0;
        }

        /// <summary>Insolação do dia e temperatura do mar (uma vez por hora simulada).</summary>
        void UpdateBoundary()
        {
            if (_insolDay >= 0 && Day - _insolDay < 1.0 / 24.0) return;
            _insolDay = Day;
            double doy = Day - Math.Floor(Day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            double e = Eccentricity;
            double M = 2.0 * Math.PI * (doy - 3.0) / ClimateModel.DaysPerYear;
            double nu = M + 2.0 * e * Math.Sin(M) + 1.25 * e * e * Math.Sin(2.0 * M);
            double lambda = nu + PerihelionLonDeg * Math.PI / 180.0;
            double dec = Math.Asin(Math.Sin(ObliquityDeg * Math.PI / 180.0) * Math.Sin(lambda));
            double r = (1.0 - e * e) / (1.0 + e * Math.Cos(nu));
            double k = SolarConstant / Math.PI / (r * r);
            for (int c = 0; c < NC; c++)
                InsolationTop[c] = (float)ClimateModel.DailyInsolation(Math.Asin(Math.Max(-1.0, Math.Min(1.0, Grid.CZ[c]))), dec, k);
            _insol.SetData(InsolationTop);
            if (_sstMonths != null)
            {
                double m = (doy - 15.2) / 30.44;
                int m0 = (((int)Math.Floor(m)) % 12 + 12) % 12, m1 = (m0 + 1) % 12;
                float t = (float)(m - Math.Floor(m));
                for (int c = 0; c < NC; c++) SeaTempK[c] = _sstMonths[m0][c] + t * (_sstMonths[m1][c] - _sstMonths[m0][c]);
                _sst.SetData(SeaTempK);
            }
        }

        /// <summary>
        /// Temperatura do mar prescrita (°C, 12 meses, grade lat-lon; NOAA OISST), como nos testes
        /// "AMIP" de modelos de atmosfera. Depois o oceano do jogo assume esse papel (SetSeaTemperature).
        /// </summary>
        public void SetObservedSst(NoaaField sst)
        {
            if (sst == null || sst.N != 12) { _sstMonths = null; return; }
            _sstMonths = new float[12][];
            int w = sst.W, h = sst.H;
            for (int m = 0; m < 12; m++)
            {
                var a = new float[NC];
                for (int c = 0; c < NC; c++)
                {
                    // média das amostras de mar perto do centro da célula; sem mar por perto: gelo (-1,8 °C)
                    double sum = 0; int n = 0;
                    int r0 = (int)((90.0 - Grid.Lat[c]) / 180.0 * h), c0 = (int)Math.Floor((Grid.Lon[c] + 180.0) / 360.0 * w);
                    for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int rr = Math.Max(0, Math.Min(h - 1, r0 + dr)), cc = (((c0 + dc) % w) + w) % w;
                        float v = sst[m, rr * w + cc];
                        if (v != 0f) { sum += v; n++; }
                    }
                    a[c] = 273.15f + (n > 0 ? (float)(sum / n) : -1.8f);
                }
                _sstMonths[m] = a;
            }
            _insolDay = -1;
        }

        /// <summary>Temperatura do mar vinda do oceano do jogo (K, por célula).</summary>
        public void SetSeaTemperature(float[] kelvin)
        {
            _sstMonths = null;
            Array.Copy(kelvin, SeaTempK, NC);
            _sst.SetData(SeaTempK);
        }

        void Stage(ComputeBuffer psIn, ComputeBuffer ptIn, ComputeBuffer vIn,
                   ComputeBuffer psOut, ComputeBuffer ptOut, ComputeBuffer vOut, float stageDt)
        {
            _cs.SetFloat("StageDt", stageDt);
            _cs.SetBuffer(_kCell, "PsIn", psIn); _cs.SetBuffer(_kCell, "PTIn", ptIn); _cs.SetBuffer(_kCell, "VIn", vIn);
            _cs.Dispatch(_kCell, _gC, 1, 1);
            _cs.SetBuffer(_kVert, "PsIn", psIn); _cs.SetBuffer(_kVert, "VIn", vIn);
            _cs.Dispatch(_kVert, _gV, 1, 1);
            _cs.SetBuffer(_kUpdC, "Ps0", _ps0); _cs.SetBuffer(_kUpdC, "PT0", _pt0);
            _cs.SetBuffer(_kUpdC, "PsOut", psOut); _cs.SetBuffer(_kUpdC, "PTOut", ptOut);
            _cs.Dispatch(_kUpdC, _gC, 1, 1);
            _cs.SetBuffer(_kUpdV, "V0", _v0); _cs.SetBuffer(_kUpdV, "VOut", vOut);
            _cs.Dispatch(_kUpdV, _gV, 1, 1);
        }

        /// <summary>Copia o estado da placa para Ps, PT e Vel (espera a placa terminar).</summary>
        public void ReadBack()
        {
            _ps0.GetData(Ps); _pt0.GetData(PT); _v0.GetData(Vel);
            _sfcDiag.GetData(SfcDiag); _sfcDiag2.GetData(SfcDiag2); _stress.GetData(Stress);
        }

        // ---------- Consultas (sobre o último ReadBack) ----------

        public float Theta(int k, int c) => PT[k * NC + c] / Ps[c];
        public float Temperature(int k, int c) => Theta(k, c) * Mathf.Pow(SigmaMid(k) * Ps[c] / P0, Rd / Cp);

        /// <summary>Componentes leste e norte do vento da camada k no vértice v.</summary>
        public void WindEN(int k, int v, out float east, out float north)
        {
            var u = Vel[k * NV + v];
            CubeGrid.Basis(Grid.VX[v], Grid.VY[v], Grid.VZ[v], out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
            east = (float)(u.x * ex + u.y * ey + u.z * ez);
            north = (float)(u.x * nx + u.y * ny + u.z * nz);
        }

        /// <summary>Massa total da atmosfera (kg), para verificar a conservação.</summary>
        public double TotalMass()
        {
            double m = 0, R2 = RadiusM * RadiusM;
            for (int c = 0; c < NC; c++) m += Ps[c] * Grid.Area[c] * R2;
            return m / Gravity;
        }

        public void Dispose()
        {
            foreach (var b in new[] { _ps0, _psA, _psB, _psC, _pt0, _ptA, _ptB, _ptC, _v0, _vA, _vB, _vC, _dps, _dpt, _diag, _sdot, _dv,
                                      _cellVert, _cellNb, _edgeLen, _diffW, _edgeN, _edgeT, _area, _phiS, _cellPos,
                                      _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig, _sigInt,
                                      _insol, _kind, _sst, _ts, _sfcDiag, _sfcDiag2, _stress })
                b?.Release();
        }
    }
}
