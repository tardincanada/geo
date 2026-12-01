using System;

namespace Planeta
{
    /// <summary>
    /// Modelo de balanço de energia (EBM) 2D na malha de cubo esférico (N = 48, ~1,9°).
    ///
    ///   C dT/dt = Q (1 - albedo) - (A + B T) + div(D grad T)
    ///
    /// Q: insolação média diária (órbita, inclinação do eixo, excentricidade).
    /// Albedo: tipo de superfície + nuvens/ângulo solar (termo P2) + neve e gelo marinho.
    /// A + B T: radiação de onda longa emitida; o CO2 desloca A (forçante 5,35 ln(CO2/CO2ref)).
    /// D: transporte de calor pela atmosfera e oceano, como difusão na esfera.
    /// T é a temperatura no nível do mar; a superfície usa T - 6,5 K/km de altitude.
    ///
    /// Calibrado para a Terra atual: média global ~15 °C, equador ~29 °C, 50° N ~5 °C,
    /// Antártida ~ -22 °C (média da faixa), Ártico ~ -9 °C.
    /// </summary>
    public class ClimateModel
    {
        public const double DaysPerYear = 365.2422;
        public const float StepSeconds = 3600f; // passo de 1 hora

        // ---------- Parâmetros editáveis ----------
        public float ObliquityDeg = 23.44f;
        public float Eccentricity = 0.0167f;
        public float PerihelionLonDeg = 282.9f;   // longitude solar no periélio (~3 de janeiro)
        public float SolarConstant = 1361f;       // W/m²
        public float Co2Ppm = 420f;
        /// <summary>
        /// Ventos dominantes perto da superfície (m/s no máximo de cada faixa): alísios de leste até ~30°,
        /// ventos de oeste entre ~30° e ~60°, de leste perto dos polos. Levam o ar (e a temperatura do
        /// mar de onde ele vem) para cima da terra: é o que deixa a Islândia e a Europa amenas no inverno.
        /// O sentido depende da rotação (RotationSign = -1 inverte tudo). 0 desliga.
        /// </summary>
        public float WindSpeed = 3f;
        /// <summary>
        /// Quantas vezes a camada de mistura (60 m) é a espessura de água quente que as correntes carregam.
        /// As correntes levam toda a camada de cima (centenas de metros), não só a parte que troca calor com
        /// o ar; 1 = só a camada de mistura (subestima o calor levado ao norte).
        /// </summary>
        public float OceanHeatFactor = 6f;
        public float RotationSign = 1f;

        /// <summary>
        /// Com a atmosfera ligada (AtmosphereModel), o clima vira só a superfície: no mar, a camada de
        /// mistura recebe o fluxo de calor que a atmosfera calcula (AtmHeat, W/m²) e o transporte pelas
        /// correntes; na terra, a temperatura é a da superfície da atmosfera (AtmSurfaceTK). Saem o
        /// A + B T, a difusão e os ventos dominantes, que eram o papel da atmosfera.
        /// </summary>
        public bool AtmosphereFluxes;
        public float[] AtmHeat, AtmSurfaceTK;
        /// <summary>
        /// Com a atmosfera: calor que o oceano leva para os polos além das correntes de superfície
        /// (giros, redemoinhos e a circulação funda que o modelo de 1 camada não tem), como difusão
        /// só entre células de mar, em W/m²/K na esfera unitária (0,25 ~ 3e4 m²/s numa camada de 60 m).
        /// </summary>
        public float OceanDiffusion = 0.25f;

        // ---------- Constantes calibradas ----------
        const float A0 = 201f;          // W/m² (T em °C) para CO2 = 420 ppm
        const float Co2Ref = 420f;
        const float B = 2.09f;          // W/m²/K
        const float D = 0.65f;          // W/m²/K (difusão na esfera unitária)
        const float CLand = 1.0e7f;     // J/m²/K (solo + coluna de ar)
        const float COcean = 4.0e6f * 60f; // camada de mistura de 60 m
        const float AlbedoFrozen = 0.62f;
        const float Lapse = 0.0065f;    // K/m
        const float CAir = 1.0e7f;      // J/m²/K: coluna de ar que o vento carrega
        const float MaxNeighbourWeight = 0.22f;
        const float MaxTotalWeight = 0.8f; // estabilidade da difusão explícita nas células menores

