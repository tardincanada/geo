using System;
using System.Reflection;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Camadas de desenho que não vêm prontas no retrato da simulação:
    /// - vento perto do chão (camada mais baixa da atmosfera, σ 0,90 a 1, uns 0 a 900 m), lido da placa de vídeo a
    ///   cada meio segundo, com partículas que mostram a direção;
    /// - pressão ao nível do mar (da atmosfera, lida com o vento) e chuva: total do ano (médias mensais das zonas) e
    ///   média dos últimos 15 dias (juntada aqui, dos retratos);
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
                if (_windShown)
                {
                    _windX = _windY = _windZ = null; _globe.SetWind(null, null, null); _wind.SetWind(null, null, null); _windShown = false;
                    _slp = null; _globe.SetCellField(DataLayer.SeaLevelPressure, null);
                }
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
            RequestPressure(atm, c);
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
            _globe.SetCellField(DataLayer.AnnualRange, null);
            _precipYear = null; _globe.SetCellField(DataLayer.AnnualPrecip, null);
            ResetRecentPrecip();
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
            AccumulateRecentPrecip(s.Day, dd);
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
                        var year = new float[n];
                        for (int m = 0; m < 12; m++) for (int i = 0; i < n; i++) year[i] += p[m][i];
                        _precipYear = year;
                        _globe.SetCellField(DataLayer.AnnualPrecip, year);
                        SetRange(RangeOf(t, n), true, Math.Max(1, _runner.KoppenYearsInMap));
                        return;
                    }
                }
                else
                {
                    if (_precipYear != null) { _precipYear = null; _globe.SetCellField(DataLayer.AnnualPrecip, null); }
                    if (_rangeFromZones) { _range = null; _rangeFromZones = false; _globe.SetCellField(DataLayer.AnnualRange, null); _rgDirty = true; }
                }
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
            _globe.SetCellField(DataLayer.AnnualRange, r);
        }

        // ----- Pressão ao nível do mar -----

        static readonly FieldInfo PsField = typeof(AtmosphereModel).GetField("_ps0", BindingFlags.NonPublic | BindingFlags.Instance);
        float[] _slp;   // hPa por célula do clima; null = sem atmosfera

        /// <summary>Pressão no chão lida da placa e reduzida ao nível do mar como em AtmosphereModel.SeaLevelHpa (ar a 2 m e meia queda padrão até o chão).</summary>
        void RequestPressure(AtmosphereModel atm, AtmosphereCoupler c)
        {
            if (!(PsField?.GetValue(atm) is ComputeBuffer buf)) return;
            int nc = atm.NC;
            var elev = atm.SurfaceElevM; float g = atm.Gravity, rd = atm.Rd;
            var t2 = _atmAirT;
            UnityEngine.Rendering.AsyncGPUReadback.Request(buf, nc * 4, 0, r =>
            {
                if (r.hasError || _coupler != c) return;
                var ps = r.GetData<float>();
                var slp = new float[nc];
                for (int i = 0; i < nc; i++)
                {
                    float z = Mathf.Max(elev[i], 0f);
                    float tv = (t2 != null ? t2[i] + 273.15f : 288f) + 0.00325f * z;
                    slp[i] = ps[i] * Mathf.Exp(g * z / (rd * tv)) / 100f;
                }
                _slp = slp;
                _globe.SetCellField(DataLayer.SeaLevelPressure, slp);
            });
        }

        // ----- Chuva -----

        float[] _precipYear;   // mm/ano por célula (soma das médias mensais das zonas); null = sem 12 meses com atmosfera
        const int RecentDays = 15;
        const int RingDays = RecentDays + 1;   // 15 dias completos mais o dia em curso
        double[][] _rpDay;     // chuva acumulada (mm) em cada um dos últimos dias, anel
        double[] _rpCover;     // dias de atmosfera cobertos em cada posição do anel
        long _rpDayIndex = long.MinValue;
        float[] _precipRecent; // mm/dia, média dos dias completos guardados
        int _precipRecentDays;

        void ResetRecentPrecip()
        {
            _rpDay = null; _rpCover = null; _rpDayIndex = long.MinValue; _precipRecent = null; _precipRecentDays = 0;
            _globe.SetCellField(DataLayer.RecentPrecip, null);
        }

        /// <summary>
        /// Chuva da atmosfera (a da última hora simulada, kg/m²/s = mm/s) vezes os dias que o retrato cobre, em dias
        /// inteiros; a média dos últimos 15 dias completos sai a cada dia novo. Com o tempo muito rápido a hora lida é
        /// uma amostra de cada quadro (a média de 15 dias continua boa).
        /// </summary>
        void AccumulateRecentPrecip(double day, double dd)
        {
            var cl = _runner.Climate;
            var pr = cl.AtmPrecip;
            bool on = WindLive && cl.AtmosphereFluxes && pr != null && pr.Length == cl.Count;
            int n = cl.Count;
            if (_rpDay == null)
            {
                _rpDay = new double[RingDays][]; _rpCover = new double[RingDays];
                for (int k = 0; k < RingDays; k++) _rpDay[k] = new double[n];
            }
            long di = (long)Math.Floor(day);
            if (_rpDayIndex == long.MinValue) _rpDayIndex = di;
            if (di != _rpDayIndex)
            {
                // dias que passaram sem retrato (tempo rápido): a posição do anel é limpa para o dia novo
                long steps = Math.Min(di - _rpDayIndex, RingDays);
                for (long q = 1; q <= steps; q++)
                {
                    int slot = (int)(((_rpDayIndex + q) % RingDays + RingDays) % RingDays);
                    Array.Clear(_rpDay[slot], 0, n); _rpCover[slot] = 0;
                }
                _rpDayIndex = di;
                PublishRecentPrecip(n);
            }
            if (!on) return;
            int cur = (int)((di % RingDays + RingDays) % RingDays);
            var acc = _rpDay[cur];
            double sec = dd * 86400.0;
            for (int i = 0; i < n; i++) acc[i] += Math.Max(0f, pr[i]) * sec;
            _rpCover[cur] += dd;
        }

        void PublishRecentPrecip(int n)
        {
            double cover = 0; int days = 0;
            int cur = (int)((_rpDayIndex % RingDays + RingDays) % RingDays);
            for (int k = 0; k < RingDays; k++) if (k != cur && _rpCover[k] > 0) { cover += _rpCover[k]; days++; }
            if (cover < 0.9) { if (_precipRecent != null) { _precipRecent = null; _globe.SetCellField(DataLayer.RecentPrecip, null); } _precipRecentDays = 0; return; }
            var m = new float[n];
            for (int k = 0; k < RingDays; k++)
            {
                if (k == cur || _rpCover[k] <= 0) continue;
                var a = _rpDay[k];
                for (int i = 0; i < n; i++) m[i] += (float)a[i];
            }
            float inv = (float)(1.0 / cover);
            for (int i = 0; i < n; i++) m[i] *= inv;
            _precipRecent = m; _precipRecentDays = days;
            _globe.SetCellField(DataLayer.RecentPrecip, m);
        }

        /// <summary>Meses próprios já completos (0 a 12), para a legenda enquanto a amplitude não sai.</summary>
        int RangeMonthsReady
        {
            get { int k = 0; for (int m = 0; m < 12; m++) if (_rgValid[m]) k++; return k; }
        }
    }
}
