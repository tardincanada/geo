using System;
using System.Diagnostics;
using System.Threading;

namespace Planeta
{
    /// <summary>Cópia do estado para desenhar, trocada entre a thread da simulação e a do Unity.</summary>
    public class Snapshot
    {
        public double Day;
        public int CompletedYears;
        public bool HasAnnualMean;
        public float GlobalMeanT, FrozenN, FrozenS;
        public float[] SurfaceT = new float[ClimateModel.W * ClimateModel.H];
        public float[] SnowLand = new float[ClimateModel.W * ClimateModel.H];
        public float[] IceSea = new float[ClimateModel.W * ClimateModel.H];
        public float[] Albedo = new float[ClimateModel.W * ClimateModel.H];
        public float[] AnnualMean = new float[ClimateModel.W * ClimateModel.H];
        public float[] RowInsolation = new float[ClimateModel.H];
        public float[] OceanH = new float[OceanModel.W * OceanModel.H];
        public float[] OceanU = new float[OceanModel.W * OceanModel.H];
        public float[] OceanV = new float[OceanModel.W * OceanModel.H];
    }

    /// <summary>
    /// Roda clima e oceano numa thread própria, para o VR nunca esperar pela física.
    /// A thread do Unity só pede "avance X segundos" e lê o último Snapshot pronto.
    /// </summary>
    public class SimulationRunner : IDisposable
    {
        public readonly ClimateModel Climate;
        public readonly OceanModel Ocean;
        public volatile bool Ready;
        public volatile string Status = "";
        public volatile Exception Error;

        readonly PlanetData _planet;
        readonly byte[] _oceanSpinup;
        readonly int _spinupYears;
        readonly Thread _thread;
        readonly object _lock = new object();
        volatile bool _running = true;
        volatile bool _resetRequested = true;
        double _pendingSeconds;
        Snapshot _front = new Snapshot(), _back = new Snapshot(), _reading = new Snapshot();
        bool _fresh;

        // taxa medida (dias simulados por segundo real)
        long _stepsDone;
        public float MeasuredDaysPerSecond { get; private set; }
        readonly Stopwatch _clock = Stopwatch.StartNew();
        long _lastSteps; double _lastTime;

        public const double MaxBacklogSeconds = 30 * 86400.0;

        /// <summary>Pasta onde o equilíbrio do oceano calculado no próprio PC fica guardado (null = não guarda).</summary>
        public string CacheDir;
        public int OceanSpinupYears = 12;

        public SimulationRunner(PlanetData planet, byte[] oceanSpinup, int spinupYears)
        {
            _planet = planet;
            _oceanSpinup = oceanSpinup;
            _spinupYears = spinupYears;
            Climate = new ClimateModel(planet);
            Ocean = new OceanModel(planet);
            _thread = new Thread(Loop) { IsBackground = true, Name = "Simulação do planeta", Priority = ThreadPriority.BelowNormal };
        }

        /// <summary>Começa a thread (configure ventos e parâmetros antes).</summary>
        public void Start() => _thread.Start();

        public void RequestReset() { Ready = false; _resetRequested = true; lock (_lock) _pendingSeconds = 0; }

        public void AddTime(double simSeconds)
        {
            lock (_lock)
            {
                _pendingSeconds += simSeconds;
                if (_pendingSeconds > MaxBacklogSeconds) _pendingSeconds = MaxBacklogSeconds;
            }
        }

        /// <summary>
        /// Devolve o snapshot mais novo (ou null se nada mudou). O objeto devolvido fica com a
        /// thread do Unity até a próxima chamada; a simulação nunca escreve nele (buffer triplo).
        /// </summary>
        public Snapshot TakeSnapshot()
        {
            lock (_lock)
            {
                if (!_fresh) return null;
                _fresh = false;
                var t = _reading; _reading = _front; _front = t;
                return _reading;
            }
        }

        public void UpdateRate()
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (now - _lastTime < 0.5) return;
            long steps = Interlocked.Read(ref _stepsDone);
            MeasuredDaysPerSecond = (float)((steps - _lastSteps) * ClimateModel.StepSeconds / 86400.0 / (now - _lastTime));
            _lastSteps = steps; _lastTime = now;
        }

        void Loop()
        {
            try
            {
                while (_running)
                {
                    if (_resetRequested) { _resetRequested = false; Reset(); Publish(); Ready = true; continue; }

                    int steps;
                    lock (_lock)
                    {
                        steps = (int)Math.Floor(_pendingSeconds / ClimateModel.StepSeconds);
                        if (steps > 6) steps = 6;          // publica pelo menos a cada 6 horas simuladas
                        _pendingSeconds -= steps * ClimateModel.StepSeconds;
                    }
                    if (steps == 0) { Thread.Sleep(2); continue; }
                    for (int s = 0; s < steps && !_resetRequested; s++) StepAll(true);
                    Publish();
                }
            }
            catch (Exception e) { Error = e; }
        }