        public readonly CubeGrid Grid;
        public readonly int Count;
        public double RadiusM = 6.371e6;

        // ---------- Estado ----------
        public float[] T, SurfaceT, Albedo, Frozen, SnowLand, IceSea, AnnualMean, Insolation;
        public double Day;                             // dias desde 1 de janeiro do ano 0
        public int CompletedYears;
        public bool HasAnnualMean;

        /// <summary>Correntes do oceano no centro de cada célula (vetor 3D tangente, m/s). Transportam calor no mar.</summary>
        public float[] OceanVX, OceanVY, OceanVZ;

        readonly float[] _next, _annualAcc;
        double _annualSeconds;
        int _accYear;
        readonly bool[] _ocean, _sheet;
        readonly float[] _lapse, _baseAlbedo, _sinLat, _cosLat;
        readonly float[] _diffW;     // 4 por célula: D * L / (d * A) (W/m²/K por K de diferença)
        readonly float[] _advW;      // 4 por célula: L / A (1/m), vezes a velocidade normal = taxa
        readonly float[] _windN;     // 4 por célula: componente do vento dominante (por m/s de WindSpeed) na normal da aresta
        // insolação por faixa de latitude (0,25°), interpolada para cada célula
        const int QBins = 721;
        readonly float[] _qBand = new float[QBins];

        public bool IsOcean(int i) => _ocean[i];

