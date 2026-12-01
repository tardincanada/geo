using System;
using System.Diagnostics;
using System.Threading;

namespace Planeta
{
    /// <summary>As duas malhas (clima N, oceano 2N) e o relevo de cada uma.</summary>
    public class PlanetGrids
    {
        public const int ClimateN = 48, OceanN = 96;
        public CubeGrid ClimateGrid, OceanGrid;
        public CubeTerrain ClimateTerrain, OceanTerrain;
        public short[] HiResSurface;
        public int HiW, HiH;

        public static PlanetGrids Earth(PlanetData fallback)
        {
            var p = new PlanetGrids { ClimateGrid = new CubeGrid(ClimateN), OceanGrid = new CubeGrid(OceanN) };
            p.OceanTerrain = CubeTerrain.LoadEarth(p.OceanGrid, fallback, out p.HiResSurface, out p.HiW, out p.HiH);
            p.ClimateTerrain = p.OceanTerrain.Coarsen(p.OceanGrid, p.ClimateGrid);
            return p;
        }
    }

    /// <summary>Cópia do estado para desenhar, trocada entre a thread da simulação e a do Unity.</summary>
    public class Snapshot
    {
        public double Day;
        public int CompletedYears;
        public bool HasAnnualMean;
        public float GlobalMeanT, FrozenN, FrozenS;
        // clima, por célula da malha do clima
        public float[] SurfaceT, SnowLand, IceSea, Albedo, AnnualMean, Insolation;
        // oceano: h por célula, velocidade por vértice da malha do oceano
        public float[] OceanH, OceanVX, OceanVY, OceanVZ;
        public float[] OceanS, OceanSigma, OceanSink;
        public float AmocSv, SinkNorthSv, SinkSouthSv;

        public Snapshot(int climateCells, int oceanCells, int oceanVerts)
        {
            SurfaceT = new float[climateCells]; SnowLand = new float[climateCells]; IceSea = new float[climateCells];
            Albedo = new float[climateCells]; AnnualMean = new float[climateCells]; Insolation = new float[climateCells];
            OceanH = new float[oceanCells];
            OceanVX = new float[oceanVerts]; OceanVY = new float[oceanVerts]; OceanVZ = new float[oceanVerts];
            OceanS = new float[oceanCells]; OceanSigma = new float[oceanCells]; OceanSink = new float[oceanCells];
        }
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

        public readonly PlanetGrids Planet;
        readonly byte[] _oceanSpinup;
        readonly int _spinupYears;
        readonly Thread _thread;
        readonly object _lock = new object();
        volatile bool _running = true;
        volatile bool _resetRequested = true;
        double _pendingSeconds;
        Snapshot _front, _back, _reading;
        readonly int[] _climateToOceanVertex;
        bool _fresh;

        // taxa medida (dias simulados por segundo real)
        long _stepsDone;
        public float MeasuredDaysPerSecond { get; private set; }
        readonly Stopwatch _clock = Stopwatch.StartNew();
        long _lastSteps; double _lastTime;

        public const double MaxBacklogSeconds = 30 * 86400.0;

        /// <summary>Pasta onde o equilíbrio do oceano calculado no próprio PC fica guardado (null = não guarda).</summary>
        public string CacheDir;
        public int OceanSpinupYears = 10;

        public SimulationRunner(PlanetGrids planet, byte[] oceanSpinup, int spinupYears)
        {
            Planet = planet;
            _oceanSpinup = oceanSpinup;
            _spinupYears = spinupYears;
            Climate = new ClimateModel(planet.ClimateGrid, planet.ClimateTerrain);
            Ocean = new OceanModel(planet.OceanGrid, planet.OceanTerrain);
            _climateToOceanVertex = ClimateToOceanVertex(planet);
            CoupleOceanToClimate(Ocean, Climate, planet);
            _front = NewSnapshot(); _back = NewSnapshot(); _reading = NewSnapshot();
            _thread = new Thread(Loop) { IsBackground = true, Name = "Simulação do planeta", Priority = ThreadPriority.BelowNormal };
        }

