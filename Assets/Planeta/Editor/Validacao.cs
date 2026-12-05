using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Validação automática: roda a Terra a partir da mesma partida equilibrada que o jogo usa,
    /// tira médias por mês e compara com observações (NOAA). Procura sozinha as regiões onde o modelo
    /// mais erra (manchas de células vizinhas com o mesmo erro), confere transportes, passagens
    /// e ruído de malha, e grava um relatório ranqueado.
    ///
    /// Menu: Planeta > Validar contra dados reais; ou em lote (de preferência num clone separado):
    ///   Unity.exe -batchmode -nographics -projectPath ... -executeMethod Planeta.Validacao.Run -quit -logFile val.log
    /// Variáveis de ambiente: PLANETA_VAL_YEARS (anos medidos, padrão 1), PLANETA_VAL_OUT (pasta; padrão Validacao/ no projeto).
    /// Saída: Validacao/AAAAMMDD-HHMM/ e cópia em Validacao/ultimo/ (relatorio.md, relatorio.json, metricas.tsv, mapas *.png).
    /// A ferramenta só lê o modelo: não muda física nem parâmetros.
    ///
    /// Com a atmosfera nova (placa de vídeo): PLANETA_VAL_ATMOS=1, SEM -nographics e SEM -quit (sai sozinho):
    ///   set PLANETA_VAL_ATMOS=1 &amp; Unity.exe -batchmode -projectPath ... -executeMethod Planeta.Validacao.Run -logFile val_atmos.log
    /// Roda no modo Play numa cena vazia, um dia simulado por quadro (a placa só recicla a memória temporária
    /// no fim do quadro). Depois da partida: atmosfera aquece 60 dias, roda acoplada PLANETA_VAL_ATMOS_SPINUP
    /// anos (padrão 1) sem medir, e mede como no modo normal. Saída em Validacao/ultimo-atmos/.
    /// </summary>
    [InitializeOnLoad]
    public static partial class Validacao
    {
        const string PlayKey = "Planeta.Validacao.Atmos";
        static IEnumerator<int> _co;
        static AtmosphereCoupler _coupler;   // para liberar a placa se der erro no meio

        static Validacao()
        {
            if (SessionState.GetBool(PlayKey, false)) EditorApplication.update += Tick;
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying) return;
            try
            {
                _co ??= RunCo(true);
                if (!_co.MoveNext()) FinishPlay(0);
            }
            catch (Exception e) { UnityEngine.Debug.LogException(e); FinishPlay(1); }
        }

        static void FinishPlay(int code)
        {
            SessionState.SetBool(PlayKey, false);
            EditorApplication.update -= Tick;
            _co = null;
            _coupler?.Dispose(); _coupler = null;
            EditorApplication.ExitPlaymode();
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly double[] MonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365 };
        static readonly string[] MonthName = { "jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez" };
        static readonly string[] SeasonName = { "DJF", "MAM", "JJA", "SON", "ANO" };
        static readonly string[] SeasonLong = { "inverno do norte (dez-fev)", "outono do sul / primavera do norte (mar-mai)", "verão do norte (jun-ago)", "primavera do sul / outono do norte (set-nov)", "média do ano" };
        static readonly int[][] SeasonMonths = { new[] { 11, 0, 1 }, new[] { 2, 3, 4 }, new[] { 5, 6, 7 }, new[] { 8, 9, 10 }, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 } };
        const double EarthKm = 6371.0;

        // ---------- Tipos do relatório ----------

        class Variable
        {
            public string Key, Name, Unit, Plus, Minus, Fmt = "0.0";
            public float Thr;
            public CubeGrid Grid;
            public bool NoiseOnly;           // ruído: só erro positivo, sem "real"
            public float[][] Model = new float[5][], Obs = new float[5][], Err = new float[5][];
            public float[] Offset;           // somado a modelo e real só para mostrar (ex.: altitude da célula)
            public string Note;
        }

        class Blob
        {
            public Variable V; public int Season; public List<int> Cells = new List<int>();
            public int Peak; public float PeakErr, MeanErr, ModelMean, ObsMean, AreaKkm2, Severity, CLat, CLon;
        }

        class Finding
        {
            public string Kind, Key, Title, Where, Detail; public float Severity;
            public float Lat = float.NaN, Lon = float.NaN, Model = float.NaN, Obs = float.NaN, Err = float.NaN;
            public string Seasons = "";
        }

        // ---------- Entrada ----------

        [MenuItem("Planeta/Validar contra dados reais")]
        public static void Run()
        {
            if (Environment.GetEnvironmentVariable("PLANETA_VAL_ATMOS") == "1")
            {
                // com a atmosfera: modo Play, um dia por quadro (veja o cabeçalho)
                SessionState.SetBool(PlayKey, true);
                Environment.SetEnvironmentVariable("PLANETA_NO_BOOT", "1");
                UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.DefaultGameObjects);
                EditorApplication.update += Tick;
                EditorApplication.EnterPlaymode();
                return;
            }
            try { var e = RunCo(false); while (e.MoveNext()) { } }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        static IEnumerator<int> RunCo(bool atmos)
        {
            var swAll = Stopwatch.StartNew();
            int years = 1;
            if (int.TryParse(Environment.GetEnvironmentVariable("PLANETA_VAL_YEARS"), out var y) && y > 0) years = y;
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string baseOut = Environment.GetEnvironmentVariable("PLANETA_VAL_OUT");
            if (string.IsNullOrEmpty(baseOut)) baseOut = Path.Combine(projectRoot, "Validacao");
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", Inv);
            string outDir = Path.Combine(baseOut, stamp + (atmos ? "-atmos" : "")), lastDir = Path.Combine(baseOut, atmos ? "ultimo-atmos" : "ultimo");
            Directory.CreateDirectory(outDir);

            // 1) a mesma partida do jogo (presets do jogo, depois o cache deste PC; calcula se faltar)
            Log("preparando a partida da Terra (a mesma do jogo)");
            var runner = SimulationRunner.ForEarth(PlanetData.LoadEarth(), SimulationController.DefaultSpinupYears);
            runner.BakedDir = Path.Combine(Application.streamingAssetsPath, "partida");
            runner.CacheDir = Path.Combine(Application.persistentDataPath, "equilibrio");
            var swPrep = Stopwatch.StartNew();
            runner.PrepareBlocking(null);
            var climate = runner.Climate; var ocean = runner.Ocean;
            if (Environment.GetEnvironmentVariable("PLANETA_ADV_CONS") == "1") { climate.ConservativeAdvection = true; Log("advecção conservativa LIGADA (teste)"); }
            if (Environment.GetEnvironmentVariable("PLANETA_EK_SPLIT") == "1") { climate.EkmanHeatSplit = true; Log("células rasas de Ekman LIGADAS (teste)"); }
            if (Environment.GetEnvironmentVariable("PLANETA_EDGE_FLUX") == "1") { climate.UseEdgeFlux = true; Log("vazão do oceano pelas arestas LIGADA (teste)"); }
            // teste: camada de mistura sazonal ligada só nos anos medidos (a partida é a de sempre)
            if (Environment.GetEnvironmentVariable("PLANETA_MLD") == "1") {
                climate.SeasonalMixedLayer = true;
                if (float.TryParse(Environment.GetEnvironmentVariable("PLANETA_MLD_MIN"), NumberStyles.Float, Inv, out float mm)) climate.MldMinFrac = mm;
                Log($"camada de mistura sazonal LIGADA (teste), MldMinFrac {climate.MldMinFrac}");
            }
            var cg = climate.Grid; var og = ocean.Grid;
            var map = SimulationRunner.ClimateToOceanVertex(runner.Planet);
            string startFrom = runner.LoadedStartFrom;
            // estabilidade: guarda o primeiro momento em que a temperatura sai do plausível
            string blowPhase = null; double blowDay = 0; int blowCell = -1; float blowVal = 0;
            void CheckBlow(string phase)
            {
                if (blowPhase != null) return;
                for (int c = 0; c < climate.Count; c++)
                {
                    float t = climate.T[c];
                    if (float.IsNaN(t) || Math.Abs(t) > 90f) { blowPhase = phase; blowDay = climate.Day; blowCell = c; blowVal = t; return; }
                }
            }
            if (startFrom == null && climate.CompletedYears > 0) startFrom = "calculada agora (e guardada no cache)";
            if (startFrom == null)
            {
                // Sem partida salva, PrepareBlocking não aquece o clima (o laço do aquecimento para porque
                // _resetRequested começa true fora da thread) e não salva a partida. Aqui o clima é aquecido
                // como o jogo faz (correntes paradas no oceano equilibrado), para a medida valer.
                int warm = (int)(SimulationController.DefaultSpinupYears * ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
                SimulationRunner.SampleOcean(ocean, climate, map);
                for (int s = 0; s < warm; s++) { climate.Step(); if (s % 6 == 0) CheckBlow("aquecimento do clima"); }
                startFrom = $"sem partida salva: oceano do cache/equilíbrio, clima aquecido {SimulationController.DefaultSpinupYears} anos aqui";
            }
            Log($"partida {runner.StartKey():x8}: {startFrom} ({swPrep.Elapsed.TotalSeconds:0} s)");

            // 1b) atmosfera nova (opcional): aquece sozinha 60 dias sobre o mar da partida e roda acoplada sem medir
            AtmosphereCoupler coupler = null;
            float[] sstK = null;
            if (atmos)
            {
                if (!AtmosphereModel.Supported) throw new Exception("sem compute shaders (rodou com -nographics?)");
                coupler = _coupler = new AtmosphereCoupler(new AtmosphereModel(cg, runner.Planet.ClimateTerrain));
                var atm = coupler.Atm;
                atm.OmegaRadS = ocean.OmegaRadS; atm.RadiusM = ocean.RadiusM;
                atm.ObliquityDeg = climate.ObliquityDeg; atm.Eccentricity = climate.Eccentricity; atm.PerihelionLonDeg = climate.PerihelionLonDeg;
                atm.SolarConstant = climate.SolarConstant; atm.Co2Ppm = climate.Co2Ppm;
                atm.Setup();
                sstK = new float[atm.NC];
                AtmosphereCoupler.SeaTemperatureFromClimate(climate, sstK);
                atm.SetSeaTemperature(sstK); atm.SetSeaIce(climate.IceThick);
                // vegetação como no jogo (antes do ResetRest, para o solo partir a 70% das raízes); parada durante a validação
                bool vegOk = false;
                if (Environment.GetEnvironmentVariable("PLANETA_VAL_VEG") != "0")
                {
                    var tAnn = (float[])climate.AnnualMean.Clone();
                    vegOk = runner.IsEarth && Vegetation.StartObserved(atm, tAnn);
                    if (!vegOk) Vegetation.StartGuess(atm, tAnn);
                    atm.VegetationDynamic = false;
                }
                atm.ResetRest();
                atm.Day = climate.Day - 60.0;
                for (int d = 0; d < 60; d++) { atm.Advance(coupler.StepsPerHour * 24); yield return 0; }
                atm.TakeCouplingAverages();
                int spinYears = 1;
                if (int.TryParse(Environment.GetEnvironmentVariable("PLANETA_VAL_ATMOS_SPINUP"), out var sy) && sy >= 0) spinYears = sy;
                int spinSteps = (int)(spinYears * ClimateModel.DaysPerYear * 24.0);
                var swSpin = Stopwatch.StartNew();
                for (int s = 0; s < spinSteps; s++)
                {
                    CoupledHour(coupler, sstK, climate, ocean, map);
                    if (s % 24 == 23) yield return 0;
                    if (s % 2000 == 0) Log($"  atmosfera acoplada, ajuste {100 * s / Math.Max(1, spinSteps)}%");
                }
                startFrom += $" · COM ATMOSFERA ({(atm.VegetationOn ? (vegOk ? "vegetação real" : "vegetação estimada") : "sem vegetação")}, aquecida 60 dias + {spinYears} ano(s) acoplada, {swSpin.Elapsed.TotalSeconds:0} s)";
                Log($"atmosfera pronta: {startFrom}");
            }

            // 2) roda e tira médias mensais
            int C = climate.Count, O = ocean.Cells;
            var sumT = new double[12][]; var sumIce = new double[12][]; var nM = new int[12];
            for (int m = 0; m < 12; m++) { sumT[m] = new double[C]; sumIce[m] = new double[C]; }
            var sumS = new double[O]; var sumH = new double[O]; var roughH = new double[O]; var roughS = new double[O]; int nO = 0;
            var lapse = new float[C];
            var transportNames = new[] { "AMOC", "Florida", "Bering", "Indonesia" };
            var trSum = new double[transportNames.Length, 12]; var trN = new int[12];
            var atmAcc = coupler != null ? new AtmosAccum(C) : null;
            int stepsPerYear = (int)(ClimateModel.DaysPerYear * 86400.0 / ClimateModel.StepSeconds);
            int total = years * stepsPerYear;
            var cor = new Correntes(ocean, climate, OceanH0());   // correntes para comparar com o ECCO
            var swRun = Stopwatch.StartNew();
            for (int s = 0; s < total; s++)
            {
                if (coupler != null)
                {
                    CoupledHour(coupler, sstK, climate, ocean, map);
                    if (s % 24 == 23) yield return 0;
                }
                else
                {
                    double doyLag = climate.DayOfYear - 25.0;
                    if (doyLag < 0) doyLag += ClimateModel.DaysPerYear;
                    climate.SunPosition(doyLag, out double dec, out _);
                    ocean.Step((float)(dec * 180.0 / Math.PI), climate.DayOfYear);
                    SimulationRunner.SampleOcean(ocean, climate, map);
                    climate.Step();
                }

                if (s % 6 == 3)
                {
                    CheckBlow("ano medido");
                    climate.UpdateDiagnostics();
                    int m = MonthOf(climate.DayOfYear);
                    var st = sumT[m]; var si = sumIce[m];
                    for (int c = 0; c < C; c++) { st[c] += climate.AirT[c]; si[c] += climate.IceSea[c]; }
                    nM[m]++;
                    atmAcc?.Sample(coupler.Atm, m);
                }
                if (s % 24 == 12)
                {
                    for (int c = 0; c < O; c++)
                    {
                        if (!ocean.Ocean[c]) continue;
                        sumS[c] += ocean.S[c]; sumH[c] += ocean.Hd[c];
                        roughH[c] += LocalRough(og, ocean.Ocean, ocean.Hd, c);
                        roughS[c] += LocalRough(og, ocean.Ocean, ocean.S, c);
                    }
                    nO++;
                    int m = MonthOf(climate.DayOfYear);
                    trSum[0, m] += ocean.NorthwardTransportSv(26.5f, -82f, -12f);
                    trSum[1, m] += ocean.NorthwardTransportSv(27f, -81f, -78f);
                    trSum[2, m] += ocean.StraitFlowSv(64.5f, 67.5f, -172f, -164f) + ocean.NorthwardTransportSv(66f, -172f, -164f);
                    trSum[3, m] += ocean.NorthwardTransportSv(-9f, 114f, 135f);
                    trN[m]++;
                    cor.Sample(m);
                }
                if (s % 2000 == 0) Log($"  medindo {100 * s / total}%");
            }
            climate.UpdateDiagnostics();
            for (int c = 0; c < C; c++) lapse[c] = climate.AirT[c] - climate.SurfaceT[c];
            double runSec = swRun.Elapsed.TotalSeconds;
            Log($"{years} ano(s) medidos em {runSec:0} s");

            var seasonalLines = new List<string>();
            var modelT = new float[12][]; var modelIce = new float[12][]; var badT = new bool[C];
            for (int m = 0; m < 12; m++)
            {
                modelT[m] = new float[C]; modelIce[m] = new float[C];
                for (int c = 0; c < C; c++)
                {
                    modelT[m][c] = nM[m] > 0 ? (float)(sumT[m][c] / nM[m]) : float.NaN;
                    if (Math.Abs(modelT[m][c]) > 90f) { modelT[m][c] = float.NaN; badT[c] = true; }   // valor que explodiu: fora das comparações
                    modelIce[m][c] = nM[m] > 0 ? (float)(sumIce[m][c] / nM[m]) : float.NaN;
                }
            }

            // 3) observações nas mesmas células
            var obsLand = ObsGrid.Load("obs_t2m_terra");
            var obsSst = ObsGrid.Load("noaa_sst");
            var obsIce = ObsGrid.Load("obs_gelo");
            var obsSalt = ObsGrid.Load("noaa_woa_salt");
            var obsWoaT = ObsGrid.Load("noaa_woa_temp");
            var missing = new List<string>();
            if (obsLand == null) missing.Add("obs_t2m_terra (rode Tools/fetch_validacao.py)");
            if (obsIce == null) missing.Add("obs_gelo (rode Tools/fetch_validacao.py)");
            if (obsSst == null) missing.Add("noaa_sst"); if (obsSalt == null) missing.Add("noaa_woa_salt"); if (obsWoaT == null) missing.Add("noaa_woa_temp");

            Func<int, bool> land = c => !climate.IsOcean(c), sea = c => climate.IsOcean(c), oceanCell = c => ocean.Ocean[c];
            var vars = new List<Variable>();

            if (obsLand != null)
            {
                var v = new Variable { Key = "T_terra", Name = "Temperatura do ar sobre a terra", Unit = "°C", Plus = "quente demais", Minus = "fria demais", Thr = 3f, Grid = cg,
                    Note = "Estações GHCN-M (1991-2020) levadas ao nível do mar com 6,5 K/km e comparadas ao T do modelo ao nível do mar; os valores mostrados voltam para a altitude média da célula do modelo." };
                v.Offset = new float[C]; for (int c = 0; c < C; c++) v.Offset[c] = -lapse[c];
                var obsM = new float[12][];
                for (int m = 0; m < 12; m++) obsM[m] = ObsClimatology.Bin(cg, obsLand, m, land);
                FillSeasons(v, modelT, obsM, x => x);
                vars.Add(v);
            }
            if (obsSst != null)
            {
                var v = new Variable { Key = "TSM", Name = "Temperatura da superfície do mar", Unit = "°C", Plus = "quente demais", Minus = "fria demais", Thr = 2f, Grid = cg,
                    Note = "OISST v2.1 (1991-2020). No modelo, a temperatura da camada de mistura (no mínimo -1,8 °C, o congelamento)." };
                var obsM = new float[12][];
                for (int m = 0; m < 12; m++) { obsM[m] = ObsClimatology.Bin(cg, obsSst, m, sea); }
                FillSeasons(v, modelT, obsM, x => Math.Max(x, -1.8f));
                vars.Add(v);
                // mares fechados: ciclo do ano da TSM, modelo / real, por mês (média da caixa)
                var boxes = new (string name, float la0, float la1, float lo0, float lo1)[]
                {
                    ("Mediterrâneo oeste", 36f, 44f, -5f, 10f), ("Mediterrâneo central", 33f, 42f, 10f, 20f), ("Mediterrâneo leste", 31f, 38f, 20f, 36f),
                    ("Mar Negro", 41f, 47f, 27f, 42f), ("Mar Vermelho", 13f, 28f, 33f, 43f),
                };
                foreach (var bx in boxes)
                {
                    var sbm = new StringBuilder($"TSM por mês, modelo/real (°C), {bx.name}:");
                    int nCells = 0;
                    for (int m = 0; m < 12; m++)
                    {
                        double sm = 0, so = 0, w = 0;
                        for (int c = 0; c < C; c++)
                        {
                            if (!sea(c)) continue;
                            float la = cg.Lat[c], lo = cg.Lon[c];
                            if (la < bx.la0 || la >= bx.la1 || lo < bx.lo0 || lo >= bx.lo1) continue;
                            float mt = modelT[m][c], ot = obsM[m] != null ? obsM[m][c] : float.NaN;
                            if (float.IsNaN(mt) || float.IsNaN(ot)) continue;
                            sm += Math.Max(mt, -1.8f) * cg.Area[c]; so += ot * cg.Area[c]; w += cg.Area[c];
                            if (m == 0) nCells++;
                        }
                        sbm.Append(w > 0 ? $" {MonthName[m]} {(sm / w).ToString("0.0", Inv)}/{(so / w).ToString("0.0", Inv)}" : $" {MonthName[m]} ?");
                    }
                    sbm.Append($" ({nCells} células)");
                    Log(sbm.ToString());
                    seasonalLines.Add(sbm.ToString());
                }
            }
            if (obsIce != null)
            {
                var v = new Variable { Key = "Gelo", Name = "Gelo marinho (fração da célula)", Unit = "", Plus = "gelo demais", Minus = "gelo de menos", Thr = 0.3f, Grid = cg, Fmt = "0.00",
                    Note = "OISST v2.1, dias 1 e 15 de cada mês de 2011-2020. No modelo, IceSea do clima (vem da temperatura)." };
                var obsM = new float[12][];
                for (int m = 0; m < 12; m++) obsM[m] = ObsClimatology.Bin(cg, obsIce, m, sea);
                FillSeasons(v, modelIce, obsM, x => x);
                vars.Add(v);
            }
            float[] sAnn = new float[O], hAnn = new float[O];
            for (int c = 0; c < O; c++) { sAnn[c] = ocean.Ocean[c] && nO > 0 ? (float)(sumS[c] / nO) : float.NaN; hAnn[c] = ocean.Ocean[c] && nO > 0 ? (float)(sumH[c] / nO) : float.NaN; }
            if (obsSalt != null)
            {
                var v = new Variable { Key = "Sal", Name = "Salinidade da superfície", Unit = "g/kg", Plus = "salgada demais", Minus = "doce demais", Thr = 1f, Grid = og, Fmt = "0.00",
                    Note = "WOA23 a 0 m, média do ano. O modelo puxa devagar para este mesmo dado (SaltRestoreYears), então erro grande aqui é forte." };
                var surf = obsSalt.MeanOfLayers(Enumerable.Range(0, 12).Select(m => m * 8).ToArray());
                v.Model[4] = sAnn; v.Obs[4] = ObsClimatology.Bin(og, obsSalt, surf, oceanCell);
                v.Err[4] = Sub(v.Model[4], v.Obs[4]);
                vars.Add(v);
            }
            float h0 = OceanH0();
            if (obsWoaT != null)
            {
                var v = new Variable { Key = "Termoclina", Name = "Profundidade da termoclina nos trópicos (relevo)", Unit = "m", Plus = "funda demais", Minus = "rasa demais", Thr = 40f, Grid = og, Fmt = "0",
                    Note = $"Isoterma de 20 °C do WOA23 (média do ano) contra H0 + h do modelo (H0 = {h0:0} m), as duas medidas a partir da sua própria média entre 20S e 20N: compara a forma (inclinação leste-oeste, cristas e vales), não a profundidade absoluta." };
                int nPix = obsWoaT.W * obsWoaT.H;
                var d20 = new float[nPix];
                for (int p = 0; p < nPix; p++)
                {
                    double s = 0; int k = 0;
                    for (int m = 0; m < 12; m++) { float d = ObsClimatology.DepthOfIsotherm(obsWoaT, m, p, 20f, ObsClimatology.WoaDepths); if (!float.IsNaN(d)) { s += d; k++; } }
                    d20[p] = k == 12 ? (float)(s / k) : float.NaN;
                }
                var obsD = ObsClimatology.Bin(og, obsWoaT, d20, c => ocean.Ocean[c] && Math.Abs(og.Lat[c]) <= 25f);
                var modD = new float[O];
                for (int c = 0; c < O; c++) modD[c] = float.IsNaN(obsD[c]) ? float.NaN : h0 + hAnn[c];
                float mm = MeanIn(og, modD, 20f), mo = MeanIn(og, obsD, 20f);
                for (int c = 0; c < O; c++) { modD[c] -= mm; obsD[c] -= mo; }
                v.Model[4] = modD; v.Obs[4] = obsD; v.Err[4] = Sub(modD, obsD);
                vars.Add(v);
            }
            // correntes contra o ECCO (mapas de velocidade, seções, AMOC por latitude, calor)
            var eccoScalars = new List<(string key, string name, float model, float obs, float tol, string unit, string src)>();
            string eccoMd = EccoCompare(cor, ocean, vars, eccoScalars, missing);

            // ruído de malha (serrilhado): |valor - média dos 4 vizinhos|, média no tempo
            var noiseVars = new List<Variable>();
            foreach (var (key, name, unit, arr, floor) in new[] { ("Ruido_h", "Serrilhado na termoclina (ruído de célula em h)", "m", roughH, 5f), ("Ruido_sal", "Serrilhado na salinidade (ruído de célula)", "g/kg", roughS, 0.15f) })
            {
                var r = new float[O];
                for (int c = 0; c < O; c++) r[c] = ocean.Ocean[c] && nO > 0 ? (float)(arr[c] / nO) : float.NaN;
                float med = Median(r);
                var v = new Variable { Key = key, Name = name, Unit = unit, Plus = "serrilhado", Minus = "", Thr = Math.Max(floor, 3f * med), Grid = og, NoiseOnly = true, Fmt = unit == "m" ? "0.0" : "0.00",
                    Note = $"Média no tempo de |valor - média dos 4 vizinhos| em cada célula. Limite = maior entre {floor.ToString(Inv)} {unit} e 3 x a mediana do oceano ({med.ToString("0.00", Inv)} {unit}). O real é liso nessa escala." };
                v.Model[4] = r; v.Err[4] = r;
                noiseVars.Add(v);
            }

            // 5a) atmosfera contra o ERA5 (só com a atmosfera nova)
            var scalars = new List<(string key, string name, float model, float obs, float tol, string unit, string src)>();
            if (atmAcc != null) AddAtmosVariables(atmAcc, cg, vars, scalars, missing);

            // 4) manchas de erro, agrupadas por região
            var findings = new List<Finding>();
            var allBlobs = new List<Blob>();
            foreach (var v in vars.Concat(noiseVars))
            {
                var blobs = new List<Blob>();
                for (int s = 0; s < 5; s++) if (v.Err[s] != null) blobs.AddRange(FindBlobs(v, s));
                allBlobs.AddRange(blobs);
                foreach (var g in GroupBlobs(blobs)) findings.Add(BlobFinding(g));
            }

            // 5) números globais (transportes, extensão do gelo, média global)
            float[] tr = new float[transportNames.Length];
            for (int k = 0; k < tr.Length; k++)
            {
                double s = 0; int n = 0;
                for (int m = 0; m < 12; m++) { s += trSum[k, m]; n += trN[m]; }
                tr[k] = n > 0 ? (float)(s / n) : float.NaN;
            }
            scalars.Add(("AMOC", "AMOC a 26,5 N (transporte da camada de cima para o norte)", tr[0], 16.9f, 3f, "Sv", "RAPID 2004-2020"));
            scalars.Add(("Florida", "Corrente da Flórida a 27 N", tr[1], 31f, 6f, "Sv", "cabo da Flórida, Meinen et al. 2010"));
            scalars.Add(("Bering", "Vazão no estreito de Bering (para o norte)", tr[2], 0.9f, 0.35f, "Sv", "Woodgate 2018"));
            scalars.Add(("Indonesia", "Passagem da Indonésia a 9 S (negativo = para o Índico)", tr[3], -15f, 5f, "Sv", "INSTANT, Gordon et al. 2010"));
            scalars.AddRange(eccoScalars);
            float tGlob = 0; { double s = 0, w = 0; for (int m = 0; m < 12; m++) for (int c = 0; c < C; c++) { if (float.IsNaN(modelT[m][c])) continue; s += (modelT[m][c] - lapse[c]) * cg.Area[c]; w += cg.Area[c]; } tGlob = w > 0 ? (float)(s / w) : float.NaN; }
            scalars.Add(("T_global", "Temperatura média global da superfície", tGlob, 14.5f, 1f, "°C", "NOAA 1991-2020 (aprox.)"));
            if (obsIce != null)
            {
                var obsM = new float[12][];
                for (int m = 0; m < 12; m++) obsM[m] = ObsClimatology.Bin(cg, obsIce, m, sea);
                foreach (var (hemi, north, months) in new[] { ("N", true, new[] { 2, 8 }), ("S", false, new[] { 1, 8 }) })
                    foreach (int m in months)
                    {
                        float me = Extent(cg, modelIce[m], sea, north), ob = Extent(cg, obsM[m], sea, north);
                        scalars.Add(($"Gelo_{hemi}_{MonthName[m]}", $"Extensão do gelo marinho {(north ? "norte" : "sul")} em {MonthName[m]} (células com 15% ou mais)", me, ob, Math.Max(1.5f, 0.25f * ob), "milhões de km²", "OISST 2011-2020 na mesma malha"));
                    }
            }
            foreach (var sc in scalars)
            {
                if (float.IsNaN(sc.model)) continue;
                float e = sc.model - sc.obs;
                float sev = Math.Abs(e) / sc.tol;
                if (sev < 1f) continue;
                findings.Add(new Finding
                {
                    Kind = "numero", Key = sc.key, Title = sc.name, Where = "global", Severity = sev,
                    Model = sc.model, Obs = sc.obs, Err = e,
                    Detail = $"modelo {sc.model.ToString("0.0", Inv)} {sc.unit}, real {sc.obs.ToString("0.0", Inv)} {sc.unit} ({sc.src}); tolerância ±{sc.tol.ToString("0.0", Inv)}"
                });
            }

            if (blowPhase != null)
            {
                int nBad = badT.Count(b => b);
                findings.Add(new Finding
                {
                    Kind = "instabilidade", Key = "T_instavel", Severity = 100f,
                    Title = "Temperatura instável: o clima explode numericamente",
                    Where = $"{PlaceName(cg.Lat[blowCell], cg.Lon[blowCell])} ({LatLon(cg.Lat[blowCell], cg.Lon[blowCell])})",
                    Lat = cg.Lat[blowCell], Lon = cg.Lon[blowCell], Model = blowVal,
                    Detail = $"passou de 90 °C em módulo pela primeira vez durante o {blowPhase}, no dia {blowDay:0} da simulação (valor {blowVal.ToString("G3", Inv)} °C); " +
                             $"{nBad} células do clima ficaram fora do plausível na média de algum mês e saíram das comparações de temperatura. Sinal alternado de célula em célula = instabilidade do passo explícito (pesos de vizinhos somando mais que 1)."
                });
            }

            // 6) passagens de água que deveriam estar abertas ou fechadas
            var passages = new (string name, bool open, string res)[]
            {
                ("Panamá", false, Connected(ocean, 15.5, -75.5, 4.5, -85.5, -2, 25, -100, -65)),
                ("Suez", false, Connected(ocean, 33.5, 30.5, 25.5, 35.5, 20, 40, 20, 45)),
                ("Gibraltar", true, Connected(ocean, 36.5, -10.5, 37.5, 4.0, 30, 45, -15, 8)),
                ("Bering", true, Connected(ocean, 60.0, -178.0, 70.0, -166.0, 55, 75, -195, -155)),
                ("Drake", true, Connected(ocean, -58, -75, -58, -50, -66, -50, -85, -40)),
                ("Malaca", true, Connected(ocean, 6.0, 95.5, 5.5, 105.5, -2, 15, 92, 110)),
                ("Dinamarca (Groenlândia-Islândia)", true, Connected(ocean, 68.5, -20.0, 62.0, -36.0, 60, 72, -42, -12)),
                ("Bab-el-Mandeb (Mar Vermelho)", true, Connected(ocean, 20.0, 38.5, 12.5, 47.0, 10, 25, 35, 52)),
                ("Estreito da Flórida", true, Connected(ocean, 25.0, -90.0, 27.0, -77.0, 20, 31, -98, -74)),
            };
            foreach (var p in passages)
            {
                bool got = p.res == "True";
                if (got == p.open) continue;
                findings.Add(new Finding
                {
                    Kind = "passagem", Key = "passagem_" + p.name, Title = $"Passagem {p.name} {(got ? "aberta" : "fechada")} no modelo (no real é {(p.open ? "aberta" : "fechada")})",
                    Where = p.name, Severity = 10f, Detail = got ? "a água passa de um lado para o outro" : p.res
                });
            }

            findings.Sort((a, b) => b.Severity.CompareTo(a.Severity));

            // 7) métricas globais, comparação com a última validação, mapas e relatório
            var metrics = new List<(string key, float val)>();
            foreach (var v in vars)
                for (int s = 0; s < 5; s++)
                {
                    if (v.Err[s] == null) continue;
                    Stats(v.Grid, v.Err[s], out float bias, out float rmse, out _);
                    metrics.Add(($"{v.Key}.vies.{SeasonName[s]}", bias));
                    metrics.Add(($"{v.Key}.rmse.{SeasonName[s]}", rmse));
                }
            foreach (var v in noiseVars) { Stats(v.Grid, v.Err[4], out float mean, out _, out _); metrics.Add(($"{v.Key}.media", mean)); }
            foreach (var sc in scalars) metrics.Add(($"{sc.key}.erro", sc.model - sc.obs));
            foreach (var p in passages) metrics.Add(($"passagem_{p.name}.erro", (p.res == "True") == p.open ? 0f : 1f));
            metrics.Add(("achados.severidade_total", findings.Sum(f => f.Severity)));
            metrics.Add(("modo.atmos", atmos ? 1f : 0f));
            var prev = ReadMetrics(Path.Combine(lastDir, "metricas.tsv"));

            var maps = WriteMaps(outDir, vars.Concat(noiseVars).ToList(), climate);

            string commit = Git(projectRoot, "rev-parse --short HEAD");
            var md = Report(stamp, commit, startFrom, runner.StartKey(), years, runSec, findings, vars, noiseVars, scalars, passages, metrics, prev, maps, missing, climate, eccoMd);
            if (seasonalLines.Count > 0) md += "\n## Mares fechados: TSM por mês (modelo/real)\n\n" + string.Join("\n", seasonalLines.Select(l => "- " + l)) + "\n";
            File.WriteAllText(Path.Combine(outDir, "relatorio.md"), md, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outDir, "relatorio.json"), Json(stamp, commit, years, findings, metrics, scalars), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(outDir, "metricas.tsv"), string.Join("\n", metrics.Select(m => m.key + "\t" + m.val.ToString("R", Inv))) + "\n", new UTF8Encoding(false));

            if (Directory.Exists(lastDir)) Directory.Delete(lastDir, true);
            Directory.CreateDirectory(lastDir);
            foreach (var f in Directory.GetFiles(outDir)) File.Copy(f, Path.Combine(lastDir, Path.GetFileName(f)));

            Log($"{findings.Count} discrepâncias; as 5 maiores:");
            foreach (var f in findings.Take(5)) Log($"  [{f.Severity:0.0}] {f.Title} — {f.Where}: {f.Detail}");
            Log($"relatório em {outDir} (cópia em {lastDir}); total {swAll.Elapsed.TotalSeconds:0} s");
            coupler?.Dispose(); _coupler = null;
            Log("Validacao concluída");
        }

        /// <summary>Uma hora com a atmosfera: mar para a atmosfera, fluxos da atmosfera, oceano e clima.</summary>
        static void CoupledHour(AtmosphereCoupler coupler, float[] sstK, ClimateModel climate, OceanModel ocean, int[] map)
        {
            var atm = coupler.Atm;
            AtmosphereCoupler.SeaTemperatureFromClimate(climate, sstK);
            atm.SetSeaTemperature(sstK); atm.SetSeaIce(climate.IceThick);
            atm.Advance(coupler.StepsPerHour);
            var d = coupler.TakeNow();
            if (d == null) throw new Exception("a atmosfera não devolveu fluxos");
            coupler.Apply(d, climate, ocean);
            double doyLag = climate.DayOfYear - 25.0;
            if (doyLag < 0) doyLag += ClimateModel.DaysPerYear;
            climate.SunPosition(doyLag, out double dec, out _);
            ocean.Step((float)(dec * 180.0 / Math.PI), climate.DayOfYear);
            SimulationRunner.SampleOcean(ocean, climate, map);
            climate.Step();
        }

        // ---------- Médias e erros ----------

        static int MonthOf(double doy)
        {
            double d = doy * 365.0 / ClimateModel.DaysPerYear;
            for (int m = 0; m < 12; m++) if (d < MonthStart[m + 1]) return m;
            return 11;
        }

        static void FillSeasons(Variable v, float[][] modelMonthly, float[][] obsMonthly, Func<float, float> modelMap)
        {
            int n = v.Grid.CellCount;
            for (int s = 0; s < 5; s++)
            {
                var mo = new float[n]; var ob = new float[n];
                var ms = SeasonMonths[s];
                for (int c = 0; c < n; c++)
                {
                    double a = 0, b = 0; bool ok = true;
                    foreach (int m in ms)
                    {
                        float x = modelMonthly[m][c], o = obsMonthly[m][c];
                        if (float.IsNaN(x) || float.IsNaN(o)) { ok = false; break; }
                        a += modelMap(x); b += o;
                    }
                    mo[c] = ok ? (float)(a / ms.Length) : float.NaN;
                    ob[c] = ok ? (float)(b / ms.Length) : float.NaN;
                }
                v.Model[s] = mo; v.Obs[s] = ob; v.Err[s] = Sub(mo, ob);
            }
        }

        static float[] Sub(float[] a, float[] b)
        {
            var o = new float[a.Length];
            for (int i = 0; i < a.Length; i++) o[i] = (float.IsNaN(a[i]) || float.IsNaN(b[i])) ? float.NaN : a[i] - b[i];
            return o;
        }

        static float MeanIn(CubeGrid g, float[] f, float latAbs)
        {
            double s = 0, w = 0;
            for (int c = 0; c < f.Length; c++) if (!float.IsNaN(f[c]) && Math.Abs(g.Lat[c]) <= latAbs) { s += f[c] * g.Area[c]; w += g.Area[c]; }
            return w > 0 ? (float)(s / w) : 0f;
        }

        static void Stats(CubeGrid g, float[] e, out float bias, out float rmse, out float areaMkm2)
        {
            double s = 0, s2 = 0, w = 0;
            for (int c = 0; c < e.Length; c++) { if (float.IsNaN(e[c])) continue; s += e[c] * g.Area[c]; s2 += e[c] * e[c] * g.Area[c]; w += g.Area[c]; }
            bias = w > 0 ? (float)(s / w) : float.NaN; rmse = w > 0 ? (float)Math.Sqrt(s2 / w) : float.NaN;
            areaMkm2 = (float)(w * EarthKm * EarthKm / 1e6);
        }

        static float Median(float[] a)
        {
            var l = a.Where(x => !float.IsNaN(x)).OrderBy(x => x).ToList();
            return l.Count > 0 ? l[l.Count / 2] : 0f;
        }

        static float LocalRough(CubeGrid g, bool[] ocean, float[] f, int c)
        {
            float m = 0;
            for (int e = 0; e < 4; e++) { int nb = g.Nb[4 * c + e]; if (!ocean[nb]) return 0f; m += f[nb]; }
            return Math.Abs(f[c] - 0.25f * m);
        }

        static float Extent(CubeGrid g, float[] conc, Func<int, bool> sea, bool north)
        {
            double a = 0;
            for (int c = 0; c < conc.Length; c++)
                if (sea(c) && (g.Lat[c] >= 0) == north && !float.IsNaN(conc[c]) && conc[c] >= 0.15f) a += g.Area[c];
            return (float)(a * EarthKm * EarthKm / 1e6);
        }

        static float OceanH0()
        {
            var f = typeof(OceanModel).GetField("H0", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
            try { if (f != null) return Convert.ToSingle(f.IsLiteral ? f.GetRawConstantValue() : f.GetValue(null), Inv); } catch (Exception) { }
            return 400f;
        }

        // ---------- Manchas ----------

        static List<Blob> FindBlobs(Variable v, int season)
        {
            var g = v.Grid; var e = v.Err[season];
            var seen = new bool[g.CellCount];
            var res = new List<Blob>();
            var q = new Queue<int>();
            for (int c0 = 0; c0 < g.CellCount; c0++)
            {
                if (seen[c0] || float.IsNaN(e[c0]) || Math.Abs(e[c0]) < v.Thr || (v.NoiseOnly && e[c0] < 0)) continue;
                int sign = Math.Sign(e[c0]);
                var b = new Blob { V = v, Season = season, Peak = c0 };
                seen[c0] = true; q.Enqueue(c0);
                double area = 0, se = 0, sm = 0, so = 0, cx = 0, cy = 0, cz = 0;
                while (q.Count > 0)
                {
                    int c = q.Dequeue();
                    b.Cells.Add(c);
                    double a = g.Area[c];
                    area += a; se += e[c] * a;
                    sm += (v.Model[season][c] + (v.Offset != null ? v.Offset[c] : 0f)) * a;
                    if (v.Obs[season] != null) so += (v.Obs[season][c] + (v.Offset != null ? v.Offset[c] : 0f)) * a;
                    cx += g.CX[c] * a; cy += g.CY[c] * a; cz += g.CZ[c] * a;
                    if (Math.Abs(e[c]) > Math.Abs(e[b.Peak])) b.Peak = c;
                    for (int k = 0; k < 4; k++)
                    {
                        int n = g.Nb[4 * c + k];
                        if (seen[n] || float.IsNaN(e[n]) || Math.Abs(e[n]) < v.Thr || Math.Sign(e[n]) != sign) continue;
                        seen[n] = true; q.Enqueue(n);
                    }
                }
                b.AreaKkm2 = (float)(area * EarthKm * EarthKm / 1e3);
                b.MeanErr = (float)(se / area); b.PeakErr = e[b.Peak];
                b.ModelMean = (float)(sm / area); b.ObsMean = v.Obs[season] != null ? (float)(so / area) : float.NaN;
                double cn = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                if (cn < 1e-12) cn = 1;
                CubeGrid.ToLatLon(cx / cn, cy / cn, cz / cn, out b.CLat, out b.CLon);
                // mesma escala para todas as variáveis: erro médio em "limites", vezes a raiz da área (em 250 mil km²)
                b.Severity = Math.Abs(b.MeanErr) / v.Thr * (float)Math.Sqrt(b.AreaKkm2 / 250.0);
                if (b.Severity >= 0.5f) res.Add(b);
            }
            return res;
        }

        static IEnumerable<List<Blob>> GroupBlobs(List<Blob> blobs)
        {
            var groups = new List<List<Blob>>();
            foreach (var b in blobs.OrderByDescending(x => x.Severity))
            {
                List<Blob> hit = null;
                foreach (var gr in groups)
                {
                    var h = gr[0];
                    if (Math.Sign(h.MeanErr) == Math.Sign(b.MeanErr) && DistKm(h.CLat, h.CLon, b.CLat, b.CLon) < 1500 && !gr.Any(x => x.Season == b.Season)) { hit = gr; break; }
                }
                if (hit != null) hit.Add(b); else groups.Add(new List<Blob> { b });
            }
            return groups;
        }

        static Finding BlobFinding(List<Blob> gr)
        {
            var b = gr[0]; var v = b.V; var g = v.Grid;
            // nome pelo centro da mancha; se a mancha for grande, diz também onde fica a pior célula
            string where = $"{PlaceName(b.CLat, b.CLon)} ({LatLon(b.CLat, b.CLon)})";
            if (b.AreaKkm2 > 1500f || DistKm(b.CLat, b.CLon, g.Lat[b.Peak], g.Lon[b.Peak]) > 800)
                where += $", mancha de {b.AreaKkm2 / 1000f:0.0} milhões de km², pior ponto: {PlaceName(g.Lat[b.Peak], g.Lon[b.Peak])} ({LatLon(g.Lat[b.Peak], g.Lon[b.Peak])})";
            string title = v.NoiseOnly ? $"{v.Name}" : $"{v.Name}: {(b.MeanErr > 0 ? v.Plus : v.Minus)}";
            var d = new StringBuilder();
            foreach (var x in gr.OrderBy(x => x.Season))
            {
                if (d.Length > 0) d.Append("; ");
                if (v.NoiseOnly)
                    d.Append($"{SeasonName[x.Season]}: ruído médio {F(x.MeanErr, v)} {v.Unit} (máx. {F(x.PeakErr, v)}) em {x.AreaKkm2:0} mil km²");
                else
                    d.Append($"{SeasonName[x.Season]}: modelo {F(x.ModelMean, v)}, real {F(x.ObsMean, v)} {v.Unit} (erro {Signed(x.MeanErr, v)}, pior célula {Signed(x.PeakErr, v)}) em {x.AreaKkm2:0} mil km²");
            }
            return new Finding
            {
                Kind = "regiao", Key = v.Key, Title = title, Where = where, Severity = b.Severity + 0.15f * (gr.Count - 1),
                Lat = b.CLat, Lon = b.CLon, Model = b.ModelMean, Obs = b.ObsMean, Err = b.MeanErr, Seasons = string.Join(",", gr.OrderBy(x => x.Season).Select(x => SeasonName[x.Season])),
                Detail = d.ToString()
            };
        }

        static string F(float x, Variable v) => float.IsNaN(x) ? "?" : x.ToString(v.Fmt, Inv);
        static string Signed(float x, Variable v) => (x >= 0 ? "+" : "") + x.ToString(v.Fmt, Inv);
        static string LatLon(float lat, float lon) => $"{Math.Abs(lat):0}°{(lat >= 0 ? "N" : "S")} {Math.Abs(lon):0}°{(lon >= 0 ? "E" : "W")}";

        static double DistKm(double la1, double lo1, double la2, double lo2)
        {
            double r = Math.PI / 180.0;
            double c = Math.Sin(la1 * r) * Math.Sin(la2 * r) + Math.Cos(la1 * r) * Math.Cos(la2 * r) * Math.Cos((lo1 - lo2) * r);
            return EarthKm * Math.Acos(Math.Max(-1.0, Math.Min(1.0, c)));
        }

        // nomes para as regiões (o mais próximo do pior ponto)
        static readonly (string name, float lat, float lon)[] Places =
        {
            ("Islândia", 64.9f, -18.6f), ("Mar da Noruega", 68f, 3f), ("Mar da Groenlândia", 75f, -5f), ("Mar de Barents", 74f, 40f), ("Mar de Kara", 75f, 70f),
            ("Mar de Laptev", 76f, 125f), ("Sibéria Oriental (mar)", 73f, 160f), ("Mar de Chukchi", 70f, -170f), ("Mar de Beaufort", 72f, -140f), ("Ártico central", 86f, 0f),
            ("Baía de Baffin", 73f, -65f), ("Mar do Labrador", 58f, -54f), ("Baía de Hudson", 60f, -85f), ("Mar de Irminger", 61f, -36f), ("Groenlândia", 72f, -40f),
            ("Escandinávia", 63f, 15f), ("Mar Báltico", 58f, 20f), ("Mar do Norte", 56f, 3f), ("Ilhas Britânicas", 54f, -3f), ("Europa Ocidental", 47f, 2f),
            ("Europa Central", 50f, 15f), ("Península Ibérica", 40f, -4f), ("Mediterrâneo", 36f, 18f), ("Leste Europeu", 52f, 30f), ("Rússia europeia", 58f, 45f),
            ("Montes Urais", 60f, 60f), ("Sibéria Ocidental", 60f, 80f), ("Sibéria Central", 63f, 105f), ("Iacútia (Sibéria Oriental)", 63f, 130f), ("Extremo Oriente russo", 63f, 165f),
            ("Mar de Okhotsk", 54f, 148f), ("Cazaquistão", 48f, 68f), ("Mongólia", 47f, 103f), ("Tibete", 33f, 88f), ("Himalaia", 29f, 84f),
            ("China oriental", 32f, 115f), ("Japão", 36f, 138f), ("Mar do Japão", 40f, 135f), ("Coreia", 37f, 127f), ("Índia", 22f, 79f),
            ("Arábia", 23f, 46f), ("Irã", 32f, 54f), ("Mar Cáspio", 42f, 51f), ("Mar Negro", 43f, 34f), ("Turquia", 39f, 35f),
            ("Saara", 23f, 10f), ("Sahel", 14f, 5f), ("Golfo da Guiné", 2f, 3f), ("Bacia do Congo", -2f, 22f), ("Chifre da África", 8f, 45f),
            ("África Oriental", -5f, 36f), ("África Austral", -25f, 25f), ("Madagascar", -19f, 47f), ("Benguela (costa de Angola e Namíbia)", -22f, 11f), ("Agulhas", -38f, 22f),
            ("Mar Arábico", 15f, 63f), ("Baía de Bengala", 15f, 88f), ("Índico equatorial", 0f, 75f), ("Índico sul", -30f, 80f), ("Sudeste Asiático", 15f, 102f),
            ("Indonésia", -3f, 118f), ("Mar da China Meridional", 13f, 114f), ("Filipinas", 12f, 123f), ("Piscina quente do Pacífico", 2f, 155f), ("Austrália", -25f, 134f),
            ("Nova Zelândia", -42f, 172f), ("Mar da Tasmânia", -38f, 160f), ("Kuroshio", 35f, 145f), ("Pacífico Norte", 40f, -170f), ("Golfo do Alasca", 56f, -145f),
            ("Alasca", 64f, -152f), ("Mar de Bering", 58f, -178f), ("Pacífico equatorial central", 0f, -150f), ("Pacífico equatorial leste (língua fria)", -2f, -100f), ("Havaí", 21f, -157f),
            ("Pacífico Sul", -30f, -130f), ("Costa do Peru (Humboldt)", -15f, -78f), ("Costa da Califórnia", 35f, -124f), ("Canadá Ocidental", 56f, -120f), ("Pradarias canadenses", 52f, -102f),
            ("Norte do Canadá", 66f, -100f), ("Arquipélago Ártico canadense", 75f, -95f), ("Grandes Lagos", 45f, -84f), ("Labrador (terra)", 54f, -62f), ("Nordeste dos EUA", 42f, -74f),
            ("Sudeste dos EUA", 33f, -85f), ("Grandes Planícies (EUA)", 40f, -100f), ("Montanhas Rochosas", 42f, -110f), ("Sudoeste dos EUA", 34f, -112f), ("México", 23f, -102f),
            ("Golfo do México", 25f, -90f), ("Caribe", 15f, -75f), ("América Central", 12f, -85f), ("Corrente do Golfo", 38f, -68f), ("Atlântico Norte subpolar", 55f, -30f),
            ("Atlântico Norte subtropical (Sargaço)", 28f, -55f), ("Açores", 38f, -28f), ("Canárias", 28f, -16f), ("Atlântico equatorial", 0f, -20f), ("Amazônia", -5f, -62f),
            ("Nordeste do Brasil", -8f, -40f), ("Sudeste do Brasil", -21f, -45f), ("Andes", -18f, -68f), ("Patagônia", -45f, -69f), ("Pampas", -35f, -61f),
            ("Confluência Brasil-Malvinas", -40f, -52f), ("Atlântico Sul", -30f, -15f), ("Passagem de Drake", -59f, -65f), ("Mar de Weddell", -70f, -40f), ("Mar de Ross", -75f, -175f),
            ("Oceano Austral (setor Índico)", -60f, 80f), ("Oceano Austral (setor Pacífico)", -62f, -120f), ("Antártida Oriental", -78f, 90f), ("Antártida Ocidental", -80f, -110f), ("Península Antártica", -67f, -63f),
        };

        static string PlaceName(float lat, float lon)
        {
            string best = ""; double bd = double.MaxValue;
            foreach (var p in Places) { double d = DistKm(lat, lon, p.lat, p.lon); if (d < bd) { bd = d; best = p.name; } }
            return bd < 900 ? best : $"perto de {best}";
        }

        // ---------- Passagens (mesma regra do SimTest) ----------

        static string Connected(OceanModel o, double latA, double lonA, double latB, double lonB, double lat0, double lat1, double lon0, double lon1)
        {
            var g = o.Grid;
            int a = g.LocateLatLon(latA, lonA, out _, out _), b = g.LocateLatLon(latB, lonB, out _, out _);
            if (!o.Ocean[a]) return "ponto A em terra";
            if (!o.Ocean[b]) return "ponto B em terra";
            var extra = new Dictionary<int, List<int>>();
            foreach (var (sa, sb) in o.StraitCells())
            {
                if (!extra.TryGetValue(sa, out var la)) extra[sa] = la = new List<int>();
                if (!extra.TryGetValue(sb, out var lb)) extra[sb] = lb = new List<int>();
                la.Add(sb); lb.Add(sa);
            }
            var seen = new bool[g.CellCount];
            var q = new Queue<int>();
            q.Enqueue(a); seen[a] = true;
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                if (c == b) return "True";
                for (int e = 0; e < 4; e++)
                {
                    int n = g.Nb[4 * c + e];
                    if (seen[n] || !o.Ocean[n]) continue;
                    float ln = g.Lon[n]; if (ln > lon1) ln -= 360f;
                    if (g.Lat[n] < lat0 || g.Lat[n] > lat1 || ln < lon0 || ln > lon1) continue;
                    int va = g.CellVert[4 * c + e], vb = g.CellVert[4 * c + (e + 1) % 4];
                    if (!o.Wet[va] && !o.Wet[vb]) continue;
                    seen[n] = true; q.Enqueue(n);
                }
                if (extra.TryGetValue(c, out var links))
                    foreach (int n in links)
                        if (!seen[n]) { seen[n] = true; q.Enqueue(n); }
            }
            int reached = 0; for (int i = 0; i < seen.Length; i++) if (seen[i]) reached++;
            return $"a água não passa ({reached} células alcançadas saindo de {LatLon((float)latA, (float)lonA)})";
        }

        // ---------- Mapas ----------

        static List<string> WriteMaps(string dir, List<Variable> vars, ClimateModel climate)
        {
            const int W = 720, H = 360;
            var files = new List<string>();
            var cg = climate.Grid;
            var cellC = new int[W * H];
            var landPix = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double lat = -90.0 + (y + 0.5) * 180.0 / H, lon = -180.0 + (x + 0.5) * 360.0 / W;
                    int c = cg.LocateLatLon(lat, lon, out _, out _);
                    cellC[y * W + x] = c; landPix[y * W + x] = !climate.IsOcean(c);
                }
            Variable vt = vars.FirstOrDefault(v => v.Key == "T_terra"), vs = vars.FirstOrDefault(v => v.Key == "TSM");
            foreach (var v in vars)
            {
                if (v == vs && vt != null) continue;   // temperatura sai num mapa só (terra + mar)
                var cellV = new int[W * H];
                if (v.Grid != cg)
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                            cellV[y * W + x] = v.Grid.LocateLatLon(-90.0 + (y + 0.5) * 180.0 / H, -180.0 + (x + 0.5) * 360.0 / W, out _, out _);
                for (int s = 0; s < 5; s++)
                {
                    if (v.Err[s] == null) continue;
                    var px = new Color32[W * H];
                    float scale = 2.5f * v.Thr;
                    for (int k = 0; k < px.Length; k++)
                    {
                        float e;
                        if (v == vt) e = landPix[k] ? v.Err[s][cellC[k]] : (vs != null ? vs.Err[s][cellC[k]] * (vt.Thr / vs.Thr) : float.NaN);
                        else e = v.Grid == cg ? v.Err[s][cellC[k]] : v.Err[s][cellV[k]];
                        px[k] = float.IsNaN(e) ? (landPix[k] ? new Color32(150, 150, 150, 255) : new Color32(60, 60, 70, 255)) : Diverging(e / scale);
                    }
                    for (int y = 0; y < H; y++)       // contorno das costas do modelo
                        for (int x = 0; x < W; x++)
                        {
                            int k = y * W + x, r = y * W + (x + 1) % W, u = Math.Min(H - 1, y + 1) * W + x;
                            if (landPix[k] != landPix[r] || landPix[k] != landPix[u]) px[k] = new Color32(0, 0, 0, 255);
                        }
                    string name = (v == vt ? "temperatura" : v.Key.ToLowerInvariant()) + "_" + SeasonName[s] + ".png";
                    var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                    tex.SetPixels32(px);
                    File.WriteAllBytes(Path.Combine(dir, name), tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(tex);
                    files.Add(name);
                }
            }
            return files;
        }

        static Color32 Diverging(float t)
        {
            t = Mathf.Clamp(t, -1f, 1f);
            Color c = t >= 0 ? Color.Lerp(Color.white, new Color(0.75f, 0.05f, 0.1f), t) : Color.Lerp(Color.white, new Color(0.1f, 0.25f, 0.8f), -t);
            return c;
        }

        // ---------- Relatório ----------

        static string Report(string stamp, string commit, string startFrom, uint startKey, int years, double runSec, List<Finding> findings,
                             List<Variable> vars, List<Variable> noiseVars,
                             List<(string key, string name, float model, float obs, float tol, string unit, string src)> scalars,
                             (string name, bool open, string res)[] passages, List<(string key, float val)> metrics,
                             Dictionary<string, float> prev, List<string> maps, List<string> missing, ClimateModel climate, string eccoMd)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Validação do modelo contra o clima real");
            sb.AppendLine();
            sb.AppendLine($"{stamp} · código {commit} · partida {startKey:x8} ({startFrom}) · {years} ano(s) medido(s) em {runSec:0} s");
            sb.AppendLine();
            if (missing.Count > 0) { sb.AppendLine($"**Faltam observações:** {string.Join(", ", missing)}. Essas comparações foram puladas."); sb.AppendLine(); }
            sb.AppendLine("Severidade: erro médio dividido pelo limite aceitável, vezes a raiz da área (250 mil km² = 1). Para números globais, erro dividido pela tolerância. Passagem errada = 10. Acima de 1 já vale olhar.");
            sb.AppendLine();
            sb.AppendLine("## As maiores discrepâncias");
            sb.AppendLine();
            if (findings.Count == 0) sb.AppendLine("Nenhuma acima dos limites.");
            else
            {
                sb.AppendLine("| # | Severidade | O quê | Onde | Estações |");
                sb.AppendLine("|---|---|---|---|---|");
                int i = 0;
                foreach (var f in findings.Take(25)) sb.AppendLine($"| {++i} | {f.Severity:0.0} | {f.Title} | {f.Where} | {f.Seasons} |");
                sb.AppendLine();
                sb.AppendLine("### Detalhes");
                sb.AppendLine();
                i = 0;
                foreach (var f in findings.Take(25)) sb.AppendLine($"{++i}. **{f.Title}**, {f.Where}. {f.Detail}");
                if (findings.Count > 25) { sb.AppendLine(); sb.AppendLine($"(mais {findings.Count - 25} menores no relatorio.json)"); }
            }
            sb.AppendLine();

            sb.AppendLine("## Mudanças desde a última validação");
            sb.AppendLine();
            if (prev == null) sb.AppendLine("Primeira validação nesta pasta (nada para comparar).");
            else
            {
                var rows = new List<(float d, string line)>();
                foreach (var (key, val) in metrics)
                {
                    if (!prev.TryGetValue(key, out float old) || float.IsNaN(old) || float.IsNaN(val)) continue;
                    float d = Math.Abs(val) - Math.Abs(old);
                    float rel = Math.Abs(d) / Math.Max(0.05f, Math.Abs(old));
                    if (rel < 0.05f || Math.Abs(d) < 1e-3f) continue;
                    rows.Add((rel, $"| {key} | {old.ToString("0.00", Inv)} | {val.ToString("0.00", Inv)} | {(d < 0 ? "melhorou" : "piorou")} |"));
                }
                if (rows.Count == 0) sb.AppendLine("Nada mudou mais de 5%.");
                else
                {
                    sb.AppendLine("| Métrica (erro) | Antes | Agora | |");
                    sb.AppendLine("|---|---|---|---|");
                    foreach (var r in rows.OrderByDescending(r => r.d).Take(30)) sb.AppendLine(r.line);
                }
            }
            sb.AppendLine();

            sb.AppendLine("## Erro médio no globo (modelo - real)");
            sb.AppendLine();
            sb.AppendLine("| Variável | " + string.Join(" | ", SeasonName) + " |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var v in vars)
            {
                var cells = new List<string>();
                for (int s = 0; s < 5; s++)
                {
                    if (v.Err[s] == null) { cells.Add(""); continue; }
                    Stats(v.Grid, v.Err[s], out float b, out float r, out _);
                    cells.Add($"viés {Signed(b, v)}, RMS {F(r, v)}");
                }
                sb.AppendLine($"| {v.Name} ({v.Unit}) | {string.Join(" | ", cells)} |");
            }
            sb.AppendLine();

            sb.AppendLine("## Números globais");
            sb.AppendLine();
            sb.AppendLine("| | Modelo | Real | Tolerância | Fonte |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var s in scalars)
                sb.AppendLine($"| {s.name} | {s.model.ToString("0.0", Inv)} {s.unit} | {s.obs.ToString("0.0", Inv)} | ±{s.tol.ToString("0.0", Inv)} | {s.src} |");
            sb.AppendLine();

            sb.AppendLine("## Passagens de água");
            sb.AppendLine();
            foreach (var p in passages)
            {
                bool got = p.res == "True";
                sb.AppendLine($"- {p.name}: modelo {(got ? "aberta" : "fechada")}, real {(p.open ? "aberta" : "fechada")} {(got == p.open ? "(ok)" : "**(ERRADO)**")}");
            }
            sb.AppendLine();

            if (eccoMd != null) sb.Append(eccoMd);

            sb.AppendLine("## Mapas de erro");
            sb.AppendLine();
            sb.AppendLine("Vermelho = modelo acima do real, azul = abaixo, branco = certo; a cor satura em 2,5 vezes o limite (temperatura: ±7,5 °C). Cinza = sem dado. Linha preta = costa do modelo.");
            sb.AppendLine();
            foreach (var m in maps) sb.AppendLine($"- [{m}]({m})");
            sb.AppendLine();

            sb.AppendLine("## O que foi comparado");
            sb.AppendLine();
            foreach (var v in vars.Concat(noiseVars)) sb.AppendLine($"- **{v.Name}** (limite {F(v.Thr, v)} {v.Unit}): {v.Note}");
            sb.AppendLine("- Fora do alcance do modelo hoje (não comparado): chuva e vento (são dados de entrada), transporte total da Circumpolar Antártica (o oceano tem só a camada de cima), El Niño.");
            return sb.ToString();
        }

        static string Json(string stamp, string commit, int years, List<Finding> findings, List<(string key, float val)> metrics,
                           List<(string key, string name, float model, float obs, float tol, string unit, string src)> scalars)
        {
            string N(float x) => float.IsNaN(x) || float.IsInfinity(x) ? "null" : x.ToString("0.####", Inv);
            string S(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"data\": {S(stamp)},\n  \"commit\": {S(commit)},\n  \"anos\": {years},\n");
            sb.Append("  \"discrepancias\": [\n");
            for (int i = 0; i < findings.Count; i++)
            {
                var f = findings[i];
                sb.Append($"    {{\"rank\": {i + 1}, \"severidade\": {N(f.Severity)}, \"tipo\": {S(f.Kind)}, \"variavel\": {S(f.Key)}, \"titulo\": {S(f.Title)}, \"onde\": {S(f.Where)}, " +
                          $"\"lat\": {N(f.Lat)}, \"lon\": {N(f.Lon)}, \"estacoes\": {S(f.Seasons)}, \"modelo\": {N(f.Model)}, \"real\": {N(f.Obs)}, \"erro\": {N(f.Err)}, \"detalhe\": {S(f.Detail)}}}");
                sb.Append(i < findings.Count - 1 ? ",\n" : "\n");
            }
            sb.Append("  ],\n  \"numeros\": [\n");
            for (int i = 0; i < scalars.Count; i++)
            {
                var s = scalars[i];
                sb.Append($"    {{\"chave\": {S(s.key)}, \"nome\": {S(s.name)}, \"modelo\": {N(s.model)}, \"real\": {N(s.obs)}, \"tolerancia\": {N(s.tol)}, \"unidade\": {S(s.unit)}, \"fonte\": {S(s.src)}}}");
                sb.Append(i < scalars.Count - 1 ? ",\n" : "\n");
            }
            sb.Append("  ],\n  \"metricas\": {\n");
            for (int i = 0; i < metrics.Count; i++) sb.Append($"    {S(metrics[i].key)}: {N(metrics[i].val)}{(i < metrics.Count - 1 ? "," : "")}\n");
            sb.Append("  }\n}\n");
            return sb.ToString();
        }

        static Dictionary<string, float> ReadMetrics(string path)
        {
            if (!File.Exists(path)) return null;
            var d = new Dictionary<string, float>();
            foreach (var line in File.ReadAllLines(path))
            {
                var p = line.Split('\t');
                if (p.Length == 2 && float.TryParse(p[1], NumberStyles.Float, Inv, out float v)) d[p[0]] = v;
            }
            return d;
        }

        static string Git(string dir, string args)
        {
            try
            {
                var psi = new ProcessStartInfo("git", args) { WorkingDirectory = dir, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using (var p = Process.Start(psi)) { string o = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(5000); return string.IsNullOrEmpty(o) ? "?" : o; }
            }
            catch (Exception) { return "?"; }
        }

        static void Log(string s) => UnityEngine.Debug.Log("[Validacao] " + s);
    }
}
