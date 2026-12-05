using System;

namespace Planeta
{
    /// <summary>
    /// Mantos de gelo dos continentes com balanço de massa (pedido do Guilherme, 2026-12-05): a neve que cai
    /// e não derrete vira gelo, o calor derrete, e o gelo escoa morro abaixo até o mar (onde se perde, como
    /// icebergs). Assim mantos somem num clima quente e mantos novos nascem onde a acumulação vence o degelo.
    ///
    /// - Acumulação: a chuva da atmosfera (ou, sem ela, uma estimativa que cresce com a temperatura como o
    ///   vapor no ar) vezes a fração que cai como neve.
    /// - Degelo: graus-dia positivos (Braithwaite), com a variação do tempo em volta da média como uma
    ///   distribuição normal (desvio IceSigmaT), então dias quentes derretem mesmo com média abaixo de 0 °C.
    /// - Escoamento: aproximação de gelo raso (Glen n = 3) entre células vizinhas; o gelo que chega ao mar sai.
    /// - A altitude do manto entra na temperatura (gradiente de 6,5 K/km): gelo que afina fica mais quente.
    /// - Célula com mais de 100 m de gelo é manto (albedo de gelo, sempre branca).
    /// O tempo do gelo pode ser acelerado (IceSpeedup): mantos reais levam séculos a milênios.
    /// Nada aqui é fixo para a Terra: densidade, gravidade e raio são parâmetros.
    /// Ainda não: nível do mar, água doce do degelo para o oceano, afundamento da crosta sob o peso, e a
    /// atmosfera segue com o relevo do início (só o tipo de superfície muda nela).
    /// </summary>
    public partial class ClimateModel
    {
        /// <summary>Espessura do gelo continental (m) por célula.</summary>
        public float[] IceH;
        /// <summary>Gelo do início (m), do relevo.</summary>
        public float[] Ice0 => _ice0;
        /// <summary>
        /// Balanço do último ano (m de gelo por ano, sem a aceleração; soma de 12 blocos de 1/12 de ano). Em célula sem
        /// gelo é o balanço "potencial": positivo = a neve do inverno sobra no verão e o manto começa.
        /// </summary>
        public float[] IceSmbYear;

        /// <summary>Liga a evolução do gelo (a partida e os aquecimentos rodam com o gelo parado).</summary>
        public bool IceActive;
        /// <summary>Quantos anos de gelo por ano simulado (1 = tempo real).</summary>
        public float IceSpeedup = 1f;
        /// <summary>Fator de graus-dia (kg/m² de água por °C por dia).</summary>
        public float IceDdf = 6f;
        /// <summary>Variação da temperatura do dia em volta da média da hora (°C).</summary>
        public float IceSigmaT = 4.5f;
        /// <summary>Fator de escoamento de Glen (Pa^-3 por ano), já com o reforço da malha grossa (encostas suavizadas).</summary>
        public float IceFlowA = 5e-17f;
        /// <summary>Sem atmosfera: precipitação estimada a 0 °C (kg/m² por ano).</summary>
        public float FallbackPrecip = 500f;
        public float IceDensity = 917f, Gravity = 9.81f;
        /// <summary>Chuva da atmosfera (kg/m²/s por célula), entregue a cada hora junto com o calor.</summary>
        public float[] AtmPrecip;
        /// <summary>Muda quando alguma célula vira manto ou deixa de ser (a atmosfera é avisada).</summary>
        public volatile int SheetVersion;
        public const float SheetMinM = 100f;

        float[] _ice0, _bedSurf, _lapse0;
        double[] _smbAcc, _smbYearAcc;          // soma do dia; soma do bloco (1/12 de ano) em andamento
        double[][] _smbRing;                    // 12 blocos completos (kg/m²)
        int _ringNext, _ringFilled;
        readonly double[] _ringSec = new double[12];
        double _iceSeconds, _blockSeconds;

