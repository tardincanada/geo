using System;
using System.Collections.Generic;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Liga a atmosfera (placa de vídeo, thread do Unity) ao oceano e ao clima de superfície
    /// (CPU, thread da simulação), trocando campos a cada hora simulada.
    ///
    /// Thread da simulação, no começo de cada hora h: TryTakeFluxes(h) devolve os fluxos médios
    /// da hora h calculados pela atmosfera; no fim da hora: PostSeaState(h+1, clima).
    /// Thread do Unity, a cada quadro: Update() avança a atmosfera quantas horas couberem no
    /// orçamento, usando a temperatura do mar mais recente, e lê os fluxos sem travar (leitura
    /// assíncrona da placa). A atmosfera anda no máximo Lead horas à frente do oceano.
    /// Quem anda mais devagar dita a velocidade do jogo (decisão do Guilherme: física completa,
    /// velocidade limitada ao que a placa aguenta).
    /// </summary>
    public class AtmosphereCoupler : IDisposable
    {
        public readonly AtmosphereModel Atm;
        public int StepsPerHour => Mathf.Max(1, Mathf.RoundToInt(3600f / Atm.StepSeconds));
        /// <summary>Quantas horas a atmosfera pode andar à frente da última temperatura do mar recebida.</summary>
        public int Lead = 2;
        /// <summary>Leituras da placa em andamento no máximo.</summary>
        public int MaxInFlight = 3;

        readonly object _lock = new object();
        readonly Dictionary<long, AtmosphereModel.CouplingData> _ready = new Dictionary<long, AtmosphereModel.CouplingData>();
        readonly float[] _sstK, _iceH;
        long _sstHour = -1;       // hora da última temperatura do mar recebida
        bool _sstFresh;
        long _atmHour;            // próxima hora que a atmosfera vai calcular
        int _inFlight;
        int _epoch;               // muda a cada recomeço: leituras atrasadas de antes são descartadas
        long _resetHour = -1; double _resetDay;

        public AtmosphereCoupler(AtmosphereModel atm)
        {
            Atm = atm;
            _sstK = new float[atm.NC]; _iceH = new float[atm.NC];
        }

        /// <summary>Recomeça a contagem (depois de carregar ou reiniciar a partida na hora h).</summary>
        public void Reset(long hour)
        {
            lock (_lock) { _ready.Clear(); _sstHour = -1; _atmHour = hour; _sstFresh = false; }
        }

        // ---------- Thread da simulação ----------

        /// <summary>
        /// Recomeço pedido pela thread da simulação (partida nova ou atmosfera recém-ligada na hora h, dia day):
        /// a thread do Unity aplica no próximo Update.
        /// </summary>
        public void RequestReset(long hour, double day)
        {
            lock (_lock) { _ready.Clear(); _sstHour = -1; _sstFresh = false; _resetHour = hour; _resetDay = day; _epoch++; }
        }

        /// <summary>Temperatura do mar e espessura do gelo (do clima do jogo) que valem a partir da hora h.</summary>
        public void PostSeaState(long hour, ClimateModel climate)
        {
            lock (_lock)
            {
                SeaTemperatureFromClimate(climate, _sstK);
                Array.Copy(climate.IceThick, _iceH, _iceH.Length);
                _sstHour = hour; _sstFresh = true;
            }
        }

        readonly Stack<AtmosphereModel.CouplingData> _free = new Stack<AtmosphereModel.CouplingData>();

        /// <summary>
        /// Devolve um pacote de fluxos que a simulação não usa mais (o da hora anterior, depois do Apply da hora nova),
        /// para a próxima leitura da placa escrever nele. Sem isso eram ~0,5 MB de memória nova por hora simulada.
        /// </summary>
        public void Recycle(AtmosphereModel.CouplingData d)
        {
            if (d == null) return;
            lock (_lock) if (_free.Count < 8) _free.Push(d);
        }

        /// <summary>Fluxos médios da hora h, se a atmosfera já terminou essa hora.</summary>
        public bool TryTakeFluxes(long hour, out AtmosphereModel.CouplingData data)
        {
            lock (_lock)
            {
                if (_ready.TryGetValue(hour, out data)) { _ready.Remove(hour); return true; }
                return false;
            }
        }

        // ---------- Thread do Unity ----------

        /// <summary>
        /// Avança a atmosfera até maxHours horas neste quadro. Devolve quantas horas andou.
        /// </summary>
        public int Update(int maxHours)
        {
            int done = 0;
            int epoch;
            lock (_lock)
            {
                if (_resetHour >= 0) { _atmHour = _resetHour; Atm.Day = _resetDay; _resetHour = -1; }
                epoch = _epoch;
            }
            while (done < maxHours)
            {
                long sstHour; bool fresh;
                lock (_lock) { sstHour = _sstHour; fresh = _sstFresh; _sstFresh = false; }
                if (sstHour < 0 || _atmHour > sstHour + Lead || _inFlight >= MaxInFlight) break;
                if (fresh) lock (_lock) { Atm.SetSeaTemperature(_sstK); Atm.SetSeaIce(_iceH); }
                Atm.Advance(StepsPerHour);
                long h = _atmHour++;
                _inFlight++;
                AtmosphereModel.CouplingData reuse = null;
                lock (_lock) if (_free.Count > 0) reuse = _free.Pop();
                if (!Atm.RequestCouplingAverages(d =>
                    {
                        _inFlight--;
                        lock (_lock) if (_epoch == epoch) _ready[h] = d;
                    }, reuse))
                {
                    _inFlight--;
                    Recycle(reuse);
                }
                done++;
            }
            return done;
        }

        // ---------- Conversões para o oceano ----------

        /// <summary>Tensão do vento (leste, norte; N/m²) em cada vértice de outra malha (ex.: a do oceano).</summary>
        public void StressOnGrid(AtmosphereModel.CouplingData d, CubeGrid g, float[] east, float[] north)
        {
            var st = StencilFor(g);
            var stress = d.Stress;
            int[] idx = st.Idx; float[] w = st.W; double[] b = st.Basis;
            SimParallel.For(g.VertexCount, (lo, hi) =>
            {
                for (int v = lo; v < hi; v++)
                {
                    // mesma conta do StressAt (pesos e base guardados): resultado idêntico, sem localizar o ponto a cada hora.
                    // Componente por componente, com cada passo arredondado para float como nos operadores do Vector3
                    // (w0*s0 + w1*s1 + w2*s2 + w3*s3, da esquerda para a direita): o Mono do Unity é lento com Vector3.
                    int k = 4 * v, q = 6 * v;
                    float w0 = w[k], w1 = w[k + 1], w2 = w[k + 2], w3 = w[k + 3];
                    Vector3 a0 = stress[idx[k]], a1 = stress[idx[k + 1]], a2 = stress[idx[k + 2]], a3 = stress[idx[k + 3]];
                    float sx = (float)((float)((float)((float)(w0 * a0.x) + (float)(w1 * a1.x)) + (float)(w2 * a2.x)) + (float)(w3 * a3.x));
                    float sy = (float)((float)((float)((float)(w0 * a0.y) + (float)(w1 * a1.y)) + (float)(w2 * a2.y)) + (float)(w3 * a3.y));
                    float sz = (float)((float)((float)((float)(w0 * a0.z) + (float)(w1 * a1.z)) + (float)(w2 * a2.z)) + (float)(w3 * a3.z));
                    east[v] = (float)(sx * b[q] + sy * b[q + 1] + sz * b[q + 2]);
                    north[v] = (float)(sx * b[q + 3] + sy * b[q + 4] + sz * b[q + 5]);
                }
            });
        }

        /// <summary>
        /// Para cada vértice da outra malha: os 4 cantos da célula da atmosfera que o contém, os pesos da interpolação e
        /// a base leste/norte do ponto. Não mudam com o tempo (só com as malhas), então são calculados uma vez; antes o
        /// ponto era localizado (2 arcos-tangentes, raiz) a cada hora simulada em cada um dos 55 mil vértices do oceano.
        /// </summary>
        sealed class Stencil { public CubeGrid Target; public int[] Idx; public float[] W; public double[] Basis; }
        Stencil _stencil;

        Stencil StencilFor(CubeGrid g)
        {
            var st = _stencil;
            if (st != null && st.Target == g) return st;
            var src = Atm.Grid;
            int n = g.VertexCount;
            st = new Stencil { Target = g, Idx = new int[4 * n], W = new float[4 * n], Basis = new double[6 * n] };
            for (int v = 0; v < n; v++)
            {
                double x = g.VX[v], y = g.VY[v], z = g.VZ[v];
                int c = src.Locate(x, y, z, out float fi, out float fj);
                st.W[4 * v] = (1 - fi) * (1 - fj); st.W[4 * v + 1] = fi * (1 - fj); st.W[4 * v + 2] = fi * fj; st.W[4 * v + 3] = (1 - fi) * fj;
                for (int k = 0; k < 4; k++) st.Idx[4 * v + k] = src.CellVert[4 * c + k];
                CubeGrid.Basis(x, y, z, out st.Basis[6 * v], out st.Basis[6 * v + 1], out st.Basis[6 * v + 2],
                               out st.Basis[6 * v + 3], out st.Basis[6 * v + 4], out st.Basis[6 * v + 5]);
            }
            _stencil = st;
            return st;
        }

        float[] _east, _north, _ev, _pr, _ro;

        /// <summary>
        /// Entrega os fluxos de uma hora ao clima de superfície e ao oceano: calor para o mar e
        /// temperatura da terra (clima), tensão do vento e água doce (oceano). Liga os modos
        /// acoplados dos dois. O clima usa a mesma malha da atmosfera.
        /// </summary>
        public void Apply(AtmosphereModel.CouplingData d, ClimateModel climate, OceanModel ocean)
        {
            climate.AtmHeat = d.Heat; climate.AtmSurfaceTK = d.SurfaceT; climate.AtmPrecip = d.Precip; climate.AtmosphereFluxes = true;
            if (ocean == null) return;
            var g = ocean.Grid;
            if (_east == null || _east.Length != g.VertexCount) { _east = new float[g.VertexCount]; _north = new float[g.VertexCount]; }
            StressOnGrid(d, g, _east, _north);
            ocean.SetWindStress(_east, _north);
            int n = ocean.Cells;
            if (_ev == null || _ev.Length != n) { _ev = new float[n]; _pr = new float[n]; _ro = new float[n]; }
            var map = ocean.ClimateCell;
            for (int c = 0; c < n; c++)
            {
                int a = map[c];
                _ev[c] = d.Evap[a]; _pr[c] = d.Precip[a]; _ro[c] = d.Runoff[a];
            }
            ocean.SetAtmosphereFreshwater(_ev, _pr, _ro);
            ocean.AtmosphereCoupled = true;
        }

        /// <summary>Temperatura do mar (K) para a atmosfera, a partir do clima de superfície (°C ao nível do mar).</summary>
        public static void SeaTemperatureFromClimate(ClimateModel climate, float[] kelvin)
        {
            // com gelo: o ponto de congelamento (a atmosfera vê gelo); sem gelo: no mínimo um pouco acima dele (água aberta)
            for (int c = 0; c < kelvin.Length; c++)
                kelvin[c] = climate.IceThick[c] > 0f ? 271.35f : Math.Max(climate.T[c], -1.7f) + 273.15f;
        }

        /// <summary>Médias da última hora sem espera (testes no editor; trava até a placa terminar).</summary>
        public AtmosphereModel.CouplingData TakeNow()
        {
            if (!Atm.TakeCouplingAverages()) return null;
            var d = new AtmosphereModel.CouplingData(Atm.NC, Atm.NV) { Day = Atm.Day };
            Array.Copy(Atm.CoupleHeat, d.Heat, Atm.NC); Array.Copy(Atm.CouplePrecip, d.Precip, Atm.NC);
            Array.Copy(Atm.CoupleEvap, d.Evap, Atm.NC); Array.Copy(Atm.CoupleRunoff, d.Runoff, Atm.NC);
            Array.Copy(Atm.CoupleStress, d.Stress, Atm.NV);
            Atm.ReadSurfaceT(d.SurfaceT);
            return d;
        }

        public void Dispose() => Atm?.Dispose();
    }
}
