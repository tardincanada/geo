using System;

namespace Planeta
{
    /// <summary>
    /// Modelo de balanço de energia (EBM) 2D, grade lat-lon de 2 graus.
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
        public const int W = 180, H = 90;
        public const float CellDeg = 2f;
        public const double DaysPerYear = 365.2422;
        public const float StepSeconds = 3600f; // passo de 1 hora (estável com D e capacidades abaixo)

        // ---------- Parâmetros editáveis ----------
        public float ObliquityDeg = 23.44f;
        public float Eccentricity = 0.0167f;
        public float PerihelionLonDeg = 282.9f;   // longitude solar no periélio (~3 de janeiro)
        public float SolarConstant = 1361f;       // W/m²
        public float Co2Ppm = 420f;

        // ---------- Constantes calibradas ----------
        const float A0 = 201f;          // W/m² (T em °C) para CO2 = 420 ppm
        const float Co2Ref = 420f;
        const float B = 2.09f;          // W/m²/K
        const float D = 0.65f;          // W/m²/K (difusão na esfera unitária)
        const float CLand = 1.0e7f;     // J/m²/K (solo + coluna de ar)
        const float COcean = 4.0e6f * 60f; // camada de mistura de 60 m
        const float AlbedoFrozen = 0.62f;
        const float Lapse = 0.0065f;    // K/m
        const float ZonalCap = 0.12f;

        // ---------- Estado ----------
        public float[] T = new float[W * H];           // °C no nível do mar
        public float[] SurfaceT = new float[W * H];    // °C na superfície (com altitude)
        public float[] Albedo = new float[W * H];
        public float[] Frozen = new float[W * H];      // 0..1 neve / gelo marinho / gelo continental
        public float[] SnowLand = new float[W * H];    // cobertura de neve se o pixel for terra (para o desenho)
        public float[] IceSea = new float[W * H];      // gelo marinho se o pixel for mar (para o desenho)
        public float[] AnnualMean = new float[W * H];  // média do último ano completo (superfície)
        public float[] RowInsolation = new float[H];   // média diária W/m² por latitude
        public double Day;                             // dias desde 1 de janeiro do ano 0
        public int CompletedYears;
        public bool HasAnnualMean;

        readonly float[] _next = new float[W * H];
        readonly float[] _annualAcc = new float[W * H];
        double _annualSeconds;
        int _accYear;

        readonly bool[] _ocean = new bool[W * H];
        readonly bool[] _sheet = new bool[W * H];
        readonly float[] _lapse = new float[W * H];
        readonly float[] _baseAlbedo = new float[W * H];
        readonly float[] _sinLat = new float[H], _cosLat = new float[H], _tanLat = new float[H];
        readonly float[] _cosFace = new float[H + 1];
        readonly float[] _fluxRow = new float[W];
        readonly float _dPhi = (float)(CellDeg * Math.PI / 180.0);

        public bool IsOcean(int i) => _ocean[i];

        /// <summary>Correntes do oceano no centro de cada célula de 2° (m/s). Transportam calor no mar.</summary>
        public float[] OceanU = new float[W * H];
        public float[] OceanV = new float[W * H];
        public const double RadiusM = 6.371e6;

        public ClimateModel(PlanetData earth)
        {
            for (int r = 0; r < H; r++)
            {
                double lat = (89.0 - CellDeg * r) * Math.PI / 180.0;
                _sinLat[r] = (float)Math.Sin(lat);
                _cosLat[r] = (float)Math.Cos(lat);
                _tanLat[r] = (float)Math.Tan(lat);
            }
            for (int f = 0; f <= H; f++)
                _cosFace[f] = (float)Math.Max(0.0, Math.Cos((90.0 - CellDeg * f) * Math.PI / 180.0));
            LoadSurface(earth);
            ResetTemperature();
        }

