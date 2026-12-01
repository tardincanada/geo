using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Monta a cena (globo, estrelas, Sol, painel, controles), avança o tempo e liga a entrada.
    /// Funciona em VR (OpenXR, Quest via Air Link / Link / Virtual Desktop) e no desktop.
    /// </summary>
    public class SimulationController : MonoBehaviour
    {
        // ---------- Inicialização automática: basta dar Play em qualquer cena ----------
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (FindFirstObjectByType<SimulationController>() != null) return;
            new GameObject("Planeta").AddComponent<SimulationController>();
        }

        // ---------- Configuração ----------
        public float GlobeRadius = 0.35f;      // metros em VR
        public int SpinupYears = 4;

        static readonly float[] Speeds = { 1f / 24f, 0.25f, 1f, 5f, 15f, 30f, 60f, 120f }; // dias simulados por segundo
        static readonly string[] SpeedNames = { "1 hora/s", "6 horas/s", "1 dia/s", "5 dias/s", "15 dias/s", "1 mês/s", "2 meses/s", "4 meses/s" };
        static readonly string[] LayerNames = { "Natural", "Temperatura agora", "Temperatura média do ano", "Insolação (média do dia)", "Albedo", "Correntes do oceano", "Profundidade da termoclina" };
        const int LayerCount = 7;
        static readonly string[] MonthNames = { "jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez" };
        static readonly int[] MonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334 };
        static readonly string[] ShadeNames = { "dia e noite", "média do dia", "luz total" };

        enum Param { Obliquity, Co2, Solar, Eccentricity }
        static readonly string[] ParamNames = { "Inclinação do eixo", "CO2", "Constante solar", "Excentricidade" };

        // ---------- Estado ----------
        PlanetData _earth;
        SimulationRunner _runner;
        ClimateModel _model;      // parâmetros (a física roda na thread do _runner)
        Snapshot _snap;
        CurrentParticles _particles;
        bool _errorLogged;
        GlobeRenderer _globe;
        Transform _globeT, _rig, _sun, _hudT;
        Camera _cam;
        TextMesh _hudTitle, _hudBody;
        Transform _leftMarker, _rightMarker;
        readonly AppInput _input = new AppInput();

        int _speedIndex = 4;
        bool _paused;
        DataLayer _layer = DataLayer.Natural;
        int _lightOverride = -1;      // -1 automático, 0..2 fixo
        Param _param = Param.Obliquity;
        float _effectiveSpeed;
        bool _vr, _centered;
        float _xrStartTime = -1f;

        // pegar o globo
        bool _grabL, _grabR;
        Quaternion _prevRotL, _prevRotR;
        float _twoHandStartDist, _twoHandStartScale;

        void Awake()
        {
            Application.targetFrameRate = -1;
            _earth = PlanetData.LoadEarth();
            var spin = Resources.Load<TextAsset>("earth_ocean_spinup");
            _runner = new SimulationRunner(_earth, spin != null ? spin.bytes : null, SpinupYears);
            _runner.Ocean.SetObservedWind(NoaaField.Load("noaa_taux"), NoaaField.Load("noaa_tauy"));
            _model = _runner.Climate;

            BuildRig();
            BuildGlobe();
            BuildStars();
            BuildSun();
            BuildHud();
            BuildHandMarkers();
            BuildParticles();

            _runner.Start();
        }

        void OnDestroy() { _runner?.Dispose(); }

        void BuildParticles()
        {
            var go = new GameObject("Partículas das correntes");
            go.transform.SetParent(_globeT, false);
            _particles = go.AddComponent<CurrentParticles>();
            _particles.Init(_runner.Ocean.Ocean, new Material(Shader.Find("Planeta/Unlit")));
            go.SetActive(false);
        }

        // ---------- Construção da cena ----------

        void BuildRig()
        {
            _rig = new GameObject("Rig").transform;
            _cam = Camera.main;
            if (_cam == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                _cam = go.AddComponent<Camera>();
                go.AddComponent<AudioListener>();
            }
            _cam.transform.SetParent(_rig, false);
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = Color.black;
            _cam.nearClipPlane = 0.02f;
            _cam.farClipPlane = 300f;
            RenderSettings.skybox = null;
            RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f);
        }

        void BuildGlobe()
        {
            var go = new GameObject("Globo");
            _globeT = go.transform;
            _globe = go.AddComponent<GlobeRenderer>();
            _globe.Build(_earth);
            _globeT.localScale = Vector3.one * GlobeRadius;
            // posição inicial; em VR é recentralizada à frente da cabeça
            _globeT.position = new Vector3(0f, 1.2f, 0.8f);
            // inclina o eixo para mostrar a inclinação real em relação ao plano da órbita
            _globeT.rotation = Quaternion.Euler(0f, 0f, -_model.ObliquityDeg);
        }

        void BuildStars()
        {
            var rnd = new System.Random(7);
            int n = 2500;
            var v = new Vector3[n];
            var col = new Color[n];
            var idx = new int[n];
            for (int i = 0; i < n; i++)
            {
                double z = rnd.NextDouble() * 2 - 1, a = rnd.NextDouble() * Math.PI * 2;
                double s = Math.Sqrt(1 - z * z);
                v[i] = new Vector3((float)(s * Math.Cos(a)), (float)z, (float)(s * Math.Sin(a))) * 150f;
                float b = (float)Math.Pow(rnd.NextDouble(), 3) * 0.8f + 0.2f;
                col[i] = new Color(b, b, b * (0.9f + 0.2f * (float)rnd.NextDouble()), 1f);
                idx[i] = i;
            }
            var m = new Mesh { name = "Estrelas", vertices = v, colors = col };
            m.SetIndices(idx, MeshTopology.Points, 0);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 400f);
            var go = new GameObject("Estrelas");
            go.transform.SetParent(_rig, false);
            go.AddComponent<MeshFilter>().sharedMesh = m;
            go.AddComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Planeta/Unlit"));
        }

        void BuildSun()
        {
            var go = new GameObject("Sol");
            _sun = go.transform;
            go.AddComponent<MeshFilter>().sharedMesh = ColoredSphere(new Color(1f, 0.92f, 0.6f));
            var mat = new Material(Shader.Find("Planeta/Unlit"));
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            _sun.localScale = Vector3.one * 2.5f;
        }

        static Mesh ColoredSphere(Color c)
        {
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var m = Instantiate(tmp.GetComponent<MeshFilter>().sharedMesh);
            Destroy(tmp);
            var cols = new Color[m.vertexCount];
            for (int i = 0; i < cols.Length; i++) cols[i] = c;
            m.colors = cols;
            return m;
        }

        void BuildHud()
        {
            Font font = null;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (font == null) try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { }

            _hudT = new GameObject("Painel").transform;
            _hudTitle = MakeText(font, _hudT, new Vector3(0f, 0.075f, 0f), 0.0048f, new Color(1f, 0.95f, 0.8f));
            _hudBody = MakeText(font, _hudT, Vector3.zero, 0.0033f, new Color(0.85f, 0.9f, 1f));
        }

        static TextMesh MakeText(Font font, Transform parent, Vector3 localPos, float size, Color color)
        {
            var go = new GameObject("Texto");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var tm = go.AddComponent<TextMesh>();
            tm.font = font;
            tm.fontSize = 48;
            tm.characterSize = size;
            tm.anchor = TextAnchor.UpperCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = color;
            tm.richText = false;
            if (font != null) go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            return tm;
        }

        void BuildHandMarkers()
        {
            var mat = new Material(Shader.Find("Planeta/Unlit"));
            _leftMarker = MakeMarker("Mão esquerda", new Color(0.4f, 0.8f, 1f), mat);
            _rightMarker = MakeMarker("Mão direita", new Color(1f, 0.7f, 0.3f), mat);
        }

        Transform MakeMarker(string name, Color c, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_rig, false);
            go.AddComponent<MeshFilter>().sharedMesh = ColoredSphere(c);
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.transform.localScale = Vector3.one * 0.03f;
            go.SetActive(false);
            return go.transform;
        }

        // ---------- Simulação ----------

        bool Ready => _runner.Ready && _snap != null;

        void Update()
        {
            // Se os scripts forem recompilados com o Play ligado (ex.: depois de um git pull),
            // o Unity recarrega o código e o estado da simulação se perde. Paramos em vez de gerar erros.
            if (_runner == null || _globe == null || _globeT == null)
            {
                Debug.LogWarning("Planeta: os scripts foram recarregados durante o Play. Pare o Play e aperte de novo.");
                enabled = false;
                return;
            }
            if (_runner.Error != null && !_errorLogged) { Debug.LogException(_runner.Error); _errorLogged = true; }

            _vr = AppInput.XRActive;
            if (_vr) _input.UpdateXR();
            if (_vr) HandleVR(); else HandleDesktop();

            var s = _runner.TakeSnapshot();
            if (s != null) { _snap = s; _particles.SetSnapshot(s); }

            if (_runner.Ready && !_paused) _runner.AddTime(Speeds[_speedIndex] * Time.deltaTime * 86400.0);
            _runner.UpdateRate();
            _effectiveSpeed = _paused ? 0f : _runner.MeasuredDaysPerSecond;

            UpdateVisuals();
        }

        int ShadeMode
        {
            get
            {
                if (_lightOverride >= 0) return _lightOverride;
                return (!_paused && Speeds[_speedIndex] >= 1f) ? 1 : 0;
            }
        }

        Vector3 SunDirLocal()
        {
            double day = _snap != null ? _snap.Day : 0.0;
            double doy = day - Math.Floor(day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            _model.SunPosition(doy, out double dec, out _);
            double hourUtc = (doy - Math.Floor(doy)) * 24.0;
            float subLon = (float)((12.0 - hourUtc) * 15.0);
            return GlobeRenderer.LatLonToLocal((float)(dec * 180.0 / Math.PI), subLon);
        }

        void UpdateVisuals()
        {
            var sunLocal = SunDirLocal();
            if (Ready) _globe.UpdateFromSnapshot(_snap, _layer, ShadeMode, sunLocal);
            _globe.SetLighting(ShadeMode, sunLocal);
            _particles.gameObject.SetActive(Ready && _layer == DataLayer.Currents);

            // Sol visível na direção real; escondido quando o tempo corre rápido demais para o ciclo dia/noite
            var sunWorld = _globeT.TransformDirection(sunLocal).normalized;
            _sun.position = _globeT.position + sunWorld * 60f;
            _sun.gameObject.SetActive(ShadeMode == 0);

            // painel abaixo do globo, virado para a câmera
            var camPos = _cam.transform.position;
            float r = _globeT.lossyScale.x;
            _hudT.position = _globeT.position + Vector3.down * (r * 1.12f + 0.02f);
            var look = _hudT.position - camPos; look.y = 0f;
            if (look.sqrMagnitude > 1e-4f) _hudT.rotation = Quaternion.LookRotation(look.normalized, Vector3.up);
            float dist = Mathf.Max(0.3f, (camPos - _hudT.position).magnitude);
            _hudT.localScale = Vector3.one * Mathf.Clamp(dist / 0.9f, 0.6f, 3f);

            // no desktop o painel 3D some e o texto vai para a tela (OnGUI), em tamanho legível
            _hudT.gameObject.SetActive(_vr);
            if (_vr)
            {
                _hudTitle.text = Title();
                _hudBody.text = Body();
            }
        }

        GUIStyle _guiTitle, _guiBody, _guiBox;
        Texture2D _guiBg;

        /// <summary>Painel de texto na tela do desktop; a fonte acompanha a altura da janela.</summary>
        void OnGUI()
        {
            if (_vr || _runner == null) return;
            if (_guiBg == null)
            {
                _guiBg = new Texture2D(1, 1);
                _guiBg.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.08f, 0.72f));
                _guiBg.Apply();
            }
            int fs = Mathf.Clamp(Screen.height / 42, 14, 40);
            if (_guiBody == null || _guiBody.fontSize != fs)
            {
                _guiBox = new GUIStyle { normal = { background = _guiBg } };
                _guiTitle = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(fs * 1.35f), fontStyle = FontStyle.Bold, wordWrap = true };
                _guiTitle.normal.textColor = new Color(1f, 0.95f, 0.8f);
                _guiBody = new GUIStyle(GUI.skin.label) { fontSize = fs, wordWrap = true };
                _guiBody.normal.textColor = new Color(0.88f, 0.92f, 1f);
            }
            string title = Title(), body = Body().Replace("   ·   ", "\n");
            float pad = fs * 0.6f;
            float w = Mathf.Min(Screen.width - 2 * pad, fs * 34f);
            float hT = _guiTitle.CalcHeight(new GUIContent(title), w - 2 * pad);
            float hB = _guiBody.CalcHeight(new GUIContent(body), w - 2 * pad);
            var box = new Rect(pad, pad, w, hT + hB + 3 * pad);
            GUI.Box(box, GUIContent.none, _guiBox);
            GUI.Label(new Rect(box.x + pad, box.y + pad, w - 2 * pad, hT), title, _guiTitle);
            GUI.Label(new Rect(box.x + pad, box.y + 2 * pad + hT, w - 2 * pad, hB), body, _guiBody);
        }

        string Title()
        {
            if (!Ready) return "Equilibrando o clima da Terra...";
            double doy = _snap.Day - Math.Floor(_snap.Day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            int d = (int)doy, mo = 11;
            for (int i = 11; i >= 0; i--) if (d >= MonthStart[i]) { mo = i; break; }
            int dayOfMonth = d - MonthStart[mo] + 1;
            int year = (int)(_snap.Day / ClimateModel.DaysPerYear) + 1;
            string speed = _paused ? "pausado" : SpeedNames[_speedIndex];
            return $"{dayOfMonth} {MonthNames[mo]}, ano {year}   ·   {speed}";
        }

        string Body()
        {
            if (!Ready) return string.IsNullOrEmpty(_runner.Status) ? "iniciando" : _runner.Status;
            string legend = _layer switch
            {
                DataLayer.Temperature => "roxo -40 °C · branco 0 °C · vermelho +40 °C",
                DataLayer.AnnualTemperature => _snap.HasAnnualMean ? "média do último ano completo · -40 a +40 °C" : "aguardando o primeiro ano completo",
                DataLayer.Currents => _runner.Ocean.UsingObservedWind ? "parado azul · 0,4 m/s branco · vento NOAA/NCEP" : "parado azul · 0,4 m/s branco · vento aproximado",
                DataLayer.Thermocline => "azul rasa (água fria sobe) · vermelho funda (água quente acumulada)",
                DataLayer.Insolation => "escuro 0 · amarelo 550 W/m²",
                DataLayer.Albedo => "preto 0 · branco 0,8",
                _ => "relevo, mares, neve e gelo",
            };
            float gm = _snap.GlobalMeanT;
            float iceN = _snap.FrozenN * 100f, iceS = _snap.FrozenS * 100f;
            string Mark(Param p) => _param == p ? "> " : "  ";
            string ctrl = _vr
                ? "A camada · B pausa · X parâmetro · stick esq ajusta · stick dir velocidade · grip gira · Y centraliza · clique stick esq reinicia"
                : "L camada · espaço pausa · +/- velocidade · Tab parâmetro · setas ajustam · F luz · R reinicia · arraste gira";
            string slowNote = (!_paused && _effectiveSpeed < Speeds[_speedIndex] * 0.7f) ? "  (limitado pelo processador)" : "";
            return
                $"Camada: {LayerNames[(int)_layer]}  ({legend})\n" +
                $"Luz: {ShadeNames[ShadeMode]}{slowNote}\n" +
                $"Média global {gm:0.0} °C   ·   neve/gelo N {iceN:0}%  S {iceS:0}%\n" +
                $"{Mark(Param.Obliquity)}{ParamNames[0]}: {_model.ObliquityDeg:0.0}°   " +
                $"{Mark(Param.Co2)}{ParamNames[1]}: {_model.Co2Ppm:0} ppm\n" +
                $"{Mark(Param.Solar)}{ParamNames[2]}: {_model.SolarConstant:0} W/m²   " +
                $"{Mark(Param.Eccentricity)}{ParamNames[3]}: {_model.Eccentricity:0.000}\n" +
                ctrl;
        }

        // ---------- Parâmetros ----------

        void AdjustParam(float axis, float dt)
        {
            if (Mathf.Abs(axis) < 0.15f || !Ready) return;
            switch (_param)
            {
                case Param.Obliquity:
                    float old = _model.ObliquityDeg;
                    _model.ObliquityDeg = Mathf.Clamp(old + axis * 10f * dt, 0f, 90f);
                    // gira o eixo do globo junto com a inclinação
                    _globeT.rotation = Quaternion.AngleAxis(-(_model.ObliquityDeg - old), Vector3.forward) * _globeT.rotation;
                    break;
                case Param.Co2:
                    _model.Co2Ppm = Mathf.Clamp(_model.Co2Ppm * Mathf.Pow(2f, axis * dt), 50f, 20000f);
                    break;
                case Param.Solar:
                    _model.SolarConstant = Mathf.Clamp(_model.SolarConstant + axis * 60f * dt, 800f, 2000f);
                    break;
                case Param.Eccentricity:
                    _model.Eccentricity = Mathf.Clamp(_model.Eccentricity + axis * 0.05f * dt, 0f, 0.5f);
                    break;
            }
        }

        void ResetEarth()
        {
            if (!Ready) return;
            _model.ObliquityDeg = 23.44f;
            _model.Eccentricity = 0.0167f;
            _model.SolarConstant = 1361f;
            _model.Co2Ppm = 420f;
            _globeT.rotation = Quaternion.Euler(0f, _globeT.eulerAngles.y, -_model.ObliquityDeg);
            _snap = null;
            _runner.RequestReset();
        }

        void NextLayer() => _layer = (DataLayer)(((int)_layer + 1) % LayerCount);
        void CycleLight() => _lightOverride = _lightOverride >= 2 ? -1 : _lightOverride + 1;
        void NextParam(int dir) => _param = (Param)((((int)_param + dir) % 4 + 4) % 4);

        // ---------- VR ----------

        float _stickCooldown;

        void HandleVR()
        {
            if (_xrStartTime < 0f) _xrStartTime = Time.time;
            if (!_centered && Time.time - _xrStartTime > 0.5f && AppInput.HeadPose(out _, out _)) { Recenter(); _centered = true; }

            var L = _input.Left; var R = _input.Right;
            _leftMarker.gameObject.SetActive(L.Valid);
            _rightMarker.gameObject.SetActive(R.Valid);
            if (L.Valid) { _leftMarker.localPosition = L.Position; _leftMarker.localRotation = L.Rotation; }
            if (R.Valid) { _rightMarker.localPosition = R.Position; _rightMarker.localRotation = R.Rotation; }

            if (R.PrimaryDown) NextLayer();
            if (R.SecondaryDown) _paused = !_paused;
            if (L.PrimaryDown) NextParam(1);
            if (L.SecondaryDown) Recenter();
            if (L.StickClickDown) ResetEarth();
            if (R.StickClickDown) CycleLight();

            // velocidade: empurrar o stick direito para os lados
            _stickCooldown -= Time.deltaTime;
            if (_stickCooldown <= 0f)
            {
                if (R.Stick.x > 0.7f) { _speedIndex = Mathf.Min(_speedIndex + 1, Speeds.Length - 1); _stickCooldown = 0.35f; }
                else if (R.Stick.x < -0.7f) { _speedIndex = Mathf.Max(_speedIndex - 1, 0); _stickCooldown = 0.35f; }
            }
            AdjustParam(L.Stick.x, Time.deltaTime);

            HandleGrab(L, R);
        }

        void HandleGrab(AppInput.Hand L, AppInput.Hand R)
        {
            bool gl = L.Valid && L.Grip, gr = R.Valid && R.Grip;
            Vector3 lw = _rig.TransformPoint(L.Position), rw = _rig.TransformPoint(R.Position);
            Quaternion lq = _rig.rotation * L.Rotation, rq = _rig.rotation * R.Rotation;

            if (gl && gr)
            {
                float dist = Vector3.Distance(lw, rw);
                if (!(_grabL && _grabR)) { _twoHandStartDist = Mathf.Max(dist, 0.01f); _twoHandStartScale = _globeT.localScale.x; }
                float s = Mathf.Clamp(_twoHandStartScale * dist / _twoHandStartDist, 0.08f, 3f);
                _globeT.localScale = Vector3.one * s;
            }
            else if (gl)
            {
                if (_grabL) _globeT.rotation = (lq * Quaternion.Inverse(_prevRotL)) * _globeT.rotation;
            }
            else if (gr)
            {
                if (_grabR) _globeT.rotation = (rq * Quaternion.Inverse(_prevRotR)) * _globeT.rotation;
            }
            _grabL = gl; _grabR = gr;
            _prevRotL = lq; _prevRotR = rq;
        }

        void Recenter()
        {
            if (!AppInput.HeadPose(out var p, out var q)) return;
            var headW = _rig.TransformPoint(p);
            var fwd = _rig.rotation * q * Vector3.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _globeT.position = headW + fwd * 0.85f + Vector3.down * 0.1f;
        }

        // ---------- Desktop ----------

        float _camDist = 1.3f;
        float _camYaw, _camPitch = 10f;

        void HandleDesktop()
        {
            if (AppInput.KeyDown(AppInput.K.Pause)) _paused = !_paused;
            if (AppInput.KeyDown(AppInput.K.Layer)) NextLayer();
            if (AppInput.KeyDown(AppInput.K.Faster)) _speedIndex = Mathf.Min(_speedIndex + 1, Speeds.Length - 1);
            if (AppInput.KeyDown(AppInput.K.Slower)) _speedIndex = Mathf.Max(_speedIndex - 1, 0);
            if (AppInput.KeyDown(AppInput.K.NextParam)) NextParam(1);
            if (AppInput.KeyDown(AppInput.K.PrevParam)) NextParam(-1);
            if (AppInput.KeyDown(AppInput.K.Reset)) ResetEarth();
            if (AppInput.KeyDown(AppInput.K.Light)) CycleLight();
            AdjustParam(AppInput.AdjustAxis(), Time.deltaTime);

            var drag = AppInput.MouseDrag();
            _camYaw += drag.x * 0.25f;
            _camPitch = Mathf.Clamp(_camPitch - drag.y * 0.25f, -85f, 85f);
            _camDist = Mathf.Clamp(_camDist * Mathf.Pow(0.9f, AppInput.MouseScroll()), 0.5f, 5f);

            var rot = Quaternion.Euler(_camPitch, _camYaw, 0f);
            _cam.transform.position = _globeT.position + rot * (Vector3.back * _camDist);
            _cam.transform.rotation = rot;
        }
    }
}
