using System;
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
    /// Threads: PLANETA_THREADS (variável de ambiente) ou o padrão, metade dos núcleos lógicos (no máximo 8).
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
            return Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
        }

        /// <summary>Blocos por núcleo: mais de um equilibra a carga (células de terra saem quase de graça).</summary>
        const int ChunksPerThread = 4;
        /// <summary>Abaixo disto o laço roda inteiro na thread que chamou (acordar núcleos custa mais que o trabalho).</summary>
        const int MinParallel = 4096;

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