        void InitIce(CubeTerrain t)
        {
            bool first = IceH == null;
            if (first)
            {
                IceH = new float[Count]; _ice0 = new float[Count]; _bedSurf = new float[Count];
                _smbAcc = new double[Count]; _smbYearAcc = new double[Count]; IceSmbYear = new float[Count];
                _smbRing = new double[12][]; for (int k = 0; k < 12; k++) _smbRing[k] = new double[Count];
            }
            for (int i = 0; i < Count; i++)
            {
                float ice = _ocean[i] ? 0f : t.Ice[i];
                // relevo novo (editor): o gelo segue do estado atual mais a diferença da edição
                IceH[i] = first ? ice : Math.Max(0f, (_ocean[i] ? 0f : IceH[i]) + ice - _ice0[i]);
                _ice0[i] = ice;
                _bedSurf[i] = t.Surface(i) - t.Ice[i];
            }
            ApplyIceToSurface();
        }

        void ResetIce()
        {
            if (IceH == null) return;
            for (int i = 0; i < Count; i++) IceH[i] = _ice0[i];
            Array.Clear(_smbAcc, 0, Count); Array.Clear(_smbYearAcc, 0, Count); Array.Clear(IceSmbYear, 0, Count);
            for (int k = 0; k < 12; k++) Array.Clear(_smbRing[k], 0, Count);
            _ringNext = _ringFilled = 0;
            _iceSeconds = _blockSeconds = 0;
            ApplyIceToSurface();
        }

        /// <summary>Manto (> 100 m) e altitude da superfície a partir da espessura atual.</summary>
        void ApplyIceToSurface()
        {
            bool changed = false;
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                bool sheet = IceH[i] > SheetMinM;
                if (sheet != _sheet[i]) { _sheet[i] = sheet; changed = true; }
                _lapse[i] = Lapse * (_bedSurf[i] + IceH[i]);
            }
            if (changed) SheetVersion++;
        }

        /// <summary>A célula é manto de gelo agora.</summary>
        public bool IsSheet(int i) => _sheet[i];

        static double Phi(double x) => 0.5 * (1.0 + Erf(x / Math.Sqrt(2.0)));
        static double Erf(double x)
        {
            // Abramowitz-Stegun 7.1.26
            double s = Math.Sign(x); x = Math.Abs(x);
            double t = 1.0 / (1.0 + 0.3275911 * x);
            double y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
            return s * y;
        }

        /// <summary>Uma hora: soma neve e degelo; uma vez por dia aplica no gelo e o faz escoar.</summary>
        void IceHour(float dt)
        {
            if (IceH == null) return;
            double sig = Math.Max(0.1, IceSigmaT);
            bool atm = AtmosphereFluxes && AtmPrecip != null && AtmPrecip.Length == Count;
            double yearSec = DaysPerYear * 86400.0;
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                double tl = T[i] - _lapse[i];
                double z = tl / sig;
                // graus-dia positivos esperados (normal em volta da média) e fração da chuva que cai como neve
                double pdd = sig * Math.Exp(-0.5 * z * z) / Math.Sqrt(2 * Math.PI) + tl * Phi(z);
                double snowFrac = Phi(-z);
                double p = atm ? Math.Max(0f, AtmPrecip[i]) * dt
                               : FallbackPrecip / yearSec * Math.Exp(0.07 * Math.Min(tl, 15.0)) * dt;
                double melt = IceDdf * pdd * dt / 86400.0;
                _smbAcc[i] += p * snowFrac - melt;   // kg/m²
            }
            _iceSeconds += dt;
            if (_iceSeconds < 86400.0) return;

