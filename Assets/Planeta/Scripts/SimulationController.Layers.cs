using System;
using System.Reflection;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Camadas de desenho que não vêm prontas no retrato da simulação:
    /// - vento perto do chão (camada mais baixa da atmosfera, σ 0,90 a 1, uns 0 a 900 m), lido da placa de vídeo a
    ///   cada meio segundo, com partículas que mostram a direção;
    /// - amplitude térmica anual (média do mês mais quente menos a do mês mais frio). Usa as médias mensais das zonas
    ///   climáticas (até 5 anos, guardadas nas partidas e nos cenários prontos) quando existem; sem atmosfera, junta as
    ///   próprias médias mensais dos retratos (precisa de um ano simulado).
    /// Só leitura e desenho: nada aqui muda a física (arquivo fora da impressão digital em PhysicsCode).
    /// </summary>
    public partial class SimulationController
    {
        WindParticles _wind;
        float _windTimer;
        bool _windShown;
        float[] _windX, _windY, _windZ;   // por vértice da malha do clima (cartesiano, m/s); null = sem atmosfera

        // o estado da atmosfera fica num buffer da placa que troca de lugar a cada passo; lido por reflexão para não
        // mexer em AtmosphereModel (mudar o código da física invalidaria os cenários prontos)
        static readonly FieldInfo VelField = typeof(AtmosphereModel).GetField("_v0", BindingFlags.NonPublic | BindingFlags.Instance);

        void BuildWindParticles()
        {
            if (_wind != null) Destroy(_wind.gameObject);
            var go = new GameObject("Partículas do vento");
            go.transform.SetParent(_globeT, false);
            go.transform.localRotation = Quaternion.Inverse(_frameQ);   // o vento está no referencial do eixo (novo polo)
            _wind = go.AddComponent<WindParticles>();
            _wind.ReliefExaggeration = _globe.ReliefExaggeration;
            _wind.Init(_runner.Climate.Grid, new Material(Shader.Find("Planeta/Additive")));
            go.SetActive(false);
            _windX = _windY = _windZ = null;
            _windShown = false;
            ResetRange();
        }

        bool WindLive => _coupler != null && _atmSpinLeft == 0 && _runner.AtmosphereActive;

        /// <summary>Chamado a cada quadro, depois de pegar o retrato novo.</summary>
        void UpdateExtraLayers(Snapshot fresh)
        {
            if (_wind == null) BuildWindParticles();
            UpdateWind();
            if (fresh != null && _runner.Ready) AccumulateRange(fresh);
            UpdateRange();
            _wind.gameObject.SetActive(Ready && _layer == DataLayer.WindSpeed && _windX != null);
        }

        void UpdateWind()
        {
            if (!WindLive)
            {
                if (_windShown) { _windX = _windY = _windZ = null; _globe.SetWind(null, null, null); _wind.SetWind(null, null, null); _windShown = false; }
                return;
            }
            _windTimer -= Time.deltaTime;
            if (_windTimer > 0f) return;
            _windTimer = 0.5f;
            var atm = _coupler.Atm;
            if (!(VelField?.GetValue(atm) is ComputeBuffer buf)) return;
            int nv = atm.NV, k = AtmosphereModel.Layers - 1;   // camada de baixo
            var c = _coupler;
            var elev = new float[_runner.Climate.Count];
            for (int i = 0; i < elev.Length; i++) elev[i] = _runner.Climate.SurfaceElev(i);
            UnityEngine.Rendering.AsyncGPUReadback.Request(buf, nv * 12, k * nv * 12, r =>
            {
                if (r.hasError || _coupler != c || _wind == null) return;
                var a = r.GetData<Vector3>();
                var x = new float[nv]; var y = new float[nv]; var z = new float[nv];
                for (int v = 0; v < nv; v++) { var u = a[v]; x[v] = u.x; y[v] = u.y; z[v] = u.z; }
                _windX = x; _windY = y; _windZ = z;
                _globe.SetWind(x, y, z);
                _wind.SetWind(x, y, z);
                _wind.SetElevation(elev);
                _windShown = true;
            });
        }

        /// <summary>Vento (leste, norte; m/s) num ponto do referencial da física; false sem atmosfera.</summary>
        bool SampleWind(float lat, float lon, out float u, out float v)
        {
            u = v = 0f;
            if (_windX == null) return false;
            return OceanModel.SampleVelocity(_runner.Climate.Grid, _windX, _windY, _windZ, lat, lon, out u, out v);
        }

        // ----- Amplitude térmica anual -----

        static readonly int[] RangeMonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365 };
        SimulationRunner _rgRunner;
        double _rgLastDay = -1;
        int _rgMonth = -1;
        double[] _rgSum;
        double _rgDays;
        float[][] _rgMon;
        readonly bool[] _rgValid = new bool[12];
        bool _rgDirty;
        int _rgKoppenVer = int.MinValue;
        float[] _range;          // por célula do clima, °C; null = ainda sem 12 meses
        bool _rangeFromZones;    // veio das médias das zonas climáticas (até 5 anos)
        int _rangeYears;

        void ResetRange()
        {
            _rgRunner = _runner; _rgLastDay = -1; _rgMonth = -1; _rgDays = 0;
            _rgSum = null; _rgMon = null;
            Array.Clear(_rgValid, 0, 12);
            _rgKoppenVer = int.MinValue;
            _range = null; _rangeFromZones = false; _rangeYears = 0;
            _globe.SetAnnualRange(null);
        }

        static int RangeMonthOf(double day)
        {
            double doy = day - Math.Floor(day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            int d = (int)doy;
            for (int m = 11; m >= 0; m--) if (d >= RangeMonthStart[m]) return m;
            return 0;
        }

        /// <summary>Médias mensais próprias, dos retratos (peso = dias que cada retrato cobre).</summary>
        void AccumulateRange(Snapshot s)
        {
            if (_rgRunner != _runner || (_rgLastDay >= 0 && s.Day < _rgLastDay - 1e-6)) ResetRange();
            int n = s.SurfaceT.Length;
            if (_rgSum == null)
            {
                _rgSum = new double[n]; _rgMon = new float[12][];
                for (int m = 0; m < 12; m++) _rgMon[m] = new float[n];
            }
            int month = RangeMonthOf(s.Day);
            if (_rgLastDay < 0) { _rgLastDay = s.Day; _rgMonth = month; return; }
            double dd = s.Day - _rgLastDay;
            if (dd <= 0) return;
            _rgLastDay = s.Day;
            if (month != _rgMonth)
            {
                // mês que acabou: só entra se foi acompanhado quase inteiro (o 1º mês da partida em geral não foi)
                int pm = _rgMonth;
                double len = RangeMonthStart[pm + 1] - RangeMonthStart[pm];
                if (_rgDays >= 0.9 * len)
                {
                    float inv = (float)(1.0 / _rgDays);
                    for (int i = 0; i < n; i++) _rgMon[pm][i] = (float)_rgSum[i] * inv;
                    _rgValid[pm] = true;
                    _rgDirty = true;
                }
                Array.Clear(_rgSum, 0, n); _rgDays = 0; _rgMonth = month;
            }
            var t = s.SurfaceT;
            for (int i = 0; i < n; i++) _rgSum[i] += t[i] * dd;
            _rgDays += dd;
        }

        void UpdateRange()
        {
            // 1º: médias das zonas climáticas (mais anos, guardadas com a partida)
            var cells = _runner.TakeKoppen(out int ver);
            if (ver != _rgKoppenVer)
            {
                _rgKoppenVer = ver;
                if (cells != null)
                {
                    int n = _runner.Climate.Count;
                    var t = new float[12][]; var p = new float[12][];
                    for (int m = 0; m < 12; m++) { t[m] = new float[n]; p[m] = new float[n]; }
                    if (_runner.KoppenMonthlyAll(t, p))
                    {
                        SetRange(RangeOf(t, n), true, Math.Max(1, _runner.KoppenYearsInMap));
                        return;
                    }
                }
                else if (_rangeFromZones) { _range = null; _rangeFromZones = false; _globe.SetAnnualRange(null); _rgDirty = true; }
            }
            // 2º: as próprias médias (sem atmosfera não há zonas)
            if (_rangeFromZones || !_rgDirty) return;
            _rgDirty = false;
            for (int m = 0; m < 12; m++) if (!_rgValid[m]) return;
            SetRange(RangeOf(_rgMon, _rgMon[0].Length), false, 1);
        }

        static float[] RangeOf(float[][] t12, int n)
        {
            var r = new float[n];
            for (int i = 0; i < n; i++)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int m = 0; m < 12; m++) { float x = t12[m][i]; if (x < lo) lo = x; if (x > hi) hi = x; }
                r[i] = hi - lo;
            }
            return r;
        }

        void SetRange(float[] r, bool fromZones, int years)
        {
            _range = r; _rangeFromZones = fromZones; _rangeYears = years;
            _globe.SetAnnualRange(r);
        }

        /// <summary>Meses próprios já completos (0 a 12), para a legenda enquanto a amplitude não sai.</summary>
        int RangeMonthsReady
        {
            get { int k = 0; for (int m = 0; m < 12; m++) if (_rgValid[m]) k++; return k; }
        }
    }
}