        public static int[] ClimateToOceanVertex(PlanetGrids p)
        {
            var map = new int[p.ClimateGrid.CellCount];
            for (int c = 0; c < map.Length; c++) map[c] = p.ClimateGrid.CenterVertexIn(p.OceanGrid, c);
            return map;
        }

        /// <summary>O oceano lê a temperatura do clima (para a densidade da água).</summary>
        public static void CoupleOceanToClimate(OceanModel ocean, ClimateModel climate, PlanetGrids p)
        {
            ocean.ClimateT = climate.T;
            ocean.ClimateCell = new int[ocean.Cells];
            for (int c = 0; c < ocean.Cells; c++) ocean.ClimateCell[c] = p.ClimateGrid.Parent(p.OceanGrid, c);
        }

        Snapshot NewSnapshot() => new Snapshot(Climate.Count, Ocean.Cells, Ocean.Verts);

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
            Ocean.Setup(Planet.OceanTerrain);
            bool loaded = Ocean.LoadState(_oceanSpinup);
            if (!loaded) loaded = SpinupOceanOrLoadCache();
            Climate.LoadSurface(Planet.ClimateTerrain);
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
            EquilibrateOcean(Ocean, Climate, _climateToOceanVertex, CacheDir, OceanSpinupYears, p => Status = $"equilibrando o oceano: {p}%", () => _resetRequested || !_running);

        /// <summary>
        /// Sem estado pronto para esta configuração (planeta novo ou editado), oceano e clima giram
        /// juntos alguns anos até equilibrar (a densidade da água depende da temperatura), e o
        /// oceano fica guardado no PC para a próxima vez. Devolve false se foi cancelado.
        /// </summary>
        public static bool EquilibrateOcean(OceanModel ocean, ClimateModel climate, int[] climateToOceanVertex, string cacheDir, int years,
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
            for (int s = 0; s < steps; s++)
            {
                if (cancel != null && cancel()) return false;
                if (s % 2000 == 0) progress?.Invoke(100 * s / steps);
                double doy = climate.DayOfYear;
                double lag = doy - 25.0; if (lag < 0) lag += ClimateModel.DaysPerYear;
                climate.SunPosition(lag, out double dec, out _);
                ocean.Step((float)(dec * 180.0 / Math.PI), doy);
                SampleOcean(ocean, climate, climateToOceanVertex);
                climate.Step();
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

        /// <summary>Correntes no centro das células do clima (= vértices da malha do oceano).</summary>
        void SampleOcean() => SampleOcean(Ocean, Climate, _climateToOceanVertex);

        public static void SampleOcean(OceanModel ocean, ClimateModel climate, int[] map)
        {
            for (int c = 0; c < climate.Count; c++)
            {
                int v = map[c];
                climate.OceanVX[c] = ocean.VelX[v]; climate.OceanVY[c] = ocean.VelY[v]; climate.OceanVZ[c] = ocean.VelZ[v];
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
            Array.Copy(Climate.Insolation, b.Insolation, b.Insolation.Length);
            Array.Copy(Ocean.Hd, b.OceanH, b.OceanH.Length);
            Array.Copy(Ocean.VelX, b.OceanVX, b.OceanVX.Length);
            Array.Copy(Ocean.VelY, b.OceanVY, b.OceanVY.Length);
            Array.Copy(Ocean.VelZ, b.OceanVZ, b.OceanVZ.Length);
            Array.Copy(Ocean.S, b.OceanS, b.OceanS.Length);
            Array.Copy(Ocean.Sigma, b.OceanSigma, b.OceanSigma.Length);
            Array.Copy(Ocean.Sink, b.OceanSink, b.OceanSink.Length);
            Ocean.UpdateDiagnostics();
            b.AmocSv = Ocean.Amoc26Sv; b.SinkNorthSv = Ocean.SinkNorthSv; b.SinkSouthSv = Ocean.SinkSouthSv;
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
