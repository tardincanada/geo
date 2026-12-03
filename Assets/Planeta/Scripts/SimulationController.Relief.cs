using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Editor de relevo (etapa 1: esculpir e ver; a física ainda não usa o relevo novo).
    /// As ferramentas ficam no ReliefMap e não sabem de onde vem a entrada: o mouse e os controles
    /// do Quest só dizem onde, com que força e por quanto tempo.
    ///
    /// Monitor: E liga/desliga · botão esquerdo esculpe · botão direito gira · roda: tamanho ·
    /// Shift+roda: intensidade · Ctrl+roda: zoom · Ctrl+Z / Ctrl+Y · T troca a ferramenta.
    /// Quest: gatilho direito esculpe (analógico = intensidade) · grip direito inverte ·
    /// grip esquerdo gira o globo · stick direito: tamanho (lados) e altura alvo (cima/baixo) · A desfaz · B refaz.
    /// </summary>
    public partial class SimulationController
    {
        ReliefMap _relief;
        bool _editMode, _pausedBeforeEdit;
        ReliefMap.Brush _brush = new ReliefMap.Brush { Tool = ReliefMap.Tool.Raise, RadiusKm = 300f, Strength = 0.5f, TargetHeight = 0f, Noise = 0.5f };
        bool _brushOnGlobe;
        float _brushLat, _brushLon;
        float _meshTimer;
        bool _strokeHasTarget;   // aplainar: a altura alvo é a do ponto onde a pincelada começou

        static readonly string[] ToolNames = { "Elevar", "Rebaixar", "Aplainar", "Suavizar" };
        static readonly string[] ToolHelp =
        {
            "Levanta o terreno: montanhas, planaltos,\nilhas novas saindo do mar.",
            "Afunda o terreno: vales, mares interiores,\nestreitos, fossas.",
            "Puxa o terreno para a altura do ponto onde\na pincelada começa (ou a altura alvo fixa).",
            "Tira picos e degraus, como erosão.",
        };

        void BuildRelief()
        {
            _relief = ReliefMap.LoadEarth();
            if (_relief == null) { Debug.LogWarning("Planeta: noaa_etopo não encontrado; editor de relevo desligado."); return; }
            _relief.PlanetRadiusM = GlobeRenderer.EarthRadiusM;
            _globe.AttachRelief(_relief);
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
                _paused = _pausedBeforeEdit;
            }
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
            if (L.PrimaryDown) NextTool();
            // stick direito: lados = tamanho (contínuo), cima/baixo = altura alvo do aplainar
            if (Mathf.Abs(R.Stick.x) > 0.2f) ResizeBrush(R.Stick.x * Time.deltaTime * 4f);
            if (Mathf.Abs(R.Stick.y) > 0.2f) { _brush.TargetHeight = Mathf.Clamp(_brush.TargetHeight + R.Stick.y * 2000f * Time.deltaTime, -11000f, 9000f); _strokeHasTarget = true; }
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
            if (ui.Button(new Rect(a.x, y, a.width, 11f), _editMode ? "Editando o relevo (tempo parado) · sair (E)" : "Editar o relevo (E)", _editMode, 3.8f))
                SetEditMode(!_editMode);
            y += 13f;

            ui.Text(new Rect(a.x, y, a.width, 5f), "Ferramenta (T troca)", 3.1f, UiPanel.TextDim);
            y += 6f;
            float bw = (a.width - 3f) / 4f;
            for (int i = 0; i < ToolNames.Length; i++)
                if (ui.Button(new Rect(a.x + i * (bw + 1f), y, bw, 9f), ToolNames[i], (int)_brush.Tool == i, 3.1f)) { _brush.Tool = (ReliefMap.Tool)i; _strokeHasTarget = false; }
            y += 10.5f;
            ui.Text(new Rect(a.x, y, a.width, 9f), ToolHelp[(int)_brush.Tool], 2.8f, UiPanel.TextDim, TextAnchor.UpperLeft);
            y += 10f;

            y = Slider(ui, a, y, "Tamanho do pincel", F(_brush.RadiusKm, "0") + " km de raio", d => ResizeBrush(d * 2f));
            y = Slider(ui, a, y, "Intensidade", F(_brush.Strength * 100f, "0") + " %", d => ChangeStrength(d * 0.6f));
            if (_brush.Tool == ReliefMap.Tool.Raise || _brush.Tool == ReliefMap.Tool.Lower)
                y = Slider(ui, a, y, "Irregularidade natural", F(_brush.Noise * 100f, "0") + " %", d => _brush.Noise = Mathf.Clamp01(_brush.Noise + d * 0.02f));
            else if (_brush.Tool == ReliefMap.Tool.Flatten)
                y = Slider(ui, a, y, "Altura alvo (o clique define)", F(_brush.TargetHeight, "0") + " m", d => { _brush.TargetHeight = Mathf.Clamp(_brush.TargetHeight + d * 50f, -11000f, 9000f); _strokeHasTarget = true; });

            float hw = (a.width - 2f) / 3f;
            if (ui.Button(new Rect(a.x, y, hw, 9f), "Desfazer", false, 3.2f)) _relief.Undo();
            if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 9f), "Refazer", false, 3.2f)) _relief.Redo();
            if (ui.Button(new Rect(a.x + 2f * (hw + 1f), y, hw, 9f), "Relevo original", false, 3.0f)) _relief.ClearAll();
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
            ui.Text(new Rect(a.x, y, a.width, 14f),
                "Por enquanto só o desenho muda: ligar o relevo\nnovo ao oceano e ao clima é a próxima etapa.\n" +
                (_vr ? "Gatilho: esculpe · grip direito: inverte · A/B: desfazer/refazer" : "Esquerdo: esculpe · direito: gira · roda: tamanho\nShift+roda: intensidade · Ctrl+roda: zoom · Ctrl+Z/Y"),
                2.7f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }

        float Slider(UiPanel ui, Rect a, float y, string label, string value, System.Action<float> change)
        {
            ui.Box(new Rect(a.x, y, a.width, 13f), UiPanel.BgLight, -0.05f);
            ui.Text(new Rect(a.x + 2f, y + 0.5f, a.width - 34f, 5f), label, 2.9f, UiPanel.TextDim);
            ui.Text(new Rect(a.x + 2f, y + 6f, a.width - 34f, 6f), value, 4f, UiPanel.Accent);
            float bx = a.xMax - 2f - 2f * 14f - 2f;
            if (ui.HoldButton(new Rect(bx, y + 1.5f, 14f, 10f), "-")) change(-Time.deltaTime * 10f);
            if (ui.HoldButton(new Rect(bx + 16f, y + 1.5f, 14f, 10f), "+")) change(Time.deltaTime * 10f);
            return y + 14.5f;
        }
    }
}
