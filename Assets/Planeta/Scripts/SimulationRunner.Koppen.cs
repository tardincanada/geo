using System;

namespace Planeta
{
    /// <summary>
    /// Zonas climáticas de Köppen-Geiger calculadas da própria simulação: médias mensais da temperatura
    /// (na altitude da superfície) e chuva mensal dos anos mais recentes (até KoppenYears; o mapa sai com o
    /// primeiro ano completo e fica mais estável depois, como as normais de 30 anos do mapa real), classificadas por
    /// KoppenGeiger.Classify em cada célula de terra. A chuva vem da atmosfera; sem ela não há mapa.
    /// Vale para qualquer cenário ou planeta (as regras não dependem da Terra).
    /// </summary>
    public partial class SimulationRunner
    {
        static readonly int[] KMonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365 };

        double[][] _kSumT, _kSumP;
        readonly double[] _kHoursT = new double[12], _kHoursP = new double[12];
        readonly bool[] _kValid = new bool[12];
        float[][] _kMonT, _kMonP;
        /// <summary>Quantos anos entram na média de cada mês (os mais recentes).</summary>
        public const int KoppenYears = 5;
        float[][][] _kRingT, _kRingP;           // [mês][ano no anel][célula]
        readonly int[] _kRingCount = new int[12], _kRingNext = new int[12];
        /// <summary>Anos na média do último mapa (1 a KoppenYears).</summary>
        public volatile int KoppenYearsInMap;
        int _kMonth = -1;
        byte[] _koppen;          // classe por célula do clima (0 = mar); null até ter 12 meses
        int _koppenVersion;

        /// <summary>Meses completos (com chuva da atmosfera) já guardados desde a partida, 0 a 12.</summary>
        public volatile int KoppenMonthsReady;
        /// <summary>A chuva da atmosfera está entrando nas médias (atmosfera ligada e acoplada).</summary>
        public volatile bool KoppenHasRain;

        /// <summary>Último mapa calculado (cópia) e sua versão; null se ainda não há 12 meses.</summary>
        public byte[] TakeKoppen(out int version)
        {
            lock (_lock) { version = _koppenVersion; return _koppen; }
        }

        /// <summary>Médias mensais usadas no último mapa (para a aba Ponto): temperatura °C e chuva mm/mês.</summary>
        public bool KoppenMonthly(int cell, float[] t12, float[] p12)
        {
            lock (_lock)
            {
                if (_kMonT == null) return false;
                for (int m = 0; m < 12; m++) { if (!_kValid[m]) return false; t12[m] = _kMonT[m][cell]; p12[m] = _kMonP[m][cell]; }
                return true;
            }
        }

        /// <summary>Médias mensais de todas as células (T na altitude da célula, °C; chuva mm/mês). false sem os 12 meses.</summary>
        public bool KoppenMonthlyAll(float[][] t12, float[][] p12)
        {
            lock (_lock)
            {
                if (_kMonT == null) return false;
                for (int m = 0; m < 12; m++) if (!_kValid[m]) return false;
                for (int m = 0; m < 12; m++) { Array.Copy(_kMonT[m], t12[m], t12[m].Length); Array.Copy(_kMonP[m], p12[m], p12[m].Length); }
                return true;
            }
        }

        void KoppenReset()
        {
            int n = Climate.Count;
            if (_kSumT == null)
            {
                _kSumT = new double[12][]; _kSumP = new double[12][]; _kMonT = new float[12][]; _kMonP = new float[12][];
                for (int m = 0; m < 12; m++) { _kSumT[m] = new double[n]; _kSumP[m] = new double[n]; _kMonT[m] = new float[n]; _kMonP[m] = new float[n]; }
                _kRingT = new float[12][][]; _kRingP = new float[12][][];
                for (int m = 0; m < 12; m++)
                {
                    _kRingT[m] = new float[KoppenYears][]; _kRingP[m] = new float[KoppenYears][];
                    for (int y = 0; y < KoppenYears; y++) { _kRingT[m][y] = new float[n]; _kRingP[m][y] = new float[n]; }
                }
            }
            lock (_lock)
            {
                for (int m = 0; m < 12; m++) { Array.Clear(_kSumT[m], 0, n); Array.Clear(_kSumP[m], 0, n); _kHoursT[m] = _kHoursP[m] = 0; _kValid[m] = false; _kRingCount[m] = _kRingNext[m] = 0; }
                KoppenYearsInMap = 0;
                _kMonth = -1; _koppen = null; _koppenVersion++;
            }
            KoppenMonthsReady = 0;
        }

