using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Editor de relevo. Enquanto se edita o tempo para; ao aplicar (botão, X no Quest ou ao sair do modo
    /// de edição) a física passa a usar o relevo novo e o clima segue do estado atual. "Acelerar até o
    /// equilíbrio" recalcula a partida do planeta editado (e a guarda no PC).
    /// As ferramentas ficam no ReliefMap e não sabem de onde vem a entrada: o mouse e os controles
    /// do Quest só dizem onde, com que força e por quanto tempo.
    ///
    /// Monitor: E liga/desliga · botão esquerdo esculpe · botão direito gira · roda: tamanho ·
    /// Shift+roda: intensidade · Ctrl+roda: zoom · Ctrl+Z / Ctrl+Y · T troca a ferramenta.
    /// Quest: gatilho direito esculpe (analógico = intensidade) · grip direito inverte ·
    /// grip esquerdo gira o globo · stick direito: tamanho (lados) e altura alvo (cima/baixo) · A desfaz · B refaz ·
    /// X aplica · clique no stick esquerdo troca a ferramenta.
    /// </summary>
    public partial class SimulationController
    {
        ReliefMap _relief;
        bool _editMode, _pausedBeforeEdit;
        ReliefMap.Brush _brush = new ReliefMap.Brush { Tool = ReliefMap.Tool.Raise, RadiusKm = 300f, Strength = 0.5f, TargetHeight = 0f, Noise = 0.5f, PeakHeight = 5000f };
        bool _brushOnGlobe;
        float _brushLat, _brushLon;
        float _meshTimer;
        bool _strokeHasTarget;   // aplainar: a altura alvo é a do ponto onde a pincelada começou
        bool _brushPinned;       // testes: o pincel fica onde foi posto (sem mouse)
        int _appliedVersion;     // versão do relevo que a física está usando
        int _atmRestartAt = -1;  // religa a atmosfera quando o relevo novo entrar na física
        bool ReliefDirty => _relief != null && _relief.Version != _appliedVersion;

        static readonly string[] ToolNames = { "Elevar", "Rebaixar", "Aplainar", "Suavizar", "Cordilheira" };
        static readonly string[] ToolHelp =
        {
            "Levanta o terreno: montanhas, planaltos,\nilhas novas saindo do mar.",
            "Afunda o terreno: vales, mares interiores,\nestreitos, fossas.",
            "Puxa o terreno para a altura do ponto onde\na pincelada começa (ou a altura alvo fixa).",
            "Tira picos e degraus, como erosão.",
            "Arraste ao longo de uma linha: cristas e vales\nnaturais, até a altura dos picos escolhida.",
        };

        void BuildRelief()
        {
            _relief = ReliefMap.LoadEarth();
            if (_relief == null) { Debug.LogWarning("Planeta: noaa_etopo não encontrado; editor de relevo desligado."); return; }
            _relief.PlanetRadiusM = GlobeRenderer.EarthRadiusM;
            _earthRelief = _relief;
            _appliedVersion = _relief.Version;
            // planeta editado da última vez: volta com as mesmas edições (a física recebe o relevo
            // logo depois da partida da Terra e segue dali)
            bool loaded = !CleanRelief && System.IO.File.Exists(EditsPath) && _relief.LoadEdits(EditsPath);
            _globe.AttachRelief(_relief);
            if (loaded && _relief.HasEdits) { _runner.RequestTerrain(_relief); _appliedVersion = _relief.Version; _editsLoaded = true; }
        }

        void SetEditMode(bool on)
        {
            if (_relief == null || on == _editMode) return;
            _editMode = on;
            _globe.SetEditView(on);
            if (on)
            {
                // o tempo para enquanto se edita
                _pausedBeforeEdit = _paused;
                _paused = true;
                _tab = Tab.Relief;
                _panelVisible = true;
            }
            else
            {
                _relief.EndStroke();
                _globe.RefreshRelief(true);
                _globe.ShowBrush(false);
                if (ReliefDirty) ApplyRelief();
                _paused = _pausedBeforeEdit;
            }
        }

        /// <summary>Relevo da Terra atual (com as edições dela); o de uma era fica em _relief enquanto ela está aberta.</summary>
        ReliefMap _earthRelief;

        /// <summary>Planeta editado: um arquivo para a Terra atual (e os cenários sobre ela) e um por era.</summary>
        string EditsPath => System.IO.Path.Combine(Application.persistentDataPath, "relevo",
            _scenario.Type == Scenario.Kind.Era ? $"planeta_editado_{_scenario.FileTag}.bytes" : "planeta_editado.bytes");

        /// <summary>
        /// Troca o mapa mestre ao mudar de cenário: o relevo da era (com as edições salvas dela) ou de volta o da Terra.
        /// Chamado depois de _scenario mudar e antes de a simulação nova começar.
        /// </summary>
        void SwitchReliefForScenario()
        {
            if (_earthRelief == null) return;
            if (_scenario.Type == Scenario.Kind.Era && _scenario.Era != null)
            {
                var m = ReliefMap.LoadEarth(_scenario.Era.Resource);
                if (m == null) { Debug.LogWarning($"Planeta: relevo da era {_scenario.Era.Resource} não encontrado."); return; }
                m.PlanetRadiusM = GlobeRenderer.EarthRadiusM;
                if (!CleanRelief && System.IO.File.Exists(EditsPath)) m.LoadEdits(EditsPath);
                _relief = m;
                _globe.AttachRelief(_relief, true);
            }
            else if (_relief != _earthRelief)
            {
                _relief = _earthRelief;
                _globe.AttachRelief(_relief);
            }
            _appliedVersion = _relief.Version;
        }
        bool _editsLoaded;
        /// <summary>Testes: começa da Terra original e não grava edições (PLANETA_RELEVO_LIMPO=1).</summary>
        static bool CleanRelief => System.Environment.GetEnvironmentVariable("PLANETA_RELEVO_LIMPO") == "1";

        void ApplyRelief()
        {
            if (_relief == null) return;
            _relief.EndStroke();
            _runner.RequestTerrain(_relief);
            _appliedVersion = _relief.Version;
            // guarda o planeta editado: o jogo abre com ele da próxima vez
            try
            {
                if (CleanRelief) { }
                else if (_relief.HasEdits) _relief.SaveEdits(EditsPath);
                else if (System.IO.File.Exists(EditsPath)) System.IO.File.Delete(EditsPath);
            }
            catch (System.Exception e) { Debug.LogWarning("Planeta: não deu para salvar o relevo editado: " + e.Message); }
            // a atmosfera guarda o relevo na placa de vídeo: desliga e religa depois que o relevo entrar
            if (UseAtmosphere) { UseAtmosphere = false; StopAtmosphere(); _atmRestartAt = _runner.TerrainApplied + 1; }
        }

        /// <summary>Recalcula o equilíbrio do planeta como está (aplica o relevo antes, se preciso).</summary>
        void EquilibrateEdited()
        {
            if (ReliefDirty) ApplyRelief();
            SetEditMode(false);
            _snap = null;
            _history.Clear();
            _runner.RequestReset();
        }

        void NextTool() => _brush.Tool = (ReliefMap.Tool)(((int)_brush.Tool + 1) % ToolNames.Length);
        void ResizeBrush(float steps) => _brush.RadiusKm = Mathf.Clamp(_brush.RadiusKm * Mathf.Pow(1.15f, steps), 30f, 3000f);
        void ChangeStrength(float steps) => _brush.Strength = Mathf.Clamp(_brush.Strength + 0.05f * steps, 0.05f, 1f);

        /// <summary>Converte um raio em lat/lon do globo (sem o painel na frente).</summary>
        bool RayToLatLon(Ray ray, out float lat, out float lon)
        {
            lat = lon = 0f;
            if (!HitGlobe(ray, out float t)) return false;
            var local = _globeT.InverseTransformPoint(ray.origin + ray.direction * t).normalized;
            lat = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
            lon = Mathf.Atan2(local.x, -local.z) * Mathf.Rad2Deg;
            return true;
        }

        /// <summary>Um quadro de pincel. strength = 0 só mostra o círculo.</summary>
        void BrushFrame(Ray ray, bool overPanel, float strength, bool invert)
        {
            if (_brushPinned) return;
            _brushOnGlobe = !overPanel && RayToLatLon(ray, out _brushLat, out _brushLon);
            if (!_brushOnGlobe || strength <= 0f)
            {
                if (_relief.InStroke) { _relief.EndStroke(); _strokeHasTarget = false; _meshTimer = 0f; }
                return;
            }
            if (!_relief.InStroke)
            {
                _relief.BeginStroke();
                if (_brush.Tool == ReliefMap.Tool.Flatten && !_strokeHasTarget)
                    _brush.TargetHeight = _relief.Surface(_relief.IndexAt(_brushLat, _brushLon));
                _strokeHasTarget = true;
            }
            var b = _brush;
            b.Strength = _brush.Strength * strength;
            if (invert && b.Tool == ReliefMap.Tool.Raise) b.Tool = ReliefMap.Tool.Lower;
            else if (invert && b.Tool == ReliefMap.Tool.Lower) b.Tool = ReliefMap.Tool.Raise;
            _relief.Apply(b, _brushLat, _brushLon, Mathf.Min(Time.deltaTime, 0.05f));
        }

        /// <summary>Atualiza o globo: textura todo quadro, malha algumas vezes por segundo durante a pincelada.</summary>
        void UpdateReliefVisuals()
        {
            if (_relief == null) return;
            if (_atmRestartAt >= 0 && _runner.TerrainApplied >= _atmRestartAt && _runner.Ready) { UseAtmosphere = true; _atmRestartAt = -1; }
            _meshTimer -= Time.deltaTime;
            bool mesh = !_relief.InStroke || _meshTimer <= 0f;
            if (mesh) _meshTimer = 0.15f;
            _globe.RefreshRelief(mesh);
            if (_editMode && _brushOnGlobe)
            {
                var col = _brush.Tool switch
                {
                    ReliefMap.Tool.Raise => new Color(1f, 0.75f, 0.3f),
                    ReliefMap.Tool.Lower => new Color(0.4f, 0.75f, 1f),
                    ReliefMap.Tool.Flatten => new Color(0.6f, 1f, 0.5f),
                    ReliefMap.Tool.Range => new Color(1f, 0.45f, 0.25f),
                    _ => new Color(0.9f, 0.9f, 0.9f),
                };
                _globe.ShowBrush(true, _brushLat, _brushLon, (float)(_brush.RadiusKm * 1000.0 / _relief.PlanetRadiusM), col);
            }
            else _globe.ShowBrush(false);
        }

        // ---------- Entrada: monitor ----------

        /// <summary>Teclas e roda do editor no monitor. Devolve true se a roda já foi usada.</summary>
        bool DesktopEditKeys()
        {
            if (_relief == null) return false;
            if (AppInput.KeyDown(AppInput.K.EditMode)) SetEditMode(!_editMode);
            if (!_editMode) return false;
            if (AppInput.KeyDown(AppInput.K.Undo)) _relief.Undo();
            if (AppInput.KeyDown(AppInput.K.Redo)) _relief.Redo();
            if (AppInput.KeyDown(AppInput.K.ToolNext)) NextTool();
            float sc = AppInput.MouseScroll();
            if (sc == 0f || AppInput.CtrlHeld) return false;   // Ctrl+roda = zoom normal
            if (AppInput.ShiftHeld) ChangeStrength(sc); else ResizeBrush(-sc);
            return true;
        }

        // ---------- Entrada: Quest ----------

        void VREdit(AppInput.Hand L, AppInput.Hand R)
        {
            if (R.PrimaryDown) _relief.Undo();
            if (R.SecondaryDown) _relief.Redo();
            if (L.PrimaryDown) ApplyRelief();
            if (L.StickClickDown) NextTool();
            // stick direito: lados = tamanho (contínuo), cima/baixo = altura alvo do aplainar
            if (Mathf.Abs(R.Stick.x) > 0.2f) ResizeBrush(R.Stick.x * Time.deltaTime * 4f);
            if (Mathf.Abs(R.Stick.y) > 0.2f && _brush.Tool == ReliefMap.Tool.Range) _brush.PeakHeight = Mathf.Clamp(_brush.PeakHeight + R.Stick.y * 2000f * Time.deltaTime, 500f, 12000f);
            else if (Mathf.Abs(R.Stick.y) > 0.2f) { _brush.TargetHeight = Mathf.Clamp(_brush.TargetHeight + R.Stick.y * 2000f * Time.deltaTime, -11000f, 9000f); _strokeHasTarget = true; }
        }

        // ---------- Painel ----------

        void DrawRelief(UiPanel ui, Rect a)
        {
            float y = a.y;
            if (_relief == null)
            {
                ui.Text(new Rect(a.x, y, a.width, 12f), "Mapa de relevo (noaa_etopo) não encontrado.", 3.3f, UiPanel.TextCol, TextAnchor.UpperLeft);
                return;
            }
            if (ui.Button(new Rect(a.x, y, a.width, 9f), _editMode ? "Editando o relevo (tempo parado) · sair (E)" : "Editar o relevo (E)", _editMode, 3.8f))
                SetEditMode(!_editMode);
            y += 11f;

            ui.Text(new Rect(a.x, y, a.width, 5f), "Ferramenta (T troca)", 3.1f, UiPanel.TextDim);
            y += 6f;
            float bw = (a.width - (ToolNames.Length - 1)) / ToolNames.Length;
            for (int i = 0; i < ToolNames.Length; i++)
                if (ui.Button(new Rect(a.x + i * (bw + 1f), y, bw, 9f), ToolNames[i], (int)_brush.Tool == i, 2.8f)) { _brush.Tool = (ReliefMap.Tool)i; _strokeHasTarget = false; }
            y += 10.5f;
            ui.Text(new Rect(a.x, y, a.width, 8f), ToolHelp[(int)_brush.Tool], 2.7f, UiPanel.TextDim, TextAnchor.UpperLeft);
            y += 8f;

            y = Slider(ui, a, y, "Tamanho do pincel", F(_brush.RadiusKm, "0") + " km de raio", d => ResizeBrush(d * 2f));
            y = Slider(ui, a, y, "Intensidade", F(_brush.Strength * 100f, "0") + " %", d => ChangeStrength(d * 0.6f));
            if (_brush.Tool == ReliefMap.Tool.Raise || _brush.Tool == ReliefMap.Tool.Lower)
                y = Slider(ui, a, y, "Irregularidade natural", F(_brush.Noise * 100f, "0") + " %", d => _brush.Noise = Mathf.Clamp01(_brush.Noise + d * 0.02f));
            else if (_brush.Tool == ReliefMap.Tool.Range)
                y = Slider(ui, a, y, "Altura dos picos", F(_brush.PeakHeight, "0") + " m", d => _brush.PeakHeight = Mathf.Clamp(_brush.PeakHeight + d * 50f, 500f, 12000f));
            else if (_brush.Tool == ReliefMap.Tool.Flatten)
                y = Slider(ui, a, y, "Altura alvo (o clique define)", F(_brush.TargetHeight, "0") + " m", d => { _brush.TargetHeight = Mathf.Clamp(_brush.TargetHeight + d * 50f, -11000f, 9000f); _strokeHasTarget = true; });

            float hw = (a.width - 2f) / 3f;
            if (ui.Button(new Rect(a.x, y, hw, 9f), "Desfazer", false, 3.2f)) _relief.Undo();
            if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 9f), "Refazer", false, 3.2f)) _relief.Redo();
            if (ui.Button(new Rect(a.x + 2f * (hw + 1f), y, hw, 9f), "Relevo original", false, 3.0f)) _relief.ClearAll();
            y += 10f;
            float hw2 = (a.width - 1f) * 0.5f;
            bool pending = _runner.TerrainPending;
            if (ui.Button(new Rect(a.x, y, hw2, 9f), pending ? "Aplicando..." : ReliefDirty ? "Aplicar ao clima" + (_vr ? " (X)" : "") : "Clima já usa este relevo", ReliefDirty, 2.9f) && ReliefDirty)
                ApplyRelief();
            if (ui.Button(new Rect(a.x + hw2 + 1f, y, hw2, 9f), "Acelerar até o equilíbrio", false, 2.9f)) EquilibrateEdited();
            y += 11f;

            string under = "";
            if (_editMode && _brushOnGlobe)
            {
                int i = _relief.IndexAt(_brushLat, _brushLon);
                float s = _relief.Surface(i), d = _relief.Delta[i];
                under = _relief.IsSea(i) ? $"Sob o pincel: mar, {F(_relief.SeaLevel - _relief.Rock(i), "0")} m de profundidade"
                                         : $"Sob o pincel: terra, {F(s - _relief.SeaLevel, "0")} m de altitude";
                if (d != 0f) under += $" ({(d > 0 ? "+" : "")}{F(d, "0")} m editado)";
            }
            ui.Text(new Rect(a.x, y, a.width, 5f), under, 3.0f, UiPanel.Accent);
            y += 6f;
            string rep = _runner.TerrainReport;
            string head = !string.IsNullOrEmpty(rep) ? "Último relevo aplicado: " + rep + ".\n"
                        : _editsLoaded ? "Abriu com o planeta editado da última vez.\n"
                        : "Ao aplicar (ou sair da edição), o clima segue do\nestado atual. O planeta editado fica salvo.\n";
            ui.Text(new Rect(a.x, y, a.width, 14f),
                head +
                (_vr ? "Gatilho: esculpe · grip direito: inverte · A/B: desfazer/refazer" : "Esquerdo: esculpe · direito: gira · roda: tamanho\nShift+roda: intensidade · Ctrl+roda: zoom · Ctrl+Z/Y"),
                2.7f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }

        float Slider(UiPanel ui, Rect a, float y, string label, string value, System.Action<float> change)
        {
            ui.Box(new Rect(a.x, y, a.width, 11f), UiPanel.BgLight, -0.05f);
            ui.Text(new Rect(a.x + 2f, y + 0.3f, a.width - 34f, 4.5f), label, 2.8f, UiPanel.TextDim);
            ui.Text(new Rect(a.x + 2f, y + 5f, a.width - 34f, 5.5f), value, 3.8f, UiPanel.Accent);
            float bx = a.xMax - 2f - 2f * 14f - 2f;
            if (ui.HoldButton(new Rect(bx, y + 1f, 14f, 9f), "-")) change(-Time.deltaTime * 10f);
            if (ui.HoldButton(new Rect(bx + 16f, y + 1f, 14f, 9f), "+")) change(Time.deltaTime * 10f);
            return y + 12f;
        }
    }
}