        public ClimateModel(CubeGrid grid, CubeTerrain terrain)
        {
            Grid = grid; Count = grid.CellCount;
            T = new float[Count]; SurfaceT = new float[Count]; Albedo = new float[Count]; Frozen = new float[Count];
            SnowLand = new float[Count]; IceSea = new float[Count]; AnnualMean = new float[Count]; Insolation = new float[Count];
            OceanVX = new float[Count]; OceanVY = new float[Count]; OceanVZ = new float[Count];
            _next = new float[Count]; _annualAcc = new float[Count];
            _ocean = new bool[Count]; _sheet = new bool[Count];
            _lapse = new float[Count]; _baseAlbedo = new float[Count];
            _sinLat = new float[Count]; _cosLat = new float[Count];
            _diffW = new float[4 * Count]; _advW = new float[4 * Count]; _windN = new float[4 * Count];
            for (int c = 0; c < Count; c++)
            {
                _sinLat[c] = (float)grid.CZ[c];
                _cosLat[c] = (float)Math.Sqrt(Math.Max(0.0, 1.0 - grid.CZ[c] * grid.CZ[c]));
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    _diffW[s] = (float)(D * grid.EdgeLen[s] / (grid.EdgeDist[s] * grid.Area[c]));
                    _advW[s] = (float)(grid.EdgeLen[s] / (grid.Area[c] * RadiusM));
                }
                // vento de leste-oeste em função da latitude: -sen(6|lat|) dá leste (-) em 15°, oeste (+) em 45°, leste em 75°
                double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, grid.CZ[c])));
                double u = -Math.Sin(6.0 * Math.Abs(lat));
                double cl = Math.Sqrt(grid.CX[c] * grid.CX[c] + grid.CY[c] * grid.CY[c]);
                double ex = cl > 1e-9 ? -grid.CY[c] / cl : 0, ey = cl > 1e-9 ? grid.CX[c] / cl : 0;
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    _windN[s] = (float)(u * (ex * grid.ENx[s] + ey * grid.ENy[s]));
                }
            }
            LoadSurface(terrain);
            ResetTemperature();
        }

        public void LoadSurface(CubeTerrain t)
        {
            for (int i = 0; i < Count; i++)
            {
                _sheet[i] = t.Ice[i] > 100f;
                _ocean[i] = t.IsOcean(i);
                _lapse[i] = Lapse * t.Surface(i);
                float p2 = 0.5f * (3f * _sinLat[i] * _sinLat[i] - 1f);
                _baseAlbedo[i] = (_ocean[i] ? 0.29f : 0.30f) + 0.07f * p2;
            }
        }

        public void ResetTemperature()
        {
            for (int i = 0; i < Count; i++) T[i] = 28f - 45f * _sinLat[i] * _sinLat[i];
            Day = 0; CompletedYears = 0; HasAnnualMean = false;
            Array.Clear(_annualAcc, 0, _annualAcc.Length);
            _annualSeconds = 0; _accYear = 0;
            ComputeInsolation(0);
            UpdateDiagnostics();
        }

        /// <summary>
        /// Versão da física do clima: aumentar sempre que uma mudança no código alterar o resultado,
        /// para que partidas salvas em disco sejam recalculadas.
        /// </summary>
        public const int PhysicsVersion = 5;   // 5 = gelo marinho isola aos poucos   // 3 = ventos dominantes com passo estável

        /// <summary>Impressão digital dos parâmetros que mudam o clima equilibrado.</summary>
        public uint ParamKey()
        {
            uint h = 2166136261u;
            void Add(float x) { foreach (var b in BitConverter.GetBytes(x)) { h ^= b; h *= 16777619u; } }
            Add(PhysicsVersion); Add(Grid.N); Add(ObliquityDeg); Add(Eccentricity); Add(PerihelionLonDeg);
            Add(SolarConstant); Add(Co2Ppm); Add((float)RadiusM); Add(WindSpeed); Add(RotationSign); Add(OceanHeatFactor); if (AtmosphereFluxes) { Add(1f); Add(OceanDiffusion); }   // só entra na chave quando ligado: não invalida as partidas salvas sem atmosfera
            for (int i = 0; i < Count; i++) { Add(_lapse[i]); h ^= (byte)((_ocean[i] ? 1 : 0) | (_sheet[i] ? 2 : 0)); h *= 16777619u; }
            return h;
        }

        /// <summary>Estado completo (temperatura, calendário e médias anuais), para salvar a partida.</summary>
        public byte[] SaveState()
        {
            using (var ms = new System.IO.MemoryStream())
            using (var w = new System.IO.BinaryWriter(ms))
            {
                w.Write(Count); w.Write(Day); w.Write(CompletedYears); w.Write(HasAnnualMean);
                w.Write(_annualSeconds); w.Write(_accYear);
                foreach (var arr in new[] { T, AnnualMean, _annualAcc }) foreach (float x in arr) w.Write(x);
                w.Flush();
                return ms.ToArray();
            }
        }

        public bool LoadState(byte[] b)
        {
            try
            {
                using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(b)))
                {
                    if (r.ReadInt32() != Count) return false;
                    Day = r.ReadDouble(); CompletedYears = r.ReadInt32(); HasAnnualMean = r.ReadBoolean();
                    _annualSeconds = r.ReadDouble(); _accYear = r.ReadInt32();
                    foreach (var arr in new[] { T, AnnualMean, _annualAcc }) for (int i = 0; i < Count; i++) arr[i] = r.ReadSingle();
                }
                ComputeInsolation(DayOfYear);
                UpdateDiagnostics();
                return true;
            }
            catch (Exception) { return false; }
        }

        public void Spinup(int years)
        {
            int steps = (int)(years * DaysPerYear * 86400.0 / StepSeconds);
            for (int s = 0; s < steps; s++) Step();
        }

        // ---------- Órbita ----------

        /// <summary>Declinação solar (rad) e distância ao Sol (UA) para um dia do ano.</summary>
        public void SunPosition(double dayOfYear, out double declination, out double distance)
        {
            double e = Eccentricity;
            double M = 2.0 * Math.PI * (dayOfYear - 3.0) / DaysPerYear;
            double nu = M + 2.0 * e * Math.Sin(M) + 1.25 * e * e * Math.Sin(2.0 * M);
            double lambda = nu + PerihelionLonDeg * Math.PI / 180.0;
            declination = Math.Asin(Math.Sin(ObliquityDeg * Math.PI / 180.0) * Math.Sin(lambda));
            distance = (1.0 - e * e) / (1.0 + e * Math.Cos(nu));
        }

        public double DayOfYear => Day - Math.Floor(Day / DaysPerYear) * DaysPerYear;

        /// <summary>Insolação média do dia numa latitude (W/m²).</summary>
        public static double DailyInsolation(double latRad, double dec, double k)
        {
            double x = -Math.Tan(latRad) * Math.Tan(dec);
            if (x > 1) x = 1; else if (x < -1) x = -1;
            double h0 = Math.Acos(x);
            return Math.Max(0.0, k * (h0 * Math.Sin(latRad) * Math.Sin(dec) + Math.Cos(latRad) * Math.Cos(dec) * Math.Sin(h0)));
        }

        void ComputeInsolation(double dayOfYear)
        {
            SunPosition(dayOfYear, out double dec, out double r);
            double k = SolarConstant / Math.PI / (r * r);
            for (int b = 0; b < QBins; b++)
                _qBand[b] = (float)DailyInsolation((-90.0 + b * 0.25) * Math.PI / 180.0, dec, k);
            for (int i = 0; i < Count; i++)
            {
                float x = (Grid.Lat[i] + 90f) * 4f;
                int b = (int)x; if (b >= QBins - 1) b = QBins - 2;
                float t = x - b;
                Insolation[i] = _qBand[b] + t * (_qBand[b + 1] - _qBand[b]);
            }
        }

        // ---------- Passo de tempo ----------

        public void Step()
        {
            float dt = StepSeconds;
            ComputeInsolation(DayOfYear);
            float A = A0 - 5.35f * (float)Math.Log(Math.Max(Co2Ppm, 1f) / Co2Ref);
            var nb = Grid.Nb;
            float windU = WindSpeed * (RotationSign < 0f ? -1f : 1f);
            if (AtmosphereFluxes && AtmHeat != null && AtmSurfaceTK != null) { StepWithAtmosphere(dt); return; }
            for (int i = 0; i < Count; i++)
            {
                float t = T[i];
                bool ocean = _ocean[i];
                float ts = t - _lapse[i];

                float frozen = ocean ? Clamp01((-1.8f - ts) / 4f) : Clamp01((0f - ts) / 10f);
                if (_sheet[i]) frozen = 1f;
                float a = _baseAlbedo[i] + frozen * (AlbedoFrozen - _baseAlbedo[i]);
                if (_sheet[i] && a < AlbedoFrozen) a = AlbedoFrozen;

                // o gelo marinho isola o oceano aos poucos, conforme cobre a célula: antes a capacidade caía de
                // uma vez (24x) ao passar de -1,8 °C, e o inverno congelava mares inteiros (gelo exagerado)
                float cap = ocean ? COcean + frozen * (CLand - COcean) : CLand;
                float k0 = dt / cap;

                // difusão (calor levado pela atmosfera e pelo oceano) e advecção pelas correntes
                float diff = 0f, adv = 0f, air = 0f, wsum = 0f;
                float airK = dt * Math.Min(1f, CAir / cap);
                bool advect = ocean && frozen < 1f;
                float vx = OceanVX[i], vy = OceanVY[i], vz = OceanVZ[i];
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * i + e, j = nb[s];
                    float w = _diffW[s] * k0;
                    if (w > MaxNeighbourWeight) w = MaxNeighbourWeight;
                    diff += w * (T[j] - t); wsum += w;
                    // ar chegando com o vento dominante traz a temperatura de onde veio (upwind)
                    float wn = windU * _windN[s];
                    if (wn < 0f) { float wa = -wn * _advW[s] * airK; air += wa * (T[j] - t); wsum += wa; }
                    if (advect && _ocean[j])
                    {
                        // água entrando por esta aresta traz a temperatura do vizinho (upwind)
                        float un = vx * Grid.ENx[s] + vy * Grid.ENy[s] + vz * Grid.ENz[s];
                        if (un < 0f) adv += -un * _advW[s] * (T[j] - t);
                    }
                }

                float net = Insolation[i] * (1f - a) - (A + B * t);
                // o vento aquece/esfria a coluna de ar; no mar o calor se espalha pela camada de mistura
                // passo explícito: a soma dos pesos dos vizinhos precisa ficar abaixo de 1 (senão vira xadrez
                // que explode); nas células de terra pequenas, difusão + vento passavam disso
                if (wsum > MaxTotalWeight) { float k = MaxTotalWeight / wsum; diff *= k; air *= k; }
                _next[i] = t + net * k0 + diff + dt * adv * OceanHeatFactor + air;
                Albedo[i] = a;
                Frozen[i] = frozen;
            }
            Array.Copy(_next, T, Count);

            for (int i = 0; i < Count; i++) _annualAcc[i] += (T[i] - _lapse[i]) * dt;
            _annualSeconds += dt;
            Day += dt / 86400.0;
            int year = (int)Math.Floor(Day / DaysPerYear);
            if (year != _accYear)
            {
                float inv = (float)(1.0 / _annualSeconds);
                for (int i = 0; i < Count; i++) { AnnualMean[i] = _annualAcc[i] * inv; _annualAcc[i] = 0f; }
                _annualSeconds = 0; _accYear = year; CompletedYears++; HasAnnualMean = true;
            }
        }

        void StepWithAtmosphere(float dt)
        {
            var nb = Grid.Nb;
            for (int i = 0; i < Count; i++)
            {
                float t = T[i];
                if (!_ocean[i])
                {
                    // terra e gelo continental: a atmosfera já calcula a superfície (no nível do mar = + lapse)
                    _next[i] = AtmSurfaceTK[i] - 273.15f + _lapse[i];
                }
                else
                {
                    float adv = 0f, diff = 0f;
                    float vx = OceanVX[i], vy = OceanVY[i], vz = OceanVZ[i];
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * i + e, j = nb[s];
                        if (!_ocean[j]) continue;
                        diff += _diffW[s] * (OceanDiffusion / D) * (T[j] - t);   // conserva: mesmo peso dos dois lados da aresta
                        if (t <= -1.8f) continue;
                        float un = vx * Grid.ENx[s] + vy * Grid.ENy[s] + vz * Grid.ENz[s];
                        if (un < 0f) adv += -un * _advW[s] * (T[j] - t);
                    }
                    float tn = t + (AtmHeat[i] + diff) * dt / COcean + dt * adv * OceanHeatFactor;
                    _next[i] = tn < -1.8f ? -1.8f : tn;   // abaixo disso a água vira gelo (a atmosfera cuida da superfície do gelo)
                }
                float ts = _next[i] - _lapse[i];
                bool ocean = _ocean[i];
                float frozen = ocean ? (_next[i] <= -1.8f ? 1f : 0f) : Clamp01((0f - ts) / 10f);
                if (_sheet[i]) frozen = 1f;
                Frozen[i] = frozen;
                Albedo[i] = _baseAlbedo[i] + frozen * (AlbedoFrozen - _baseAlbedo[i]);
            }
            Array.Copy(_next, T, Count);
            ComputeInsolation(DayOfYear);
            for (int i = 0; i < Count; i++) _annualAcc[i] += (T[i] - _lapse[i]) * dt;
            _annualSeconds += dt;
            Day += dt / 86400.0;
            int year = (int)Math.Floor(Day / DaysPerYear);
            if (year != _accYear)
            {
                float inv = (float)(1.0 / _annualSeconds);
                for (int i = 0; i < Count; i++) { AnnualMean[i] = _annualAcc[i] * inv; _annualAcc[i] = 0f; }
                _annualSeconds = 0; _accYear = year; CompletedYears++; HasAnnualMean = true;
            }
        }

        public void UpdateDiagnostics()
        {
            for (int i = 0; i < Count; i++)
            {
                float ts = T[i] - _lapse[i];
                SurfaceT[i] = ts;
                SnowLand[i] = _sheet[i] ? 1f : Clamp01(-ts / 10f);
                IceSea[i] = Clamp01((-1.8f - ts) / 4f);
            }
        }

        /// <summary>Média global ponderada por área.</summary>
        public float GlobalMean(float[] field)
        {
            double s = 0, w = 0;
            for (int i = 0; i < Count; i++) { s += field[i] * Grid.Area[i]; w += Grid.Area[i]; }
            return (float)(s / w);
        }

        /// <summary>Fração da área de um hemisfério coberta de neve/gelo (0..1).</summary>
        public float FrozenFraction(bool north)
        {
            double s = 0, w = 0;
            for (int i = 0; i < Count; i++)
            {
                if ((Grid.Lat[i] >= 0f) != north) continue;
                s += Frozen[i] * Grid.Area[i]; w += Grid.Area[i];
            }
            return (float)(s / w);
        }

        /// <summary>Valor de um campo (por célula) num ponto lat/lon, célula mais próxima.</summary>
        public float At(float[] field, double lat, double lon) => field[Grid.LocateLatLon(lat, lon, out _, out _)];

        static float Clamp01(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);
    }
}
