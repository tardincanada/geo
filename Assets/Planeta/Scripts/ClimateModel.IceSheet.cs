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
        /// Balanço do último ano (m de gelo por ano, sem a aceleração; soma de 12 blocos de 1/12 de ano), média
        /// das faixas de altitude da célula, incluindo as faixas sem gelo (balanço "potencial").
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
        // Faixas de altitude dentro da célula (da hipsometria do relevo fino): cada faixa tem seu chão e seu gelo.
        // As partes altas de uma célula guardam a neve do verão mesmo quando a média da célula derrete: são as
        // geleiras de montanha que servem de semente para um manto novo.
        int _nbH;
        float[] _bandF, _bandG, _bandH;          // fração da área, chão (m) e gelo (m) de cada faixa: [i * _nbH + b]
        /// <summary>Fração da célula com gelo permanente (faixas com mais de 10 m).</summary>
        public float[] IceCover;
        double[] _dayT, _dayP;                   // soma da temperatura (ao nível do mar) e da chuva no dia
        double[] _smbYearAcc;                    // soma do bloco (1/12 de ano) em andamento, por faixa (kg/m²)
        float[][] _smbRing;                      // 12 blocos completos, por faixa (kg/m²)
        float[] _smbBandYear;                    // balanço do último ano por faixa (m de gelo/ano)
        int _ringNext, _ringFilled;
        readonly double[] _ringSec = new double[12];
        double _iceSeconds, _blockSeconds;
        public const float GlacierMinM = 10f;

        void InitIce(CubeTerrain t)
        {
            bool first = IceH == null;
            int nb = CubeTerrain.HypsBins;
            if (first)
            {
                _nbH = nb;
                IceH = new float[Count]; _ice0 = new float[Count]; _bedSurf = new float[Count]; IceCover = new float[Count];
                IceSmbYear = new float[Count];
                _bandF = new float[Count * nb]; _bandG = new float[Count * nb]; _bandH = new float[Count * nb];
                _dayT = new double[Count]; _dayP = new double[Count];
                _smbYearAcc = new double[Count * nb]; _smbBandYear = new float[Count * nb];
                _smbRing = new float[12][]; for (int k = 0; k < 12; k++) _smbRing[k] = new float[Count * nb];
            }
            for (int i = 0; i < Count; i++)
            {
                float ice = _ocean[i] ? 0f : t.Ice[i];
                // relevo novo (editor): o gelo segue do estado atual mais a diferença da edição
                float dIce = first ? 0f : ice - _ice0[i];
                _bedSurf[i] = t.Surface(i) - t.Ice[i];

                // faixas: frações da hipsometria; chão = altitude da faixa deslocada para que a média dê o chão da célula
                int o = i * nb;
                double fs = 0, zm = 0;
                for (int b = 0; b < nb; b++)
                {
                    float f = t.Hyps != null ? t.Hyps[o + b] : 0f;
                    _bandF[o + b] = f; fs += f;
                    zm += f * 0.5 * (CubeTerrain.HypsEdges[b] + CubeTerrain.HypsEdges[b + 1]);
                }
                if (fs <= 1e-6)
                {
                    // sem curva: uma faixa só, na altitude da célula
                    for (int b = 0; b < nb; b++) _bandF[o + b] = 0f;
                    _bandF[o] = 1f; _bandG[o] = _bedSurf[i];
                }
                else
                {
                    zm /= fs;
                    for (int b = 0; b < nb; b++)
                    {
                        _bandF[o + b] = (float)(_bandF[o + b] / fs);
                        double zc = 0.5 * (CubeTerrain.HypsEdges[b] + CubeTerrain.HypsEdges[b + 1]);
                        _bandG[o + b] = (float)(_bedSurf[i] + zc - zm);
                    }
                }
                for (int b = 0; b < nb; b++)
                {
                    if (_ocean[i] || _bandF[o + b] <= 0f) { _bandH[o + b] = 0f; continue; }
                    _bandH[o + b] = first ? ice : Math.Max(0f, _bandH[o + b] + dIce);
                }
                _ice0[i] = ice;
            }
            SumBands();
            ApplyIceToSurface();
        }

        void ResetIce()
        {
            if (IceH == null) return;
            int nb = _nbH;
            for (int i = 0; i < Count; i++)
                for (int b = 0; b < nb; b++) _bandH[i * nb + b] = _ocean[i] || _bandF[i * nb + b] <= 0f ? 0f : _ice0[i];
            Array.Clear(_dayT, 0, Count); Array.Clear(_dayP, 0, Count);
            Array.Clear(_smbYearAcc, 0, _smbYearAcc.Length); Array.Clear(_smbBandYear, 0, _smbBandYear.Length);
            Array.Clear(IceSmbYear, 0, Count);
            for (int k = 0; k < 12; k++) Array.Clear(_smbRing[k], 0, _smbRing[k].Length);
            _ringNext = _ringFilled = 0;
            _iceSeconds = _blockSeconds = 0;
            SumBands();
            ApplyIceToSurface();
        }

        /// <summary>Espessura média da célula e fração coberta, a partir das faixas.</summary>
        void SumBands()
        {
            int nb = _nbH;
            for (int i = 0; i < Count; i++)
            {
                double h = 0, cov = 0;
                if (!_ocean[i])
                    for (int b = 0; b < nb; b++)
                    {
                        float f = _bandF[i * nb + b]; if (f <= 0f) continue;
                        float hb = _bandH[i * nb + b];
                        h += f * hb; if (hb > GlacierMinM) cov += f;
                    }
                IceH[i] = (float)h; IceCover[i] = (float)Math.Min(1.0, cov);
            }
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

        /// <summary>
        /// Uma hora: soma a temperatura e a chuva. Uma vez por dia, em cada faixa de altitude da célula: neve, degelo
        /// (graus-dia com a temperatura da faixa), escoamento entre as faixas e entre as células.
        /// </summary>
        void IceHour(float dt)
        {
            if (IceH == null) return;
            bool atm = AtmosphereFluxes && AtmPrecip != null && AtmPrecip.Length == Count;
            double yearSec = DaysPerYear * 86400.0;
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                _dayT[i] += T[i] * dt;   // temperatura "ao nível do mar" do modelo; cada faixa tira a sua altitude
                if (atm) _dayP[i] += Math.Max(0f, AtmPrecip[i]) * dt;
            }
            _iceSeconds += dt;
            if (_iceSeconds < 86400.0) return;

            // ----- uma vez por dia -----
            // A aceleração vale só para a tendência do ano, não para o ciclo das estações: a neve do inverno e o
            // degelo do verão entram uma vez (como na natureza) e o saldo médio do último ano entra (x - 1) vezes.
            double days = _iceSeconds / 86400.0;
            double years = _iceSeconds / yearSec;
            double speed = Math.Max(1.0, IceSpeedup);
            bool haveYear = _ringFilled >= 12;   // a tendência só entra com um ano inteiro de balanço
            double sig = Math.Max(0.1, IceSigmaT), inv2pi = 1.0 / Math.Sqrt(2 * Math.PI);
            int nb = _nbH;
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                double tSea = _dayT[i] / _iceSeconds;
                double pDay = _dayP[i];
                _dayT[i] = 0; _dayP[i] = 0;
                int o = i * nb;
                for (int b = 0; b < nb; b++)
                {
                    int k = o + b;
                    if (_bandF[k] <= 0f) continue;
                    double tl = tSea - Lapse * (_bandG[k] + _bandH[k]);
                    double z = tl / sig;
                    // Phi(z) e Phi(-z) com uma erf só: Erf(-x) = -Erf(x) exatamente (o sinal sai à parte), mesmo resultado
                    double ez = Erf(z / Math.Sqrt(2.0));
                    double pdd = sig * Math.Exp(-0.5 * z * z) * inv2pi + tl * (0.5 * (1.0 + ez));   // °C por dia, esperado
                    double p = atm ? pDay : FallbackPrecip * years * Math.Exp(0.07 * Math.Min(tl, 15.0));
                    double smb = p * (0.5 * (1.0 + -ez)) - IceDdf * pdd * days;                     // kg/m²
                    _smbYearAcc[k] += smb;
                    double trend = haveYear ? _smbBandYear[k] * (speed - 1.0) * years : 0.0;
                    _bandH[k] = (float)Math.Max(0.0, _bandH[k] + smb / IceDensity + trend);
                }
            }
            _blockSeconds += _iceSeconds;
            if (_blockSeconds >= yearSec / 12.0)
            {
                var blk = _smbRing[_ringNext];
                for (int k = 0; k < blk.Length; k++) { blk[k] = (float)_smbYearAcc[k]; _smbYearAcc[k] = 0; }
                _ringSec[_ringNext] = _blockSeconds;
                _ringNext = (_ringNext + 1) % 12; _ringFilled++;
                _blockSeconds = 0;
                if (_ringFilled >= 12)
                {
                    double secs = 0; for (int r = 0; r < 12; r++) secs += _ringSec[r];
                    double toYear = yearSec / secs / IceDensity;   // os 12 blocos somam um ano e poucos dias; em m de gelo
                    for (int i = 0; i < Count; i++)
                    {
                        double cell = 0;
                        for (int b = 0; b < nb; b++)
                        {
                            int k = i * nb + b;
                            double sum = 0; for (int r = 0; r < 12; r++) sum += _smbRing[r][k];
                            _smbBandYear[k] = (float)(sum * toYear);
                            cell += _bandF[k] * _smbBandYear[k];
                        }
                        IceSmbYear[i] = (float)cell;   // média da célula ("potencial": inclui faixas sem gelo)
                    }
                }
            }
            // o escoamento só acelera junto com a tendência do balanço (antes, um ano de escoamento x1000 sem a neve x1000 afinava os mantos)
            double dtY = years * (haveYear ? speed : 1.0);
            BandFlow(dtY);
            SumBands();
            if (_hBefore == null) _hBefore = new float[Count];
            Array.Copy(IceH, _hBefore, Count);
            IceFlow(dtY);
            // o que entrou ou saiu da célula pelo escoamento: entra igual em todas as faixas, sai na proporção do gelo
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i]) continue;
                float h0 = _hBefore[i], h1 = IceH[i];
                if (h1 == h0) continue;
                int o = i * nb;
                if (h1 > h0) { float add = h1 - h0; for (int b = 0; b < nb; b++) if (_bandF[o + b] > 0f) _bandH[o + b] += add; }
                else { float r = h0 > 0f ? h1 / h0 : 0f; for (int b = 0; b < nb; b++) _bandH[o + b] *= r; }
            }
            SumBands();
            _iceSeconds = 0;
            ApplyIceToSurface();
        }

        float[] _hBefore;

        /// <summary>
        /// Escoamento dentro da célula, das faixas altas para as baixas (gelo raso, mesma lei do escoamento entre
        /// células). A distância entre faixas vizinhas é a largura da célula vezes a fração das faixas; o passo nunca
        /// passa do ponto em que as superfícies se igualam.
        /// </summary>
        void BandFlow(double dtYears)
        {
            if (dtYears <= 0) return;
            int nb = _nbH;
            double R = RadiusM, rg = IceDensity * Gravity, c0 = 2.0 * IceFlowA / 5.0 * rg * rg * rg;
            for (int i = 0; i < Count; i++)
            {
                if (_ocean[i] || IceH[i] <= 0f) continue;
                int o = i * nb;
                double width = Math.Sqrt(Grid.Area[i]) * R, aCell = Grid.Area[i] * R * R;
                int hi = -1;
                for (int b = nb - 1; b >= 0; b--)
                {
                    if (_bandF[o + b] <= 0f) continue;
                    if (hi < 0) { hi = b; continue; }
                    int ku = o + hi, kd = o + b;
                    double su = _bandG[ku] + _bandH[ku], sd = _bandG[kd] + _bandH[kd];
                    int donor = su >= sd ? ku : kd, recv = donor == ku ? kd : ku;
                    double ds = Math.Abs(su - sd), h = _bandH[donor];
                    if (h > 0 && ds > 0)
                    {
                        double L = Math.Max(5000.0, width * 0.5 * (_bandF[ku] + _bandF[kd]));
                        double sl = ds / L;
                        double vol = c0 * Math.Pow(h, 5) * sl * sl * sl * width * dtYears;   // m³
                        double aD = _bandF[donor] * aCell, aR = _bandF[recv] * aCell;
                        double eq = ds / (1.0 / aD + 1.0 / aR);                             // volume que iguala as superfícies
                        vol = Math.Min(vol, Math.Min(0.5 * eq, h * aD));
                        _bandH[donor] = (float)Math.Max(0.0, h - vol / aD);
                        _bandH[recv] += (float)(vol / aR);
                    }
                    hi = b;
                }
            }
        }

        double[] _dH, _out, _h5;

        /// <summary>Escoamento do gelo raso entre vizinhos, em dtYears anos (subpassos para não passar do estável).</summary>
        void IceFlow(double dtYears)
        {
            if (dtYears <= 0) return;
            if (_dH == null) { _dH = new double[Count]; _out = new double[Count]; }
            double R = RadiusM, rg = IceDensity * Gravity, c0 = 2.0 * IceFlowA / 5.0 * rg * rg * rg;
            var nb = Grid.Nb;
            double left = dtYears;
            if (_h5 == null) _h5 = new double[Count];
            for (int sub = 0; sub < 200 && left > 1e-9; sub++)
            {
                Array.Clear(_dH, 0, Count); Array.Clear(_out, 0, Count);
                // h^5 de cada célula uma vez por subpasso (antes, uma vez por aresta: a mesma conta repetida)
                for (int i = 0; i < Count; i++) _h5[i] = !_ocean[i] && IceH[i] > 0f ? Math.Pow(IceH[i], 5) : 0.0;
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
                        double q = c0 * _h5[donor] * slope * slope * slope;   // m²/ano por metro de borda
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