            // ----- uma vez por dia -----
            // A aceleração vale só para a tendência do ano, não para o ciclo das estações: a neve do inverno e o
            // degelo do verão entram uma vez (como na natureza) e o saldo médio do último ano entra (x - 1) vezes.
            // Acelerar o dia inteiro faria um inverno de 300 m de neve e um verão que derrete 300 m (o manto
            // desabava num verão).
            double years = _iceSeconds / yearSec;
            double speed = Math.Max(1.0, IceSpeedup);
            bool haveYear = _ringFilled >= 12;   // a tendência só entra com um ano inteiro de balanço
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                _smbYearAcc[i] += _smbAcc[i];
                double trend = haveYear ? IceSmbYear[i] * (speed - 1.0) * years : 0.0;
                IceH[i] = (float)Math.Max(0.0, IceH[i] + _smbAcc[i] / IceDensity + trend);
                _smbAcc[i] = 0;
            }
            _blockSeconds += _iceSeconds;
            if (_blockSeconds >= yearSec / 12.0)
            {
                var blk = _smbRing[_ringNext];
                for (int i = 0; i < Count; i++) { blk[i] = _smbYearAcc[i]; _smbYearAcc[i] = 0; }
                _ringSec[_ringNext] = _blockSeconds;
                _ringNext = (_ringNext + 1) % 12; _ringFilled++;
                _blockSeconds = 0;
                if (_ringFilled >= 12)
                {
                    double secs = 0; for (int k = 0; k < 12; k++) secs += _ringSec[k];
                    double toYear = yearSec / secs;   // os 12 blocos somam um ano e poucos dias
                    for (int i = 0; i < Count; i++)
                    {
                        double sum = 0; for (int k = 0; k < 12; k++) sum += _smbRing[k][i];
                        IceSmbYear[i] = (float)(sum * toYear / IceDensity);   // m de gelo por ano
                    }
                }
            }
            IceFlow(years * speed);
            _iceSeconds = 0;
            ApplyIceToSurface();
        }

        double[] _dH, _out;

        /// <summary>Escoamento do gelo raso entre vizinhos, em dtYears anos (subpassos para não passar do estável).</summary>
        void IceFlow(double dtYears)
        {
            if (dtYears <= 0) return;
            if (_dH == null) { _dH = new double[Count]; _out = new double[Count]; }
            double R = RadiusM, rg = IceDensity * Gravity, c0 = 2.0 * IceFlowA / 5.0 * rg * rg * rg;
            var nb = Grid.Nb;
            double left = dtYears;
            for (int sub = 0; sub < 200 && left > 1e-9; sub++)
            {
                Array.Clear(_dH, 0, Count); Array.Clear(_out, 0, Count);
                for (int i = 0; i < Count; i++)
                {
                    if (_ocean[i]) continue;
                    double si = _bedSurf[i] + IceH[i];
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * i + e, j = nb[s];
                        if (j < 0) continue;
                        // cada aresta uma vez: de terra para mar sempre por aqui; terra-terra pela de índice menor
                        if (!_ocean[j] && j < i) continue;
                        double sj = _ocean[j] ? 0.0 : _bedSurf[j] + IceH[j];
                        double ds = si - sj;
                        int donor = ds >= 0 ? i : j;
                        if (_ocean[donor]) continue;
                        double h = IceH[donor];
                        if (h <= 0) continue;
                        double slope = Math.Abs(ds) / (Grid.EdgeDist[s] * R);
                        double q = c0 * Math.Pow(h, 5) * slope * slope * slope;   // m²/ano por metro de borda
                        double vol = q * Grid.EdgeLen[s] * R;                     // m³/ano
                        double aD = Grid.Area[donor] * R * R;
                        _dH[donor] -= vol / aD;
                        _out[donor] += vol / aD;
                        int recv = donor == i ? j : i;
                        if (!_ocean[recv]) _dH[recv] += vol / (Grid.Area[recv] * R * R);   // no mar o gelo sai (icebergs)
                    }
                }
                // passo que tira no máximo 20% do gelo de qualquer célula
                double maxRate = 0;   // fração da espessura que sai por ano, no pior lugar
                for (int i = 0; i < Count; i++) if (_out[i] > 0) maxRate = Math.Max(maxRate, _out[i] / Math.Max(IceH[i], 1.0));
                double step = maxRate > 0 ? Math.Min(left, 0.2 / maxRate) : left;
                for (int i = 0; i < Count; i++) if (!_ocean[i]) IceH[i] = (float)Math.Max(0.0, IceH[i] + _dH[i] * step);
                left -= step;
            }
        }

        /// <summary>Volume de gelo continental (m³).</summary>
        public double IceVolume()
        {
            if (IceH == null) return 0;
            double v = 0, R2 = RadiusM * RadiusM;
            for (int i = 0; i < Count; i++) v += IceH[i] * Grid.Area[i] * R2;
            return v;
        }

        public double IceVolume0()
        {
            if (_ice0 == null) return 0;
            double v = 0, R2 = RadiusM * RadiusM;
            for (int i = 0; i < Count; i++) v += _ice0[i] * Grid.Area[i] * R2;
            return v;
        }
    }
}