        static int MonthOf(double dayOfYear)
        {
            int d = (int)dayOfYear;
            for (int m = 11; m >= 0; m--) if (d >= KMonthStart[m]) return m;
            return 0;
        }

        /// <summary>Uma hora simulada. precip: kg/m²/s por célula do clima (da atmosfera) ou null.</summary>
        void KoppenStep(float[] precip, double hours)
        {
            if (_kSumT == null) KoppenReset();
            int m = MonthOf(Climate.DayOfYear);
            if (m != _kMonth)
            {
                if (_kMonth >= 0) KoppenFinishMonth(_kMonth);
                _kMonth = m;
                int n0 = Climate.Count;
                Array.Clear(_kSumT[m], 0, n0); Array.Clear(_kSumP[m], 0, n0); _kHoursT[m] = _kHoursP[m] = 0;
            }
            int n = Climate.Count;
            var st = _kSumT[m];
            for (int i = 0; i < n; i++) st[i] += Climate.LocalT(i) * hours;
            _kHoursT[m] += hours;
            KoppenHasRain = precip != null;
            if (precip != null)
            {
                var sp = _kSumP[m];
                for (int i = 0; i < n; i++) sp[i] += precip[i] * hours;
                _kHoursP[m] += hours;
            }
        }

        void KoppenFinishMonth(int m)
        {
            double expected = (KMonthStart[m + 1] - KMonthStart[m]) * 24.0;
            bool ok = _kHoursT[m] >= 0.9 * expected && _kHoursP[m] >= 0.9 * _kHoursT[m];
            int n = Climate.Count;
            lock (_lock)
            {
                // um mês incompleto (atmosfera desligada) não entra; os anos já guardados seguem valendo
                if (ok)
                {
                    double secMonth = (KMonthStart[m + 1] - KMonthStart[m]) * 86400.0;
                    int slot = _kRingNext[m];
                    var rt = _kRingT[m][slot]; var rp = _kRingP[m][slot];
                    for (int i = 0; i < n; i++)
                    {
                        rt[i] = (float)(_kSumT[m][i] / _kHoursT[m]);
                        rp[i] = (float)(_kSumP[m][i] / _kHoursP[m] * secMonth);   // kg/m²/s médio x segundos = mm no mês
                    }
                    _kRingNext[m] = (slot + 1) % KoppenYears;
                    _kRingCount[m] = Math.Min(_kRingCount[m] + 1, KoppenYears);
                    // média dos anos guardados deste mês
                    int cnt = _kRingCount[m];
                    for (int i = 0; i < n; i++)
                    {
                        float st = 0f, sp = 0f;
                        for (int y = 0; y < cnt; y++) { st += _kRingT[m][y][i]; sp += _kRingP[m][y][i]; }
                        _kMonT[m][i] = st / cnt; _kMonP[m][i] = sp / cnt;
                    }
                    _kValid[m] = true;
                }
            }
            int ready = 0;
            for (int k = 0; k < 12; k++) if (_kValid[k]) ready++;
            KoppenMonthsReady = ready;
            if (ready == 12)
            {
                int yrs = KoppenYears;
                for (int k = 0; k < 12; k++) yrs = Math.Min(yrs, _kRingCount[k]);
                KoppenYearsInMap = yrs;
                KoppenClassify();
            }
        }

        void KoppenClassify()
        {
            int n = Climate.Count;
            var cls = new byte[n];
            var t = new float[12]; var p = new float[12];
            for (int i = 0; i < n; i++)
            {
                if (Climate.IsOcean(i)) continue;
                for (int m = 0; m < 12; m++) { t[m] = _kMonT[m][i]; p[m] = _kMonP[m][i]; }
                cls[i] = (byte)KoppenGeiger.Classify(t, p);
            }
            lock (_lock) { _koppen = cls; _koppenVersion++; }
        }
    }
}
