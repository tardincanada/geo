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
    /// da hora h calculados pela atmosfera; no fim da hora: PostSeaTemperature(h+1, ...).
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
        readonly float[] _sstK;
        long _sstHour = -1;       // hora da última temperatura do mar recebida
        bool _sstFresh;
        long _atmHour;            // próxima hora que a atmosfera vai calcular
        int _inFlight;

        public AtmosphereCoupler(AtmosphereModel atm)
        {
            Atm = atm;
            _sstK = new float[atm.NC];
        }

        /// <summary>Recomeça a contagem (depois de carregar ou reiniciar a partida na hora h).</summary>
        public void Reset(long hour)
        {
            lock (_lock) { _ready.Clear(); _sstHour = -1; _atmHour = hour; _sstFresh = false; }
        }

        // ---------- Thread da simulação ----------

        /// <summary>Temperatura no nível do mar (°C, por célula do clima) que vale a partir da hora h.</summary>
        public void PostSeaTemperature(long hour, float[] celsius)
        {
            lock (_lock)
            {
                for (int c = 0; c < _sstK.Length; c++) _sstK[c] = celsius[c] + 273.15f;
                _sstHour = hour; _sstFresh = true;
            }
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
            while (done < maxHours)
            {
                long sstHour; bool fresh;
                lock (_lock) { sstHour = _sstHour; fresh = _sstFresh; _sstFresh = false; }
                if (sstHour < 0 || _atmHour > sstHour + Lead || _inFlight >= MaxInFlight) break;
                if (fresh) lock (_lock) Atm.SetSeaTemperature(_sstK);
                Atm.Advance(StepsPerHour);
                long h = _atmHour++;
                _inFlight++;
                if (!Atm.RequestCouplingAverages(d =>
                    {
                        _inFlight--;
                        lock (_lock) _ready[h] = d;
                    }))
                    _inFlight--;
                done++;
            }
            return done;
        }

        // ---------- Conversões para o oceano ----------

        /// <summary>Tensão do vento (leste, norte; N/m²) em cada vértice de outra malha (ex.: a do oceano).</summary>
        public void StressOnGrid(AtmosphereModel.CouplingData d, CubeGrid g, float[] east, float[] north)
        {
            for (int v = 0; v < g.VertexCount; v++)
                Atm.StressAt(d.Stress, g.VX[v], g.VY[v], g.VZ[v], out east[v], out north[v]);
        }

        public void Dispose() => Atm?.Dispose();
    }
}
