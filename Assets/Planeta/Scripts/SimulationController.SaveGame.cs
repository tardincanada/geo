using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Partidas salvas e cenários prontos.
    ///
    /// Partida salva (aba Partidas): o planeta inteiro como está (oceano, clima, gelo, atmosfera, vegetação, zonas,
    /// relevo editado, parâmetros), em persistentDataPath/partidas. Ao sair do jogo a partida é salva sozinha
    /// ("Salvamento automático").
    ///
    /// Cenário pronto: o mesmo arquivo, calculado antes (Planeta > Preparar cenários prontos) e posto em
    /// StreamingAssets/cenarios/&lt;cenário&gt;.plsav, que vai dentro do executável. Ao abrir um cenário que tem um
    /// pronto, oceano e atmosfera já vêm equilibrados e o jogo começa na hora. Ele só vale se foi calculado com a
    /// mesma física (PhysicsCode) e a mesma configuração (StartKey); senão o equilíbrio é calculado como antes.
    /// </summary>
    public partial class SimulationController
    {
        static string SavesDir => Path.Combine(Application.persistentDataPath, "partidas");
        public static string PresetsDir => Path.Combine(Application.streamingAssetsPath, "cenarios");
        public static string PresetPath(Scenario sc) => Path.Combine(PresetsDir, sc.FileTag + SaveData.Extension);
        static string AutoSavePath => Path.Combine(SavesDir, "automatico" + SaveData.Extension);

        /// <summary>Testes e preparo dos cenários: não usa os cenários prontos (PLANETA_SEM_CENARIO_PRONTO=1).</summary>
        static bool NoPresets => Environment.GetEnvironmentVariable("PLANETA_SEM_CENARIO_PRONTO") == "1";

        SaveData _atmLoad;          // estado da atmosfera a usar quando ela ligar (se a partida entrou)
        double _atmLoadVegDay = -1;
        /// <summary>A atmosfera atual veio de uma partida salva (sem aquecer).</summary>
        public bool AtmosphereFromSave { get; private set; }
        /// <summary>A partida em andamento começou de um cenário pronto ou de uma partida salva (caminho), ou null.</summary>
        public string StartedFrom => _runner != null && _runner.LoadedSave != null ? _runner.LoadedSave.Path : null;

        volatile string _saveMsg = "";
        float _saveMsgUntil;
        System.Threading.Tasks.Task _saveTask;

        // ---------- começar de um estado gravado ----------

        /// <summary>
        /// Antes de _runner.Start: usa a partida salva pedida ou, sem ela, o cenário pronto do cenário (se houver e valer).
        /// </summary>
        void PrepareStartState(Scenario sc, SaveData save)
        {
            _atmLoad = null; _atmLoadVegDay = -1; AtmosphereFromSave = false;
            bool preset = false;
            if (save == null && !NoPresets) { save = FindPreset(sc); preset = save != null; }
            if (save == null) return;
            _runner.LoadOnReset = save;
            _runner.LoadRequiresKey = preset;
            _atmLoad = save.Has("atmosfera") ? save : null;
            using (var r = save.Open("controle"))
                if (r != null) ReadControl(r, applyParams: !preset);
        }

        /// <summary>O cenário pronto deste cenário, se existir e for da física atual. null se não.</summary>
        static SaveData FindPreset(Scenario sc)
        {
            string path = PresetPath(sc);
            if (!File.Exists(path)) return null;
            var s = SaveData.Read(path);
            if (s == null) { Debug.LogWarning($"Planeta: cenário pronto ilegível ou de outra versão do formato: {path}"); return null; }
            string code = PhysicsCode.Current;
            if (code != null && s.CodeHash != code)
            {
                Debug.LogWarning($"Planeta: o cenário pronto {Path.GetFileName(path)} foi calculado com outra física ({s.CodeHash} contra {code}); " +
                                 "o equilíbrio vai ser calculado agora. Refaça os cenários: Planeta > Preparar cenários prontos.");
                return null;
            }
            return s;
        }

        /// <summary>Na partida, ao ligar a atmosfera: estado gravado dela, se a partida entrou e ainda é o mesmo dia.</summary>
        bool TryLoadAtmosphere(AtmosphereModel atm)
        {
            var ls = _atmLoad; _atmLoad = null;
            AtmosphereFromSave = false;
            if (ls == null || _runner.LoadedSave != ls || Math.Abs(_runner.Climate.Day - ls.Day) > 0.5) return false;
            using (var r = ls.Open("atmosfera"))
            {
                if (r == null || !atm.ReadFullState(r)) { Debug.LogWarning("Planeta: a atmosfera da partida não serve nesta versão; ela vai aquecer do repouso."); return false; }
            }
            if (_atmLoadVegDay > 0) _atmVegDay = _atmLoadVegDay;
            AtmosphereFromSave = true;
            return true;
        }

        void WriteControl(BinaryWriter w)
        {
            w.Write(1);
            w.Write(_model.ObliquityDeg); w.Write(_model.Eccentricity); w.Write(_model.PerihelionLonDeg); w.Write(_model.SolarConstant); w.Write(_model.Co2Ppm);
            w.Write(_model.IceSpeedup);
            w.Write(UseAtmosphere); w.Write(_atmVegDay);
            w.Write(_speedIndex);
        }

        void ReadControl(BinaryReader r, bool applyParams)
        {
            try
            {
                if (r.ReadInt32() != 1) return;
                float obl = r.ReadSingle(), ecc = r.ReadSingle(), peri = r.ReadSingle(), sol = r.ReadSingle(), co2 = r.ReadSingle(), ice = r.ReadSingle();
                bool atmOn = r.ReadBoolean(); double vegDay = r.ReadDouble(); int speed = r.ReadInt32();
                if (applyParams)
                {
                    _model.ObliquityDeg = obl; _model.Eccentricity = ecc; _model.PerihelionLonDeg = peri; _model.SolarConstant = sol; _model.Co2Ppm = co2;
                    _model.IceSpeedup = ice;
                    if (speed >= 0 && speed < Speeds.Length) _speedIndex = speed;
                    if (!_vr && _globeT != null) _globeT.rotation = GlobeBaseRotation();   // inclinação do eixo da partida
                }
                UseAtmosphere = atmOn;
                _atmLoadVegDay = vegDay;
            }
            catch (Exception) { }
        }

        // ---------- salvar ----------

        /// <summary>
        /// Grava o planeta como está. A simulação para um instante (entre dois passos) para copiar o estado; a
        /// compressão e a escrita no disco correm à parte (background = false espera terminar). null se não deu.
        /// </summary>
        SaveData SaveTo(string path, string name, bool preset, bool background)
        {
            if (!Ready || AtmosphereWarming) { _saveMsg = Loc.T("partidas.espere"); _saveMsgUntil = Time.time + 4f; return null; }
            if (_saveTask != null && !_saveTask.IsCompleted) { _saveMsg = Loc.T("partidas.gravando_anterior"); _saveMsgUntil = Time.time + 4f; return null; }
            var s = new SaveData { Name = name, IsPreset = preset, CodeHash = PhysicsCode.Current ?? "", SavedUtc = DateTime.UtcNow };
            if (!_runner.Hold()) { _saveMsg = Loc.T("partidas.nao_parou"); _saveMsgUntil = Time.time + 4f; return null; }
            try
            {
                _runner.WriteState(s);
                if (AtmosphereOn && !AtmosphereWarming) s.Put("atmosfera", _coupler.Atm.WriteFullState);
                s.Put("controle", WriteControl);
                if (!preset && _relief != null && _relief.HasEdits) s.Put("relevo", _relief.WriteEdits);
            }
            finally { _runner.Release(); }

            void Write()
            {
                try { s.Write(path); _saveMsg = Loc.T("partidas.salvo", s.Name, F(s.FileBytes / 1048576f, "0.0")); }
                catch (Exception e) { _saveMsg = Loc.T("partidas.erro_salvar", e.Message); }
                _savesDirty = true;
            }
            _saveMsg = Loc.T("partidas.salvando"); _saveMsgUntil = Time.time + 6f;
            if (background) _saveTask = System.Threading.Tasks.Task.Run(Write);
            else Write();
            return s;
        }

        string DefaultSaveName()
        {
            double day = _snap != null ? _snap.Day : 0.0;
            int year = (int)(day / ClimateModel.DaysPerYear) + 1;
            return Loc.T("partidas.nome_auto", _scenario.Name, year, DateTime.Now.ToString(Loc.T("partidas.formato_data_curta")));
        }

        void SaveNew()
        {
            string file = $"partida_{DateTime.Now:yyyyMMdd_HHmmss}{SaveData.Extension}";
            SaveTo(Path.Combine(SavesDir, file), DefaultSaveName(), false, true);
        }

        void OnApplicationQuit()
        {
            // salvamento automático ao sair (não nos testes em lote nem no preparo dos cenários)
            if (Application.isBatchMode) return;
            AutoSave();
        }

        SaveData AutoSave()
        {
            if (_runner == null || !Ready) return null;
            try { return SaveTo(AutoSavePath, Loc.T("partidas.automatico") + " · " + DefaultSaveName(), false, false); }
            catch (Exception e) { Debug.LogWarning("Planeta: salvamento automático falhou: " + e.Message); return null; }
        }

        bool DeleteSave(string path)
        {
            try { File.Delete(path); _savesDirty = true; return true; }
            catch (Exception e) { _saveMsg = Loc.T("partidas.erro_apagar", e.Message); _saveMsgUntil = Time.time + 4f; return false; }
        }

        // ---------- abrir ----------

        /// <summary>Abre uma partida salva: refaz a simulação do cenário dela e começa do estado gravado.</summary>
        void LoadGame(string path)
        {
            var s = SaveData.Read(path);
            if (s == null)
            {
                _saveMsg = SaveData.PeekFormat(path) > 0 ? Loc.T("partidas.versao_antiga") : Loc.T("partidas.ilegivel");
                _saveMsgUntil = Time.time + 6f;
                return;
            }
            var sc = Scenario.FromCode(s.ScenarioCode);
            if (sc == null) { _saveMsg = Loc.T("partidas.cenario_desconhecido", s.ScenarioCode); _saveMsgUntil = Time.time + 6f; return; }
            string code = PhysicsCode.Current;
            _saveMsg = code != null && s.CodeHash != code
                ? Loc.T("partidas.aberta_outra_fisica")
                : Loc.T("partidas.aberta", s.Name);
            _saveMsgUntil = Time.time + 8f;
            ApplyScenario(sc, s);
        }

        /// <summary>Relevo de uma partida salva (ou o original, se ela não tem edições), antes da simulação começar.</summary>
        void ApplySavedRelief(SaveData s)
        {
            if (_relief == null) return;
            bool ok;
            using (var r = s.Open("relevo")) ok = _relief.ReadEdits(r);
            if (!ok) _relief.ReadEdits(null);
            _globe.AttachRelief(_relief, _scenario.Type == Scenario.Kind.Era);
            _appliedVersion = _relief.Version;
            _runner.LoadTerrainFirst = _relief.HasEdits;
        }

        // ---------- aba Partidas ----------

        List<SaveData> _saves = new List<SaveData>();
        bool _savesDirty = true;
        float _savesListedAt = -10f;
        string _confirmDelete;
        int _savesScroll;

        void RefreshSaves()
        {
            if (!_savesDirty && Time.unscaledTime - _savesListedAt < 5f) return;
            _savesDirty = false; _savesListedAt = Time.unscaledTime;
            var list = new List<SaveData>();
            try
            {
                if (Directory.Exists(SavesDir))
                    foreach (var f in Directory.GetFiles(SavesDir, "*" + SaveData.Extension))
                    {
                        var h = SaveData.Read(f, headerOnly: true);
                        if (h != null) list.Add(h);
                        else list.Add(new SaveData { Name = Loc.T("partidas.item_antigo", Path.GetFileNameWithoutExtension(f)), Path = f, SavedUtc = File.GetLastWriteTimeUtc(f), ScenarioCode = "" });
                    }
            }
            catch (Exception) { }
            list.Sort((a, b) => b.SavedUtc.CompareTo(a.SavedUtc));
            _saves = list;
        }

        void DrawSaves(UiPanel ui, Rect a)
        {
            RefreshSaves();
            float y = a.y;
            bool busy = _saveTask != null && !_saveTask.IsCompleted;
            if (ui.Button(new Rect(a.x, y, a.width, 11f), Ready ? Loc.T("partidas.salvar") : Loc.T("partidas.salvar_espere"), false, 4f) && Ready && !busy) SaveNew();
            y += 13f;
            string msg = _saveMsg;
            if (!string.IsNullOrEmpty(msg) && (Time.time < _saveMsgUntil || busy))
                ui.Text(new Rect(a.x, y, a.width, 8f), msg, 2.9f, UiPanel.Accent, TextAnchor.UpperLeft);
            else
            {
                string from = StartedFrom;
                ui.Text(new Rect(a.x, y, a.width, 8f), from == null ? Loc.T("partidas.origem_calculada") :
                    (from.StartsWith(PresetsDir) ? Loc.T("partidas.origem_pronto") : Loc.T("partidas.origem_arquivo", Path.GetFileNameWithoutExtension(from))),
                    2.9f, UiPanel.TextDim, TextAnchor.UpperLeft);
            }
            y += 9f;
            ui.Text(new Rect(a.x, y, a.width, 5f), _saves.Count == 0 ? Loc.T("partidas.nenhuma") : Loc.T("partidas.lista"), 3.1f, UiPanel.TextDim);
            y += 6f;

            const int rows = 8;
            const float rh = 9.5f;
            int maxScroll = Mathf.Max(0, _saves.Count - rows);
            _savesScroll = Mathf.Clamp(_savesScroll, 0, maxScroll);
            float bw = 13f;
            for (int k = 0; k < rows && _savesScroll + k < _saves.Count; k++)
            {
                var s = _saves[_savesScroll + k];
                var r = new Rect(a.x, y, a.width, rh - 0.8f);
                ui.Box(r, UiPanel.BgLight, -0.05f);
                var sc = Scenario.FromCode(s.ScenarioCode);
                int year = (int)(s.Day / ClimateModel.DaysPerYear) + 1;
                string line2 = sc != null && s.ScenarioCode != ""
                    ? Loc.T("partidas.item", sc.Name, year, F(s.GlobalT, "0.0"), s.SavedUtc.ToLocalTime().ToString(Loc.T("partidas.formato_data")))
                    : s.SavedUtc.ToLocalTime().ToString(Loc.T("partidas.formato_data"));
                ui.Text(new Rect(r.x + 1.5f, r.y + 0.4f, r.width - 2 * bw - 4f, 4f), s.Name, 2.8f, UiPanel.TextCol, TextAnchor.UpperLeft);
                ui.Text(new Rect(r.x + 1.5f, r.y + 4.4f, r.width - 2 * bw - 4f, 4f), line2, 2.3f, UiPanel.TextDim, TextAnchor.UpperLeft);
                bool confirm = _confirmDelete == s.Path;
                if (ui.Button(new Rect(r.xMax - 2 * bw - 1f, r.y + 1f, bw, rh - 2.8f), Loc.T("partidas.abrir"), false, 2.9f) && !busy) { _confirmDelete = null; LoadGame(s.Path); return; }
                if (ui.Button(new Rect(r.xMax - bw, r.y + 1f, bw, rh - 2.8f), confirm ? Loc.T("partidas.certeza") : Loc.T("partidas.apagar"), confirm, 2.6f))
                {
                    if (!confirm) _confirmDelete = s.Path;
                    else
                    {
                        DeleteSave(s.Path);
                        _confirmDelete = null; _savesDirty = true;
                    }
                }
                y += rh;
            }
            if (maxScroll > 0)
            {
                float hw = (a.width - 1f) * 0.5f;
                if (ui.Button(new Rect(a.x, y, hw, 7f), Loc.T("partidas.mais_novas"), false, 2.8f)) _savesScroll = Mathf.Max(0, _savesScroll - rows);
                if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 7f), Loc.T("partidas.mais_antigas"), false, 2.8f)) _savesScroll = Mathf.Min(maxScroll, _savesScroll + rows);
                y += 8f;
            }
            ui.Text(new Rect(a.x, a.yMax - 7f, a.width, 7f), Loc.T("partidas.rodape"), 2.6f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }

        // ---------- ferramentas do editor (preparo dos cenários prontos, testes) ----------

        /// <summary>Troca de cenário pelo código (Scenario.Code), sem cenário pronto se usePreset = false.</summary>
        public bool ToolApplyScenario(string code, bool useAtmosphere)
        {
            var sc = Scenario.FromCode(code);
            if (sc == null) return false;
            ApplyScenario(sc);
            UseAtmosphere = useAtmosphere;
            return true;
        }

        /// <summary>Abre um arquivo de partida (ou de cenário pronto) como o jogador abriria.</summary>
        public void ToolLoad(string path) => LoadGame(path);

        /// <summary>Grava o planeta agora (espera terminar). preset: arquivo de cenário pronto (sem relevo editado).</summary>
        public SaveData ToolSave(string path, string name, bool preset) => SaveTo(path, name, preset, false);

        /// <summary>Testes: o que o botão "Salvar partida" faz (nome automático, pasta das partidas), esperando terminar.</summary>
        public SaveData ToolSaveNew()
        {
            string file = $"partida_{DateTime.Now:yyyyMMdd_HHmmss}{SaveData.Extension}";
            return SaveTo(Path.Combine(SavesDir, file), DefaultSaveName(), false, false);
        }
        /// <summary>Testes: o salvamento automático de quando o jogo fecha.</summary>
        public SaveData ToolAutoSave() => AutoSave();
        public static string ToolAutoSavePath => AutoSavePath;
        public static string ToolSavesDir => SavesDir;
        /// <summary>Testes: a lista da aba Partidas (como ela é lida do disco).</summary>
        public List<SaveData> ToolListSaves() { _savesDirty = true; _savesListedAt = -10f; RefreshSaves(); return _saves; }
        public bool ToolDelete(string path) => DeleteSave(path);
        public string ToolSaveMessage => _saveMsg;

        public SimulationRunner ToolRunner => _runner;
        public bool ToolReady => Ready;
        /// <summary>Atmosfera ligada, aquecida e trocando calor com o oceano.</summary>
        public bool ToolAtmosphereCoupled => AtmosphereOn && !AtmosphereWarming && _runner.AtmosphereActive;
        public void ToolSetSpeed(int index) => _speedIndex = Mathf.Clamp(index, 0, Speeds.Length - 1);
        public void ToolPause(bool paused) => _paused = paused;
        public Snapshot ToolSnapshot => _snap;
        public Scenario ToolScenario => _scenario;
    }
}