        /// <summary>Lê relevo e gelo da grade de 1 grau, média 2x2.</summary>
        public void LoadSurface(PlanetData d)
        {
            for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
            {
                float bed = 0, ice = 0;
                for (int dr = 0; dr < 2; dr++)
                for (int dc = 0; dc < 2; dc++)
                {
                    int k = d.Index(2 * r + dr, 2 * c + dc);
                    bed += d.Bed[k]; ice += d.Ice[k];
                }
                bed *= 0.25f; ice *= 0.25f;
                int i = r * W + c;
                _sheet[i] = ice > 100f;
                _ocean[i] = bed < 0f && !_sheet[i];
                _lapse[i] = Lapse * (Math.Max(bed, 0f) + ice);
                float p2 = 0.5f * (3f * _sinLat[r] * _sinLat[r] - 1f);
                _baseAlbedo[i] = (_ocean[i] ? 0.29f : 0.30f) + 0.07f * p2;
            }
        }

        public void ResetTemperature()
        {
            for (int r = 0; r < H; r++)
            for (int c = 0; c < W; c++)
            {
                int i = r * W + c;
                T[i] = 28f - 45f * _sinLat[r] * _sinLat[r];
            }
            Day = 0; CompletedYears = 0; HasAnnualMean = false;
            Array.Clear(_annualAcc, 0, _annualAcc.Length);
            _annualSeconds = 0; _accYear = 0;
            ComputeInsolation(0);
            UpdateDiagnostics();
        }

        /// <summary>Roda anos inteiros para equilibrar o clima (use fora da thread principal).</summary>
        public void Spinup(int years)
        {
            int steps = (int)(years * DaysPerYear * 86400.0 / StepSeconds);
            for (int s = 0; s < steps; s++) Step();
        }

        // ---------- Órbita ----------

        /// <summary>Declinação solar (rad) e distância Terra-Sol (UA) para um dia do ano.</summary>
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

        void ComputeInsolation(double dayOfYear)
        {
            SunPosition(dayOfYear, out double dec, out double r);
            double sinDec = Math.Sin(dec), cosDec = Math.Cos(dec), tanDec = Math.Tan(dec);
            double k = SolarConstant / Math.PI / (r * r);
            for (int row = 0; row < H; row++)
            {
                double x = -_tanLat[row] * tanDec;
                if (x > 1) x = 1; else if (x < -1) x = -1;
                double h0 = Math.Acos(x);
                double q = k * (h0 * _sinLat[row] * sinDec + _cosLat[row] * cosDec * Math.Sin(h0));
                RowInsolation[row] = (float)Math.Max(0.0, q);
            }
        }

        // ---------- Passo de tempo ----------