        void Reset()
        {
            Status = "preparando o oceano";
            Ocean.Setup(_planet);
            bool loaded = Ocean.LoadState(_oceanSpinup);
            if (!loaded) loaded = SpinupOceanOrLoadCache();
            Climate.LoadSurface(_planet);
            Climate.ResetTemperature();
            SampleOcean();
            // o clima se ajusta com as correntes paradas no estado equilibrado (bem mais rápido);
            // sem estado salvo, o oceano também gira durante o aquecimento
            int steps = (int)(_spinupYears * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            for (int s = 0; s < steps && !_resetRequested && _running; s++)
            {
                if (s % 2000 == 0) Status = $"equilibrando o clima: {100 * s / steps}%";
                StepAll(!loaded);
            }
            Status = "";
        }

        bool SpinupOceanOrLoadCache() =>
            EquilibrateOcean(Ocean, Climate, CacheDir, OceanSpinupYears, p => Status = $"equilibrando o oceano: {p}%", () => _resetRequested || !_running);

        /// <summary>
        /// Sem estado pronto para esta configuração (planeta novo ou editado), o oceano gira sozinho
        /// alguns anos até equilibrar, e o resultado fica guardado no PC para a próxima vez.
        /// Devolve false se foi cancelado.
        /// </summary>
        public static bool EquilibrateOcean(OceanModel ocean, ClimateModel climate, string cacheDir, int years,
                                            Action<int> progress = null, Func<bool> cancel = null)
        {
            string path = null;
            if (!string.IsNullOrEmpty(cacheDir))
            {
                path = System.IO.Path.Combine(cacheDir, $"oceano_{ocean.StateKey():x8}.bytes");
                try { if (System.IO.File.Exists(path) && ocean.LoadState(System.IO.File.ReadAllBytes(path))) return true; }
                catch (Exception) { }
            }
            int steps = (int)(years * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            double day = 0;
            for (int s = 0; s < steps; s++)
            {
                if (cancel != null && cancel()) return false;
                if (s % 2000 == 0) progress?.Invoke(100 * s / steps);
                double doy = day - Math.Floor(day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
                double lag = doy - 25.0; if (lag < 0) lag += ClimateModel.DaysPerYear;
                climate.SunPosition(lag, out double dec, out _);
                ocean.Step((float)(dec * 180.0 / Math.PI), doy);
                day += ClimateModel.StepSeconds / 86400.0;
            }
            if (path != null)
            {
                try { System.IO.Directory.CreateDirectory(cacheDir); System.IO.File.WriteAllBytes(path, ocean.SaveState()); }
                catch (Exception) { }
            }
            return true;
        }

        void StepAll(bool stepOcean)
        {
            if (stepOcean)
            {
                double doy = Climate.DayOfYear - 25.0;
                if (doy < 0) doy += ClimateModel.DaysPerYear;
                Climate.SunPosition(doy, out double dec, out _);
                Ocean.Step((float)(dec * 180.0 / Math.PI), Climate.DayOfYear);
                SampleOcean();
            }
            Climate.Step();
            Interlocked.Increment(ref _stepsDone);
        }

        /// <summary>Correntes de 1° para o centro das células de 2° do clima.</summary>
        void SampleOcean()
        {
            for (int r = 0; r < ClimateModel.H; r++)
            for (int c = 0; c < ClimateModel.W; c++)
            {
                int k = (2 * r) * OceanModel.W + 2 * c;   // canto que fica no centro do bloco 2x2
                Climate.OceanU[r * ClimateModel.W + c] = Ocean.U[k];
                Climate.OceanV[r * ClimateModel.W + c] = Ocean.V[k];
            }
        }

        void Publish()
        {
            Climate.UpdateDiagnostics();
            var b = _back;
            b.Day = Climate.Day;
            b.CompletedYears = Climate.CompletedYears;
            b.HasAnnualMean = Climate.HasAnnualMean;
            b.GlobalMeanT = Climate.GlobalMean(Climate.SurfaceT);
            b.FrozenN = Climate.FrozenFraction(true);
            b.FrozenS = Climate.FrozenFraction(false);
            Array.Copy(Climate.SurfaceT, b.SurfaceT, b.SurfaceT.Length);
            Array.Copy(Climate.SnowLand, b.SnowLand, b.SnowLand.Length);
            Array.Copy(Climate.IceSea, b.IceSea, b.IceSea.Length);
            Array.Copy(Climate.Albedo, b.Albedo, b.Albedo.Length);
            Array.Copy(Climate.AnnualMean, b.AnnualMean, b.AnnualMean.Length);
            Array.Copy(Climate.RowInsolation, b.RowInsolation, b.RowInsolation.Length);
            Array.Copy(Ocean.Hd, b.OceanH, b.OceanH.Length);
            Array.Copy(Ocean.U, b.OceanU, b.OceanU.Length);
            Array.Copy(Ocean.V, b.OceanV, b.OceanV.Length);
            lock (_lock)
            {
                var t = _front; _front = _back; _back = t;   // _reading não é tocado
                _fresh = true;
            }
        }

        public void Dispose()
        {
            _running = false;
            if (_thread.IsAlive) _thread.Join(500);
        }
    }
}
