using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Planeta
{
    /// <summary>
    /// Laços paralelos da física (oceano): poucos blocos grandes e um teto de núcleos.
    ///
    /// Antes cada laço era um Parallel.For por célula em todos os núcleos (16 no PC do Guilherme), várias vezes por hora
    /// simulada. Com laços curtos (55 mil células, décimos de milissegundo), boa parte do tempo era acordar e sincronizar
    /// núcleos, e todos esquentavam. Aqui cada laço vira alguns blocos contíguos por núcleo, num número limitado de núcleos.
    /// O resultado é idêntico (cada célula é calculada do mesmo jeito; nenhuma soma é dividida entre blocos).
    ///
    /// Threads: PLANETA_THREADS (variável de ambiente) ou o padrão, metade dos núcleos lógicos (no máximo 4).
    /// </summary>
    public static class SimParallel
    {
        static int _threads = DefaultThreads();
        static ParallelOptions _options = new ParallelOptions { MaxDegreeOfParallelism = _threads };

        /// <summary>Núcleos que a física pode usar ao mesmo tempo (1 = tudo na thread da simulação).</summary>
        public static int Threads
        {
            get => _threads;
            set { _threads = Math.Max(1, value); _options = new ParallelOptions { MaxDegreeOfParallelism = _threads }; }
        }

        /// <summary>Opções com o teto de núcleos, para laços que precisam do Parallel.For com estado por thread.</summary>
        public static ParallelOptions Options => _options;

        static int DefaultThreads()
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("PLANETA_THREADS"), out int n) && n > 0) return n;
            // 4 bastam: no PC do Guilherme (Ryzen 7700X, 16 threads) o equilíbrio do oceano andou no mesmo ritmo com 4, 6 e 8
            // (o passo do clima, que é serial, pesa tanto quanto o oceano), e cada núcleo a menos é potência a menos
            return Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
        }

        /// <summary>Blocos por núcleo: mais de um equilibra a carga (células de terra saem quase de graça).</summary>
        const int ChunksPerThread = 4;
        /// <summary>Abaixo disto o laço roda inteiro na thread que chamou (acordar núcleos custa mais que o trabalho).</summary>
        const int MinParallel = 4096;

        /// <summary>
        /// Fração do tempo em que a física trabalha sem descanso (1 = sem pausas; 0,7 = descansa 30% do tempo).
        /// O Ryzen acelera cada núcleo até perto do limite de temperatura, então menos núcleos esquentam quase o mesmo;
        /// o que baixa a temperatura é a potência média, e pausas curtas e frequentes a reduzem na mesma proporção.
        /// Não muda nenhum resultado, só o tempo. PLANETA_CPU (0,1 a 1) muda o padrão.
        /// </summary>
        public static float Duty
        {
            get => _duty;
            set => _duty = value <= 0.1f ? 0.1f : (value >= 1f ? 1f : value);
        }
        static float _duty = DefaultDuty();

        static float DefaultDuty()
        {
            var e = Environment.GetEnvironmentVariable("PLANETA_CPU");
            if (!string.IsNullOrEmpty(e) && float.TryParse(e.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d) && d > 0f)
                return d <= 0.1f ? 0.1f : (d >= 1f ? 1f : d);
            return 1f;
        }

        [ThreadStatic] static Stopwatch _paceSw;
        [ThreadStatic] static double _paceDebtMs;

        /// <summary>
        /// Chamado depois de cada passo da física (na thread da simulação): guarda o tempo de trabalho desde a última
        /// chamada e, quando a pausa devida passa de ~20 ms, dorme esse tanto (pausas curtas demais o Windows arredonda).
        /// </summary>
        public static void Pace()
        {
            var sw = _paceSw;
            if (sw == null) { _paceSw = Stopwatch.StartNew(); return; }
            float d = _duty;
            if (d >= 1f) { _paceDebtMs = 0; sw.Restart(); return; }
            double busy = Math.Min(sw.Elapsed.TotalMilliseconds, 200.0);   // uma espera longa (pausa, atmosfera) não conta como trabalho
            _paceDebtMs += busy * (1.0 - d) / d;
            if (_paceDebtMs >= 20.0)
            {
                sw.Restart();
                Thread.Sleep((int)_paceDebtMs);
                _paceDebtMs -= sw.Elapsed.TotalMilliseconds;
                if (_paceDebtMs < -20.0) _paceDebtMs = -20.0;
            }
            sw.Restart();
        }

        /// <summary>body(início, fim) para blocos contíguos de [0, n), em paralelo.</summary>
        public static void For(int n, Action<int, int> body)
        {
            int t = _threads;
            if (t <= 1 || n < MinParallel) { body(0, n); return; }
            int chunks = t * ChunksPerThread;
            int size = (n + chunks - 1) / chunks;
            Parallel.For(0, chunks, _options, k =>
            {
                int lo = k * size, hi = Math.Min(n, lo + size);
                if (lo < hi) body(lo, hi);
            });
        }
    }
}