        public void Step()
        {
            float dt = StepSeconds;
            ComputeInsolation(DayOfYear);
            float A = A0 - 5.35f * (float)Math.Log(Math.Max(Co2Ppm, 1f) / Co2Ref);
            float dLam = _dPhi;
            float invDphi = 1f / _dPhi;

            // fluxo meridional na face norte de cada linha: guardamos a face anterior
            for (int c = 0; c < W; c++) _fluxRow[c] = 0f; // face 0 (polo norte)

            for (int r = 0; r < H; r++)
            {
                float q = RowInsolation[r];
                float cosC = _cosLat[r];
                float faceS = _cosFace[r + 1];
                float zonalBase = D * dt / (cosC * dLam * cosC * dLam);
                int rowStart = r * W;
                for (int c = 0; c < W; c++)
                {
                    int i = rowStart + c;
                    float t = T[i];
                    bool ocean = _ocean[i];
                    float ts = t - _lapse[i];

                    // albedo
                    float frozen = ocean ? Clamp01((-1.8f - ts) / 4f) : Clamp01((0f - ts) / 10f);
                    if (_sheet[i]) frozen = 1f;
                    float a = _baseAlbedo[i] + frozen * (AlbedoFrozen - _baseAlbedo[i]);
                    if (_sheet[i] && a < AlbedoFrozen) a = AlbedoFrozen;

                    float cap = (ocean && t >= -1.8f) ? COcean : CLand; // gelo marinho isola o oceano

                    // difusão meridional (fluxo para o norte positivo na convenção D*cos*(Tnorte-Tsul))
                    float fluxN = _fluxRow[c];
                    float fluxS = 0f;
                    if (r < H - 1) fluxS = D * faceS * (t - T[i + W]) * invDphi;
                    float merid = -(fluxS - fluxN) * invDphi / cosC;
                    _fluxRow[c] = fluxS;

                    // difusão zonal (coeficiente limitado perto dos polos)
                    float tl = T[rowStart + (c == 0 ? W - 1 : c - 1)];
                    float tr = T[rowStart + (c == W - 1 ? 0 : c + 1)];
                    float kz = zonalBase / cap; if (kz > ZonalCap) kz = ZonalCap;

                    // advecção de calor pelas correntes (upwind), só no mar sem gelo
                    float adv = 0f;
                    if (ocean && t > -1.8f)
                    {
                        float uo = OceanU[i], vo = OceanV[i];
                        float te = _ocean[rowStart + (c == W - 1 ? 0 : c + 1)] ? tr : t;
                        float tw = _ocean[rowStart + (c == 0 ? W - 1 : c - 1)] ? tl : t;
                        float tn = (r > 0 && _ocean[i - W]) ? T[i - W] : t;
                        float tsn = (r < H - 1 && _ocean[i + W]) ? T[i + W] : t;
                        float dx = (float)(RadiusM * cosC * dLam), dy = (float)(RadiusM * _dPhi);
                        adv = -((uo > 0 ? uo * (t - tw) : uo * (te - t)) / dx + (vo > 0 ? vo * (t - tsn) : vo * (tn - t)) / dy);
                    }

                    float net = q * (1f - a) - (A + B * t);
                    _next[i] = t + dt * (net + merid) / cap + (tl + tr - 2f * t) * kz + dt * adv;

                    Albedo[i] = a;
                    Frozen[i] = frozen;
                }
            }

            Array.Copy(_next, T, T.Length);

            // médias anuais
            for (int i = 0; i < T.Length; i++) _annualAcc[i] += (T[i] - _lapse[i]) * dt;
            _annualSeconds += dt;
            Day += dt / 86400.0;
            int year = (int)Math.Floor(Day / DaysPerYear);
            if (year != _accYear)
            {
                float inv = (float)(1.0 / _annualSeconds);
                for (int i = 0; i < T.Length; i++) { AnnualMean[i] = _annualAcc[i] * inv; _annualAcc[i] = 0f; }
                _annualSeconds = 0; _accYear = year; CompletedYears++; HasAnnualMean = true;
            }
        }

        public void UpdateDiagnostics()
        {
            for (int i = 0; i < T.Length; i++)
            {
                float ts = T[i] - _lapse[i];
                SurfaceT[i] = ts;
                SnowLand[i] = _sheet[i] ? 1f : Clamp01(-ts / 10f);
                IceSea[i] = Clamp01((-1.8f - ts) / 4f);
            }
        }

        /// <summary>Média global ponderada por área (°C, superfície).</summary>
        public float GlobalMean(float[] field)
        {
            double s = 0, w = 0;
            for (int r = 0; r < H; r++)
            {
                double cw = _cosLat[r];
                for (int c = 0; c < W; c++) { s += field[r * W + c] * cw; w += cw; }
            }
            return (float)(s / w);
        }

        /// <summary>Fração da área de um hemisfério coberta de neve/gelo (0..1).</summary>
        public float FrozenFraction(bool north)
        {
            double s = 0, w = 0;
            int r0 = north ? 0 : H / 2, r1 = north ? H / 2 : H;
            for (int r = r0; r < r1; r++)
            {
                double cw = _cosLat[r];
                for (int c = 0; c < W; c++) { s += Frozen[r * W + c] * cw; w += cw; }
            }
            return (float)(s / w);
        }

        static float Clamp01(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);
    }
}
