using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Cenários "E se...?" (rotação invertida, novo polo num ponto escolhido) e as zonas climáticas de
    /// Köppen calculadas pela simulação, com o destaque do que mudou em relação à Terra.
    /// Trocar de cenário refaz a simulação: cada cenário calcula o próprio equilíbrio na primeira vez e o
    /// guarda no PC (as próximas partidas são rápidas). A atmosfera é ligada nos cenários porque a chuva,
    /// que decide as zonas, vem dela.
    /// </summary>
    public partial class SimulationController
    {
        Scenario _scenario = Scenario.Earth;
        /// <summary>Rotação da geografia (malha do globo) para o referencial físico: q * local(geo) = local(físico).</summary>
        Quaternion _frameQ = Quaternion.identity;

        // zonas calculadas
        int _koppenSeen = -1;
        byte[] _koppenCells;
        bool _koppenBaselineTried;

        /// <summary>
        /// Referência das mudanças de zona: a Terra atual no modelo para a Terra e os cenários sobre ela;
        /// numa era, a própria era com os valores da época (o que muda quando o jogador mexe nela).
        /// </summary>
        string BaselineFile => System.IO.Path.Combine("clima", _scenario.Type == Scenario.Kind.Era ? $"koppen_{_scenario.FileTag}_modelo.bytes" : "koppen_terra_modelo.bytes");

        // valores padrão do cenário (os da época numa era; os da Terra de hoje nos outros)
        float DefObliquity => _scenario.Era != null ? _scenario.Era.ObliquityDeg : 23.44f;
        float DefEccentricity => _scenario.Era != null ? _scenario.Era.Eccentricity : 0.0167f;
        float DefSolar => _scenario.Era != null ? _scenario.Era.SolarConstant : 1361f;
        float DefCo2 => _scenario.Era != null ? _scenario.Era.Co2Ppm : 420f;

        static Quaternion FrameQuat(Scenario sc)
        {
            if (sc == null || !sc.Rotated) return Quaternion.identity;
            // dois pontos bastam: a rotação leva (0°, 0°) e o polo norte geográfico às suas imagens
            Vector3 a = GlobeRenderer.LatLonToLocal(0f, 0f), b = GlobeRenderer.LatLonToLocal(90f, 0f);
            sc.GeoToPhys(0, 0, out double la, out double loa);
            sc.GeoToPhys(90, 0, out double lb, out double lob);
            Vector3 a2 = GlobeRenderer.LatLonToLocal((float)la, (float)loa), b2 = GlobeRenderer.LatLonToLocal((float)lb, (float)lob);
            return Quaternion.LookRotation(a2, b2) * Quaternion.Inverse(Quaternion.LookRotation(a, b));
        }

        /// <summary>Posição geográfica (graus) para o referencial da simulação.</summary>
        void ToPhys(float lat, float lon, out float plat, out float plon)
        {
            _scenario.GeoToPhys(lat, lon, out double a, out double b);
            plat = (float)a; plon = (float)b;
        }

        /// <summary>Inclinação do eixo (obliquidade) e o eixo novo do cenário.</summary>
        Quaternion GlobeBaseRotation() => Quaternion.Euler(0f, 0f, -_model.ObliquityDeg) * _frameQ;

        /// <summary>
        /// Refaz a simulação no cenário sc. Com save, começa dessa partida salva; sem ela, do cenário pronto (se houver)
        /// ou calculando o equilíbrio.
        /// </summary>
        void ApplyScenario(Scenario sc, SaveData save = null)
        {
            if (_editMode) SetEditMode(false);
            bool atmWasOn = UseAtmosphere;
            UseAtmosphere = false;
            StopAtmosphere();
            _atmRestartAt = -1;
            _runner.Dispose();

            _scenario = sc;
            _koppenBaseT = null; _koppenBaseP = null; _koppenBaselineTried = false;   // cada era tem a própria referência
            _runner = SimulationRunner.ForEarth(_earth, SpinupYears, sc);
            _runner.BakedDir = System.IO.Path.Combine(Application.streamingAssetsPath, "partida");
            _runner.CacheDir = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
            _model = _runner.Climate;
            _frameQ = FrameQuat(sc);
            if (_vr) ResetVrOrientation(); else _globeT.rotation = GlobeBaseRotation();
            _globe.SetGrids(_runner.Climate.Grid, _runner.Ocean.Grid, sc);
            SwitchReliefForScenario();
            SetShowNames(_showNames);   // nomes da época
            if (_particles != null) Destroy(_particles.gameObject);
            BuildParticles();
            BuildWindParticles();
            _snap = null;
            _history.Clear();
            _koppenSeen = -1; _koppenCells = null; _koppenTask = null;
            if (save != null) ApplySavedRelief(save);
            if (_relief != null && _relief.HasEdits) { _runner.RequestTerrain(_relief); _appliedVersion = _relief.Version; }
            // cenários: atmosfera ligada (a chuva decide as zonas climáticas); na Terra, como estava
            UseAtmosphere = sc.Type != Scenario.Kind.Earth || atmWasOn;
            PrepareStartState(sc, save);   // partida salva ou cenário pronto (pode ligar a atmosfera)
            _runner.Start();
            Debug.Log($"Planeta: cenário {sc.Name}");
        }

        /// <summary>A Terra atual (ou a era) com os valores de sempre: o mapa de zonas vira a referência das mudanças.</summary>
        bool EarthDefaults =>
            (_scenario.Type == Scenario.Kind.Earth || _scenario.Type == Scenario.Kind.Era) && Mathf.Abs(_model.ObliquityDeg - DefObliquity) < 0.05f && Mathf.Abs(_model.Co2Ppm - DefCo2) < 1f &&
            Mathf.Abs(_model.SolarConstant - DefSolar) < 1f && Mathf.Abs(_model.Eccentricity - DefEccentricity) < 0.0005f && (_relief == null || !_relief.HasEdits);

        void LoadKoppenBaseline()
        {
            if (_koppenBaselineTried) return;
            _koppenBaselineTried = true;
            foreach (var dir in new[] { Application.persistentDataPath, Application.streamingAssetsPath })
            {
                try
                {
                    string path = System.IO.Path.Combine(dir, BaselineFile);
                    if (!System.IO.File.Exists(path)) continue;
                    var b = System.IO.File.ReadAllBytes(path);
                    int n = _runner.Climate.Count;
                    if (b.Length != 8 + 24 * 4 * n || b[0] != 'K' || b[1] != 'G' || b[2] != 'M' || b[3] != '2' || BitConverter.ToInt32(b, 4) != n) continue;
                    var t = new float[12][]; var p = new float[12][];
                    for (int m = 0; m < 12; m++)
                    {
                        t[m] = new float[n]; p[m] = new float[n];
                        Buffer.BlockCopy(b, 8 + 4 * n * m, t[m], 0, 4 * n);
                        Buffer.BlockCopy(b, 8 + 4 * n * (12 + m), p[m], 0, 4 * n);
                    }
                    _koppenBaseT = t; _koppenBaseP = p;
                    Debug.Log("Planeta: clima de referência das zonas lido de " + path);
                    return;
                }
                catch (Exception) { }
            }
        }

        /// <summary>Guarda as médias mensais da Terra atual (temperatura ao nível do mar e chuva, por célula).</summary>
        void SaveKoppenBaseline(float[][] tSea, float[][] p)
        {
            _koppenBaseT = tSea; _koppenBaseP = p;
            try
            {
                int n = tSea[0].Length;
                string path = System.IO.Path.Combine(Application.persistentDataPath, BaselineFile);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                var b = new byte[8 + 24 * 4 * n];
                b[0] = (byte)'K'; b[1] = (byte)'G'; b[2] = (byte)'M'; b[3] = (byte)'2';
                Buffer.BlockCopy(BitConverter.GetBytes(n), 0, b, 4, 4);
                for (int m = 0; m < 12; m++)
                {
                    Buffer.BlockCopy(tSea[m], 0, b, 8 + 4 * n * m, 4 * n);
                    Buffer.BlockCopy(p[m], 0, b, 8 + 4 * n * (12 + m), 4 * n);
                }
                System.IO.File.WriteAllBytes(path, b);
            }
            catch (Exception e) { Debug.LogWarning("Planeta: não deu para salvar as zonas de referência: " + e.Message); }
        }

        float[][] _koppenBaseT, _koppenBaseP;   // Terra atual no modelo: T ao nível do mar e chuva por mês e célula (null = compara com o mapa real)
        System.Threading.Tasks.Task<(byte[] model, byte[] baseline)> _koppenTask;
        int _koppenTaskVer;

        /// <summary>
        /// Pega o mapa novo da simulação (um por mês simulado) e o refaz em 1/4° numa thread à parte: as médias
        /// mensais são interpoladas entre as células e a temperatura é corrigida pela altitude do relevo fino, com
        /// a costa do relevo fino. Assim a malha não aparece e as montanhas têm zonas próprias.
        /// </summary>
        void UpdateKoppen()
        {
            LoadKoppenBaseline();
            if (_koppenTask != null && _koppenTask.IsCompleted)
            {
                if (_koppenTask.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && _koppenTaskVer == _koppenSeen)
                {
                    var (model, baseline) = _koppenTask.Result;
                    _globe.SetKoppenRaster(model, baseline, KoppenRaster.W, KoppenRaster.H);
                }
                else if (_koppenTask.Exception != null) Debug.LogException(_koppenTask.Exception);
                _koppenTask = null;
            }
            var cells = _runner.TakeKoppen(out int ver);
            if (ver == _koppenSeen || _koppenTask != null) return;
            _koppenSeen = ver;
            _koppenCells = cells;
            if (cells == null) { _globe.ClearKoppenModel(); return; }

            var climate = _runner.Climate;
            int n = climate.Count;
            var t = new float[12][]; var p = new float[12][];
            for (int m = 0; m < 12; m++) { t[m] = new float[n]; p[m] = new float[n]; }
            if (!_runner.KoppenMonthlyAll(t, p)) return;
            // temperatura ao nível do mar (a média é na altitude da célula); o relevo fino desce de novo
            var elev = new float[n]; var drop = new float[n]; var melt = new float[n]; var isSea = new bool[n];
            var snap = _snap;
            for (int i = 0; i < n; i++)
            {
                elev[i] = climate.SurfaceElev(i);
                isSea[i] = climate.IsOcean(i);
                if (snap != null)
                {
                    // manto que derreteu (fração do gelo do início; o relevo fino ainda tem o gelo) e gelo novo (sobe a superfície)
                    float i0 = snap.Ice0[i], ih = snap.IceH[i];
                    melt[i] = i0 > 1f ? Mathf.Clamp01((i0 - ih) / i0) : 0f;
                    drop[i] = Mathf.Max(0f, ih - i0);
                }
            }
            for (int m = 0; m < 12; m++) for (int i = 0; i < n; i++) t[m][i] += ClimateModel.LapseRate * elev[i];
            // a Terra atual com os valores de sempre vira a referência das mudanças
            if (EarthDefaults) SaveKoppenBaseline(t, p);
            var g = climate.Grid; var sc = _scenario; var relief = _relief; var bt = _koppenBaseT; var bp = _koppenBaseP;
            var obs = KoppenGeiger.Observed;
            int reliefVer = relief != null ? relief.Version : 0;
            var prev = _koppenBaseCache;
            _koppenTaskVer = ver;
            _koppenTask = System.Threading.Tasks.Task.Run(() =>
            {
                var model = KoppenRaster.Classify(g, sc, t, p, melt, drop, isSea, relief);
                // a referência só muda quando muda o clima de referência, o relevo ou a costa: antes era refeita todo mês
                var key = new KoppenBaseKey { T = bt, P = bp, Obs = obs, Grid = g, Relief = relief, ReliefVersion = reliefVer, IsSea = isSea };
                byte[] baseline;
                if (prev != null && prev.Key.Same(key)) baseline = prev.Raster;
                else if (bt == null) baseline = KoppenRaster.FromMap(obs);
                // a Terra (ou a era) com os valores de sempre e o gelo do início: a referência é o próprio mapa (mesma conta, mesmo resultado)
                else if (bt == t && bp == p && !sc.Rotated && AllZero(melt) && AllZero(drop)) baseline = model;
                else baseline = KoppenRaster.Classify(g, Scenario.Earth, bt, bp, null, null, isSea, relief);
                _koppenBaseCache = new KoppenBaseEntry { Key = key, Raster = baseline };
                return (model, baseline);
            });
        }

        static bool AllZero(float[] a) { foreach (float x in a) if (x != 0f) return false; return true; }

        /// <summary>O que define o mapa de referência das mudanças (comparado por referência, versão do relevo e costa).</summary>
        sealed class KoppenBaseKey
        {
            public float[][] T, P; public KoppenGeiger.Map Obs; public CubeGrid Grid; public ReliefMap Relief; public int ReliefVersion; public bool[] IsSea;
            public bool Same(KoppenBaseKey o)
            {
                if (T != o.T || P != o.P || Grid != o.Grid || Relief != o.Relief || ReliefVersion != o.ReliefVersion) return false;
                if (T == null && Obs != o.Obs) return false;
                if (T != null && (IsSea == null) != (o.IsSea == null)) return false;
                if (T != null && IsSea != null)
                {
                    if (IsSea.Length != o.IsSea.Length) return false;
                    for (int i = 0; i < IsSea.Length; i++) if (IsSea[i] != o.IsSea[i]) return false;
                }
                return true;
            }
        }
        sealed class KoppenBaseEntry { public KoppenBaseKey Key; public byte[] Raster; }
        volatile KoppenBaseEntry _koppenBaseCache;

        string KoppenStatus()
        {
            if (_koppenCells != null)
            {
                float f = _globe.KoppenChangedFraction;
                bool hasBase = _koppenBaseT != null;
                string refName = _scenario.Type == Scenario.Kind.Era
                    ? (hasBase ? (_scenario.Era.Blank ? Loc.T("koppen.ref_branco_modelo") : Loc.T("koppen.ref_era_modelo", _scenario.Era.Name)) : Loc.T("koppen.ref_era_real"))
                    : (hasBase ? Loc.T("koppen.ref_terra_modelo") : Loc.T("koppen.ref_real"));
                int yrs = Mathf.Max(1, _runner.KoppenYearsInMap);
                string per = yrs == 1 ? Loc.T("koppen.ultimo_ano") : Loc.T("koppen.ultimos_anos", yrs);
                return f >= 0f ? Loc.T("koppen.mudou", per, F(100f * f, "0"), refName) : Loc.T("koppen.zonas", per);
            }
            if (!AtmosphereOn) return Loc.T("koppen.sem_atmosfera");
            if (AtmosphereWarming || !_runner.AtmosphereActive) return Loc.T("koppen.aquecendo");
            return Loc.T("koppen.juntando", _runner.KoppenMonthsReady);
        }

        // ----- Aba Cenários -----

        void DrawScenarios(UiPanel ui, Rect a)
        {
            float y = a.y;
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.atual"), 3.0f, UiPanel.TextDim);
            y += 5f;
            ui.Text(new Rect(a.x, y, a.width, 7f), _scenario.Name, 4.6f, UiPanel.Accent);
            y += 8f;
            if (!Ready)
            {
                ui.Text(new Rect(a.x, y, a.width, 9f), (string.IsNullOrEmpty(_runner.Status) ? Loc.T("cenarios.iniciando") : _runner.Status) +
                    "...\n" + Loc.T("cenarios.primeira_vez"), 3.0f, UiPanel.TextCol, TextAnchor.UpperLeft);
                y += 10f;
            }
            else y += 1f;

            float hw = (a.width - 1f) * 0.5f;
            if (ui.Button(new Rect(a.x, y, hw, 9f), Loc.T("cenario.terra"), _scenario.Type == Scenario.Kind.Earth, 3.3f) && _scenario.Type != Scenario.Kind.Earth)
                ApplyScenario(Scenario.Earth);
            if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 9f), Loc.T("cenario.invertida"), _scenario.Type == Scenario.Kind.ReversedRotation, 3.3f) && _scenario.Type != Scenario.Kind.ReversedRotation)
                ApplyScenario(new Scenario { Type = Scenario.Kind.ReversedRotation });
            y += 11f;

            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.eras"), 3.0f, UiPanel.TextDim);
            y += 5.5f;
            for (int k = 0; k < GeoEra.All.Length; k++)
            {
                var era = GeoEra.All[k];
                bool on = _scenario.Type == Scenario.Kind.Era && _scenario.Era == era;
                var rc = new Rect(a.x + (k % 2) * (hw + 1f), y + (k / 2) * 10f, hw, 9f);
                if (ui.Button(rc, era.Name, on, 3.2f) && !on) ApplyScenario(new Scenario { Type = Scenario.Kind.Era, Era = era });
            }
            y += ((GeoEra.All.Length + 1) / 2) * 10f + 1f;
            if (_scenario.Type == Scenario.Kind.Era && _scenario.Era != null && !_scenario.Era.Blank)
            {
                var e = _scenario.Era;
                // uma ideia por linha: as frases longas passavam da borda do painel
                ui.Text(new Rect(a.x, y, a.width, 15f),
                    Loc.T("cenarios.era_info", e.When, e.Note, F(e.Co2Ppm, "0"), F(e.SolarConstant, "0"), F(e.DayHours, "0.0")),
                    2.7f, UiPanel.TextCol, TextAnchor.UpperLeft);
                y += 15f;
            }

            // planetas em branco para esculpir com o editor de relevo
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.brancos"), 3.0f, UiPanel.TextDim);
            y += 5.5f;
            for (int k = 0; k < GeoEra.Blanks.Length; k++)
            {
                var b = GeoEra.Blanks[k];
                bool on = _scenario.Type == Scenario.Kind.Era && _scenario.Era == b;
                var rc = new Rect(a.x + (k % 2) * (hw + 1f), y + (k / 2) * 10f, hw, 9f);
                if (ui.Button(rc, b.Name, on, 3.2f) && !on) ApplyScenario(new Scenario { Type = Scenario.Kind.Era, Era = b });
            }
            y += ((GeoEra.Blanks.Length + 1) / 2) * 10f + 1f;
            if (_scenario.Type == Scenario.Kind.Era && _scenario.Era != null && _scenario.Era.Blank)
            {
                ui.Text(new Rect(a.x, y, a.width, 10f), _scenario.Era.Note + "\n" + Loc.T("cenarios.branco_dica"), 2.7f, UiPanel.TextCol, TextAnchor.UpperLeft);
                y += 10f;
            }

            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.eixo"), 3.0f, UiPanel.TextDim);
            y += 5.5f;
            if (_hasPick)
            {
                ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.ponto", Scenario.LatLonText(_pickLat, _pickLon)), 3.1f, UiPanel.TextCol);
                y += 6f;
                if (ui.Button(new Rect(a.x, y, hw, 9f), Loc.T("cenarios.polo_norte"), false, 3.2f))
                    ApplyScenario(new Scenario { Type = Scenario.Kind.NewPole, PoleLat = _pickLat, PoleLon = _pickLon });
                if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 9f), Loc.T("cenarios.polo_sul"), false, 3.2f))
                    ApplyScenario(new Scenario { Type = Scenario.Kind.NewPole, PoleLat = _pickLat, PoleLon = _pickLon, PoleIsSouth = true });
                y += 11f;
            }
            else
            {
                ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T(_vr ? "cenarios.aponte_vr" : "cenarios.clique_pc"), 3.0f, UiPanel.TextCol, TextAnchor.UpperLeft);
                y += 7f;
            }

            y += 2f;
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("cenarios.koppen"), 3.0f, UiPanel.TextDim);
            y += 5.5f;
            ui.Text(new Rect(a.x, y, a.width, 9f), KoppenStatus(), 2.9f, UiPanel.TextCol, TextAnchor.UpperLeft);
            y += 10f;
            if (ui.Button(new Rect(a.x, y, hw, 8f), Loc.T("cenarios.ver_zonas"), _layer == DataLayer.KoppenModel, 3.0f)) _layer = DataLayer.KoppenModel;
            if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 8f), Loc.T("cenarios.ver_mudou"), _layer == DataLayer.KoppenChange, 3.0f)) _layer = DataLayer.KoppenChange;
            y += 10f;
            ui.Text(new Rect(a.x, y, a.width, 14f),
                Loc.T("cenarios.notas"),
                2.7f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }
    }
}
