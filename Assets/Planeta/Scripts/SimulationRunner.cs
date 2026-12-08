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

        /// <summary>Cenário da geografia (novo polo gira o relevo para o referencial físico).</summary>
        public Scenario Scenario = Scenario.Earth;

        public static PlanetGrids Earth(PlanetData fallback, Scenario scenario = null)
        {
            var p = new PlanetGrids { ClimateGrid = new CubeGrid(ClimateN), OceanGrid = new CubeGrid(OceanN), Scenario = scenario ?? Scenario.Earth };
            p.OceanTerrain = CubeTerrain.LoadEarth(p.OceanGrid, fallback, out p.HiResSurface, out p.HiW, out p.HiH, p.Scenario);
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
        // ar (por célula do clima): só com a atmosfera completa; null = não calculado
        public float[] AirT, RelHumidity, ColumnWater;   // °C a 2 m, 0..1 perto do chão, kg/m² de vapor na coluna
        // gelo dos continentes (por célula do clima): espessura agora e no início (m); volume relativo ao início
        public float[] IceH, Ice0, IceSmb, IceCover;   // IceCover: fração da célula com geleira/manto (faixas de altitude)
        public float IceVolumeFrac = 1f;

        public Snapshot(int climateCells, int oceanCells, int oceanVerts)
        {
            SurfaceT = new float[climateCells]; SnowLand = new float[climateCells]; IceSea = new float[climateCells];
            Albedo = new float[climateCells]; AnnualMean = new float[climateCells]; Insolation = new float[climateCells];
            OceanH = new float[oceanCells];
            OceanVX = new float[oceanVerts]; OceanVY = new float[oceanVerts]; OceanVZ = new float[oceanVerts];
            OceanS = new float[oceanCells]; OceanSigma = new float[oceanCells]; OceanSink = new float[oceanCells];
            IceH = new float[climateCells]; Ice0 = new float[climateCells]; IceSmb = new float[climateCells]; IceCover = new float[climateCells];
        }
    }

    /// <summary>
    /// Roda clima e oceano numa thread própria, para o VR nunca esperar pela física.
    /// A thread do Unity só pede "avance X segundos" e lê o último Snapshot pronto.
    /// </summary>
    public partial class SimulationRunner : IDisposable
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
        /// <summary>Pasta só de leitura com partidas prontas que vêm com o jogo (presets), olhada antes do cache.</summary>
        public string BakedDir;
        /// <summary>Caminho da partida salva usada no último início (vazio se foi calculada agora).</summary>
        public string LoadedStartFrom { get; private set; }
        public int OceanSpinupYears = 10;
        /// <summary>
        /// Horas por passo do oceano no equilíbrio inicial (no jogo o oceano anda sempre de hora em hora). Com 2 h o
        /// equilíbrio de 10 anos gasta ~40% menos CPU e fica a 0,007 °C (RMS) do de 1 h, 18 vezes menos que a deriva
        /// de um ano nesse ponto (escolha do Guilherme, 2026-12-06). Testes: PLANETA_OCEANO_PASSO=1 volta ao antigo.
        /// </summary>
        public int OceanSpinupStepHours = DefaultOceanSpinupStepHours();

        public static int DefaultOceanSpinupStepHours() =>
            int.TryParse(Environment.GetEnvironmentVariable("PLANETA_OCEANO_PASSO"), out int h) && h > 0 ? h : 2;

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

        /// <summary>É a Terra com os dados observados (a atmosfera parte da vegetação real).</summary>
        public bool IsEarth { get; private set; }

        /// <summary>Cenário "E se...?" desta simulação (Terra, rotação invertida, novo polo).</summary>
        public Scenario Scenario { get; private set; } = Scenario.Earth;

        /// <summary>A Terra com os dados observados (vento, relevo fino, sal), pronta para Start ou PrepareBlocking.</summary>
        public static SimulationRunner ForEarth(PlanetData earth, int spinupYears, Scenario scenario = null)
        {
            scenario = scenario ?? Scenario.Earth;
            var grids = PlanetGrids.Earth(earth, scenario);
            var r = new SimulationRunner(grids, null, spinupYears);
            r.Scenario = scenario;
            if (scenario.Reversed)
            {
                // gira ao contrário: Coriolis, ventos prescritos, ciclo do dia e a atmosfera seguem o sinal
                r.Ocean.OmegaRadS = -Math.Abs(r.Ocean.OmegaRadS);
                CoupleOceanToClimate(r.Ocean, r.Climate, grids);
            }
            if (scenario.Type == Scenario.Kind.Era && scenario.Era != null) ApplyEra(r, scenario.Era);
            // a Terra com a geografia de sempre parte do mapa real de vegetação (a atmosfera usa)
            r.IsEarth = scenario.PresentGeography;
            // partida observada (janeiro real) só com a geografia de sempre; novo polo e eras partem do clima inventado
            if (scenario.PresentGeography) UseObservedStart(r.Climate);
            // vento real só na Terra de verdade: com outra rotação ou outro eixo ele não vale (fica o vento aproximado, que segue a rotação)
            if (scenario.Type == Scenario.Kind.Earth) r.Ocean.SetObservedWind(NoaaField.Load("noaa_taux"), NoaaField.Load("noaa_tauy"));
            r.Ocean.SetHighResElevation(grids.HiResSurface, grids.HiW, grids.HiH);
            // sal e água doce medidos hoje: não valem para a geografia de outra era
            if (scenario.Type != Scenario.Kind.Era)
            {
                r.SaltEvap = scenario.Remap(NoaaField.Load("noaa_evap")); r.SaltPrecip = scenario.Remap(NoaaField.Load("noaa_precip")); r.SaltObs = scenario.Remap(NoaaField.Load("noaa_woa_salt"));
            }
            r.Ocean.SetSaltData(r.SaltEvap, r.SaltPrecip, r.SaltObs);
            return r;
        }

        /// <summary>Parâmetros da era: CO2, Sol, órbita e duração do dia (antes de Start: entram na chave da partida).</summary>
        public static void ApplyEra(SimulationRunner r, GeoEra era)
        {
            var c = r.Climate;
            c.Co2Ppm = era.Co2Ppm; c.SolarConstant = era.SolarConstant;
            c.ObliquityDeg = era.ObliquityDeg; c.Eccentricity = era.Eccentricity; c.PerihelionLonDeg = era.PerihelionLonDeg;
            if (Math.Abs(era.DayHours - 24f) > 0.01f)
                r.Ocean.OmegaRadS = Math.Sign(r.Ocean.OmegaRadS) * GeoEra.OmegaFromSolarDay(era.DayHours * 3600.0, ClimateModel.DaysPerYear * 86400.0);
        }

        /// <summary>
        /// Partida a partir do clima observado de janeiro (NOAA): temperatura do mar (OISST), do ar sobre a terra
        /// (GHCN-M, ao nível do mar) e gelo marinho (concentração; espessura 2 m no norte e 1 m no sul).
        /// Devolve false se faltar algum arquivo (aí fica a partida inventada).
        /// </summary>
        public static bool UseObservedStart(ClimateModel climate)
        {
            var sst = ObsGrid.Load("noaa_sst");
            var land = ObsGrid.Load("obs_t2m_terra");
            var ice = ObsGrid.Load("obs_gelo");
            if (sst == null || land == null || ice == null) { climate.StartT = climate.StartIce = null; return false; }
            var g = climate.Grid;
            var tSea = ObsClimatology.Bin(g, sst, 0, climate.IsOcean);
            var tLand = ObsClimatology.Bin(g, land, 0, i => !climate.IsOcean(i));
            var conc = ObsClimatology.Bin(g, ice, 0, climate.IsOcean);
            var t = new float[climate.Count]; var th = new float[climate.Count];
            for (int i = 0; i < climate.Count; i++)
            {
                t[i] = climate.IsOcean(i) ? tSea[i] : tLand[i];
                float c = float.IsNaN(conc[i]) ? 0f : conc[i];
                th[i] = c < 0.15f ? 0f : c * (g.CZ[i] > 0 ? 2f : 1f);
            }
            climate.StartT = t; climate.StartIce = th;
            return true;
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
            climate.RotationSign = ocean.OmegaRadS >= 0 ? 1f : -1f;
            ocean.ClimateT = climate.T;
            ocean.ClimateAnnualT = climate.AnnualMean;
            ocean.ClimateAnnualReady = () => climate.HasAnnualMean;
            ocean.ClimateCell = new int[ocean.Cells];
            for (int c = 0; c < ocean.Cells; c++) ocean.ClimateCell[c] = p.ClimateGrid.Parent(p.OceanGrid, c);
        }

        Snapshot NewSnapshot() => new Snapshot(Climate.Count, Ocean.Cells, Ocean.Verts);

        /// <summary>Começa a thread (configure ventos e parâmetros antes).</summary>
        public void Start() => _thread.Start();

        public void RequestReset() { Ready = false; _resetRequested = true; lock (_lock) _pendingSeconds = 0; }

        /// <summary>
        /// Soma tempo a simular. maxBacklog limita o atraso acumulado: quando o pedido passa do que o
        /// processador aguenta, o excesso é descartado (senão, ao pausar, o tempo continuaria correndo
        /// até gastar o atraso).
        /// </summary>
        public void AddTime(double simSeconds, double maxBacklog = MaxBacklogSeconds)
        {
            lock (_lock)
            {
                _pendingSeconds += simSeconds;
                double cap = Math.Min(MaxBacklogSeconds, Math.Max(maxBacklog, 6 * ClimateModel.StepSeconds));
                if (_pendingSeconds > cap) _pendingSeconds = cap;
            }
        }

        /// <summary>Descarta o tempo que ainda falta simular (pausa: o planeta para na hora).</summary>
        public void ClearTime() { lock (_lock) _pendingSeconds = 0; }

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
            if (now - _lastTime < 2.0) return;   // janela de 2 s: em velocidades baixas um passo leva mais que 0,5 s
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
                    if (HoldPoint()) continue;   // alguém está gravando a partida
                    SyncAtmosphere();
                    // relevo novo só depois da primeira partida (senão a partida salva da Terra não serve e o equilíbrio é refeito)
                    if (_startedOnce && ApplyPendingTerrain()) { Publish(); continue; }
                    if (_resetRequested)
                    {
                        _resetRequested = false;
                        // o aquecimento e as partidas salvas são do clima sem atmosfera
                        Climate.AtmosphereFluxes = false; Ocean.AtmosphereCoupled = false;
                        Climate.IceActive = false;   // o gelo fica parado no aquecimento
                        // partida salva ou cenário pronto: começa do estado gravado (sem equilíbrio a calcular)
                        var save = LoadOnReset; LoadOnReset = null;
                        LoadedSave = null;
                        bool loaded = save != null && TryLoadSave(save);
                        if (!loaded) { Reset(); KoppenReset(); }
                        Climate.IceActive = true;
                        if (_atm != null) StartAtmosphereHours();
                        Publish(); Ready = true; _startedOnce = true; continue;
                    }

                    int steps;
                    lock (_lock)
                    {
                        steps = (int)Math.Floor(_pendingSeconds / ClimateModel.StepSeconds);
                        if (steps > 6) steps = 6;          // publica pelo menos a cada 6 horas simuladas
                        _pendingSeconds -= steps * ClimateModel.StepSeconds;
                    }
                    if (steps == 0) { Thread.Sleep(2); continue; }
                    int done = 0;
                    for (int s = 0; s < steps && !_resetRequested; s++)
                    {
                        if (_atm != null)
                        {
                            // com a atmosfera: cada hora espera os fluxos dela (a placa dita a velocidade)
                            if (!_atm.TryTakeFluxes(_atmHour, out var d)) break;
                            _atm.Apply(d, Climate, Ocean);
                            // o pacote da hora anterior não é mais lido por ninguém (o clima e o oceano já apontam para o novo)
                            if (_atmPrevData != null && _atmPrevData != d) _atm.Recycle(_atmPrevData);
                            _atmPrevData = d;
                            StepAll(true);
                            KoppenStep(d.Precip, ClimateModel.StepSeconds / 3600.0);
                            _atmHour++;
                            _atm.PostSeaState(_atmHour, Climate);
                        }
                        else { StepAll(true); KoppenStep(null, ClimateModel.StepSeconds / 3600.0); }
                        done++;
                    }
                    if (done < steps) lock (_lock) _pendingSeconds += (steps - done) * ClimateModel.StepSeconds;
                    if (done == 0) { Thread.Sleep(1); continue; }
                    Publish();
                }
            }
            catch (Exception e) { Error = e; }
        }

        // ---------- Atmosfera (opcional, experimental) ----------

        AtmosphereCoupler _atm, _atmPending;
        AtmosphereModel.CouplingData _atmPrevData;   // fluxos da hora anterior (devolvidos ao coupler depois do Apply seguinte)
        bool _atmDetach;
        long _atmHour;

        /// <summary>Liga a atmosfera (já aquecida, na thread do Unity). Ela passa a valer na próxima hora simulada.</summary>
        public void AttachAtmosphere(AtmosphereCoupler coupler) { lock (_lock) { _atmPending = coupler; _atmDetach = false; } }

        /// <summary>Desliga a atmosfera: o clima volta ao modelo simples na próxima hora.</summary>
        public void DetachAtmosphere() { lock (_lock) { _atmPending = null; _atmDetach = true; } }

        public bool AtmosphereActive => _atm != null;

        void SyncAtmosphere()
        {
            AtmosphereCoupler p; bool det;
            lock (_lock) { p = _atmPending; _atmPending = null; det = _atmDetach; _atmDetach = false; }
            if (det && _atm != null)
            {
                _atm = null; _atmPrevData = null;
                Climate.AtmosphereFluxes = false; Ocean.AtmosphereCoupled = false;
            }
            if (p != null) { _atm = p; _atmPrevData = null; StartAtmosphereHours(); }
        }

        void StartAtmosphereHours()
        {
            _atmHour = (long)Math.Round(Climate.Day * 24.0);
            _atm.RequestReset(_atmHour, Climate.Day);
            Climate.AtmosphereFluxes = true;
            _atm.PostSeaState(_atmHour, Climate);
        }

        /// <summary>
        /// Chave da partida inicial: configuração do oceano, parâmetros do clima e duração dos
        /// aquecimentos. Igual = mesmo resultado, então a partida pode vir do disco.
        /// </summary>
        public uint StartKey()
        {
            uint h = 2166136261u;
            void Add(uint x) { foreach (var b in BitConverter.GetBytes(x)) { h ^= b; h *= 16777619u; } }
            Add(1u);   // versão do formato da partida
            Add(Ocean.StateKey()); Add(Climate.ParamKey());
            Add((uint)_spinupYears); Add((uint)OceanSpinupYears);
            if (OceanSpinupStepHours != 1) Add((uint)OceanSpinupStepHours);   // 1 h teria as chaves (e as partidas) de antes
            return h;
        }

        string StartFileName() => $"partida_{StartKey():x8}.bytes";

        bool TryLoadStart()
        {
            string name = StartFileName();
            foreach (var dir in new[] { BakedDir, CacheDir })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string path = System.IO.Path.Combine(dir, name);
                try
                {
                    if (!System.IO.File.Exists(path)) continue;
                    using (var r = new System.IO.BinaryReader(System.IO.File.OpenRead(path)))
                    {
                        if (new string(r.ReadChars(4)) != "PTD1" || r.ReadUInt32() != StartKey()) continue;
                        var ob = r.ReadBytes(r.ReadInt32());
                        var cb = r.ReadBytes(r.ReadInt32());
                        if (!Ocean.LoadState(ob) || !Climate.LoadState(cb)) continue;
                    }
                    LoadedStartFrom = path;
                    return true;
                }
                catch (Exception) { }
            }
            return false;
        }

        void SaveStart(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, StartFileName());
                var ob = Ocean.SaveState(); var cb = Climate.SaveState();
                using (var w = new System.IO.BinaryWriter(System.IO.File.Create(path + ".tmp")))
                {
                    w.Write("PTD1".ToCharArray()); w.Write(StartKey());
                    w.Write(ob.Length); w.Write(ob); w.Write(cb.Length); w.Write(cb);
                }
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(path + ".tmp", path);
            }
            catch (Exception) { }
        }

        /// <summary>Prepara a partida sem thread (ferramentas do editor) e a salva em saveDir.</summary>
        public void PrepareBlocking(string saveDir)
        {
            _running = true;
            _resetRequested = false;   // sem a thread ninguém zera isto, e o aquecimento do clima seria pulado
            Reset();
            if (LoadedStartFrom == null) SaveStart(saveDir);
            else if (!string.IsNullOrEmpty(saveDir) && System.IO.Path.GetDirectoryName(LoadedStartFrom) != System.IO.Path.GetFullPath(saveDir))
                SaveStart(saveDir);
            _running = false;
        }

        void Reset()
        {
            Status = Loc.T("status.preparando");
            LoadedStartFrom = null;
            Ocean.Setup(Planet.OceanTerrain);
            Climate.LoadSurface(Planet.ClimateTerrain);
            Climate.ResetTemperature();
            ResetKey = StartKey();
            if (TryLoadStart()) { SampleOcean(); Status = ""; return; }   // início rápido: partida já calculada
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
                if (s % 2000 == 0) Status = Loc.T("status.equilibrando_clima", 100 * s / steps);
                StepAll(!loaded);
            }
            // guarda a partida pronta para os próximos inícios (se não foi interrompida)
            if (!_resetRequested && _running) SaveStart(CacheDir);
            Status = "";
        }

        bool SpinupOceanOrLoadCache() =>
            EquilibrateOcean(Ocean, Climate, _climateToOceanVertex, CacheDir, OceanSpinupYears, p => Status = Loc.T("status.equilibrando_oceano", p), () => _resetRequested || !_running, OceanSpinupStepHours);

        /// <summary>
        /// Sem estado pronto para esta configuração (planeta novo ou editado), oceano e clima giram
        /// juntos alguns anos até equilibrar (a densidade da água depende da temperatura), e o
        /// oceano fica guardado no PC para a próxima vez. Devolve false se foi cancelado.
        /// </summary>
        public static bool EquilibrateOcean(OceanModel ocean, ClimateModel climate, int[] climateToOceanVertex, string cacheDir, int years,
                                            Action<int> progress = null, Func<bool> cancel = null, int oceanStepHours = 0)
        {
            int k = oceanStepHours > 0 ? oceanStepHours : DefaultOceanSpinupStepHours();   // 0 = o padrão do jogo
            string path = null;
            if (!string.IsNullOrEmpty(cacheDir))
            {
                string passo = k != 1 ? $"_passo{k}h" : "";
                path = System.IO.Path.Combine(cacheDir, $"oceano_{ocean.StateKey():x8}_{climate.ParamKey():x8}_{years}anos{passo}.bytes");   // clima e anos de equilíbrio no nome
                try { if (System.IO.File.Exists(path) && ocean.LoadState(System.IO.File.ReadAllBytes(path))) return true; }
                catch (Exception) { }
            }
            int steps = (int)(years * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            for (int s = 0; s < steps; s++)
            {
                if (cancel != null && cancel()) return false;
                if (s % 2000 == 0) progress?.Invoke(100 * s / steps);
                if (s % k == 0)
                {
                    // o oceano anda k horas de uma vez (o clima segue de hora em hora)
                    double doy = climate.DayOfYear;
                    double lag = doy - 25.0; if (lag < 0) lag += ClimateModel.DaysPerYear;
                    climate.SunPosition(lag, out double dec, out _);
                    ocean.Step((float)(dec * 180.0 / Math.PI), doy, k * OceanModel.StepSeconds);
                    SampleOcean(ocean, climate, climateToOceanVertex);
                }
                climate.Step();
                SimParallel.Pace();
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
            SimParallel.Pace();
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
                // subida de Ekman: média das células do oceano em volta desse vértice
                float w = 0f, d = 0f; int n = 0;
                for (int k = 0; k < 4; k++)
                {
                    int oc = ocean.Grid.VCells[4 * v + k];
                    if (oc < 0 || !ocean.Ocean[oc]) continue;
                    w += ocean.EkmanW[oc]; d += ocean.ThermoclineDepth(oc); n++;
                }
                climate.Upwelling[c] = n > 0 ? w / n : 0f;
                climate.ThermoclineDepth[c] = n > 0 ? d / n : 400f;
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
            Array.Copy(Climate.IceH, b.IceH, b.IceH.Length); Array.Copy(Climate.Ice0, b.Ice0, b.Ice0.Length); Array.Copy(Climate.IceSmbYear, b.IceSmb, b.IceSmb.Length);
            Array.Copy(Climate.IceCover, b.IceCover, b.IceCover.Length);
            double v0 = Climate.IceVolume0();
            b.IceVolumeFrac = v0 > 0 ? (float)(Climate.IceVolume() / v0) : 1f;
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
