using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Teste da atmosfera na placa de vídeo, sem o resto do jogo. Precisa da GPU, então roda em batchmode SEM -nographics:
    ///   Unity.exe -batchmode -projectPath ... -executeMethod Planeta.AtmosTest.Run -quit -logFile log.txt
    /// PLANETA_ATMOS_MODE: "real" (padrão: sol, radiação, superfície, mar da NOAA prescrito) ou "hs" (Held-Suarez).
    /// PLANETA_ATMOS_DAYS: dias por caso (padrão 730 no real, 400 no hs; as médias usam a segunda metade).
    /// PLANETA_ATMOS_ROT: 1 (Terra), -1 (rotação invertida) ou "ambos" (padrão).
    /// PLANETA_ATMOS_DT: passo em segundos (padrão 240). PLANETA_ATMOS_FLAT=1: sem relevo.
    /// Parâmetros da radiação para calibrar: PLANETA_ATMOS_TAU0, PLANETA_ATMOS_TAUVAP, PLANETA_ATMOS_REFATM, PLANETA_ATMOS_ABSSW.
    /// </summary>
    public static class AtmosTest
    {
        public static void Run()
        {
            try { RunInner(); }
            catch (Exception e) { Log("ERRO: " + e); }
        }

        static float Env(string name, float def) =>
            float.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        static void RunInner()
        {
            Log($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}), compute: {SystemInfo.supportsComputeShaders}");
            if (!AtmosphereModel.Supported) { Log("sem compute shaders (rodou com -nographics?)"); return; }
            bool hs = (Environment.GetEnvironmentVariable("PLANETA_ATMOS_MODE") ?? "real") == "hs";
            float days = Env("PLANETA_ATMOS_DAYS", hs ? 400f : 730f);
            string rot = Environment.GetEnvironmentVariable("PLANETA_ATMOS_ROT") ?? "ambos";
            float dt = Env("PLANETA_ATMOS_DT", 240f);
            bool flat = Environment.GetEnvironmentVariable("PLANETA_ATMOS_FLAT") == "1";

            var earth = PlanetData.LoadEarth();
            var grids = PlanetGrids.Earth(earth);
            var sst = hs ? null : NoaaField.Load("noaa_sst");
            if (!hs) Log($"mar prescrito (NOAA OISST): {(sst != null ? "sim" : "NÃO ACHADO, usando perfil liso")}");
            if (rot != "-1") Case(grids, sst, hs, +1, days, dt, flat);
            if (rot != "1") Case(grids, sst, hs, -1, days, dt, flat);
        }

        static void Case(PlanetGrids grids, NoaaField sst, bool hs, int sign, float days, float dt, bool flat)
        {
            var g = grids.ClimateGrid;
            using var atm = new AtmosphereModel(g, flat ? null : grids.ClimateTerrain);
            atm.OmegaRadS = sign * 7.292e-5; atm.StepSeconds = dt; atm.HeldSuarez = hs;
            atm.TauDry = Env("PLANETA_ATMOS_TAUDRY", atm.TauDry);
            atm.KappaVap = Env("PLANETA_ATMOS_KVAP", atm.KappaVap);
            atm.CloudAlb = Env("PLANETA_ATMOS_CLOUDALB", atm.CloudAlb);
            atm.CloudTau = Env("PLANETA_ATMOS_CLOUDTAU", atm.CloudTau);
            atm.RhCloud = Env("PLANETA_ATMOS_RHCLOUD", atm.RhCloud);
            atm.RhConv = Env("PLANETA_ATMOS_RHCONV", atm.RhConv);
            atm.RhCloudHigh = Env("PLANETA_ATMOS_RHCLOUDHIGH", atm.RhCloudHigh);
            atm.PblSigma = Env("PLANETA_ATMOS_PBLSIGMA", atm.PblSigma);
            atm.AlbSnow = Env("PLANETA_ATMOS_ALBSNOW", atm.AlbSnow);
            atm.AlbSeaIce = Env("PLANETA_ATMOS_ALBSEAICE", atm.AlbSeaIce);
            atm.StableK = Env("PLANETA_ATMOS_STABLEK", atm.StableK);
            atm.StableMin = Env("PLANETA_ATMOS_STABLEMIN", atm.StableMin);
            atm.Diurnal = Environment.GetEnvironmentVariable("PLANETA_ATMOS_DIURNAL") == "1";
            atm.CloudCold = Env("PLANETA_ATMOS_CLOUDCOLD", atm.CloudCold); atm.CloudColdTau = Env("PLANETA_ATMOS_CLOUDCOLDTAU", atm.CloudColdTau);
            atm.CloudWater = Env("PLANETA_ATMOS_CLOUDWATER", atm.CloudWater); atm.CwReLiq = Env("PLANETA_ATMOS_CWRELIQ", atm.CwReLiq); atm.CwReIce = Env("PLANETA_ATMOS_CWREICE", atm.CwReIce);
            atm.CwKLw = Env("PLANETA_ATMOS_CWKLW", atm.CwKLw); atm.CwAutoC0 = Env("PLANETA_ATMOS_CWC0", atm.CwAutoC0); atm.CwQcrit = Env("PLANETA_ATMOS_CWQCRIT", atm.CwQcrit); atm.CwInhom = Env("PLANETA_ATMOS_CWINHOM", atm.CwInhom); atm.CwAreaPow = Env("PLANETA_ATMOS_CWAREAPOW", atm.CwAreaPow); atm.CwIceFall = Env("PLANETA_ATMOS_CWICEFALL", atm.CwIceFall); atm.CwDetrain = Env("PLANETA_ATMOS_CWDETRAIN", atm.CwDetrain); atm.SwMultiRef = Env("PLANETA_ATMOS_SWMULTIREF", atm.SwMultiRef); atm.DissHeat = Env("PLANETA_ATMOS_DISSHEAT", atm.DissHeat);
            atm.Co2Ppm = Env("PLANETA_ATMOS_CO2", atm.Co2Ppm); atm.SstPlusK = Env("PLANETA_ATMOS_SSTPLUS", 0f);
            atm.IceSat = Env("PLANETA_ATMOS_ICESAT", atm.IceSat); atm.IceSatSpan = Env("PLANETA_ATMOS_ICESATSPAN", atm.IceSatSpan);
            atm.BlockScale = Env("PLANETA_ATMOS_BLOCK", atm.BlockScale);
            atm.LtsCloud = Env("PLANETA_ATMOS_LTS", atm.LtsCloud); atm.FreezeDryQ = Env("PLANETA_ATMOS_FREEZEDRY", atm.FreezeDryQ); atm.AbsSwDry = Env("PLANETA_ATMOS_ABSDRY", atm.AbsSwDry); atm.AbsSwVap = Env("PLANETA_ATMOS_ABSVAP", atm.AbsSwVap);
            atm.OroScale = Env("PLANETA_ATMOS_ORO", atm.OroScale); atm.OroLift = Env("PLANETA_ATMOS_OROLIFT", atm.OroLift);
            {
                var sbS = new StringBuilder($"montanhas dentro da célula (bloqueio x{atm.BlockScale}): altitude média / desvio-padrão (m):");
                foreach (var (nm, la, lo) in new (string, float, float)[] { ("Rochosas 40N 106W", 40, -106), ("Rochosas 50N 116W", 50, -116), ("Andes 20S 68W", -20, -68), ("Tibete 32N 88E", 32, 88), ("Himalaia 28N 85E", 28, 85), ("Alpes 46N 9E", 46, 9), ("Planícies 38N 98W", 38, -98) })
                {
                    int cS = atm.Grid.LocateLatLon(la, lo, out _, out _);
                    sbS.Append($" {nm} {atm.SurfaceElevM[cS]:0}/{atm.SubgridStdM[cS]:0};");
                }
                Log(sbS.ToString());
            }
            atm.CSnow = Env("PLANETA_ATMOS_CSNOW", atm.CSnow);
            atm.ConvCloud = Env("PLANETA_ATMOS_CONVCLOUD", atm.ConvCloud);
            atm.BmTau = Env("PLANETA_ATMOS_BMTAU", atm.BmTau);
            atm.Visc = Env("PLANETA_ATMOS_VISC", atm.Visc);
            atm.Visc4 = Env("PLANETA_ATMOS_VISC4", atm.Visc4);
            atm.SpongePerDay = Env("PLANETA_ATMOS_SPONGE", atm.SpongePerDay);
            atm.PblRatePerDay = Env("PLANETA_ATMOS_PBLRATE", atm.PblRatePerDay);
            atm.DiffPs = Env("PLANETA_ATMOS_DIFFPS", atm.DiffPs);
            atm.DiffT = Env("PLANETA_ATMOS_DIFFT", atm.DiffT);
            atm.StartSlp = Env("PLANETA_ATMOS_SLP0", atm.StartSlp);
            atm.CdLand = Env("PLANETA_ATMOS_CDLAND", atm.CdLand);
            atm.CdSea = Env("PLANETA_ATMOS_CDSEA", atm.CdSea);
            atm.Gust = Env("PLANETA_ATMOS_GUST", atm.Gust);
            atm.DragScale = Env("PLANETA_ATMOS_DRAG", atm.DragScale);
            atm.SeaZ0 = Env("PLANETA_ATMOS_SEAZ0", atm.SeaZ0);
            atm.PblHeat = Env("PLANETA_ATMOS_PBLHEAT", atm.PblHeat);
            atm.BmEntrain = Env("PLANETA_ATMOS_BMENTRAIN", atm.BmEntrain);
            atm.BmTopPure = Env("PLANETA_ATMOS_BMTOPPURE", atm.BmTopPure);
            atm.BmOffFree = Env("PLANETA_ATMOS_BMOFFFREE", atm.BmOffFree);
            atm.HeatDiag = Environment.GetEnvironmentVariable("PLANETA_ATMOS_HEATDIAG") == "1";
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
            atm.EvapScale = Env("PLANETA_ATMOS_EVAP", atm.EvapScale);
            atm.HsRad = Environment.GetEnvironmentVariable("PLANETA_ATMOS_HSRAD") == "1";
            atm.VapPresN = Env("PLANETA_ATMOS_VAPPRES", atm.VapPresN);
            atm.KappaVap = Env("PLANETA_ATMOS_KVAP", atm.KappaVap);
            atm.TauDry = Env("PLANETA_ATMOS_TAUDRY", atm.TauDry);
            atm.Setup();
            if (Environment.GetEnvironmentVariable("PLANETA_ATMOS_VEG") == "1")
            {
                bool okVeg = Vegetation.StartObserved(atm);
                atm.VegetationDynamic = Environment.GetEnvironmentVariable("PLANETA_ATMOS_VEGDYN") == "1";
                atm.VegYears = Env("PLANETA_ATMOS_VEGYEARS", atm.VegYears);
                Log($"vegetação: {(okVeg ? "real (NOAA)" : "SEM ARQUIVO")}, {(atm.VegetationDynamic ? $"segue o clima (floresta {atm.VegYears} anos, campo {atm.VegGrassYears}, perda {atm.VegLossYears})" : "parada")}");
            }
            if (sst != null) atm.SetObservedSst(sst);
            atm.ResetRest();
            // velocidade pura: 10 dias sem ler nada da placa, depois uma leitura (espera a placa terminar)
            {
                var b = Stopwatch.StartNew();
                int st = Mathf.RoundToInt(10f * 86400f / dt);
                atm.Advance(st);
                atm.ReadBack();
                Log($"velocidade pura: {b.Elapsed.TotalMilliseconds / st:0.000} ms por passo, {b.Elapsed.TotalSeconds / 10.0 * 365.0:0.0} s por ano simulado (inclui gravar os comandos)");
                atm.ResetRest();
                if (atm.VegetationOn) { bool dyn = atm.VegetationDynamic; Vegetation.StartObserved(atm); atm.VegetationDynamic = dyn; }   // a medição de velocidade mexeu na vegetação
            }
            atm.ReadBack();
            double mass0 = atm.TotalMass();
            Log($"--- {(hs ? "Held-Suarez" : "física real, mar prescrito")}, rotação {(sign > 0 ? "normal" : "INVERTIDA")}, {days} dias, passo {dt} s, " +
                $"{g.CellCount} células, {AtmosphereModel.Layers} camadas, relevo {(flat ? "não" : "sim")}; " +
                $"tauDry {atm.TauDry}, kVap {atm.KappaVap}, faixa forte {atm.StrFrac} kappa {atm.StrKappa} pressão {atm.StrPresN}, umidade vertical {atm.QAdvV}, gases x pressão {atm.DryPresN}, troca mar log {atm.SeaHeatLogN}, BM seca origem {atm.BmSrcDry} UR {atm.BmRh}, estratos até chuva {atm.LtsRainMax}, nuvem x sol {atm.CloudMuK}, cúmulos {atm.ConvCloud}, vapor x pressão {atm.VapPresN}, nuvens alb {atm.CloudAlb} tau {atm.CloudTau} UR baixas {atm.RhCloud} altas {atm.RhCloudHigh}, UR conv {atm.RhConv}, cúmulos {atm.ConvCloud}, entranhamento {atm.BmEntrain} topo puro {atm.BmTopPure} correção livre {atm.BmOffFree}, neve alb {atm.AlbSnow} C {atm.CSnow:0}, ar estável K {atm.StableK} mín {atm.StableMin}, camada limite até sigma {atm.PblSigma}, CO2 {atm.Co2Ppm} ppm, mar +{atm.SstPlusK} K, saturação no gelo {atm.IceSat} (faixa {atm.IceSatSpan} K), nuvem fria {atm.CloudCold} (Beer τ0 {atm.CloudColdTau}), água de nuvem {atm.CloudWater} (raio {atm.CwReLiq}/{atm.CwReIce} µm, kIV {atm.CwKLw}, chuva c0 {atm.CwAutoC0} qcrit {atm.CwQcrit}, desigual {atm.CwInhom}, área^{atm.CwAreaPow}, gelo cai x{atm.CwIceFall} (Heymsfield-Donner), bigorna {atm.CwDetrain}), reflexões múltiplas chão-nuvem {atm.SwMultiRef}, calor da dissipação {atm.DissHeat}, sol absorvido no ar {atm.AbsSwDry}/{atm.AbsSwVap}, estratos EIS {atm.LtsEis}, ar frio sobre mar {atm.CaoCloud} ---");

            int L = AtmosphereModel.Layers;
            const int nb = 18;
            int k200 = 2, kSfc = L - 1;
            // acumuladores por faixa de latitude: [0] ano, [1] dez-fev, [2] jun-ago
            var uTop = new double[3, nb]; var nV = new double[3, nb];
            var uSfc = new double[nb]; var vSfc = new double[nb];
            var ts = new double[3, nb]; var tair = new double[nb]; var olr = new double[nb]; var refl = new double[nb]; var ins = new double[nb]; var nC = new double[3, nb];
            var uAll = new double[L, nb]; var vAll = new double[L, nb]; var uvAll = new double[L, nb]; var keAll = new double[L, nb];
            bool eddyDamp = Environment.GetEnvironmentVariable("PLANETA_ATMOS_EDDYDAMP") == "1";
            if (eddyDamp) atm.HeatDiag = true;
            int[] edK = { 4, 6 };   // sigma 0,51 e 0,835
            var edTT = new double[2, nb]; var edN = new double[2, nb]; var edQT = new double[2, nb, 7]; var tvAll = new double[L, nb]; var vtAll = new double[L, nb]; var rhAll = new double[L, nb]; var tAll = new double[L, nb]; var qAll = new double[L, nb];
            var pr = new double[nb]; var evap = new double[nb]; var cld = new double[nb]; var pwb = new double[nb]; var lwpB = new double[nb]; var iwpB = new double[nb];   // água de nuvem líquida e gelo (g/m²)
            var oSw = new double[nb]; var oLw = new double[nb]; var oLe = new double[nb]; var oNet = new double[nb]; var oN = new double[nb];   // balanço na superfície do mar
            double gTs = 0, gOlr = 0, gIns = 0, gRef = 0, gArea = 0, gNet = 0, gP = 0, gE = 0, gC = 0, gPw = 0;
            int stepsPerDay = Mathf.RoundToInt(86400f / dt);
            int total = Mathf.RoundToInt(days * stepsPerDay);
            // temperatura da terra (reduzida ao nível do mar) por mês, para comparar com a NOAA (GHCN)
            var modM = new double[12][]; var modIce = new double[12][]; var modN = new int[12];
            for (int m = 0; m < 12; m++) { modM[m] = new double[atm.NC]; modIce[m] = new double[atm.NC]; }
            // pressão ao nível do mar (hPa): por faixa e estação, e em pontos com valor real aproximado (dez-fev / jun-ago)
            var slp = new double[3, nb];
            var slpPts = new (string n, float lat, float lon, float djf, float jja)[] {
                ("Bermudas/Açores 32N 50W", 32, -50, 1020, 1024), ("Pacífico N 32N 145W", 32, -145, 1020, 1025), ("Golfo 25N 90W", 25, -90, 1018, 1015),
                ("Planícies 35N 95W", 35, -95, 1019, 1012), ("Canadá 55N 105W", 55, -105, 1023, 1011), ("Sibéria 50N 100E", 50, 100, 1035, 1005),
                ("Aleutas 52N 175W", 52, -175, 1000, 1012), ("Islândia 64N 22W", 64, -22, 1000, 1010), ("Índia 25N 78E", 25, 78, 1015, 999),
                ("Pacífico S 30S 100W", -30, -100, 1020, 1022), ("Atlântico S 30S 10W", -30, -10, 1019, 1023), ("Oceano Austral 60S 60E", -60, 60, 988, 988) };
            var slpPt = new double[3, slpPts.Length]; var slpPtN = new int[3];
            var slpCell = new int[slpPts.Length];
            for (int k = 0; k < slpPts.Length; k++) slpCell[k] = g.LocateLatLon(slpPts[k].lat, slpPts[k].lon, out _, out _);
            var snowJJA = new double[nb]; var snowN = new double[nb];
            // cidades: janeiro médio (2 m) e dias com neve no chão, para separar o erro da atmosfera do erro do mar acoplado
            var cityPts = new (string n, float lat, float lon, float jan)[] {
                ("Nova Orleans", 30.0f, -90.1f, 11.5f), ("Houston", 29.8f, -95.4f, 12f), ("Dallas", 32.8f, -96.8f, 8f), ("Kansas City", 39.1f, -94.6f, -1.5f),
                ("Winnipeg", 49.9f, -97.1f, -16f), ("Pequim", 39.9f, 116.4f, -3f), ("Xangai", 31.2f, 121.5f, 4.5f), ("Almaty", 43.2f, 76.9f, -5f), ("Novosibirsk", 55.0f, 82.9f, -17f) };
            var cityCell = new int[cityPts.Length]; var cityJan = new double[cityPts.Length]; var citySnow = new int[cityPts.Length]; int cityJanN = 0;
            for (int k = 0; k < cityPts.Length; k++) cityCell[k] = g.LocateLatLon(cityPts[k].lat, cityPts[k].lon, out _, out _);
            // chuva a barlavento e a sotavento (mm/ano, valor real aproximado)
            var oroPts = new (string n, float lat, float lon, float mm)[] {
                ("Cascatas oeste 47N 123W", 47, -123, 2000), ("Cascatas leste 46.5N 119W", 46.5f, -119, 250),
                ("Chile 40S 73W", -40, -73, 2000), ("Patagônia 40S 69W", -40, -69, 250),
                ("Gates 14N 74.5E", 14, 74.5f, 3000), ("Decã 17N 77E", 17, 77, 700),
                ("Noruega 61N 6E", 61, 6, 2000), ("Suécia 61N 16E", 61, 16, 600),
                ("Himalaia sul 27N 89E", 27, 89, 3000), ("Tibete 32N 88E", 32, 88, 300) };
            // CERES EBAF (climatologia mensal, na malha do cubo N=48): nuvens %, SW refletido no topo, OLR, sol no topo, SW no chão
            short[] ceres = null;
            var ceresTa = Resources.Load<TextAsset>("obs_ceres");
            // (arquivo novo: + SW refletido e OLR de céu limpo, clr_t). Modelo: os mesmos 7 campos + nuvens baixas e altas (%)
            int cerF = ceresTa != null ? ceresTa.bytes.Length / (12 * atm.NC * 2) : 0;
            if (ceresTa != null && (cerF == 5 || cerF == 7) && ceresTa.bytes.Length == cerF * 12 * atm.NC * 2) { ceres = new short[cerF * 12 * atm.NC]; Buffer.BlockCopy(ceresTa.bytes, 0, ceres, 0, ceresTa.bytes.Length); }
            var cerM = ceres != null ? new double[9 * 12 * atm.NC] : null;
            var oroCell = new int[oroPts.Length]; var oroP = new double[oroPts.Length]; int oroN = 0;
            for (int k = 0; k < oroPts.Length; k++) oroCell[k] = g.LocateLatLon(oroPts[k].lat, oroPts[k].lon, out _, out _);
            float T2(int c) => atm.SfcDiag[c].w;
            var sw = Stopwatch.StartNew();
            float maxWind = 0f;
            bool vegAnchor = Environment.GetEnvironmentVariable("PLANETA_ATMOS_VEGANCHOR") == "1" && atm.VegetationOn;
            if (vegAnchor) atm.VegetationDynamic = false;
            for (int day = 1; day <= total / stepsPerDay; day++)
            {
                if (vegAnchor && day == (int)Env("PLANETA_ATMOS_VEGANCHORDAY", 1100))
                {
                    atm.AnchorVegetation(); atm.VegetationDynamic = true;
                    Log($"vegetação presa ao mapa real e solta para seguir a mudança do clima (dia {day})");
                }
                if (atm.Diurnal)
                {
                    // com noite e dia, a leitura do dia gira entre 0, 6, 12 e 18 h UTC (uma leitura por dia: mais vazava memória)
                    int q = stepsPerDay / 4 * (day % 4);
                    atm.Advance(q); atm.ReadBack(); atm.Advance(stepsPerDay - q);
                }
                else { atm.Advance(stepsPerDay); atm.ReadBack(); }
                if (atm.VegetationOn && day % 365 == 0) Log($"ano {day / 365}: " + VegYearLine(atm));
                float vmax = 0f; bool bad = false;
                foreach (var v in atm.Vel) { float m = v.magnitude; if (float.IsNaN(m) || float.IsInfinity(m)) bad = true; else if (m > vmax) vmax = m; }
                foreach (var p in atm.PT) if (float.IsNaN(p) || float.IsInfinity(p)) bad = true;
                foreach (var p in atm.PQ) if (float.IsNaN(p) || float.IsInfinity(p)) bad = true;
                if (bad) { Log($"EXPLODIU no dia {day}"); return; }
                maxWind = Mathf.Max(maxWind, vmax);
                if (day % 30 == 0)
                {
                    float pmin = float.MaxValue, pmax = 0f;
                    foreach (var p in atm.Ps) { pmin = Mathf.Min(pmin, p); pmax = Mathf.Max(pmax, p); }
                    double ts1 = 0, olr1 = 0, a1 = 0, p1 = 0, pw1 = 0;
                    for (int c = 0; c < atm.NC; c++)
                    {
                        ts1 += atm.SfcDiag[c].x * g.Area[c]; olr1 += atm.SfcDiag[c].y * g.Area[c]; a1 += g.Area[c];
                        p1 += atm.SfcDiag3[c].x * g.Area[c]; pw1 += atm.SfcDiag3[c].w * g.Area[c];
                    }
                    Log($"dia {day,4}: vento máx {vmax,5:0.0} m/s, ps {pmin / 100f:0} a {pmax / 100f:0} hPa, massa {(atm.TotalMass() / mass0 - 1) * 100:+0.0000;-0.0000}%" +
                        (hs ? "" : $", Ts média {ts1 / a1 - 273.15:0.0} °C, OLR {olr1 / a1:0} W/m², chuva {p1 / a1 * 86400:0.00} mm/dia, água na coluna {pw1 / a1:0} kg/m²") +
                        $", {sw.Elapsed.TotalSeconds / day * 365:0} s por ano simulado");
                }
                if (atm.HeatDiag && day == (int)(days / 2)) atm.ClearHeatBudget();
                if (day <= days / 2) continue;
                if (eddyDamp)
                {
                    // amortecimento dos turbilhões por processo: um passo depois da leitura do dia, o aquecimento de cada
                    // processo nas anomalias zonais de T (T menos a média da faixa naquele dia); taxa = -cov(Q*,T*)/var(T*)
                    atm.ClearHeatBudget(); atm.Advance(1);
                    var hq = atm.ReadHeatBudget();
                    for (int ki = 0; ki < 2; ki++)
                    {
                        int k = edK[ki];
                        var mT = new double[nb]; var mQ = new double[nb, 7]; var cnt = new double[nb];
                        for (int c = 0; c < atm.NC; c++)
                        {
                            int b = Band(g.Lat[c]); cnt[b]++; mT[b] += atm.Temperature(k, c);
                            for (int ip = 0; ip < 7; ip++) mQ[b, ip] += hq[(k * 2 + ip / 4) * atm.NC + c][ip % 4];
                        }
                        for (int c = 0; c < atm.NC; c++)
                        {
                            int b = Band(g.Lat[c]); double n = Math.Max(1, cnt[b]);
                            double tA = atm.Temperature(k, c) - mT[b] / n;
                            edTT[ki, b] += tA * tA; edN[ki, b]++;
                            for (int ip = 0; ip < 7; ip++) edQT[ki, b, ip] += (hq[(k * 2 + ip / 4) * atm.NC + c][ip % 4] - mQ[b, ip] / n) * tA;
                        }
                    }
                }
                double doy = (day - 1) % 365.2422;
                int season = doy < 59 || doy >= 334 ? 1 : (doy >= 151 && doy < 243 ? 2 : 0);
                if (!hs)
                {
                    int mo = CoupledTest.Month(doy);
                    for (int c = 0; c < atm.NC; c++)
                    {
                        modM[mo][c] += T2(c) - 273.15f + 0.0065f * Mathf.Max(atm.SurfaceElevM[c], 0f);
                        if (season == 2 && atm.SurfaceKind[c] > 0.5f && atm.SurfaceKind[c] < 1.5f) { int b = Band(g.Lat[c]); snowJJA[b] += atm.Land[c].y; snowN[b]++; }
                    }
                    modN[mo]++;
                    for (int k = 0; k < cityPts.Length; k++)
                    {
                        int cc = cityCell[k];
                        if (mo == 0) cityJan[k] += T2(cc) - 273.15f;   // na altitude da célula, como o valor real da cidade
                        if (atm.Land[cc].y > 1f) citySnow[k]++;
                    }
                    if (mo == 0) cityJanN++;
                    for (int k = 0; k < oroPts.Length; k++) oroP[k] += atm.SfcDiag3[oroCell[k]].x * 86400.0 * 365.24;
                    if (cerM != null)
                        for (int c = 0; c < atm.NC; c++)
                        {
                            int bm = mo * atm.NC + c, st = 12 * atm.NC;
                            cerM[bm] += atm.SfcDiag3[c].z * 100.0;
                            cerM[st + bm] += atm.SfcDiag2[c].w;
                            cerM[2 * st + bm] += atm.SfcDiag[c].y;
                            cerM[3 * st + bm] += atm.InsolationTop[c];
                            cerM[4 * st + bm] += atm.SfcDiag2[c].x / Math.Max(0.05, 1.0 - atm.SfcDiag[c].z);
                            cerM[5 * st + bm] += atm.SfcDiag4[c].y;
                            cerM[6 * st + bm] += atm.SfcDiag4[c].x;
                            cerM[7 * st + bm] += atm.SfcDiag4[c].z * 100.0;
                            cerM[8 * st + bm] += atm.SfcDiag4[c].w * 100.0;
                        }
                    oroN++;
                }
                for (int v = 0; v < atm.NV; v++)
                {
                    int b = Band(g.VLat[v]);
                    atm.WindEN(k200, v, out float e2, out _);
                    uTop[0, b] += e2; nV[0, b]++;
                    if (season > 0) { uTop[season, b] += e2; nV[season, b]++; }
                    atm.WindEN(kSfc, v, out float es, out float ns);
                    uSfc[b] += es; vSfc[b] += ns;
                    for (int k = 0; k < L; k++)
                    {
                        atm.WindEN(k, v, out float ek, out float nk); uAll[k, b] += ek; vAll[k, b] += nk; uvAll[k, b] += ek * nk; keAll[k, b] += 0.5 * (ek * ek + nk * nk);
                        double tv = 0; int nt = 0;   // temperatura no vértice: média das células em volta
                        for (int j = 0; j < 4; j++) { int cj = g.VCells[4 * v + j]; if (cj >= 0) { tv += atm.Temperature(k, cj); nt++; } }
                        tv /= Math.Max(1, nt); tvAll[k, b] += tv; vtAll[k, b] += nk * tv;
                    }
                }
                for (int c = 0; c < atm.NC; c++)
                {
                    int b = Band(g.Lat[c]);
                    var d1 = atm.SfcDiag[c]; var d2 = atm.SfcDiag2[c];
                    float t = hs ? atm.Temperature(kSfc, c) : d1.x;
                    ts[0, b] += t; nC[0, b]++;
                    if (season > 0) { ts[season, b] += t; nC[season, b]++; }
                    tair[b] += atm.Temperature(kSfc, c);
                    float sl = atm.SeaLevelHpa(c);
                    slp[0, b] += sl; if (season > 0) slp[season, b] += sl;
                    for (int k = 0; k < L; k++)
                    {
                        float tk = atm.Temperature(k, c), pk = AtmosphereModel.SigmaMid(k) * atm.Ps[c];
                        float es = 610.78f * Mathf.Exp(17.27f * (tk - 273.15f) / (tk - 35.86f));
                        rhAll[k, b] += atm.PQ[k * atm.NC + c] / atm.Ps[c] / (0.622f * es / (pk - 0.378f * es));
                        tAll[k, b] += tk - 273.15f; qAll[k, b] += atm.PQ[k * atm.NC + c] / atm.Ps[c] * 1000f;
                    }
                    olr[b] += d1.y; refl[b] += d2.w; ins[b] += atm.InsolationTop[c];
                    var d3 = atm.SfcDiag3[c];
                    pr[b] += d3.x; evap[b] += d3.y; cld[b] += d3.z; pwb[b] += d3.w;
                    if (atm.CloudWater > 0f)
                        for (int k = 0; k < L; k++)
                        {
                            float tk = atm.Temperature(k, c);
                            float fl = atm.IceSat > 0f ? Mathf.Clamp01((tk - (273.15f - atm.IceSatSpan)) / Mathf.Max(atm.IceSatSpan, 0.1f)) : (tk >= 273.15f ? 1f : 0f);
                            double wpk = atm.PQ[(L + k) * atm.NC + c] / atm.Gravity * AtmosphereModel.DSigmaOf(k) * 1000.0;   // ps·qw·Δσ/g, g/m²
                            lwpB[b] += wpk * fl; iwpB[b] += wpk * (1 - fl);
                        }
                    if (atm.SurfaceKind[c] < 0.5f) { oSw[b] += d2.x; oLw[b] += d2.y; oLe[b] += 2.5e6 * d3.y; oNet[b] += d2.z; oN[b]++; }
                    double a = g.Area[c];
                    gTs += d1.x * a; gOlr += d1.y * a; gIns += atm.InsolationTop[c] * a; gRef += d2.w * a; gNet += d2.z * a; gArea += a;
                    gP += d3.x * a; gE += d3.y * a; gC += d3.z * a; gPw += d3.w * a;
                }
                for (int k = 0; k < slpPts.Length; k++) { float sl = atm.SeaLevelHpa(slpCell[k]); slpPt[0, k] += sl; if (season > 0) slpPt[season, k] += sl; }
                slpPtN[0]++; if (season > 0) slpPtN[season]++;
            }
            Log($"tempo: {sw.Elapsed.TotalSeconds:0.0} s para {days} dias ({sw.Elapsed.TotalSeconds / days * 365:0} s por ano); vento máximo {maxWind:0.0} m/s");

            var sb = new StringBuilder();
            sb.AppendLine("média zonal do vento leste (m/s) por camada, segunda metade (colunas: sigma de cima para o chão)");
            sb.Append("  lat ");
            for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
            sb.AppendLine();
            for (int b = 0; b < nb; b++)
            {
                sb.Append($"{-85 + 10 * b,+5} ");
                for (int k = 0; k < L; k++) sb.Append($"{uAll[k, b] / Math.Max(1, nV[0, b]),7:0.0}");
                sb.AppendLine();
            }
            Log(sb.ToString());
            // turbilhões (transientes + estacionários): <u'v'> = <uv> - <u><v> na faixa; positivo = momento de oeste para o norte
            sb.Clear();
            sb.AppendLine("fluxo de momento por turbilhões u'v' (m²/s²) por camada, segunda metade (colunas: sigma de cima para o chão)");
            sb.Append("  lat ");
            for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
            sb.AppendLine();
            for (int b = 0; b < nb; b++)
            {
                double n = Math.Max(1, nV[0, b]);
                sb.Append($"{-85 + 10 * b,+5} ");
                for (int k = 0; k < L; k++) sb.Append($"{uvAll[k, b] / n - uAll[k, b] / n * (vAll[k, b] / n),7:0.0}");
                sb.AppendLine();
            }
            sb.AppendLine("fluxo de calor por turbilhões v'T' (K m/s) por camada; positivo = calor para o norte");
            for (int b = 0; b < nb; b++)
            {
                double n = Math.Max(1, nV[0, b]);
                sb.Append($"{-85 + 10 * b,+5} ");
                for (int k = 0; k < L; k++) sb.Append($"{vtAll[k, b] / n - vAll[k, b] / n * (tvAll[k, b] / n),7:0.0}");
                sb.AppendLine();
            }
            sb.AppendLine("energia cinética dos turbilhões (m²/s²) por camada");
            for (int b = 0; b < nb; b++)
            {
                double n = Math.Max(1, nV[0, b]);
                sb.Append($"{-85 + 10 * b,+5} ");
                for (int k = 0; k < L; k++) { double um = uAll[k, b] / n, vm = vAll[k, b] / n; sb.Append($"{keAll[k, b] / n - 0.5 * (um * um + vm * vm),7:0.0}"); }
                sb.AppendLine();
            }
            Log(sb.ToString());
            if (eddyDamp)
            {
                sb.Clear();
                sb.AppendLine("amortecimento dos turbilhões por processo (1/dia; positivo = apaga as anomalias de T): -cov(Q*,T*)/var(T*), anomalias zonais; colunas: radiação, chão/PBL, condensação, Betts-Miller, Manabe, conv. seca, reevaporação, desvio de T (K)");
                for (int ki = 0; ki < 2; ki++)
                {
                    sb.AppendLine($"  sigma {AtmosphereModel.SigmaMid(edK[ki]):0.000}");
                    for (int b = 0; b < nb; b++)
                    {
                        double n = Math.Max(1, edN[ki, b]), vt = edTT[ki, b] / n;
                        sb.Append($"{-85 + 10 * b,+5} ");
                        for (int ip = 0; ip < 7; ip++) sb.Append($"{-edQT[ki, b, ip] / n / Math.Max(vt, 1e-6),7:0.000}");
                        sb.AppendLine($"{Math.Sqrt(vt),7:0.0}");
                    }
                }
                Log(sb.ToString());
            }
            if (!hs)
            {
                sb.Clear();
                sb.AppendLine("umidade relativa média por camada (colunas: sigma de cima para o chão)");
                sb.Append("  lat ");
                for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
                sb.AppendLine();
                for (int b = 0; b < nb; b++)
                {
                    sb.Append($"{-85 + 10 * b,+5} ");
                    for (int k = 0; k < L; k++) sb.Append($"{rhAll[k, b] / Math.Max(1, nC[0, b]),7:0.00}");
                    sb.AppendLine();
                }
                Log(sb.ToString());
                if (atm.HeatDiag)
                {
                    var hb = atm.ReadHeatBudget();
                    {
                        // nuvens baixas e altas (espaços 6 e 7): média simples e pesada pelo sol, e refletividade pesada pelo sol
                        sb.Clear();
                        sb.AppendLine("nuvens por faixa, segunda metade, pesadas pelo sol: baixa, alta, refletividade (céu limpo + nuvens)");
                        for (int b = 0; b < nb; b++)
                        {
                            double loS = 0, hiS = 0, sS = 0, rS = 0;
                            for (int c = 0; c < atm.NC; c++)
                            {
                                if (Band(g.Lat[c]) != b) continue;
                                loS += hb[(0 * 2 + 1) * atm.NC + c].z; hiS += hb[(1 * 2 + 1) * atm.NC + c].z;
                                sS += hb[(2 * 2 + 1) * atm.NC + c].z; rS += hb[(3 * 2 + 1) * atm.NC + c].z;
                            }
                            sb.AppendLine($"{-85 + 10 * b,+5}  baixa {loS / Math.Max(1e-9, sS):0.00}  alta {hiS / Math.Max(1e-9, sS):0.00}  refl {rS / Math.Max(1e-9, sS):0.000}");
                        }
                        Log(sb.ToString());
                    }
                    string[] pn = { "radiação", "chão e camada limite", "condensação em grande escala e orográfica", "Betts-Miller", "Manabe", "convecção seca", "reevaporação da chuva" };
                    for (int pi = 0; pi < pn.Length; pi++)
                    {
                        sb.Clear();
                        sb.AppendLine($"aquecimento por {pn[pi]}, K/dia, segunda metade (colunas: sigma de cima para o chão)");
                        sb.Append("  lat ");
                        for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
                        sb.AppendLine();
                        for (int b = 0; b < nb; b++)
                        {
                            sb.Append($"{-85 + 10 * b,+5} ");
                            for (int k = 0; k < L; k++)
                            {
                                double sum = 0; int cnt = 0;
                                for (int c = 0; c < atm.NC; c++)
                                {
                                    if (Band(g.Lat[c]) != b) continue;
                                    var v = hb[(k * 2 + pi / 4) * atm.NC + c];
                                    sum += v[pi & 3]; cnt++;
                                }
                                sb.Append((sum / Math.Max(1, cnt)).ToString("0.00").PadLeft(7));
                            }
                            sb.AppendLine();
                        }
                        Log(sb.ToString());
                    }
                }
                foreach (var (nm, arr, fmt) in new[] { ("temperatura média por camada, °C", tAll, "0.0"), ("umidade específica média por camada, g/kg", qAll, "0.00") })
                {
                    sb.Clear();
                    sb.AppendLine(nm + " (colunas: sigma de cima para o chão)");
                    sb.Append("  lat ");
                    for (int k = 0; k < L; k++) sb.Append($"{AtmosphereModel.SigmaMid(k),7:0.000}");
                    sb.AppendLine();
                    for (int b = 0; b < nb; b++)
                    {
                        sb.Append($"{-85 + 10 * b,+5} ");
                        for (int k = 0; k < L; k++) sb.Append((arr[k, b] / Math.Max(1, nC[0, b])).ToString(fmt).PadLeft(7));
                        sb.AppendLine();
                    }
                    Log(sb.ToString());
                }
                sb.Clear();
                sb.AppendLine("por latitude (segunda metade): u a 200 hPa no ano / dez-fev / jun-ago; vento no chão leste e norte; Ts ano / dez-fev / jun-ago (°C); ar no chão (°C); OLR e albedo planetário");
                sb.AppendLine("  lat  u200  u_DJF  u_JJA   u_chão  v_chão     Ts   Ts_DJF  Ts_JJA  T_ar    OLR  albedo  chuva  evap  nuvens  água");
                for (int b = 0; b < nb; b++)
                {
                    double n0 = Math.Max(1, nV[0, b]), c0 = Math.Max(1, nC[0, b]);
                    sb.AppendLine($"{-85 + 10 * b,+5} {uTop[0, b] / n0,5:0.0} {uTop[1, b] / Math.Max(1, nV[1, b]),6:0.0} {uTop[2, b] / Math.Max(1, nV[2, b]),6:0.0}  " +
                                  $"{uSfc[b] / n0,7:0.0} {vSfc[b] / n0,7:0.00}  {ts[0, b] / c0 - 273.15,6:0.0} {ts[1, b] / Math.Max(1, nC[1, b]) - 273.15,7:0.0} {ts[2, b] / Math.Max(1, nC[2, b]) - 273.15,7:0.0} " +
                                  $"{tair[b] / c0 - 273.15,6:0.0} {olr[b] / c0,6:0} {refl[b] / Math.Max(1e-6, ins[b]),7:0.00} " +
                                  $"{pr[b] / c0 * 86400,6:0.0} {evap[b] / c0 * 86400,5:0.0} {cld[b] / c0,7:0.00} {pwb[b] / c0,5:0}");
                }
                Log(sb.ToString());
                if (atm.CloudWater > 0f)
                {
                    sb.Clear();
                    sb.AppendLine("água de nuvem por latitude (segunda metade, g/m², média da célula): líquida / gelo (real aproximado: líquida 80-120 nos mares de 40-60°, 40-60 nos subtrópicos; gelo 20-60)");
                    for (int b = 0; b < nb; b++) { double c0 = Math.Max(1, nC[0, b]); sb.Append($"{-85 + 10 * b}:{lwpB[b] / c0:0}/{iwpB[b] / c0:0} "); }
                    Log(sb.ToString());
                }
                sb.Clear();
                sb.AppendLine("superfície do mar por latitude (segunda metade, W/m², positivo = para o mar): sol absorvido, infravermelho líquido, latente, sensível, líquido");
                for (int b = 0; b < nb; b++)
                {
                    if (oN[b] < 1) continue;
                    double oNb = oN[b], oSwB = oSw[b] / oNb, oLwB = oLw[b] / oNb, oLeB = oLe[b] / oNb, oNetB = oNet[b] / oNb;
                    sb.AppendLine($"{-85 + 10 * b,+5} {oSwB,6:0} {oLwB,6:0} {-oLeB,6:0} {-(oSwB + oLwB - oLeB - oNetB),6:0} {oNetB,6:+0;-0}");
                }
                Log(sb.ToString());
                Log($"médias globais: Ts {gTs / gArea - 273.15:0.0} °C (Terra ~15), OLR {gOlr / gArea:0} W/m² (Terra ~240), albedo planetário {gRef / gIns:0.000} (Terra ~0,30), " +
                    $"sol absorvido {(gIns - gRef) / gArea:0} W/m², desequilíbrio no topo {(gIns - gRef - gOlr) / gArea:+0.0;-0.0} W/m², fluxo para a superfície {gNet / gArea:+0.0;-0.0} W/m², " +
                    $"chuva {gP / gArea * 86400:0.00} mm/dia (Terra ~2,7), evaporação {gE / gArea * 86400:0.00}, nuvens {gC / gArea:0.00} (Terra ~0,65), água na coluna {gPw / gArea:0} kg/m² (Terra ~25)");
                var sp = new StringBuilder("pressão ao nível do mar por faixa, hPa, ano / dez-fev / jun-ago (85S..85N):");
                for (int b = 0; b < nb; b++)
                    sp.Append($" {-85 + 10 * b}:{slp[0, b] / Math.Max(1, nC[0, b]):0}/{slp[1, b] / Math.Max(1, nC[1, b]):0}/{slp[2, b] / Math.Max(1, nC[2, b]):0}");
                Log(sp.ToString());
                sp.Clear().Append("pressão ao nível do mar em pontos, hPa, dez-fev / jun-ago, modelo (real aproximado):");
                for (int k = 0; k < slpPts.Length; k++)
                    sp.Append($" {slpPts[k].n} {slpPt[1, k] / Math.Max(1, slpPtN[1]):0}/{slpPt[2, k] / Math.Max(1, slpPtN[2]):0} ({slpPts[k].djf:0}/{slpPts[k].jja:0});");
                Log(sp.ToString());
                Log("(real por faixa, aproximado: 1013 no equador, ~1018 a 30°, ~985 a 60S, ~1010 a 60N)");
                if (atm.VegetationOn)
                {
                    // vegetação: a que o clima do modelo pediria (mesma regra do shader) contra a real, por região
                    atm.ReadVegetation();
                    var vObs = ObsGrid.Load("noaa_veg");
                    Func<int, bool> landV = cV => atm.SurfaceKind[cV] > 0.5f && atm.SurfaceKind[cV] < 1.5f;
                    var fObs = vObs != null ? ObsClimatology.Bin(g, vObs, 0, landV) : null;
                    var gObs = vObs != null ? ObsClimatology.Bin(g, vObs, 1, landV) : null;
                    var regs = new (string n, float lat, float lon)[] { ("Amazônia", -4, -62), ("Cerrado", -14, -48), ("Congo", 0, 22), ("Sahel", 14, 5), ("Saara", 24, 10),
                        ("Índia", 22, 78), ("Sudeste Asiático", 15, 102), ("Sibéria", 60, 100), ("Canadá boreal", 55, -100), ("Planícies EUA", 40, -100), ("Leste EUA", 37, -82),
                        ("Europa", 50, 15), ("Austrália", -25, 135), ("Tundra", 68, 140) };
                    var vb = new StringBuilder("vegetação, modelo agora / a que o clima do modelo pede / real (floresta, campo); chuva do ano mm/dia, T do ano, mês mais quente:");
                    foreach (var rgV in regs)
                    {
                        double aV = 0, f0V = 0, g0V = 0, ftV = 0, fgV = 0, foV = 0, goV = 0, prV = 0, tyV = 0, twV = 0;
                        for (int cV = 0; cV < atm.NC; cV++)
                        {
                            if (!landV(cV)) continue;
                            double dlatV = g.Lat[cV] - rgV.lat, dlonV = Mathf.DeltaAngle(rgV.lon, g.Lon[cV]) * Math.Cos(rgV.lat * Math.PI / 180);
                            if (dlatV * dlatV + dlonV * dlonV > 25) continue;
                            var vV = atm.Veg[cV]; var vcV = atm.VegClim[cV];
                            float petV = Mathf.Max(0.15f * (vcV.y + 5f), 0.1f), aiV = vcV.x / petV;
                            float ftTV = Mathf.Clamp01((aiV - 0.5f) / 0.6f) * Mathf.Clamp01((vcV.w - 8f) / 6f);
                            float fgTV = (1 - ftTV) * Mathf.Clamp01((aiV - 0.08f) / 0.25f) * Mathf.Clamp01(vcV.w / 6f);
                            double wV = g.Area[cV];
                            aV += wV; f0V += vV.x * wV; g0V += vV.y * wV; ftV += ftTV * wV; fgV += fgTV * wV; prV += vcV.x * wV; tyV += vcV.y * wV; twV += vcV.w * wV;
                            if (fObs != null && !float.IsNaN(fObs[cV])) { foV += fObs[cV] * wV; goV += gObs[cV] * wV; }
                        }
                        if (aV > 0) vb.Append($" {rgV.n} {f0V / aV:0.00}/{g0V / aV:0.00} | {ftV / aV:0.00}/{fgV / aV:0.00} | {foV / aV:0.00}/{goV / aV:0.00}, chuva {prV / aV:0.0}, T {tyV / aV:0} / {twV / aV:0};");
                    }
                    Log(vb.ToString());
                }
                var sn = new StringBuilder("neve média na terra em jun-ago (kg/m², sem os mantos de gelo), 85S..85N:");
                for (int b = 0; b < nb; b++) sn.Append($" {-85 + 10 * b}:{snowJJA[b] / Math.Max(1, snowN[b]):0}");
                Log(sn.ToString());
                var cityLine = new StringBuilder($"cidades, janeiro médio °C (real) e dias com neve no chão em {(days - days / 2):0} dias:");
                for (int k = 0; k < cityPts.Length; k++) cityLine.Append($" {cityPts[k].n} {cityJan[k] / Math.Max(1, cityJanN):0.0} ({cityPts[k].jan:0.0}) neve {citySnow[k]};");
                Log(cityLine.ToString());
                var oroLine = new StringBuilder("chuva a barlavento/sotavento, mm/ano (real):");
                for (int k = 0; k < oroPts.Length; k++) oroLine.Append($" {oroPts[k].n} {oroP[k] / Math.Max(1, oroN):0} ({oroPts[k].mm:0});");
                Log(oroLine.ToString());
                if (cerM != null) LogCeres(atm, g, ceres, cerM, modN);
                var oLand = ObsGrid.Load("obs_t2m_terra");
                float[][] obsLand = null;
                if (oLand != null)
                {
                    obsLand = new float[12][];
                    for (int m = 0; m < 12; m++) obsLand[m] = ObsClimatology.Bin(g, oLand, m, c => atm.SurfaceKind[c] > 0.5f);
                }
                CoupledTest.Compare(g, atm, modM, modIce, modN, obsLand, null, null, "[AtmosTest]");
                var cities = new (string name, float lat, float lon)[]
                {
                    ("Reykjavik", 64.1f, -21.9f), ("Londres", 51.5f, -0.1f), ("Moscou", 55.8f, 37.6f), ("Yakutsk", 62.0f, 129.7f),
                    ("Winnipeg", 49.9f, -97.1f), ("Moosonee", 51.3f, -80.6f), ("Thunder Bay", 48.4f, -89.2f), ("Fairbanks", 64.8f, -147.7f), ("Vancouver", 49.3f, -123.1f), ("Cairo", 30.0f, 31.2f), ("Manaus", -3.1f, -60.0f),
                };
                var cs = new StringBuilder("jan/jul ao nível do mar, modelo (NOAA na célula):");
                foreach (var (name, la, lo) in cities)
                {
                    int c = g.LocateLatLon(la, lo, out _, out _);
                    string O(int m) => obsLand == null || float.IsNaN(obsLand[m][c]) ? "?" : obsLand[m][c].ToString("0");
                    cs.Append($" {name}{(atm.SurfaceKind[c] < 0.5f ? "(mar)" : "")} {modM[0][c] / Math.Max(1, modN[0]):0}/{modM[6][c] / Math.Max(1, modN[6]):0} ({O(0)}/{O(6)});");
                }
                Log(cs.ToString());
                Log("Terra (referência): jato a 200 hPa ~+30..40 m/s em 30-40° no inverno de cada hemisfério, alísios no chão -5..-7 m/s, ventos de oeste no chão ~+7 m/s em 50S; chuva máxima ~6-8 mm/dia perto do equador, mínimos ~1 em 20-30°.");
            }
            else
                Log("esperado (Held-Suarez, rotação normal): jatos de oeste de ~30 m/s perto de 45° em cima, ventos de leste no chão nos trópicos. Com a rotação invertida os sinais trocam.");
        }

        /// <summary>Floresta agora / pedida pelo clima e o verão do modelo, por região (para ver a vegetação andar ano a ano).</summary>
        /// <summary>Compara nuvens e radiação com o CERES EBAF: médias globais, faixas de latitude e regiões (DJF/JJA).</summary>
        static void LogCeres(AtmosphereModel atm, CubeGrid g, short[] obs, double[] mdl, int[] nMo)
        {
            int nc = atm.NC, st = 12 * nc;
            bool clr = obs.Length >= 7 * st;
            // 0-6 como no arquivo; 7 = efeito da nuvem no sol (céu limpo − tudo, W/m² refletidos a mais), 8 = efeito no infravermelho
            // (OLR de céu limpo − OLR); 9, 10 = nuvens baixas e altas do modelo (%, sem dado real)
            string[] nm = { "nuvens %", "SW refletido", "OLR", "sol no topo", "SW no chão", "SW céu limpo", "OLR céu limpo", "efeito nuvem SW", "efeito nuvem IV", "nuvens baixas %", "nuvens altas %" };
            double M0(int f, int m, int c) => mdl[f * st + m * nc + c] / Math.Max(1, nMo[m]);
            double M(int f, int m, int c) => f == 7 ? M0(1, m, c) - M0(5, m, c) : f == 8 ? M0(6, m, c) - M0(2, m, c) : f >= 9 ? M0(f - 2, m, c) : M0(f, m, c);
            double O0(int f, int m, int c) => obs[f * st + m * nc + c] / 10.0;
            double O(int f, int m, int c) => f == 7 ? O0(1, m, c) - O0(5, m, c) : f == 8 ? O0(6, m, c) - O0(2, m, c) : f >= 9 ? double.NaN : O0(f, m, c);
            var fGlob = clr ? new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 } : new[] { 0, 1, 2, 3, 4, 9, 10 };
            var sb = new StringBuilder("CERES, média global anual modelo/real:");
            foreach (int f in fGlob)
            {
                double a = 0, b = 0, w = 0;
                for (int c = 0; c < nc; c++) for (int m = 0; m < 12; m++) { if (nMo[m] == 0) continue; a += M(f, m, c) * g.Area[c]; b += O(f, m, c) * g.Area[c]; w += g.Area[c]; }
                sb.Append(f >= 9 ? $" {nm[f]} {a / w:0.0};" : $" {nm[f]} {a / w:0.0}/{b / w:0.0};");
            }
            Log(sb.ToString());
            foreach (int f in clr ? new[] { 0, 1, 2, 4, 5, 6, 7, 8, 9, 10 } : new[] { 0, 1, 2, 4, 9, 10 })
            {
                var zb = new StringBuilder($"CERES {nm[f]} por faixa (ano, modelo/real), 75S..75N:");
                for (int b = -75; b <= 75; b += 15)
                {
                    double a = 0, o = 0, w = 0;
                    for (int c = 0; c < nc; c++)
                    {
                        if (Math.Abs(g.Lat[c] - b) > 7.5f) continue;
                        for (int m = 0; m < 12; m++) { if (nMo[m] == 0) continue; a += M(f, m, c) * g.Area[c]; o += O(f, m, c) * g.Area[c]; w += g.Area[c]; }
                    }
                    zb.Append(f >= 9 ? $" {b}:{a / w:0}" : $" {b}:{a / w:0}/{o / w:0}");
                }
                Log(zb.ToString());
            }
            var regs = new (string n, float lat0, float lat1, float lon0, float lon1)[] {
                ("Amazônia", -10, 2, -70, -50), ("Congo", -5, 5, 12, 28), ("Saara", 18, 30, -10, 25), ("Arábia", 18, 28, 40, 55), ("Índia", 15, 28, 72, 88),
                ("Indonésia", -8, 5, 95, 125), ("estratos Peru", -25, -10, -90, -75), ("estratos Califórnia", 18, 32, -135, -118), ("Pacífico equatorial", -5, 5, -170, -110),
                ("Oceano Austral", -62, -48, -180, 180), ("Ártico", 70, 90, -180, 180), ("Sibéria", 55, 70, 90, 140), ("Canadá", 55, 70, -120, -80), ("Grandes Planícies", 33, 45, -105, -92), ("China leste", 25, 40, 105, 122) };
            int[][] seasons = { new[] { 11, 0, 1 }, new[] { 5, 6, 7 } };
            foreach (var r in regs)
            {
                var rb = new StringBuilder($"CERES {r.n} DJF | JJA, modelo/real:");
                for (int si = 0; si < 2; si++)
                {
                    rb.Append(si == 0 ? "" : " |");
                    foreach (int f in clr ? new[] { 0, 1, 4, 7, 8, 9, 10 } : new[] { 0, 1, 4, 9, 10 })
                    {
                        double a = 0, o = 0, w = 0;
                        for (int c = 0; c < nc; c++)
                        {
                            if (g.Lat[c] < r.lat0 || g.Lat[c] > r.lat1 || g.Lon[c] < r.lon0 || g.Lon[c] > r.lon1) continue;
                            foreach (int m in seasons[si]) { if (nMo[m] == 0) continue; a += M(f, m, c) * g.Area[c]; o += O(f, m, c) * g.Area[c]; w += g.Area[c]; }
                        }
                        if (w > 0) rb.Append(f >= 9 ? $" {nm[f]} {a / w:0};" : $" {nm[f]} {a / w:0}/{o / w:0};");
                    }
                }
                Log(rb.ToString());
            }
        }

        static string VegYearLine(AtmosphereModel atm)
        {
            atm.ReadVegetation(); atm.ReadLand();
            var g = atm.Grid;
            var regs = new (string n, float lat, float lon)[] { ("Amazônia", -4, -62), ("Congo", 0, 22), ("Sahel", 14, 5), ("Sibéria", 60, 100),
                ("Canadá", 55, -100), ("Leste EUA", 37, -82), ("Europa", 50, 15), ("Tundra", 68, 140) };
            var sb = new StringBuilder("floresta agora/pedida, verão °C, chuva mm/dia, água no solo kg/m²:");
            foreach (var r in regs)
            {
                double a = 0, f = 0, ft = 0, tw = 0, p = 0, sw = 0;
                for (int c = 0; c < atm.NC; c++)
                {
                    if (atm.SurfaceKind[c] < 0.5f || atm.SurfaceKind[c] > 1.5f) continue;
                    double dlat = g.Lat[c] - r.lat, dlon = Mathf.DeltaAngle(r.lon, g.Lon[c]) * Math.Cos(r.lat * Math.PI / 180);
                    if (dlat * dlat + dlon * dlon > 25) continue;
                    AtmosphereModel.VegetationTarget(atm.VegClim[c], out float t, out _);
                    double w = g.Area[c];
                    a += w; f += atm.Veg[c].x * w; ft += t * w; tw += atm.VegClim[c].w * w; p += atm.VegClim[c].x * w; sw += atm.Land[c].x * w;
                }
                if (a > 0) sb.Append($" {r.n} {f / a:0.00}/{ft / a:0.00} {tw / a:0.0} {p / a:0.0} {sw / a:0};");
            }
            return sb.ToString();
        }

        static int Band(float lat) => Mathf.Clamp((int)((lat + 90f) / 10f), 0, 17);

        static void Log(string s) => UnityEngine.Debug.Log("[AtmosTest] " + s);
    }
}
