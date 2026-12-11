using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Painel com abas (Camadas, Tempo, Parâmetros, Dados, Ponto). O mesmo painel serve no
    /// monitor (preso à câmera, no lado direito da tela) e no Quest (flutuando ao lado do globo,
    /// operado pelo raio do controle direito e o gatilho).
    /// </summary>
    public partial class SimulationController
    {
        enum Tab { Layers, Time, Params, Data, Point, Relief, Scenarios, Saves }
        const int TabCount = 8;   // nomes: aba.<n> no arquivo de idioma

        Tab _tab = Tab.Layers;
        UiPanel _panel;
        bool _panelVisible = true;
        Transform _pickMarker;
        bool _hasPick;
        float _pickLat, _pickLon;

        // ponteiro do mouse
        bool _mouseHeldPrev, _pressOnPanel;
        Vector2 _mouseDownPos;
        float _panelScreenFraction;   // fração da largura da tela ocupada pelo painel (desktop)

        // raio do controle (VR)
        Mesh _rayMesh;
        GameObject _rayGo;

        // ---------- Construção ----------

        void BuildPanel()
        {
            Font font = null;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (font == null) try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { }

            // nomes das formações no globo (camada didática, liga e desliga na aba Camadas)
            var lg = new GameObject("Nomes no globo");
            lg.transform.SetParent(_globeT, false);
            _labels = lg.AddComponent<GlobeLabels>();
            _labels.Init(font, _cam);
            lg.SetActive(false);

            // linhas de latitude e meridianos (opcionais, aba Camadas)
            var gg = new GameObject("Linhas de latitude");
            gg.transform.SetParent(_globeT, false);
            _grid = gg.AddComponent<GlobeGrid>();
            _grid.Init(new Material(Shader.Find("Planeta/Unlit")));
            gg.SetActive(false);

            var go = new GameObject("Painel");
            _panel = go.AddComponent<UiPanel>();
            _panel.Width = 110f; _panel.Height = 160f;
            _panel.Init(font, new Material(Shader.Find("Planeta/Unlit")));

            var mat = new Material(Shader.Find("Planeta/Unlit"));
            var mk = new GameObject("Ponto escolhido");
            _pickMarker = mk.transform;
            _pickMarker.SetParent(_globeT, false);
            mk.AddComponent<MeshFilter>().sharedMesh = ColoredSphere(new Color(1f, 0.25f, 0.6f));
            mk.AddComponent<MeshRenderer>().sharedMaterial = mat;
            _pickMarker.localScale = Vector3.one * 0.025f;
            mk.SetActive(false);

            _rayGo = new GameObject("Raio do controle");
            _rayMesh = new Mesh { name = "Raio" };
            _rayMesh.MarkDynamic();
            _rayMesh.vertices = new Vector3[2];
            _rayMesh.colors = new[] { new Color(1f, 1f, 1f), new Color(0.3f, 0.6f, 1f) };
            _rayMesh.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            _rayGo.AddComponent<MeshFilter>().sharedMesh = _rayMesh;
            _rayGo.AddComponent<MeshRenderer>().sharedMaterial = mat;
            _rayGo.SetActive(false);
        }

        // ---------- Posição do painel ----------

        /// <summary>Altura extra do painel no VR (metros), ajustada pelo stick esquerdo para cima/baixo.</summary>
        float _panelYOffset;

        void PlacePanel()
        {
            _panel.gameObject.SetActive(_panelVisible);
            if (!_panelVisible) { _panelScreenFraction = 0f; return; }
            float W = _panel.Width, H = _panel.Height;
            if (_vr)
            {
                // ao lado esquerdo do globo, virado para a cabeça
                Vector3 head = _cam.transform.position;
                if (AppInput.HeadPose(out var hp, out _)) head = _rig.TransformPoint(hp);
                var f = _globeT.position - head; f.y = 0f;
                if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
                f.Normalize();
                var left = -Vector3.Cross(Vector3.up, f);
                float unit = 0.0042f;   // 110 unidades = 46 cm de largura
                float r = _globeT.lossyScale.x;
                var pos = _globeT.position + left * (r * 1.2f + W * unit * 0.5f + 0.04f) - f * 0.08f + Vector3.up * _panelYOffset;
                // virado para os olhos, inclusive na vertical: acima ou abaixo da vista ele se inclina para a cabeça
                var look = pos - head;
                _panel.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(look.sqrMagnitude > 1e-4f ? look.normalized : f, Vector3.up));
                _panel.transform.localScale = Vector3.one * unit;
                _panelScreenFraction = 0f;
            }
            else
            {
                // preso à câmera, encostado no lado direito da tela
                const float d = 0.5f;
                // na vista paralela a área visível não cresce com a distância
                float halfH = _parallelView ? ViewHalfHeight : d * Mathf.Tan(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                float halfW = halfH * _cam.aspect;
                float unit = Mathf.Min(2f * halfH * 0.96f / H, 2f * halfW * 0.55f / W);
                float margin = halfH * 0.03f;
                float fr = (W * unit + margin) / (2f * halfW);   // deslocamento da imagem (ver HandleDesktop)
                float x = halfW - W * unit * 0.5f - margin + fr * halfW;
                var ct = _cam.transform;
                _panel.transform.SetPositionAndRotation(ct.position + ct.rotation * new Vector3(x, 0f, d), ct.rotation);
                _panel.transform.localScale = Vector3.one * unit;
                _panelScreenFraction = fr;
            }
        }

        // ---------- Ponteiro ----------

        /// <summary>Mouse: cliques no painel, arrastar fora dele gira, clique curto no globo escolhe um ponto.
        /// Devolve true se o arraste atual deve girar a câmera.</summary>
        bool DesktopPointer()
        {
            _rayGo.SetActive(false);
            if (!AppInput.MouseState(out var mp, out bool held))
            {
                _panel.PointerValid = false;
                return false;
            }
            bool pressed = held && !_mouseHeldPrev, released = !held && _mouseHeldPrev;
            _mouseHeldPrev = held;
            var ray = _cam.ScreenPointToRay(mp);
            Vector2 pp = default;
            bool onPanel = _panelVisible && _panel.Raycast(ray, out pp, out _);
            if (pressed) { _pressOnPanel = onPanel; _mouseDownPos = mp; }
            _panel.PointerValid = onPanel;
            _panel.Pointer = pp;
            _panel.PressedThisFrame = pressed && onPanel;
            _panel.Held = held && onPanel && _pressOnPanel;
            if (_editMode)
            {
                // botão esquerdo esculpe; girar fica com o botão direito (HandleDesktop)
                BrushFrame(ray, onPanel || (held && _pressOnPanel), held && !_pressOnPanel ? 1f : 0f, false);
                return false;
            }
            if (released && !_pressOnPanel && (mp - _mouseDownPos).magnitude < 6f) PickGlobe(ray, out _);
            return held && !_pressOnPanel;
        }

        void VRPointer(AppInput.Hand R)
        {
            if (!R.Valid) { _panel.PointerValid = false; _rayGo.SetActive(false); return; }
            var o = _rig.TransformPoint(R.AimValid ? R.AimPosition : R.Position);
            var dir = (_rig.rotation * (R.AimValid ? R.AimRotation : R.Rotation)) * Vector3.forward;
            var ray = new Ray(o, dir);
            Vector2 pp = default; float dist = 0f;
            bool onPanel = _panelVisible && _panel.Raycast(ray, out pp, out dist);
            _panel.PointerValid = onPanel;
            _panel.Pointer = pp;
            _panel.PressedThisFrame = onPanel && R.TriggerDown;
            _panel.Held = onPanel && R.Trigger;
            float len = 1.5f;
            if (onPanel) len = dist;
            else if (HitGlobe(ray, out float tg)) { len = tg; if (R.TriggerDown && !_editMode) PickGlobe(ray, out _); }
            if (_editMode) BrushFrame(ray, onPanel, onPanel ? 0f : R.TriggerValue, R.Grip);
            _rayGo.SetActive(true);
            _rayMesh.vertices = new[] { o, o + dir * len };
            _rayMesh.bounds = new Bounds(o, Vector3.one * 4f);
        }

        bool HitGlobe(Ray ray, out float t)
        {
            t = 0f;
            var c = _globeT.position;
            float R = _globeT.lossyScale.x;
            var oc = ray.origin - c;
            float b = Vector3.Dot(oc, ray.direction);
            float disc = b * b - (oc.sqrMagnitude - R * R);
            if (disc < 0f) return false;
            t = -b - Mathf.Sqrt(disc);
            return t > 0f;
        }

        bool PickGlobe(Ray ray, out Vector2 latLon)
        {
            latLon = Vector2.zero;
            if (!HitGlobe(ray, out float t)) return false;
            var local = _globeT.InverseTransformPoint(ray.origin + ray.direction * t).normalized;
            _pickLat = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
            _pickLon = Mathf.Atan2(local.x, -local.z) * Mathf.Rad2Deg;
            _hasPick = true;
            if (_tab != Tab.Scenarios) _tab = Tab.Point;   // escolhendo o ponto de um novo polo, fica na aba Cenários
            _panelVisible = true;
            latLon = new Vector2(_pickLat, _pickLon);
            return true;
        }

        // ---------- Histórico para os gráficos ----------

        class History
        {
            public readonly List<float> Day = new List<float>(), T = new List<float>(), IceN = new List<float>(),
                IceS = new List<float>(), VMax = new List<float>(), Amoc = new List<float>();
            public float Interval = 2f;   // dias simulados entre amostras
            public float NextDay = float.NegativeInfinity;

            public void Clear() { Day.Clear(); T.Clear(); IceN.Clear(); IceS.Clear(); VMax.Clear(); Amoc.Clear(); Interval = 2f; NextDay = float.NegativeInfinity; }

            public void Add(Snapshot s)
            {
                float day = (float)s.Day;
                if (day < NextDay) return;
                NextDay = day + Interval;
                float vmax = 0f;
                var X = s.OceanVX; var Y = s.OceanVY; var Z = s.OceanVZ;
                for (int i = 0; i < X.Length; i++) { float q = X[i] * X[i] + Y[i] * Y[i] + Z[i] * Z[i]; if (q > vmax) vmax = q; }
                Day.Add(day); T.Add(s.GlobalMeanT); IceN.Add(s.FrozenN * 100f); IceS.Add(s.FrozenS * 100f); VMax.Add(Mathf.Sqrt(vmax)); Amoc.Add(s.AmocSv);
                if (Day.Count > 3000)
                {
                    // guarda a história toda com metade da resolução
                    Halve(Day); Halve(T); Halve(IceN); Halve(IceS); Halve(VMax); Halve(Amoc);
                    Interval *= 2f;
                }
            }

            static void Halve(List<float> l)
            {
                int n = l.Count / 2;
                for (int i = 0; i < n; i++) l[i] = l[2 * i];
                l.RemoveRange(n, l.Count - n);
            }
        }

        readonly History _history = new History();

        // ---------- Desenho ----------

        static string F(float v, string fmt) => Loc.Num(v, fmt);

        void DrawPanel()
        {
            var ui = _panel;
            if (!_panelVisible) return;
            ui.Begin();
            float W = ui.Width, H = ui.Height;
            ui.Box(new Rect(0, 0, W, H), UiPanel.Bg, 0f);
            ui.Text(new Rect(4, 1, W - 8, 9), Title(), 4.4f, UiPanel.Accent);

            int nt = TabCount;
            float tw = (W - 8 - (nt - 1)) / nt;
            for (int i = 0; i < nt; i++)
                if (ui.Button(new Rect(4 + i * (tw + 1f), 11, tw, 8), Loc.T("aba." + i), (int)_tab == i, nt > 7 ? 2.4f : 2.8f)) _tab = (Tab)i;

            var area = new Rect(4, 22, W - 8, H - 22 - 13);
            if (!Ready && _tab != Tab.Layers && _tab != Tab.Time && _tab != Tab.Relief && _tab != Tab.Scenarios && _tab != Tab.Saves)
            {
                ui.Text(new Rect(area.x, area.y, area.width, 8), string.IsNullOrEmpty(_runner.Status) ? Loc.T("painel.iniciando") : _runner.Status, 3.6f, UiPanel.TextCol);
            }
            else
            {
                switch (_tab)
                {
                    case Tab.Layers: DrawLayers(ui, area); break;
                    case Tab.Time: DrawTime(ui, area); break;
                    case Tab.Params: DrawParams(ui, area); break;
                    case Tab.Data: DrawData(ui, area); break;
                    case Tab.Point: DrawPoint(ui, area); break;
                    case Tab.Relief: DrawRelief(ui, area); break;
                    case Tab.Scenarios: DrawScenarios(ui, area); break;
                    case Tab.Saves: DrawSaves(ui, area); break;
                }
            }

            string hint = _editMode
                ? Loc.T(_vr ? "dica.editando_vr" : "dica.editando_pc")
                : Loc.T(_vr ? "dica.vr" : "dica.pc");
            ui.Box(new Rect(0, H - 12, W, 12), UiPanel.BgLight, -0.05f);
            ui.Text(new Rect(4, H - 11, W - 8, 10), hint, 2.7f, UiPanel.TextDim, TextAnchor.UpperLeft);
            ui.End();
        }

        // ----- Camadas -----

        static readonly Color[] RampTemperature =
        {
            new Color(0.35f, 0.10f, 0.55f), new Color(0.10f, 0.30f, 0.85f), new Color(0.45f, 0.80f, 0.95f), new Color(0.97f, 0.97f, 0.97f),
            new Color(1.00f, 0.85f, 0.35f), new Color(0.95f, 0.45f, 0.15f), new Color(0.70f, 0.08f, 0.10f),
        };
        static readonly Color[] RampSun = { new Color(0.05f, 0.03f, 0.15f), new Color(0.65f, 0.15f, 0.30f), new Color(1f, 0.55f, 0.10f), new Color(1f, 0.95f, 0.60f) };
        static readonly Color[] RampCurrent = { new Color(0.02f, 0.05f, 0.15f), new Color(0.05f, 0.35f, 0.60f), new Color(0.30f, 0.85f, 0.95f), Color.white };
        static readonly Color[] RampThermo = { new Color(0.10f, 0.25f, 0.75f), new Color(0.92f, 0.92f, 0.92f), new Color(0.80f, 0.15f, 0.20f) };
        static readonly Color[] RampGray = { Color.black, Color.white };
        static readonly Color[] RampSalt = { new Color(0.10f, 0.45f, 0.40f), new Color(0.92f, 0.92f, 0.88f), new Color(0.90f, 0.45f, 0.10f) };
        static readonly Color[] RampHumidity = { new Color(0.85f, 0.72f, 0.45f), new Color(0.45f, 0.75f, 0.40f), new Color(0.15f, 0.35f, 0.85f) };
        static readonly Color[] RampWater = { new Color(0.95f, 0.95f, 0.92f), new Color(0.40f, 0.70f, 0.95f), new Color(0.10f, 0.25f, 0.75f), new Color(0.35f, 0.10f, 0.50f) };
        static readonly Color[] RampWind =
        {
            new Color(0.20f, 0.25f, 0.45f), new Color(0.15f, 0.55f, 0.75f), new Color(0.35f, 0.80f, 0.45f),
            new Color(0.98f, 0.85f, 0.25f), new Color(0.90f, 0.30f, 0.15f), new Color(0.75f, 0.15f, 0.60f),
        };
        static readonly Color[] RampRange =
        {
            new Color(0.25f, 0.55f, 0.65f), new Color(0.85f, 0.92f, 0.80f), new Color(0.98f, 0.80f, 0.35f),
            new Color(0.88f, 0.35f, 0.15f), new Color(0.45f, 0.08f, 0.35f),
        };
        static readonly Color[] RampPressure =
        {
            new Color(0.35f, 0.15f, 0.55f), new Color(0.20f, 0.45f, 0.85f), new Color(0.95f, 0.95f, 0.95f),
            new Color(0.98f, 0.65f, 0.30f), new Color(0.75f, 0.12f, 0.12f),
        };
        static readonly Color[] RampPrecip =
        {
            new Color(0.55f, 0.38f, 0.20f), new Color(0.92f, 0.85f, 0.55f), new Color(0.40f, 0.75f, 0.35f),
            new Color(0.15f, 0.55f, 0.80f), new Color(0.12f, 0.20f, 0.65f), new Color(0.45f, 0.12f, 0.55f),
        };
        static readonly Color[] RampDensity = { new Color(0.95f, 0.90f, 0.55f), new Color(0.30f, 0.65f, 0.75f), new Color(0.08f, 0.12f, 0.45f), new Color(1f, 0.3f, 0.8f) };

        void Legend(out Color[] stops, out string lo, out string hi, out string text)
        {
            stops = null; lo = hi = "";
            switch (_layer)
            {
                case DataLayer.Temperature:
                    stops = RampTemperature; lo = "-40 °C"; hi = "+40 °C";
                    text = Loc.T("legenda.temperatura"); break;
                case DataLayer.AnnualTemperature:
                    stops = RampTemperature; lo = "-40 °C"; hi = "+40 °C";
                    text = Loc.T(Ready && _snap.HasAnnualMean ? "legenda.media_ano" : "legenda.media_ano_aguardando"); break;
                case DataLayer.Insolation:
                    stops = RampSun; lo = "0"; hi = "550 W/m²";
                    text = Loc.T("legenda.insolacao"); break;
                case DataLayer.Albedo:
                    stops = RampGray; lo = Loc.T("legenda.albedo_min"); hi = Loc.T("legenda.albedo_max");
                    text = Loc.T("legenda.albedo"); break;
                case DataLayer.Currents:
                    stops = RampCurrent; lo = Loc.T("legenda.correntes_min"); hi = Loc.T("legenda.correntes_max");
                    text = Loc.T(_runner.Ocean.UsingObservedWind ? "legenda.correntes_real" : "legenda.correntes_aprox"); break;
                case DataLayer.Thermocline:
                    stops = RampThermo; lo = Loc.T("legenda.termoclina_min"); hi = Loc.T("legenda.termoclina_max");
                    text = Loc.T("legenda.termoclina"); break;
                case DataLayer.Salinity:
                    stops = RampSalt; lo = Loc.T("legenda.salinidade_min"); hi = Loc.T("legenda.salinidade_max");
                    text = Loc.T("legenda.salinidade"); break;
                case DataLayer.Density:
                    stops = RampDensity; lo = Loc.T("legenda.densidade_min"); hi = Loc.T("legenda.densidade_max");
                    text = Loc.T("legenda.densidade"); break;
                case DataLayer.SeaTemperature:
                    stops = RampTemperature; lo = "-2 °C"; hi = "+32 °C";
                    text = Loc.T("legenda.temperatura_mar"); break;
                case DataLayer.AirTemperature:
                    stops = RampTemperature; lo = "-40 °C"; hi = "+40 °C";
                    text = Loc.T(Ready && _snap.AirT != null ? "legenda.temperatura_ar" : "legenda.temperatura_ar_sem_atmosfera"); break;
                case DataLayer.RelativeHumidity:
                    stops = RampHumidity; lo = Loc.T("legenda.umidade_min"); hi = Loc.T("legenda.umidade_max");
                    text = Loc.T(Ready && _snap.RelHumidity != null ? "legenda.umidade" : "legenda.atmosfera_nova"); break;
                case DataLayer.ColumnWater:
                    stops = RampWater; lo = "0"; hi = "70 kg/m²";
                    text = Loc.T(Ready && _snap.ColumnWater != null ? "legenda.agua_no_ar" : "legenda.atmosfera_nova"); break;
                case DataLayer.WindSpeed:
                    stops = RampWind; lo = "0"; hi = F(GlobeRenderer.WindMaxMs, "0") + " m/s";
                    text = Loc.T(_windX != null ? "legenda.vento" : WindLive ? "legenda.vento_lendo" : "legenda.vento_sem_atmosfera"); break;
                case DataLayer.AnnualRange:
                    stops = RampRange; lo = "0 °C"; hi = F(GlobeRenderer.RangeMaxC, "0") + " °C";
                    text = _range == null ? Loc.T("legenda.amplitude_aguardando", RangeMonthsReady)
                         : _rangeFromZones ? Loc.T("legenda.amplitude_zonas", _rangeYears) : Loc.T("legenda.amplitude");
                    break;
                case DataLayer.SeaLevelPressure:
                    stops = RampPressure; lo = F(GlobeRenderer.PressureLoHpa, "0") + " hPa"; hi = F(GlobeRenderer.PressureHiHpa, "0") + " hPa";
                    text = Loc.T(_slp != null ? "legenda.pressao" : WindLive ? "legenda.vento_lendo" : "legenda.vento_sem_atmosfera"); break;
                case DataLayer.AnnualPrecip:
                    stops = RampPrecip; lo = "0"; hi = F(GlobeRenderer.PrecipYearMaxMm, "0") + " mm";
                    text = _precipYear != null ? Loc.T("legenda.chuva_ano", _rangeYears) : Loc.T(WindLive ? "legenda.chuva_ano_aguardando" : "legenda.vento_sem_atmosfera", _runner.KoppenMonthsReady);
                    break;
                case DataLayer.RecentPrecip:
                    stops = RampPrecip; lo = "0"; hi = F(GlobeRenderer.PrecipDayMaxMm, "0") + " mm/" + Loc.T("legenda.dia");
                    text = _precipRecent != null ? Loc.T("legenda.chuva_15", _precipRecentDays) : Loc.T(WindLive ? "legenda.chuva_15_aguardando" : "legenda.vento_sem_atmosfera");
                    break;
                case DataLayer.KoppenObserved:
                    text = Loc.T(_globe.HasKoppen ? "legenda.koppen_real" : "legenda.koppen_falta"); break;
                case DataLayer.KoppenModel:
                case DataLayer.KoppenChange:
                    text = Loc.T(_layer == DataLayer.KoppenChange ? "legenda.koppen_mudanca" : "legenda.koppen_modelo") + " " + KoppenStatus();
                    break;
                case DataLayer.RealEarth:
                    if (!_imagery.Available) text = Loc.T("legenda.imagens_falta");
                    else if (_imagery.Loaded < SurfaceImagery.Months)
                        text = Loc.T("legenda.imagens_carregando", _imagery.Loaded, SurfaceImagery.Months) + (_imagery.Failed ? " " + Loc.T("legenda.imagens_erro") : "...");
                    else text = Loc.T("legenda.imagens");
                    break;
                default:
                    text = Loc.T("legenda.natural"); break;
            }
        }

        GlobeLabels _labels;
        bool _showNames;
        GlobeGrid _grid;
        bool _showGrid;

        /// <summary>Liga ou desliga os nomes de continentes, oceanos, mares e cordilheiras (os da época, numa era).</summary>
        void SetShowNames(bool on)
        {
            _showNames = on;
            if (_labels == null) return;
            if (on) _labels.SetSet(_scenario.Type == Scenario.Kind.Era && _scenario.Era != null ? _scenario.Era.Id : "terra");
            _labels.gameObject.SetActive(on);
        }

        void DrawLayers(UiPanel ui, Rect a)
        {
            float y = a.y;
            // duas colunas: as camadas não cabem numa só
            float lbw = (a.width - 1f) / 2f;
            int rowsN = (LayerCount + 1) / 2;
            for (int i = 0; i < LayerCount; i++)
            {
                int col = i / rowsN, row = i % rowsN;
                if (ui.Button(new Rect(a.x + col * (lbw + 1f), y + row * 6.9f, lbw, 6.3f), LayerName(i), (int)_layer == i, 2.8f)) _layer = (DataLayer)i;
            }
            y += rowsN * 6.9f;
            if (ui.Button(new Rect(a.x, y, lbw, 6.6f), Loc.T(_showNames ? "camadas.nomes_ligados" : "camadas.nomes_desligados"), _showNames, 2.8f)) SetShowNames(!_showNames);
            if (ui.Button(new Rect(a.x + lbw + 1f, y, lbw, 6.6f), Loc.T(_showGrid ? "camadas.latitudes_ligadas" : "camadas.latitudes_desligadas"), _showGrid, 2.8f))
            {
                _showGrid = !_showGrid;
                _grid.gameObject.SetActive(_showGrid);
            }
            y += 7.3f;
            y += 2f;
            if ((_layer == DataLayer.KoppenObserved && _globe.HasKoppen) || ((_layer == DataLayer.KoppenModel || _layer == DataLayer.KoppenChange) && _globe.HasKoppenModel)) y = DrawKoppenLegend(ui, a, y);
            if (_layer == DataLayer.RealEarth) y = DrawMonthPicker(ui, a, y);
            Legend(out var stops, out var lo, out var hi, out var text);
            if (stops != null)
            {
                ui.Gradient(new Rect(a.x, y, a.width, 5f), stops);
                y += 6f;
                ui.Text(new Rect(a.x, y, a.width, 4f), lo, 3f, UiPanel.TextCol);
                ui.Text(new Rect(a.x, y, a.width, 4f), hi, 3f, UiPanel.TextCol, TextAnchor.MiddleRight);
                y += 5.5f;
            }
            ui.Text(new Rect(a.x, y, a.width, 10f), text, 3f, UiPanel.TextDim, TextAnchor.UpperLeft);
            y += 12f;
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("camadas.luz"), 3.1f, UiPanel.TextDim);
            y += 6f;
            float bw = (a.width - 3f) / 4f;
            for (int i = 0; i < 4; i++)
                if (ui.Button(new Rect(a.x + i * (bw + 1f), y, bw, 8f), Loc.T("camadas.luz." + i), _lightOverride == i - 1, 2.9f)) _lightOverride = i - 1;
        }

        float DrawKoppenLegend(UiPanel ui, Rect a, float y)
        {
            // 30 classes em 6 colunas, na ordem da legenda (A, B, C, D, E)
            const int cols = 6;
            float cw = a.width / cols, rh = 4.6f;
            for (int k = 1; k <= KoppenGeiger.ClassCount; k++)
            {
                int col = (k - 1) % cols, row = (k - 1) / cols;
                float x = a.x + col * cw, yy = y + row * rh;
                ui.Box(new Rect(x, yy + 0.5f, 3.4f, 3.4f), KoppenGeiger.Color(k), -0.1f);
                ui.Text(new Rect(x + 4.2f, yy, cw - 4.5f, 4.4f), KoppenGeiger.Codes[k], 2.7f, UiPanel.TextCol);
            }
            return y + 5 * rh + 1.5f;
        }

        float DrawMonthPicker(UiPanel ui, Rect a, float y)
        {
            float hw = (a.width - 1f) * 0.5f;
            if (ui.Button(new Rect(a.x, y, hw, 6.6f), Loc.T("camadas.mes_segue"), _monthMode == -2, 2.8f)) _monthMode = -2;
            if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 6.6f), Loc.T("camadas.mes_animar"), _monthMode == -1, 2.8f))
            {
                if (_monthMode != -1) _animMonth = SurfaceMonthPos();
                _monthMode = -1;
            }
            y += 7.4f;
            float bw = (a.width - 11f * 0.6f) / 12f;
            for (int m = 0; m < 12; m++)
                if (ui.Button(new Rect(a.x + m * (bw + 0.6f), y, bw, 6.6f), MonthName(m), _monthMode == m, 2.5f)) _monthMode = m;
            return y + 8.4f;
        }

        // ----- Tempo -----

        void DrawTime(UiPanel ui, Rect a)
        {
            float y = a.y;
            if (ui.Button(new Rect(a.x, y, a.width, 12f), Loc.T(_paused ? "tempo.continuar" : "tempo.pausar"), _paused, 5f)) _paused = !_paused;
            y += 15f;
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("tempo.velocidade"), 3.1f, UiPanel.TextDim);
            y += 6f;
            float bw = (a.width - 3f) / 4f;
            for (int i = 0; i < Speeds.Length; i++)
            {
                int row = i / 4, col = i % 4;
                if (ui.Button(new Rect(a.x + col * (bw + 1f), y + row * 10f, bw, 9f), SpeedName(i), _speedIndex == i, 3.1f)) _speedIndex = i;
            }
            y += 22f;
            string eff = !Ready ? Loc.T("tempo.equilibrio") : _paused ? Loc.T("tempo.pausado") : Loc.T("tempo.rodando", F(_effectiveSpeed, _effectiveSpeed < 1f ? "0.00" : "0.0"));
            if (AtmosphereWarming) eff += "\n" + Loc.T("tempo.aquecendo");
            else if (!_paused && Speeds[_speedIndex] >= 1f && _effectiveSpeed < Speeds[_speedIndex] * 0.7f && Ready) eff += "\n" + Loc.T(AtmosphereOn ? "tempo.limite_gpu" : "tempo.limite_cpu");
            ui.Text(new Rect(a.x, y, a.width, 10f), eff, 3.2f, UiPanel.TextCol, TextAnchor.UpperLeft);
            y += 14f;
            if (Ready)
            {
                double doy = _snap.Day - Math.Floor(_snap.Day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
                // 20 mar, 21 jun, 22 set, 21 dez
                int q = doy < 79 ? 0 : doy < 172 ? 1 : doy < 265 ? 2 : doy < 355 ? 3 : 0;
                ui.Text(new Rect(a.x, y, a.width, 10f),
                    Loc.T("tempo.estacoes", Loc.T("estacao." + q), Loc.T("estacao." + (q + 2) % 4)), 3.4f, UiPanel.TextCol, TextAnchor.UpperLeft);
            }
            y += 14f;
            if (_vr)
            {
                if (ui.Button(new Rect(a.x, y, a.width, 9f), Loc.T("tempo.recentrar"), false, 3.4f)) Recenter();
            }
            else
            {
                float hw = (a.width - 1f) * 0.5f;
                if (ui.Button(new Rect(a.x, y, hw, 9f), Loc.T("tempo.camera_inicio"), false, 3.0f)) { _camYaw = 0f; _camPitch = 10f; _camDist = 1.3f; }
                if (ui.Button(new Rect(a.x + hw + 1f, y, hw, 9f), Loc.T("tempo.telescopio"), _parallelView, 3.0f)) _parallelView = !_parallelView;
            }
            y += 11f;
            float hw2 = (a.width - 1f) * 0.5f;
            if (ui.Button(new Rect(a.x, y, hw2, 9f), Loc.T("tempo.recomecar"), false, 3.0f)) { ResetEarth(); _history.Clear(); }
            if (ui.Button(new Rect(a.x + hw2 + 1f, y, hw2, 9f), Loc.T(UseAtmosphere ? "tempo.atmosfera_ligada" : "tempo.atmosfera_desligada"), UseAtmosphere, 2.6f))
                UseAtmosphere = !UseAtmosphere;
            y += 11f;
            DrawLanguages(ui, a, y);
        }

        /// <summary>Seletor de idioma (aba Tempo): um botão por arquivo Resources/idiomas/ui_*.txt; a escolha fica salva.</summary>
        void DrawLanguages(UiPanel ui, Rect a, float y)
        {
            ui.Text(new Rect(a.x, y, a.width, 5f), Loc.T("tempo.idioma"), 3.1f, UiPanel.TextDim);
            y += 6f;
            var langs = Loc.Languages;
            int n = Mathf.Max(1, langs.Count);
            float bw = (a.width - (n - 1)) / n;
            for (int i = 0; i < langs.Count; i++)
            {
                bool on = langs[i].code == Loc.Language;
                if (ui.Button(new Rect(a.x + i * (bw + 1f), y, bw, 8f), langs[i].name, on, 3.0f) && !on)
                {
                    Loc.SetLanguage(langs[i].code);
                    if (_showNames) SetShowNames(true);   // refaz os nomes no globo no idioma novo
                }
            }
        }

        // ----- Parâmetros -----

        void DrawParams(UiPanel ui, Rect a)
        {
            float y = a.y;
            for (int i = 0; i < 4; i++)
            {
                var p = (Param)i;
                string val, def;
                bool era = _scenario.Era != null && !_scenario.Era.Blank;   // planetas em branco usam os valores da Terra de hoje
                string who = Loc.T(era ? "parametros.na_epoca" : "parametros.terra");
                switch (p)
                {
                    case Param.Obliquity: val = F(_model.ObliquityDeg, "0.0") + "°"; def = $"{who}: {F(DefObliquity, "0.0")}°"; break;
                    case Param.Co2: val = F(_model.Co2Ppm, "0") + " ppm"; def = $"{(era ? who : Loc.T("parametros.terra_hoje"))}: {F(DefCo2, "0")} ppm"; break;
                    case Param.Solar: val = F(_model.SolarConstant, "0") + " W/m²"; def = $"{who}: {F(DefSolar, "0")} W/m²"; break;
                    default: val = F(_model.Eccentricity, "0.0000"); def = $"{who}: {F(DefEccentricity, "0.0000")}"; break;
                }
                ui.Box(new Rect(a.x, y, a.width, 21f), UiPanel.BgLight, -0.05f);
                ui.Text(new Rect(a.x + 2f, y + 1f, a.width - 4f, 5f), ParamName(i), 3.3f, UiPanel.TextDim);
                ui.Text(new Rect(a.x + 2f, y + 7f, 60f, 8f), val, 5.5f, UiPanel.Accent);
                ui.Text(new Rect(a.x + 2f, y + 15f, 60f, 5f), def, 2.8f, UiPanel.TextDim);
                float bx = a.xMax - 2f - 2f * 14f - 2f;
                if (ui.HoldButton(new Rect(bx, y + 5f, 14f, 12f), "-")) AdjustParam(p, -1f, Time.deltaTime);
                if (ui.HoldButton(new Rect(bx + 16f, y + 5f, 14f, 12f), "+")) AdjustParam(p, 1f, Time.deltaTime);
                y += 23f;
            }
            if (ui.Button(new Rect(a.x, y, a.width, 9f), Loc.T("parametros.voltar"), false, 3.4f)) RestoreEarthParams();
            y += 11f;
            // mantos de gelo: o tempo deles pode correr mais rápido (os reais levam séculos a milênios)
            ui.Text(new Rect(a.x, y, a.width, 4.5f), Loc.T("parametros.tempo_gelo"), 3.0f, UiPanel.TextDim);
            y += 5f;
            float[] speeds = { 1f, 10f, 100f, 1000f };
            string[] sNames = { Loc.T("parametros.gelo_real"), "×10", "×100", "×1000" };
            float bw = (a.width - 3f) / 4f;
            for (int k = 0; k < 4; k++)
                if (ui.Button(new Rect(a.x + k * (bw + 1f), y, bw, 7.5f), sNames[k], Mathf.Approximately(_model.IceSpeedup, speeds[k]), 3.0f)) _model.IceSpeedup = speeds[k];
            y += 9f;
            ui.Text(new Rect(a.x, y, a.width, 10f), Loc.T("parametros.ajuda"), 2.9f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }

        // ----- Dados -----

        void DrawData(UiPanel ui, Rect a)
        {
            var h = _history;
            float y = a.y;
            float ch = 27f;
            string last(List<float> l, string fmt, string unit) => l.Count > 0 ? F(l[l.Count - 1], fmt) + unit : "";
            Chart(ui, new Rect(a.x, y, a.width, ch), Loc.T("dados.temperatura"), last(h.T, "0.0", " °C"), " °C", "0.0",
                (h.T, new Color(1f, 0.6f, 0.3f)));
            y += ch + 3f;
            Chart(ui, new Rect(a.x, y, a.width, ch), Loc.T("dados.gelo"),
                h.IceN.Count > 0 ? Loc.T("dados.gelo_valor", F(h.IceN[h.IceN.Count - 1], "0"), F(h.IceS[h.IceS.Count - 1], "0")) : "", "%", "0",
                (h.IceN, new Color(0.45f, 0.75f, 1f)), (h.IceS, new Color(0.95f, 0.95f, 0.95f)));
            y += ch + 3f;
            Chart(ui, new Rect(a.x, y, a.width, ch), Loc.T("dados.amoc"), last(h.Amoc, "0.0", " Sv"), " Sv", "0.0",
                (h.Amoc, new Color(0.35f, 0.9f, 0.95f)));
            y += ch + 3f;
            float years = h.Day.Count > 1 ? (h.Day[h.Day.Count - 1] - h.Day[0]) / (float)ClimateModel.DaysPerYear : 0f;
            ui.Text(new Rect(a.x, y, a.width, 10f),
                Loc.T(years < 2f ? "dados.desde_1" : "dados.desde", F(years, "0.0")) + "\n" +
                (Ready ? Loc.T("dados.afundando", F(_snap.SinkNorthSv, "0.0"), F(_snap.SinkSouthSv, "0.0")) + "\n" + Loc.T("dados.gelo_continentes", F(100f * _snap.IceVolumeFrac, "0.0")) : ""), 2.9f, UiPanel.TextDim, TextAnchor.UpperLeft);
        }

        void Chart(UiPanel ui, Rect r, string title, string value, string unit, string fmt, params (List<float> data, Color color)[] series)
        {
            ui.Text(new Rect(r.x, r.y, r.width, 5f), title, 3.1f, UiPanel.TextDim);
            ui.Text(new Rect(r.x, r.y, r.width, 5f), value, 3.3f, UiPanel.Accent, TextAnchor.MiddleRight);
            var plot = new Rect(r.x + 13f, r.y + 6f, r.width - 13f, r.height - 6f);
            ui.Box(plot, UiPanel.BgLight, -0.05f);
            int n = series[0].data.Count;
            if (n < 2) { ui.Text(plot, Loc.T("dados.juntando"), 2.8f, UiPanel.TextDim, TextAnchor.MiddleCenter); return; }
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var s in series) foreach (var v in s.data) { lo = Mathf.Min(lo, v); hi = Mathf.Max(hi, v); }
            float span = Mathf.Max(hi - lo, 1e-3f);
            bool nonNeg = lo >= 0f;
            lo -= span * 0.1f; hi += span * 0.1f;
            if (nonNeg) lo = Mathf.Max(lo, 0f);
            ui.Text(new Rect(r.x, plot.y, 12f, 3f), F(hi, fmt), 2.5f, UiPanel.TextDim, TextAnchor.UpperRight);
            ui.Text(new Rect(r.x, plot.yMax - 3f, 12f, 3f), F(lo, fmt), 2.5f, UiPanel.TextDim, TextAnchor.LowerRight);
            int step = Mathf.Max(1, n / 160);
            foreach (var s in series)
            {
                Vector2 prev = default;
                for (int i = 0, k = 0; i < n; i += step, k++)
                {
                    int j = Mathf.Min(i, n - 1);
                    var p = new Vector2(Mathf.Lerp(plot.xMin + 1f, plot.xMax - 1f, j / (float)(n - 1)),
                                        Mathf.Lerp(plot.yMax - 1f, plot.yMin + 1f, (s.data[j] - lo) / (hi - lo)));
                    if (k > 0) ui.Segment(prev, p, 0.6f, s.color);
                    prev = p;
                }
            }
        }

        // ----- Ponto -----

        void DrawPoint(UiPanel ui, Rect a)
        {
            float y = a.y;
            if (!_hasPick)
            {
                ui.Text(new Rect(a.x, y, a.width, 20f), Loc.T(_vr ? "ponto.aponte_vr" : "ponto.clique_pc"), 3.5f, UiPanel.TextCol, TextAnchor.UpperLeft);
                return;
            }
            float lat = _pickLat, lon = _pickLon;
            string latS = F(Mathf.Abs(lat), "0.0") + "° " + Loc.T(lat >= 0 ? "dir.n" : "dir.s");
            string lonS = F(Mathf.Abs(lon), "0.0") + "° " + Loc.T(lon >= 0 ? "dir.l" : "dir.o");
            ui.Text(new Rect(a.x, y, a.width, 7f), $"{latS}   {lonS}", 5f, UiPanel.Accent);
            y += 9f;

            // relevo e máscara exatamente como a simulação vê (célula da malha do oceano)
            ToPhys(lat, lon, out float plat, out float plon);   // a simulação usa o referencial do eixo (novo polo)
            int i1 = _runner.Ocean.Grid.LocateLatLon(plat, plon, out _, out _);
            var terr = _runner.Planet.OceanTerrain;
            float bed = terr.Bed[i1];
            bool ocean = _runner.Ocean.Ocean[i1];
            int i2 = _runner.Climate.Grid.LocateLatLon(plat, plon, out _, out _);
            var s = _snap;
            float ice = ocean ? 0f : s.IceH[i2];   // gelo de agora (o manto muda com o clima)
            string kind = ice > 100f ? Loc.T("ponto.tipo_gelo", F(ice, "0"))
                        : ocean ? Loc.T("ponto.tipo_oceano", F(-bed, "0"))
                        : Loc.T("ponto.tipo_terra", F(bed, "0"));


            var rows = new List<(string, string)>
            {
                (Loc.T("ponto.tipo"), kind),
                (Loc.T("ponto.temperatura"), Loc.T("ponto.agora", F(s.SurfaceT[i2], "0.0")) + " · " + (s.HasAnnualMean ? Loc.T("ponto.media_ano", F(s.AnnualMean[i2], "0.0")) : Loc.T("ponto.media_aguardando"))),
            };
            if (ocean) rows.Add((Loc.T("ponto.temperatura_mar"), F(s.SurfaceT[i2], "0.0") + " °C"));
            rows.Add((Loc.T("ponto.ar"), F((s.AirT ?? s.SurfaceT)[i2], "0.0") + " °C"));
            rows.Add((Loc.T("ponto.umidade"), s.RelHumidity != null && s.ColumnWater != null
                ? Loc.T("ponto.umidade_valor", F(100f * s.RelHumidity[i2], "0"), F(s.ColumnWater[i2], "0"))
                : Loc.T("ponto.atmosfera_nova")));
            // vento e pressão numa linha só (a aba já tem muitas linhas)
            if (SampleWind(plat, plon, out float wu, out float wv))
            {
                float ws = Mathf.Sqrt(wu * wu + wv * wv);
                string wind = ws < 0.3f ? Loc.T("ponto.vento_calmo") : Loc.T("ponto.vento_valor", F(ws, "0.0"), CompassFrom(wu, wv));
                rows.Add(_slp != null ? (Loc.T("ponto.vento_pressao"), wind + " · " + F(_slp[i2], "0") + " hPa") : (Loc.T("ponto.vento"), wind));
            }
            else if (_slp != null) rows.Add((Loc.T("ponto.pressao"), F(_slp[i2], "0") + " hPa"));
            if (_range != null) rows.Add((Loc.T("ponto.amplitude"), F(_range[i2], "0.0") + " °C"));
            if (_precipYear != null || _precipRecent != null)
                rows.Add((Loc.T("ponto.chuva"), (_precipYear != null ? F(_precipYear[i2], "0") + " mm/" + Loc.T("ponto.ano") : "-") + " · " +
                    (_precipRecent != null ? Loc.T("ponto.chuva_15", F(_precipRecent[i2], "0.0")) : "-")));
            var kg = KoppenGeiger.Observed;
            int kc = kg != null ? kg.Sample(lat, lon) : 0;
            if (kc > 0 && kc <= KoppenGeiger.ClassCount) rows.Add((Loc.T("ponto.koppen_real"), $"{KoppenGeiger.Codes[kc]} · {KoppenGeiger.Name(kc)}"));
            if (!ocean && _koppenCells != null)
            {
                _globe.KoppenAt(lat, lon, out int km, out int kb);
                string label = km > 0 && km <= KoppenGeiger.ClassCount ? $"{KoppenGeiger.Codes[km]} · {KoppenGeiger.Name(km)}" : Loc.T("ponto.sem_zona");
                if (kb > 0 && kb != km && kb <= KoppenGeiger.ClassCount) label += " " + Loc.T("ponto.zona_antes", KoppenGeiger.Codes[kb]);
                rows.Add((Loc.T("ponto.koppen_modelo"), label));
            }
            if (_scenario.Rotated) rows.Add((Loc.T("ponto.latitude_eixo"), F(Mathf.Abs(plat), "0.0") + "° " + Loc.T(plat >= 0 ? "dir.n" : "dir.s")));
            rows.Add((Loc.T("ponto.sol"), F(s.Insolation[i2], "0") + " W/m² · " + F(s.Albedo[i2], "0.00")));
            string cover = Loc.T(s.SnowLand[i2] > 0.5f && !ocean ? "ponto.neve" : s.IceSea[i2] > 0.5f && ocean ? "ponto.gelo_marinho" : "ponto.nenhuma");
            rows.Add((Loc.T("ponto.neve_gelo"), ice > 100f ? Loc.T("ponto.gelo_continental") : cover));
            if (!ocean && (s.IceH[i2] > 1f || s.Ice0[i2] > 1f || s.IceSmb[i2] > 0f || s.IceCover[i2] > 0f))
            {
                string glac = s.IceCover[i2] > 0f && s.IceCover[i2] < 0.995f ? " · " + Loc.T("ponto.geleiras", F(100f * s.IceCover[i2], "0")) : "";
                rows.Add((Loc.T("ponto.manto"), Loc.T("ponto.manto_valor", F(s.IceH[i2], "0"), F(s.Ice0[i2], "0")) + glac + " · " +
                    (s.IceH[i2] < 1f && s.IceCover[i2] <= 0f && s.IceSmb[i2] <= 0f ? Loc.T("ponto.verao_derrete") : Loc.T("ponto.balanco", F(s.IceSmb[i2], "+0.00;-0.00")))));
            }
            if (ocean && SampleCurrent(plat, plon, out float u, out float v))
            {
                float sp = Mathf.Sqrt(u * u + v * v);
                rows.Add((Loc.T("ponto.corrente"), sp < 0.005f ? Loc.T("ponto.quase_parada") : Loc.T("ponto.corrente_valor", F(sp, "0.00"), Compass(u, v))));
                int io = _runner.Ocean.Grid.LocateLatLon(plat, plon, out _, out _);
                float hh = s.OceanH[io];
                rows.Add((Loc.T("ponto.salinidade"), $"{F(s.OceanS[io], "0.00")} g/kg · {F(1000f + s.OceanSigma[io], "0.00")} kg/m³" + (s.OceanSink[io] > 0f ? " · " + Loc.T("ponto.afundando") : "")));
                rows.Add((Loc.T("ponto.termoclina"), Mathf.Abs(hh) < 5f ? Loc.T("ponto.termoclina_normal") : Loc.T(hh > 0 ? "ponto.termoclina_funda" : "ponto.termoclina_rasa", F(Mathf.Abs(hh), "0"))));
            }
            // as linhas encolhem um pouco quando não cabem acima do botão (mar com atmosfera: umas 15 linhas)
            float avail = a.yMax - 10f - y;
            float f = rows.Count > 0 ? Mathf.Clamp(avail / (rows.Count * 9.3f), 0.72f, 1f) : 1f;
            foreach (var (label, value) in rows)
            {
                ui.Text(new Rect(a.x, y, a.width, 3.6f * f), label, 2.7f * Mathf.Max(f, 0.85f), UiPanel.TextDim);
                ui.Text(new Rect(a.x, y + 3.7f * f, a.width, 4.8f * f), value, 3.4f * Mathf.Max(f, 0.85f), UiPanel.TextCol);
                y += 9.3f * f;
            }
            if (ui.Button(new Rect(a.x, a.yMax - 9f, a.width, 9f), Loc.T("ponto.limpar"), false, 3.4f)) _hasPick = false;
        }

        bool SampleCurrent(float lat, float lon, out float u, out float v) =>
            OceanModel.SampleVelocity(_runner.Ocean.Grid, _snap.OceanVX, _snap.OceanVY, _snap.OceanVZ, lat, lon, out u, out v);

        /// <summary>De onde o vento vem (como se diz na meteorologia: vento norte = vem do norte).</summary>
        static string CompassFrom(float u, float v)
        {
            float ang = Mathf.Atan2(-v, -u) * Mathf.Rad2Deg;
            int k = Mathf.RoundToInt(((ang % 360f) + 360f) % 360f / 45f) % 8;
            return Loc.T("rumo_de." + k);
        }

        static string Compass(float u, float v)
        {
            float ang = Mathf.Atan2(v, u) * Mathf.Rad2Deg;
            int k = Mathf.RoundToInt(((ang % 360f) + 360f) % 360f / 45f) % 8;
            return Loc.T("rumo." + k);   // leste, nordeste, norte... (sentido anti-horário a partir do leste)
        }

        void UpdatePickMarker()
        {
            _pickMarker.gameObject.SetActive(_hasPick);
            if (_hasPick) _pickMarker.localPosition = GlobeRenderer.LatLonToLocal(_pickLat, _pickLon) * 1.01f;
        }
    }
}
