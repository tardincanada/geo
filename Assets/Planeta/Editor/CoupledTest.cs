using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Teste do acoplamento atmosfera + clima de superfície + oceano, tudo na thread do editor,
    /// hora a hora (sem o atraso da versão do jogo). Precisa da GPU: batchmode SEM -nographics.
    ///   Unity.exe -batchmode -projectPath ... -executeMethod Planeta.CoupledTest.Run -logFile log.txt   (SEM -quit: sai sozinho)
    /// Roda dentro do modo Play numa cena vazia, um dia simulado por quadro: a placa só recicla a memória
    /// temporária dos despachos no fim de cada quadro (num laço sem quadros ela acabava em ~2 anos).
    /// PLANETA_COUPLED_YEARS: anos acoplados (padrão 2). PLANETA_COUPLED_SPINUP_DAYS: dias da atmosfera
    /// sozinha sobre o mar do clima antes de acoplar (padrão 60).
    /// Parte do mesmo equilíbrio do oceano que o jogo usa (cache) e do clima antigo ajustado 4 anos.
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    public static class CoupledTest
    {
        const string Key = "Planeta.CoupledTest";
        static IEnumerator<int> _co;

        static CoupledTest()
        {
            if (UnityEditor.SessionState.GetBool(Key, false)) UnityEditor.EditorApplication.update += Tick;
        }

        public static void Run()
        {
            UnityEditor.SessionState.SetBool(Key, true);
            Environment.SetEnvironmentVariable("PLANETA_NO_BOOT", "1");   // o jogo não sobe junto no modo Play
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.DefaultGameObjects);
            UnityEditor.EditorApplication.update += Tick;
            UnityEditor.EditorApplication.EnterPlaymode();
        }

        static void Tick()
        {
            if (!UnityEditor.EditorApplication.isPlaying) return;
            try
            {
                _co ??= RunInner();
                if (!_co.MoveNext()) Finish(0);
            }
            catch (Exception e) { Log("ERRO: " + e); Finish(1); }
        }

        static void Finish(int code)
        {
            UnityEditor.SessionState.SetBool(Key, false);
            UnityEditor.EditorApplication.update -= Tick;
            try { _co?.Dispose(); } catch (Exception) { }
            _co = null;
            UnityEditor.EditorApplication.ExitPlaymode();
            UnityEditor.EditorApplication.Exit(code);
        }

        static float Env(string name, float def) =>
            float.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        static IEnumerator<int> RunInner()
        {
            Log($"GPU: {SystemInfo.graphicsDeviceName}, compute: {SystemInfo.supportsComputeShaders}");
            if (!AtmosphereModel.Supported) { Log("sem compute shaders (rodou com -nographics?)"); yield break; }
            int years = Mathf.Max(1, Mathf.RoundToInt(Env("PLANETA_COUPLED_YEARS", 2f)));
            float spinDays = Env("PLANETA_COUPLED_SPINUP_DAYS", 60f);

            var earth = PlanetData.LoadEarth();
            var grids = PlanetGrids.Earth(earth);
            var climate = new ClimateModel(grids.ClimateGrid, grids.ClimateTerrain);
            var ocean = new OceanModel(grids.OceanGrid, grids.OceanTerrain);
            ocean.SetObservedWind(NoaaField.Load("noaa_taux"), NoaaField.Load("noaa_tauy"));
            ocean.SetHighResElevation(grids.HiResSurface, grids.HiW, grids.HiH);
            ocean.SetSaltData(NoaaField.Load("noaa_evap"), NoaaField.Load("noaa_precip"), NoaaField.Load("noaa_woa_salt"));
            SimulationRunner.CoupleOceanToClimate(ocean, climate, grids);
            climate.OceanDiffusion = Env("PLANETA_OCEAN_DIFF", climate.OceanDiffusion);
            var map = SimulationRunner.ClimateToOceanVertex(grids);

            // 1) ponto de partida igual ao do jogo sem atmosfera
            var sw = Stopwatch.StartNew();
            string cache = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
            SimulationRunner.EquilibrateOcean(ocean, climate, map, cache, 10, p => Log($"  equilibrando o oceano {p}%"));
            climate.ResetTemperature();
            SimulationRunner.SampleOcean(ocean, climate, map);
            int warm = (int)(SimulationController.DefaultSpinupYears * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            for (int s = 0; s < warm; s++) climate.Step();
            climate.UpdateDiagnostics();
            Log($"partida (sem atmosfera): T global {climate.GlobalMean(climate.SurfaceT):0.0} C, AMOC {AmocNow(ocean):0.0} Sv, {sw.Elapsed.TotalSeconds:0} s");

            // mudanças do clima só para o modo com atmosfera (depois da partida, que fica igual à do jogo)
            climate.UpwellTAtm = Env("PLANETA_UPWELL_T", climate.UpwellTAtm);
            climate.UpwellFactor = Env("PLANETA_UPWELL_FACTOR", climate.UpwellFactor);
            climate.OceanHeatFactor = Env("PLANETA_OCEAN_HEAT_FACTOR", climate.OceanHeatFactor);
            climate.ChannelBlock = Env("PLANETA_CHANNEL_BLOCK", climate.ChannelBlock);
            climate.IceDiffBlock = Env("PLANETA_ICE_DIFF_BLOCK", climate.IceDiffBlock);
            climate.IceAdvBlock = Env("PLANETA_ICE_ADV_BLOCK", climate.IceAdvBlock);
            climate.ChannelWidenDeg = Env("PLANETA_CHANNEL_WIDEN", climate.ChannelWidenDeg);
            climate.ChannelTaperDeg = Env("PLANETA_CHANNEL_TAPER", climate.ChannelTaperDeg);
            climate.BasinSillM = Env("PLANETA_BASIN_SILL", climate.BasinSillM);
            climate.PolarSinkS = Env("PLANETA_SINK_S", climate.PolarSinkS); climate.PolarSinkN = Env("PLANETA_SINK_N", climate.PolarSinkN);
            climate.PolarSinkSLat0 = Env("PLANETA_SINK_S_LAT0", climate.PolarSinkSLat0); climate.PolarSinkSLat1 = Env("PLANETA_SINK_S_LAT1", climate.PolarSinkSLat1);
            climate.PolarSinkNLat0 = Env("PLANETA_SINK_N_LAT0", climate.PolarSinkNLat0); climate.PolarSinkNLat1 = Env("PLANETA_SINK_N_LAT1", climate.PolarSinkNLat1);
            if (Environment.GetEnvironmentVariable("PLANETA_MLD") == "1") climate.SeasonalMixedLayer = true;
            if (Environment.GetEnvironmentVariable("PLANETA_ADV_CONS") == "1") climate.ConservativeAdvection = true;
            climate.MldMinFrac = Env("PLANETA_MLD_MIN", climate.MldMinFrac);
            climate.UpdateChannels();
            climate.ResetBasins();
            Log($"bacias fundas: {climate.BasinReport()}");
            foreach (var gp in new (string n, float lat, float lon)[] { ("Houston", 29.8f, -95.4f), ("Nova Orleans", 30.0f, -90.1f), ("Tampa", 28.0f, -82.5f) })
            {
                int gc = grids.ClimateGrid.LocateLatLon(gp.lat, gp.lon, out _, out _);
                Log($"célula de {gp.n}: {gc} centro ({grids.ClimateGrid.Lat[gc]:0.0},{grids.ClimateGrid.Lon[gc]:0.0}), mar {grids.ClimateTerrain.IsOcean(gc)} (fração {grids.ClimateTerrain.SeaFrac[gc]:0.00}), " +
                    $"altitude {grids.ClimateTerrain.Surface(gc):0} m, gelo {grids.ClimateTerrain.Ice[gc]:0}, fundo {grids.ClimateTerrain.Bed[gc]:0} m");
            }
            Log($"canal circumpolar (latitudes): {climate.ChannelBands()}, bloqueio {climate.ChannelBlock}; difusão sob o gelo bloqueada {climate.IceDiffBlock}, correntes sob o gelo bloqueadas {climate.IceAdvBlock}");
            climate.Budget = new double[4 * climate.Count];
            Log($"clima com atmosfera: difusão do mar {climate.OceanDiffusion}, água que sobe {climate.UpwellTAtm} °C x{climate.UpwellFactor}, correntes x{climate.OceanHeatFactor}");

            // 2) atmosfera sozinha sobre o mar do clima, para sair do repouso
            using var coupler = new AtmosphereCoupler(new AtmosphereModel(grids.ClimateGrid, grids.ClimateTerrain));
            var atm = coupler.Atm;
            atm.OmegaRadS = ocean.OmegaRadS; atm.RadiusM = ocean.RadiusM;
            atm.ConvCloud = Env("PLANETA_ATMOS_CONVCLOUD", atm.ConvCloud);
            atm.BmTau = Env("PLANETA_ATMOS_BMTAU", atm.BmTau);
            atm.Visc = Env("PLANETA_ATMOS_VISC", atm.Visc);
            atm.Visc4 = Env("PLANETA_ATMOS_VISC4", atm.Visc4);
            atm.SpongePerDay = Env("PLANETA_ATMOS_SPONGE", atm.SpongePerDay);
            atm.DragScale = Env("PLANETA_ATMOS_DRAG", atm.DragScale);
            atm.SeaZ0 = Env("PLANETA_ATMOS_SEAZ0", atm.SeaZ0);
            atm.PblHeat = Env("PLANETA_ATMOS_PBLHEAT", atm.PblHeat);
            atm.BmEntrain = Env("PLANETA_ATMOS_BMENTRAIN", atm.BmEntrain);
            atm.BmTopPure = Env("PLANETA_ATMOS_BMTOPPURE", atm.BmTopPure);
            atm.BmOffFree = Env("PLANETA_ATMOS_BMOFFFREE", atm.BmOffFree);
            atm.ReEvap = Env("PLANETA_ATMOS_REEVAP", atm.ReEvap);
            atm.WinFrac = Env("PLANETA_ATMOS_WIN", atm.WinFrac);
            atm.WinKappa = Env("PLANETA_ATMOS_WINKAPPA", atm.WinKappa);
            atm.StrFrac = Env("PLANETA_ATMOS_STRFRAC", atm.StrFrac);
            atm.StrKappa = Env("PLANETA_ATMOS_STRKAPPA", atm.StrKappa);
            atm.StrPresN = Env("PLANETA_ATMOS_STRPRES", atm.StrPresN);
            atm.QAdvV = Env("PLANETA_ATMOS_QADVV", atm.QAdvV);
            atm.DryPresN = Env("PLANETA_ATMOS_DRYPRES", atm.DryPresN);
            atm.SeaHeatLogN = Env("PLANETA_ATMOS_SEAHEATLOG", atm.SeaHeatLogN);
            atm.BmSrcDry = Env("PLANETA_ATMOS_BMSRCDRY", atm.BmSrcDry);
            atm.LtsRainMax = Env("PLANETA_ATMOS_LTSRAIN", atm.LtsRainMax);
            atm.LtsEis = Env("PLANETA_ATMOS_LTSEIS", atm.LtsEis);
            atm.CaoCloud = Env("PLANETA_ATMOS_CAOCLOUD", atm.CaoCloud);
            atm.CloudDepth = Env("PLANETA_ATMOS_CLOUDDEPTH", atm.CloudDepth);
            atm.ConvAlb = Env("PLANETA_ATMOS_CONVALB", atm.ConvAlb);
            atm.IceAlb = Env("PLANETA_ATMOS_ICEALB", atm.IceAlb);
            atm.CloudMuK = Env("PLANETA_ATMOS_CLOUDMU", atm.CloudMuK);
            atm.BmRh = Env("PLANETA_ATMOS_BMRH", atm.BmRh);
            atm.VapPresN = Env("PLANETA_ATMOS_VAPPRES", atm.VapPresN);
            atm.KappaVap = Env("PLANETA_ATMOS_KVAP", atm.KappaVap);
            atm.Diurnal = Environment.GetEnvironmentVariable("PLANETA_ATMOS_DIURNAL") == "1";
            atm.CloudCold = Env("PLANETA_ATMOS_CLOUDCOLD", atm.CloudCold); atm.CloudColdTau = Env("PLANETA_ATMOS_CLOUDCOLDTAU", atm.CloudColdTau);
            atm.CloudWater = Env("PLANETA_ATMOS_CLOUDWATER", atm.CloudWater); atm.CwReLiq = Env("PLANETA_ATMOS_CWRELIQ", atm.CwReLiq); atm.CwReIce = Env("PLANETA_ATMOS_CWREICE", atm.CwReIce);
            atm.CwKLw = Env("PLANETA_ATMOS_CWKLW", atm.CwKLw); atm.CwAutoC0 = Env("PLANETA_ATMOS_CWC0", atm.CwAutoC0); atm.CwQcrit = Env("PLANETA_ATMOS_CWQCRIT", atm.CwQcrit); atm.CwInhom = Env("PLANETA_ATMOS_CWINHOM", atm.CwInhom); atm.CwAreaPow = Env("PLANETA_ATMOS_CWAREAPOW", atm.CwAreaPow); atm.CwIceFall = Env("PLANETA_ATMOS_CWICEFALL", atm.CwIceFall); atm.CwDetrain = Env("PLANETA_ATMOS_CWDETRAIN", atm.CwDetrain); atm.SwMultiRef = Env("PLANETA_ATMOS_SWMULTIREF", atm.SwMultiRef); atm.DissHeat = Env("PLANETA_ATMOS_DISSHEAT", atm.DissHeat);
            atm.IceSat = Env("PLANETA_ATMOS_ICESAT", atm.IceSat); atm.IceSatSpan = Env("PLANETA_ATMOS_ICESATSPAN", atm.IceSatSpan);
            atm.BlockScale = Env("PLANETA_ATMOS_BLOCK", atm.BlockScale);
            atm.CloudAlb = Env("PLANETA_ATMOS_CLOUDALB", atm.CloudAlb); atm.RhCloud = Env("PLANETA_ATMOS_RHCLOUD", atm.RhCloud); atm.RhCloudHigh = Env("PLANETA_ATMOS_RHCLOUDHIGH", atm.RhCloudHigh);
            atm.LtsCloud = Env("PLANETA_ATMOS_LTS", atm.LtsCloud); atm.FreezeDryQ = Env("PLANETA_ATMOS_FREEZEDRY", atm.FreezeDryQ); atm.AbsSwDry = Env("PLANETA_ATMOS_ABSDRY", atm.AbsSwDry); atm.AbsSwVap = Env("PLANETA_ATMOS_ABSVAP", atm.AbsSwVap);
            atm.OroScale = Env("PLANETA_ATMOS_ORO", atm.OroScale); atm.OroLift = Env("PLANETA_ATMOS_OROLIFT", atm.OroLift);
            atm.StableK = Env("PLANETA_ATMOS_STABLEK", atm.StableK);
            atm.StableMin = Env("PLANETA_ATMOS_STABLEMIN", atm.StableMin);
            atm.TauDry = Env("PLANETA_ATMOS_TAUDRY", atm.TauDry);
            Log($"atmosfera: viscosidade {atm.Visc} m²/s, hiperviscosidade {atm.Visc4} m⁴/s, esponja {atm.SpongePerDay}/dia, arrasto do vento x{atm.DragScale}");
            Log($"atmosfera: convecção Betts-Miller {atm.BmTau} s, nuvens de convecção x{atm.ConvCloud}");
            Log($"correção assumida do oceano (água funda): sul {climate.PolarSinkS} W/m² em {climate.PolarSinkSLat0}-{climate.PolarSinkSLat1}S, norte {climate.PolarSinkN} W/m² em {climate.PolarSinkNLat0}-{climate.PolarSinkNLat1}N");
            Log($"nuvens: albedo {atm.CloudAlb}, UR baixas {atm.RhCloud} altas {atm.RhCloudHigh}, freeze-dry {atm.FreezeDryQ}, nuvem fria {atm.CloudCold} (Beer τ0 {atm.CloudColdTau}), água de nuvem {atm.CloudWater} (raio {atm.CwReLiq}/{atm.CwReIce} µm, kIV {atm.CwKLw}, chuva c0 {atm.CwAutoC0} qcrit {atm.CwQcrit}, desigual {atm.CwInhom}, área^{atm.CwAreaPow}, gelo cai x{atm.CwIceFall} (Heymsfield-Donner), bigorna {atm.CwDetrain}), reflexões múltiplas chão-nuvem {atm.SwMultiRef}, calor da dissipação {atm.DissHeat}, sol absorvido no ar {atm.AbsSwDry}/{atm.AbsSwVap}, estratos EIS {atm.LtsEis}, ar frio sobre mar {atm.CaoCloud}, estratos {atm.LtsCloud}, absorção do sol {atm.AbsSwDry}/{atm.AbsSwVap}, montanhas {atm.BlockScale}");
            atm.Setup();
            if (Environment.GetEnvironmentVariable("PLANETA_ATMOS_VEG") == "1")
            {
                bool okVeg = Vegetation.StartObserved(atm);
                atm.VegetationDynamic = Environment.GetEnvironmentVariable("PLANETA_ATMOS_VEGDYN") == "1";
                atm.VegYears = Env("PLANETA_ATMOS_VEGYEARS", atm.VegYears);
                Log($"vegetação: {(okVeg ? "real (NOAA)" : "SEM ARQUIVO")}, {(atm.VegetationDynamic ? $"segue o clima (floresta {atm.VegYears} anos, campo {atm.VegGrassYears}, perda {atm.VegLossYears})" : "parada")}");
            }
            var sstK = new float[atm.NC];
            AtmosphereCoupler.SeaTemperatureFromClimate(climate, sstK);
            atm.SetSeaTemperature(sstK); atm.SetSeaIce(climate.IceThick);
            atm.ResetRest();
            atm.Day = climate.Day - spinDays;
            sw.Restart();
            atm.Advance(Mathf.RoundToInt(spinDays * 86400f / atm.StepSeconds));
            atm.TakeCouplingAverages();   // descarta as médias do aquecimento
            atm.ReadBack();
            double mass0 = atm.TotalMass();
            Log($"difusão de calor no oceano {climate.OceanDiffusion} W/m²/K (esfera unitária), calor das correntes x{climate.OceanHeatFactor}");
            yield return 0;
            Log($"atmosfera aquecida {spinDays} dias sobre o mar do clima em {sw.Elapsed.TotalSeconds:0.0} s; dia {atm.Day:0.0} (clima {climate.Day:0.0})");

            // 3) acoplado, hora a hora
            var cities = new (string name, float lat, float lon, float jan, float jul)[]
            {
                ("Reykjavik", 64.1f, -21.9f, -0.5f, 11.5f), ("Bergen", 60.4f, 5.3f, 1.5f, 15f), ("Londres", 51.5f, -0.1f, 5.5f, 19f),
                ("Moscou", 55.8f, 37.6f, -6.5f, 19f), ("Yakutsk", 62.0f, 129.7f, -38f, 19.5f), ("Winnipeg", 49.9f, -97.1f, -16f, 20f), ("Moosonee", 51.3f, -80.6f, -20f, 15.5f), ("Houston", 29.8f, -95.4f, 12f, 29f), ("Nova Orleans", 30.0f, -90.1f, 11.5f, 28f), ("Jacarta", -6.2f, 106.8f, 26.5f, 27.5f), ("Singapura", 1.3f, 103.8f, 26.5f, 27.5f), ("Kinshasa", -4.3f, 15.3f, 26.5f, 23f), ("Thunder Bay", 48.4f, -89.2f, -14.5f, 17.5f), ("Fairbanks", 64.8f, -147.7f, -22f, 17f),
                ("Goose Bay", 53.3f, -60.4f, -17f, 16f), ("Vancouver", 49.3f, -123.1f, 4f, 18f), ("Cairo", 30.0f, 31.2f, 14f, 28f),
                ("Manaus", -3.1f, -60.0f, 26.5f, 27f), ("Sydney", -33.9f, 151.2f, 23f, 13f), ("Cid. do Cabo", -33.9f, 18.4f, 21.5f, 12.5f),
            };
            int spH = coupler.StepsPerHour;
            int hoursPerYear = (int)(ClimateModel.DaysPerYear * 24.0);
            var swA = new Stopwatch(); var swO = new Stopwatch(); var swC = new Stopwatch();
            const int nb = 18;
            // observações (NOAA) nas células do clima, por mês: ar sobre a terra reduzido ao nível do mar, mar, gelo
            var cg = grids.ClimateGrid;
            Func<int, bool> isLand = c => atm.SurfaceKind[c] > 0.5f, isSea = c => atm.SurfaceKind[c] < 0.5f;
            var obsPrecip = NoaaField.Load("noaa_precip");
            var oLand = ObsGrid.Load("obs_t2m_terra"); var oSst = ObsGrid.Load("noaa_sst"); var oIce = ObsGrid.Load("obs_gelo");
            float[][] obsLand = null, obsSst = null, obsIce = null;
            if (oLand != null) { obsLand = new float[12][]; for (int m = 0; m < 12; m++) obsLand[m] = ObsClimatology.Bin(cg, oLand, m, isLand); }
            if (oSst != null) { obsSst = new float[12][]; for (int m = 0; m < 12; m++) obsSst[m] = ObsClimatology.Bin(cg, oSst, m, isSea); }
            if (oIce != null) { obsIce = new float[12][]; for (int m = 0; m < 12; m++) obsIce[m] = ObsClimatology.Bin(cg, oIce, m, isSea); }
            Log($"observações: ar sobre a terra {(obsLand != null ? "sim" : "NÃO")}, mar {(obsSst != null ? "sim" : "NÃO")}, gelo {(obsIce != null ? "sim" : "NÃO")}");
            var modM = new double[12][]; var modIce = new double[12][]; var modN = new int[12];
            for (int m = 0; m < 12; m++) { modM[m] = new double[atm.NC]; modIce[m] = new double[atm.NC]; }
            // energia da atmosfera (J/m², média do globo): soma de (cp·T + Lv·q)·ps·Δσ/g, sem a cinética
            double AtmEnergy()
            {
                atm.ReadBack();
                var gaE = grids.ClimateGrid; double eSumE = 0, aSumE = 0; float kapE = atm.Rd / atm.Cp;
                for (int cE = 0; cE < atm.NC; cE++)
                {
                    double psE = atm.Ps[cE], colE = 0;
                    for (int kE = 0; kE < AtmosphereModel.Layers; kE++)
                    {
                        double thE = atm.PT[kE * atm.NC + cE] / psE, qE = atm.PQ[kE * atm.NC + cE] / psE;
                        double tE = thE * Math.Pow(AtmosphereModel.SigmaMid(kE) * psE / atm.P0, kapE);
                        colE += (atm.Cp * tE + atm.Lv * qE) * psE * AtmosphereModel.DSigmaOf(kE) / atm.Gravity;
                    }
                    eSumE += colE * gaE.Area[cE]; aSumE += gaE.Area[cE];
                }
                return eSumE / aSumE;
            }
            double eAtm0 = AtmEnergy();
            for (int yr = 0; yr < years; yr++)
            {
                for (int m = 0; m < 12; m++) { Array.Clear(modM[m], 0, atm.NC); Array.Clear(modIce[m], 0, atm.NC); modN[m] = 0; }
                var janSum = new double[cities.Length]; var julSum = new double[cities.Length]; int janN = 0, julN = 0;
                var tauE = new double[nb]; var tauA = new double[nb];
                var u835 = new double[nb]; var u835N = new double[nb];   // vento leste perto do chão (sigma 0,835), a cada 5 dias
                var prJJA = new double[atm.NC]; var prDJF = new double[atm.NC]; int nJJA = 0, nDJF = 0;
                var gulf = new (string n, float lat, float lon)[] { ("Houston", 29.8f, -95.4f), ("Nova Orleans", 30.0f, -90.1f), ("Tampa", 28.0f, -82.5f), ("Monterrey", 25.7f, -100.3f) };
                // vento de baixo no inverno (dez-fev): planícies e costa do Golfo; de onde vem o frio
                var wpt = new (string n, float lat, float lon)[] { ("Planícies 35N 95W", 35f, -95f), ("Costa 30N 92W", 30f, -92f) };
                var wNorth = new int[wpt.Length]; var wSouth = new int[wpt.Length]; var wDays = new int[wpt.Length];
                var wMeanN = new double[wpt.Length]; var wStrN = new double[wpt.Length]; var wTN = new double[wpt.Length]; var wTS = new double[wpt.Length];
                var wUpT = new double[wpt.Length];   // ar nas planícies do Canadá (50N 97W) nos dias de vento norte
                var wQS = new double[wpt.Length];    // vapor na coluna nos dias de vento sul
                var wFlx = new double[wpt.Length];   // fluxo líquido para a superfície nos dias de vento norte (negativo: o chão aquece o ar)
                // pressão ao nível do mar média de dez-fev (hPa): alta das Bermudas, Golfo, planícies, alta do Canadá
                var slpP = new (string n, float lat, float lon, float real)[] { ("Bermudas 32N 65W", 32f, -65f, 1020f), ("Golfo 25N 90W", 25f, -90f, 1018f),
                    ("Planícies 35N 95W", 35f, -95f, 1019f), ("Canadá 55N 105W", 55f, -105f, 1023f), ("Aleutas 52N 175W", 52f, -175f, 1000f), ("Islândia 64N 22W", 64f, -22f, 1000f) };
                var slpSum = new double[slpP.Length]; int slpN = 0;
                var gulfSnow = new int[gulf.Length]; var gulfMin = new float[gulf.Length]; for (int k = 0; k < gulf.Length; k++) gulfMin[k] = 99f;
                double heat = 0, heatIce = 0, prec = 0, evap = 0, area = 0, oceanArea = 0, iceArea = 0, n = 0;
                double toaIn = 0, toaRefl = 0, toaOlr = 0, landTs = 0, landA = 0;
                double sfcOpen = 0, sfcIce = 0, sfcLand = 0;
                double eToa = 0, eOpen = 0, eIce = 0, eLand = 0, eHeat = 0, eArea = 0;   // as mesmas somas a cada 3 h (o resto é amostrado só às 12 UTC, o que enviesa o ciclo diário)   // fluxo líquido para a superfície visto pela atmosfera (W/m² × área)
                var bandTs = new double[nb]; var bandIce = new double[nb]; var bandA = new double[nb]; var bandOA = new double[nb]; var bandHeat = new double[nb];
                // balanço de calor do mar por estação: a cada dia, o que o Budget somou entra em DJF ou JJA
                double[] budPrev = climate.Budget != null ? (double[])climate.Budget.Clone() : null;
                var budDJF = budPrev != null ? new double[budPrev.Length] : null; var budJJA = budPrev != null ? new double[budPrev.Length] : null;
                double secDJF = 0, secJJA = 0;
                for (int h = 0; h < hoursPerYear; h++)
                {
                    swA.Start();
                    AtmosphereCoupler.SeaTemperatureFromClimate(climate, sstK);
                    atm.SetSeaTemperature(sstK); atm.SetSeaIce(climate.IceThick);
                    atm.Advance(spH);
                    var d = coupler.TakeNow();
                    swA.Stop();
                    if (d == null) throw new Exception("a atmosfera não devolveu fluxos");
                    coupler.Apply(d, climate, ocean);
                    if (h % 3 == 0)
                    {
                        atm.ReadSurface();
                        var ge = grids.ClimateGrid;
                        for (int c = 0; c < atm.NC; c++)
                        {
                            double a = ge.Area[c];
                            eToa += (atm.InsolationTop[c] - atm.SfcDiag2[c].w - atm.SfcDiag[c].y) * a; eArea += a;
                            float sN = atm.SfcDiag2[c].z;
                            if (atm.SurfaceKind[c] < 0.5f) { if (climate.T[c] <= -1.8f) eIce += sN * a; else eOpen += sN * a; eHeat += d.Heat[c] * a; }
                            else eLand += sN * a;
                        }
                    }
                    {
                        int mo0 = Month(climate.DayOfYear);
                        if (mo0 >= 5 && mo0 <= 7) { for (int c = 0; c < atm.NC; c++) prJJA[c] += d.Precip[c]; nJJA++; }
                        else if (mo0 == 11 || mo0 <= 1) { for (int c = 0; c < atm.NC; c++) prDJF[c] += d.Precip[c]; nDJF++; }
                    }

                    double doy = climate.DayOfYear - 25.0; if (doy < 0) doy += ClimateModel.DaysPerYear;
                    climate.SunPosition(doy, out double dec, out _);
                    swO.Start(); ocean.Step((float)(dec * 180.0 / Math.PI), climate.DayOfYear); swO.Stop();
                    SimulationRunner.SampleOcean(ocean, climate, map);
                    swC.Start(); climate.Step(); swC.Stop();

                    if (budPrev != null && h % 24 == 23)
                    {
                        int moB = Month(climate.DayOfYear);
                        double[] tgt = (moB >= 5 && moB <= 7) ? budJJA : (moB == 11 || moB <= 1) ? budDJF : null;
                        if (tgt != null) { if (tgt == budJJA) secJJA += 86400; else secDJF += 86400; }
                        for (int i = 0; i < budPrev.Length; i++)
                        {
                            double v = climate.Budget[i];
                            if (tgt != null) tgt[i] += v - budPrev[i];
                            budPrev[i] = v;
                        }
                    }
                    if (h % 24 == 12)
                    {
                        double dd = climate.DayOfYear;
                        bool jan = dd < 31, jul = dd >= 181 && dd < 212;
                        if (jan || jul)
                        {
                            climate.UpdateDiagnostics();
                            for (int k = 0; k < cities.Length; k++)
                            {
                                float v = climate.At(climate.SurfaceT, cities[k].lat, cities[k].lon);
                                if (jan) janSum[k] += v; else julSum[k] += v;
                            }
                            if (jan) janN++; else julN++;
                        }
                        // neve no chão e mínima perto do Golfo do México (nov a mai)
                        if (dd < 151 || dd >= 304)
                        {
                            atm.ReadLand();
                            for (int k = 0; k < gulf.Length; k++)
                            {
                                int gc = cg.LocateLatLon(gulf[k].lat, gulf[k].lon, out _, out _);
                                if (atm.Land[gc].y > 1f) gulfSnow[k]++;
                                gulfMin[k] = Mathf.Min(gulfMin[k], climate.SurfaceT[gc]);
                            }
                        }
                        if (dd < 59 || dd >= 334)
                        {
                            atm.ReadBack();
                            for (int k = 0; k < slpP.Length; k++)
                            {
                                int sc = cg.LocateLatLon(slpP[k].lat, slpP[k].lon, out _, out _);
                                float z = atm.SurfaceElevM[sc], tv = atm.SfcDiag[sc].w + 0.00325f * z;
                                slpSum[k] += atm.Ps[sc] * Math.Exp(9.81 * z / (287.0 * tv)) / 100.0;
                            }
                            slpN++;
                            int kb = AtmosphereModel.Layers - 1;
                            int up = cg.LocateLatLon(50f, -97f, out _, out _);
                            for (int k = 0; k < wpt.Length; k++)
                            {
                                int wc = cg.LocateLatLon(wpt[k].lat, wpt[k].lon, out _, out _);
                                float ve = 0, vn = 0;
                                for (int q = 0; q < 4; q++) { atm.WindEN(kb, cg.CellVert[4 * wc + q], out float e1, out float n1); ve += e1 / 4; vn += n1 / 4; }
                                wDays[k]++; wMeanN[k] += vn;
                                if (vn < -3f) { wNorth[k]++; wStrN[k] += vn; wTN[k] += climate.SurfaceT[wc]; wUpT[k] += climate.SurfaceT[up]; wFlx[k] += atm.SfcDiag2[wc].z; }
                                else if (vn > 3f) { wSouth[k]++; wTS[k] += climate.SurfaceT[wc]; wQS[k] += atm.SfcDiag3[wc].w; }
                            }
                        }
                        // médias diárias de fluxos e tensão do vento no mar
                        var g = grids.ClimateGrid;
                        atm.ReadSurface();
                        climate.UpdateDiagnostics();
                        {
                            int mo = Month(climate.DayOfYear);
                            for (int c = 0; c < atm.NC; c++) { modM[mo][c] += climate.T[c]; modIce[mo][c] += climate.T[c] <= -1.8f ? 1 : 0; }
                            modN[mo]++;
                        }
                        for (int c = 0; c < atm.NC; c++)
                        {
                            float a = (float)g.Area[c];
                            prec += d.Precip[c] * a; evap += d.Evap[c] * a; area += a;
                            toaIn += atm.InsolationTop[c] * a; toaRefl += atm.SfcDiag2[c].w * a; toaOlr += atm.SfcDiag[c].y * a;
                            float sNet = atm.SfcDiag2[c].z;
                            int b = Band(g.Lat[c]);
                            bandTs[b] += climate.SurfaceT[c] * a; bandA[b] += a;
                            if (atm.SurfaceKind[c] < 0.5f)
                            {
                                bool ice = climate.T[c] <= -1.8f;
                                if (ice) { heatIce += d.Heat[c] * a; iceArea += a; bandIce[b] += a; sfcIce += sNet * a; }
                                else { heat += d.Heat[c] * a; oceanArea += a; bandHeat[b] += d.Heat[c] * a; sfcOpen += sNet * a; }
                                bandOA[b] += a;
                            }
                            else { landTs += climate.SurfaceT[c] * a; landA += a; sfcLand += sNet * a; }
                        }
                        for (int v = 0; v < atm.NV; v++)
                        {
                            atm.StressAt(d.Stress, g.VX[v], g.VY[v], g.VZ[v], out float e, out _);
                            int b = Band(g.VLat[v]);
                            tauE[b] += e; tauA[b] += 1;
                        }
                        if ((h / 24) % 5 == 0)
                        {
                            atm.ReadBack();
                            for (int v = 0; v < atm.NV; v++)
                            {
                                atm.WindEN(AtmosphereModel.Layers - 2, v, out float ue, out _);
                                int b = Band(g.VLat[v]);
                                u835[b] += ue; u835N[b] += 1;
                            }
                        }
                        n++;
                    }
                    if (h % (24 * 30) == 0 && h > 0)
                        Log($"  ano {yr + 1} dia {h / 24}: T global {climate.GlobalMean(climate.T):0.0} C, {sw.Elapsed.TotalSeconds:0} s");
                    if (h % 24 == 23) yield return 0;   // um dia por quadro
                }
                climate.UpdateDiagnostics(); ocean.UpdateDiagnostics(); atm.ReadBack();
                var cs = new System.Text.StringBuilder("  jan/jul modelo (real):");
                for (int k = 0; k < cities.Length; k++)
                    cs.Append($" {cities[k].name} {janSum[k] / Math.Max(1, janN):0}/{julSum[k] / Math.Max(1, julN):0} ({cities[k].jan:0}/{cities[k].jul:0});");
                Log(cs.ToString());
                var ts = new System.Text.StringBuilder("  tensão do vento leste média por faixa (N/m², 85S..85N):");
                for (int b = 0; b < nb; b++) ts.Append($" {(b * 10 - 85):0}:{tauE[b] / Math.Max(1, tauA[b]):0.000}");
                Log(ts.ToString());
                var us = new System.Text.StringBuilder("  vento leste sigma 0,835 médio por faixa (m/s, 85S..85N):");
                for (int b = 0; b < nb; b++) us.Append($" {(b * 10 - 85):0}:{u835[b] / Math.Max(1, u835N[b]):0.0}");
                Log(us.ToString());
                var zb = new System.Text.StringBuilder("  por faixa (85S..85N) T sup média anual °C / fração de gelo no mar / calor para o mar aberto W/m²:");
                for (int b = 0; b < nb; b++)
                    zb.Append($" {(b * 10 - 85):0}:{bandTs[b] / Math.Max(bandA[b], 1e-12):0.0}/{bandIce[b] / Math.Max(bandOA[b], 1e-12):0.00}/{bandHeat[b] / Math.Max(bandOA[b] - bandIce[b], 1e-12):0}");
                Log(zb.ToString());
                Log($"  balanço: topo {(toaIn - toaRefl - toaOlr) / area:+0.0;-0.0} W/m² (sol {toaIn / area:0}, albedo {toaRefl / Math.Max(toaIn, 1e-9):0.000}, OLR {toaOlr / area:0}); " +
                    $"mar aberto {heat / Math.Max(oceanArea, 1e-12):+0.0;-0.0} W/m² em {oceanArea / Math.Max(oceanArea + iceArea, 1e-12):0.00} do mar, sob gelo {heatIce / Math.Max(iceArea, 1e-12):+0.0;-0.0}; terra T média {landTs / Math.Max(landA, 1e-12):0.0} °C");
                Log($"  fecho de energia (W/m² do globo): topo {(toaIn - toaRefl - toaOlr) / area:+0.00;-0.00}; para a superfície segundo a atmosfera {(sfcOpen + sfcIce + sfcLand) / area:+0.00;-0.00} " +
                    $"(mar aberto {sfcOpen / area:+0.00;-0.00}, gelo {sfcIce / area:+0.00;-0.00}, terra {sfcLand / area:+0.00;-0.00}); atmosfera retém {(toaIn - toaRefl - toaOlr - sfcOpen - sfcIce - sfcLand) / area:+0.00;-0.00}; " +
                    $"mar recebe segundo o oceano {(heat + heatIce) / area:+0.00;-0.00} (aberto {heat / area:+0.00;-0.00}, sob gelo {heatIce / area:+0.00;-0.00}); fração de mar {(oceanArea + iceArea) / area:0.000}");
                Log($"  fecho de energia a cada 3 h (W/m² do globo): topo {eToa / Math.Max(eArea, 1e-12):+0.00;-0.00}; superfície {(eOpen + eIce + eLand) / Math.Max(eArea, 1e-12):+0.00;-0.00} " +
                    $"(mar aberto {eOpen / Math.Max(eArea, 1e-12):+0.00;-0.00}, gelo {eIce / Math.Max(eArea, 1e-12):+0.00;-0.00}, terra {eLand / Math.Max(eArea, 1e-12):+0.00;-0.00}); atmosfera retém {(eToa - eOpen - eIce - eLand) / Math.Max(eArea, 1e-12):+0.00;-0.00}; oceano recebe {eHeat / Math.Max(eArea, 1e-12):+0.00;-0.00}");
                {
                    double eAtm1 = AtmEnergy();
                    Log($"  energia da atmosfera (cp·T + Lv·q): variação no ano {(eAtm1 - eAtm0) / (hoursPerYear * 3600.0):+0.00;-0.00} W/m² do globo (o resto do \"retém\" é perda da própria atmosfera)");
                    eAtm0 = eAtm1;
                }
                Compare(cg, atm, modM, modIce, modN, obsLand, obsSst, obsIce);
                // monções: chuva de jun-ago e dez-fev (mm/dia) em regiões, contra a NOAA (GPCP)
                {
                    var mons = new (string n, float lat, float lon)[] { ("Índia central", 22, 78), ("Bangladesh/Assam", 24, 90), ("Indochina", 15, 102),
                        ("Sul da China", 25, 112), ("Filipinas", 13, 122), ("Sahel", 13, 0), ("Amazônia", -5, -60), ("Golfo do México (costa)", 30, -92), ("Tibete", 33, 88), ("Encosta sul do Himalaia", 27, 86) };
                    var mb = new System.Text.StringBuilder("  chuva mm/dia jun-ago e dez-fev, modelo (NOAA):");
                    foreach (var rg in mons)
                    {
                        double sj = 0, sd = 0, oj = 0, od = 0, ra = 0;
                        for (int c = 0; c < cg.CellCount; c++)
                        {
                            double dlat = cg.Lat[c] - rg.lat, dlon = Mathf.DeltaAngle(rg.lon, cg.Lon[c]) * Math.Cos(rg.lat * Math.PI / 180);
                            if (dlat * dlat + dlon * dlon > 16) continue;
                            double a2 = cg.Area[c];
                            sj += prJJA[c] / Math.Max(1, nJJA) * 86400 * a2; sd += prDJF[c] / Math.Max(1, nDJF) * 86400 * a2;
                            if (obsPrecip != null)
                            {
                                double j = 0, w = 0;
                                for (int m = 5; m <= 7; m++) j += ObsPrecip(obsPrecip, m, cg.Lat[c], cg.Lon[c]);
                                foreach (int m in new[] { 11, 0, 1 }) w += ObsPrecip(obsPrecip, m, cg.Lat[c], cg.Lon[c]);
                                oj += j / 3 * a2; od += w / 3 * a2;
                            }
                            ra += a2;
                        }
                        if (ra > 0) mb.Append($" {rg.n} {sj / ra:0.0}/{sd / ra:0.0} ({oj / ra:0.0}/{od / ra:0.0});");
                    }
                    Log(mb.ToString());
                    var gb = new System.Text.StringBuilder("  Golfo do México nov-mai: dias com neve no chão / mínima diária °C (real: ~0 dias, mínimas de -5 a 0):");
                    for (int k = 0; k < gulf.Length; k++) gb.Append($" {gulf[k].n} {gulfSnow[k]} / {gulfMin[k]:0};");
                    Log(gb.ToString());
                    var wb = new System.Text.StringBuilder("  vento de baixo dez-fev (norte < -3 m/s, sul > +3): ");
                    for (int k = 0; k < wpt.Length; k++)
                    {
                        int dn = Math.Max(1, wNorth[k]), ds = Math.Max(1, wSouth[k]);
                        wb.Append($" {wpt[k].n}: {wDays[k]} dias, vento norte médio {wMeanN[k] / Math.Max(1, wDays[k]):+0.0;-0.0} m/s; " +
                                  $"dias de vento norte {wNorth[k]} (força {wStrN[k] / dn:0.0} m/s, ar {wTN[k] / dn:0.0} °C, no Canadá 50N {wUpT[k] / dn:0.0} °C, fluxo para o chão {wFlx[k] / dn:+0;-0} W/m²); " +
                                  $"dias de vento sul {wSouth[k]} (ar {wTS[k] / ds:0.0} °C, vapor {wQS[k] / ds:0} kg/m²);");
                    }
                    Log(wb.ToString());
                    var sb2 = new System.Text.StringBuilder("  pressão ao nível do mar dez-fev, hPa, modelo (real aproximado):");
                    for (int k = 0; k < slpP.Length; k++) sb2.Append($" {slpP[k].n} {slpSum[k] / Math.Max(1, slpN):0} ({slpP[k].real:0});");
                    Log(sb2.ToString());
                }
                if (climate.Budget != null)
                {
                    // de onde vem o calor da água (W/m², média do ano no mar): global e por faixa
                    double yrSec = hoursPerYear * 3600.0;
                    var bs = new double[nb, 4]; var ba = new double[nb]; var gs = new double[4]; double ga = 0;
                    for (int c = 0; c < cg.CellCount; c++)
                    {
                        if (!isSea(c)) continue;
                        double a = cg.Area[c]; int b = Band(cg.Lat[c]);
                        for (int k = 0; k < 4; k++) { double v = climate.Budget[4 * c + k] / yrSec * a; bs[b, k] += v; gs[k] += v; }
                        ba[b] += a; ga += a;
                    }
                    Log($"  calor da água do mar, média global W/m²: atmosfera {gs[0] / ga:+0.0;-0.0}, difusão {gs[1] / ga:+0.0;-0.0}, correntes {gs[2] / ga:+0.0;-0.0}, água que sobe {gs[3] / ga:+0.0;-0.0}");
                    var bb = new System.Text.StringBuilder("  por faixa atm/difusão/correntes/sobe:");
                    for (int b = 0; b < nb; b++)
                        if (ba[b] > 0) bb.Append($" {(b * 10 - 85):0}:{bs[b, 0] / ba[b]:0}/{bs[b, 1] / ba[b]:0}/{bs[b, 2] / ba[b]:0}/{bs[b, 3] / ba[b]:0}");
                    Log(bb.ToString());
                    // Oceano Austral: mar aberto contra mar com gelo agora (pedido da conversa do oceano)
                    var ab = new System.Text.StringBuilder("  Austral atm/difusão/correntes/sobe W/m², aberto | com gelo (fração de área com gelo):");
                    foreach (var (lo, hi) in new[] { (-65f, -55f), (-75f, -65f) })
                    {
                        double[] tO = new double[4], tI = new double[4]; double aO = 0, aI = 0;
                        for (int c = 0; c < cg.CellCount; c++)
                        {
                            if (!isSea(c) || cg.Lat[c] < lo || cg.Lat[c] >= hi) continue;
                            double a2 = cg.Area[c]; bool ice = climate.IceThick != null && climate.IceThick[c] > 0.01f;
                            for (int k = 0; k < 4; k++) { double v = climate.Budget[4 * c + k] / yrSec * a2; if (ice) tI[k] += v; else tO[k] += v; }
                            if (ice) aI += a2; else aO += a2;
                        }
                        double mo = Math.Max(aO, 1e-30), mi = Math.Max(aI, 1e-30);
                        ab.Append($" {-hi:0}-{-lo:0}S {tO[0] / mo:0}/{tO[1] / mo:0}/{tO[2] / mo:0}/{tO[3] / mo:0} | {tI[0] / mi:0}/{tI[1] / mi:0}/{tI[2] / mi:0}/{tI[3] / mi:0} ({aI / Math.Max(aO + aI, 1e-30):0.00});");
                    }
                    Log(ab.ToString());
                    // regiões: média das células de mar num raio de 4°
                    var regs = new (string n, float lat, float lon)[] { ("Mediterrâneo", 36, 18), ("Cáspio", 41, 51), ("Mar Negro", 43, 34), ("Irminger/Islândia", 63, -25),
                        ("Mar da Noruega", 68, 5), ("Atlântico N 45N30W", 45, -30), ("Barents", 75, 40), ("Labrador", 58, -55), ("Golfo Stream 38N65W", 38, -65) };
                    var rb = new System.Text.StringBuilder("  calor da água por região atm/difusão/correntes/sobe W/m², T do mar agora:");
                    foreach (var rg in regs)
                    {
                        double[] t4 = new double[4]; double ra = 0, rt = 0;
                        double cy = Math.Sin(rg.lat * Math.PI / 180), cx = Math.Cos(rg.lat * Math.PI / 180) * Math.Cos(rg.lon * Math.PI / 180), cz2 = Math.Cos(rg.lat * Math.PI / 180) * Math.Sin(rg.lon * Math.PI / 180);
                        for (int c = 0; c < cg.CellCount; c++)
                        {
                            if (!isSea(c)) continue;
                            double dlat = cg.Lat[c] - rg.lat, dlon = Mathf.DeltaAngle(rg.lon, cg.Lon[c]) * Math.Cos(rg.lat * Math.PI / 180);
                            if (dlat * dlat + dlon * dlon > 16) continue;
                            double a2 = cg.Area[c];
                            for (int k = 0; k < 4; k++) t4[k] += climate.Budget[4 * c + k] / yrSec * a2;
                            rt += climate.T[c] * a2; ra += a2;
                        }
                        if (ra > 0) rb.Append($" {rg.n} {t4[0] / ra:0}/{t4[1] / ra:0}/{t4[2] / ra:0}/{t4[3] / ra:0} T {rt / ra:0.0};");
                        else rb.Append($" {rg.n} sem mar;");
                    }
                    Log(rb.ToString());
                    // mares fechados por estação (pedido da conversa do oceano)
                    var regs2 = new (string n, float lat, float lon, float r)[] { ("Mediterrâneo oeste 39N5E", 39, 5, 3), ("Mediterrâneo leste 34N28E", 34, 28, 3), ("Mar Vermelho 20N38E", 20, 38, 3) };
                    var rs = new System.Text.StringBuilder("  mares fechados, calor da água atm/difusão/correntes/sobe W/m², DJF | JJA | ano:");
                    foreach (var rg in regs2)
                    {
                        double[] tD = new double[4], tJ = new double[4], tY = new double[4]; double ra = 0;
                        for (int c = 0; c < cg.CellCount; c++)
                        {
                            if (!isSea(c)) continue;
                            double dlat = cg.Lat[c] - rg.lat, dlon = Mathf.DeltaAngle(rg.lon, cg.Lon[c]) * Math.Cos(rg.lat * Math.PI / 180);
                            if (dlat * dlat + dlon * dlon > rg.r * rg.r) continue;
                            double a2 = cg.Area[c]; ra += a2;
                            for (int k = 0; k < 4; k++)
                            {
                                tD[k] += budDJF[4 * c + k] / Math.Max(secDJF, 1) * a2;
                                tJ[k] += budJJA[4 * c + k] / Math.Max(secJJA, 1) * a2;
                                tY[k] += climate.Budget[4 * c + k] / yrSec * a2;
                            }
                        }
                        if (ra > 0) rs.Append($" {rg.n} {tD[0] / ra:0}/{tD[1] / ra:0}/{tD[2] / ra:0}/{tD[3] / ra:0} | {tJ[0] / ra:0}/{tJ[1] / ra:0}/{tJ[2] / ra:0}/{tJ[3] / ra:0} | {tY[0] / ra:0}/{tY[1] / ra:0}/{tY[2] / ra:0}/{tY[3] / ra:0};");
                        else rs.Append($" {rg.n} sem mar;");
                    }
                    Log(rs.ToString());
                    Array.Clear(climate.Budget, 0, climate.Budget.Length);
                }
                Log($"  ano {yr + 1}: T global {climate.GlobalMean(climate.SurfaceT):0.0} C (Terra ~14,5), " +
                    $"chuva {prec / Math.Max(area, 1e-9) * 86400:0.00} evap {evap / Math.Max(area, 1e-9) * 86400:0.00} mm/dia, rios {ocean.RiverTotalSv:0.00} Sv (Ártico {ocean.RiverArcticSv:0.000}), " +
                    $"gelo N {climate.FrozenFraction(true):0.00} S {climate.FrozenFraction(false):0.00}, massa do ar {(atm.TotalMass() / mass0 - 1) * 100:+0.000;-0.000}%");
                Log($"  mar no fim do ano °C (real média anual): Mediterrâneo 36N18E {climate.At(climate.T, 36f, 18f):0.0} (19.5), Cáspio 40N51E {climate.At(climate.T, 40f, 51f):0.0} (15), Mar Negro 43N34E {climate.At(climate.T, 43f, 34f):0.0} (16), Islândia 64N20W {climate.At(climate.T, 64f, -20f):0.0} (7)");
                Log($"  AMOC 26,5N {ocean.Amoc26Sv:0.0} Sv; afundamento N {ocean.SinkNorthSv:0.0} S {ocean.SinkSouthSv:0.0} Sv; " +
                    $"sal Atl N 60N30W {SaltAt(ocean, 60, -30)}, subtrop 26N50W {SaltAt(ocean, 26.5f, -50)}, Ártico 84N45E {SaltAt(ocean, 84, 45)}");
            }
            double hours = years * (double)hoursPerYear;
            Log($"tempo por hora simulada: atmosfera {swA.Elapsed.TotalMilliseconds / hours:0.00} ms, oceano {swO.Elapsed.TotalMilliseconds / hours:0.00} ms, clima {swC.Elapsed.TotalMilliseconds / hours:0.00} ms " +
                $"(~{1000.0 / ((swA.Elapsed.TotalMilliseconds + swO.Elapsed.TotalMilliseconds + swC.Elapsed.TotalMilliseconds) / hours * 24.0):0.0} dias por segundo em série)");
            Log("CoupledTest concluído");
        }

        static readonly double[] MonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 366 };
        internal static int Month(double doy) { int m = 0; while (m < 11 && doy >= MonthStart[m + 1]) m++; return m; }

        /// <summary>Modelo contra observações: erro médio e RMS (área) por estação, e os piores lugares.</summary>
        internal static void Compare(CubeGrid g, AtmosphereModel atm, double[][] modM, double[][] modIce, int[] modN,
                            float[][] obsLand, float[][] obsSst, float[][] obsIce, string tag = "[CoupledTest]")
        {
            string Stat(float[][] obs, Func<int, bool> use, int[] months, string name, int worstN)
            {
                if (obs == null) return name + ": sem observação";
                double se = 0, sb = 0, sa = 0;
                var err = new List<(float e, int c)>();
                for (int c = 0; c < atm.NC; c++)
                {
                    if (!use(c)) continue;
                    double mod = 0, ob = 0; int k = 0;
                    foreach (int m in months)
                    {
                        if (modN[m] == 0 || float.IsNaN(obs[m][c])) { k = -1; break; }
                        mod += modM[m][c] / modN[m]; ob += obs[m][c]; k++;
                    }
                    if (k <= 0) continue;
                    double e = (mod - ob) / k, a = g.Area[c];
                    se += e * e * a; sb += e * a; sa += a;
                    err.Add(((float)e, c));
                }
                if (sa <= 0) return name + ": sem dado";
                err.Sort((x, y) => Math.Abs(y.e).CompareTo(Math.Abs(x.e)));
                var sb2 = new System.Text.StringBuilder($"{name}: viés {sb / sa:+0.0;-0.0} °C, RMS {Math.Sqrt(se / sa):0.0} °C; piores:");
                var used = new List<int>();
                foreach (var (e, c) in err)
                {
                    bool near = false;
                    foreach (int u in used) if (Math.Abs(g.Lat[u] - g.Lat[c]) < 8 && Math.Abs(Mathf.DeltaAngle(g.Lon[u], g.Lon[c])) < 12) { near = true; break; }
                    if (near) continue;
                    used.Add(c);
                    sb2.Append($" ({g.Lat[c]:0},{g.Lon[c]:0}) {e:+0;-0}");
                    if (used.Count >= worstN) break;
                }
                return sb2.ToString();
            }
            Func<int, bool> land = c => atm.SurfaceKind[c] > 0.5f && atm.SurfaceKind[c] < 1.5f, sea = c => atm.SurfaceKind[c] < 0.5f;
            int[] djf = { 11, 0, 1 }, jja = { 5, 6, 7 }, year = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            UnityEngine.Debug.Log(tag + "  contra NOAA, ar sobre a terra (nível do mar) " + Stat(obsLand, land, year, "ano", 5));
            UnityEngine.Debug.Log(tag + "  contra NOAA, ar sobre a terra " + Stat(obsLand, land, djf, "dez-fev", 5));
            UnityEngine.Debug.Log(tag + "  contra NOAA, ar sobre a terra " + Stat(obsLand, land, jja, "jun-ago", 5));
            UnityEngine.Debug.Log(tag + "  contra NOAA, temperatura do mar " + Stat(obsSst, sea, year, "ano", 5));
            if (obsIce != null)
            {
                // área de gelo marinho (milhões de km²): março e setembro, norte e sul
                var sbI = new System.Text.StringBuilder("  gelo marinho, milhões de km² modelo (NOAA):");
                double R2 = 6371.0 * 6371.0 / 1e6;
                foreach (int m in new[] { 2, 8 })
                foreach (bool north in new[] { true, false })
                {
                    double mod = 0, ob = 0;
                    for (int c = 0; c < atm.NC; c++)
                    {
                        if (!sea(c) || (g.Lat[c] > 0) != north) continue;
                        if (modN[m] > 0) mod += modIce[m][c] / modN[m] * g.Area[c] * R2;
                        if (!float.IsNaN(obsIce[m][c])) ob += obsIce[m][c] * g.Area[c] * R2;
                    }
                    sbI.Append($" {(m == 2 ? "mar" : "set")} {(north ? "N" : "S")} {mod:0.0} ({ob:0.0});");
                }
                UnityEngine.Debug.Log(tag + sbI.ToString());
            }
        }

        static float AmocNow(OceanModel o) { o.UpdateDiagnostics(); return o.Amoc26Sv; }

        static string SaltAt(OceanModel o, float lat, float lon)
        {
            int c = o.Grid.LocateLatLon(lat, lon, out _, out _);
            return o.Ocean[c] ? $"{o.S[c]:0.00}/{o.ObservedSalt(c):0.00}" : "terra";
        }

        /// <summary>Chuva observada (mm/dia) no mês m, no ponto (NOAA GPCP em m/s, grade lat-lon de norte para sul).</summary>
        static double ObsPrecip(NoaaField f, int m, float lat, float lon)
        {
            int r = Math.Max(0, Math.Min(f.H - 1, (int)((90.0 - lat) / 180.0 * f.H)));
            int c = (((int)Math.Floor((lon + 180.0) / 360.0 * f.W)) % f.W + f.W) % f.W;
            return f[m, r * f.W + c] * 86400.0 * 1000.0;
        }

        static int Band(float lat) => Mathf.Clamp((int)((lat + 90f) / 10f), 0, 17);

        static void Log(string s) => UnityEngine.Debug.Log("[CoupledTest] " + s);
    }
}
