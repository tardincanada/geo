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
    /// Etapa 1 (agora): dinâmica seca com o forçamento de Held-Suarez, o teste padrão de núcleos
    /// dinâmicos. Etapas seguintes: radiação, superfície e acoplamento com o oceano, umidade e chuva.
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

        readonly ComputeShader _cs;
        readonly int _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV;
        readonly int _gC, _gV;

        // estados: 0 = início do passo, A e B = estágios, C = fim (troca com 0)
        ComputeBuffer _ps0, _psA, _psB, _psC, _pt0, _ptA, _ptB, _ptC, _v0, _vA, _vB, _vC;
        ComputeBuffer _dps, _dpt, _diag, _sdot, _dv;
        ComputeBuffer _cellVert, _cellNb, _edgeLen, _diffW, _edgeN, _edgeT, _area, _phiS, _cellPos;
        ComputeBuffer _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig;

        public static bool Supported => SystemInfo.supportsComputeShaders;

        public AtmosphereModel(CubeGrid grid, CubeTerrain terrain, ComputeShader shader = null)
        {
            Grid = grid; NC = grid.CellCount; NV = grid.VertexCount;
            _cs = shader != null ? shader : Resources.Load<ComputeShader>("AtmosphereDynamics");
            if (_cs == null) throw new Exception("compute shader AtmosphereDynamics não encontrado");
            _kCell = _cs.FindKernel("CellColumn"); _kVert = _cs.FindKernel("VertexMomentum");
            _kUpdC = _cs.FindKernel("UpdateCells"); _kUpdV = _cs.FindKernel("UpdateVerts");
            _kHsC = _cs.FindKernel("HeldSuarezCells"); _kHsV = _cs.FindKernel("HeldSuarezVerts");
            _gC = (NC + 63) / 64; _gV = (NV + 63) / 64;
            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV })
                if (!_cs.IsSupported(k)) throw new Exception("o compute shader AtmosphereDynamics não compilou nesta placa (veja os erros de shader no log)");

            SurfaceElevM = new float[NC];
            for (int c = 0; c < NC; c++) SurfaceElevM[c] = terrain != null ? terrain.Surface(c) : 0f;
            Ps = new float[NC]; PT = new float[Layers * NC]; Vel = new Vector3[Layers * NV];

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
            _sigMid = F(L); _dSig = F(L);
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
            _sigMid.SetData(sm); _dSig.SetData(ds);

            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV })
            {
                _cs.SetBuffer(k, "SigmaMid", _sigMid); _cs.SetBuffer(k, "DSigma", _dSig);
            }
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
            Day = 0;
        }

        /// <summary>Um passo de tempo (StepSeconds): 3 estágios de Runge-Kutta e depois o forçamento.</summary>
        public void Step(bool heldSuarez = true)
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

            if (heldSuarez)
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
                                      _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig })
                b?.Release();
        }
    }
}
