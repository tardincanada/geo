using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Monta a cena (globo, estrelas, Sol, painel, controles), avança o tempo e liga a entrada.
    /// Funciona em VR (OpenXR, Quest via Air Link / Link / Virtual Desktop) e no desktop.
    /// </summary>
    public partial class SimulationController : MonoBehaviour
    {
        // ---------- Inicialização automática: basta dar Play em qualquer cena ----------
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (FindFirstObjectByType<SimulationController>() != null) return;
            if (Environment.GetEnvironmentVariable("PLANETA_NO_BOOT") == "1") return;   // testes do editor que usam o modo Play sem o jogo
            new GameObject("Planeta").AddComponent<SimulationController>();
        }

        // ---------- Configuração ----------
        public float GlobeRadius = 0.35f;      // metros em VR
        public const int DefaultSpinupYears = 4;
        public int SpinupYears = DefaultSpinupYears;

        static readonly float[] Speeds = { 1f / 24f, 0.25f, 1f, 5f, 15f, 30f, 60f, 120f }; // dias simulados por segundo
        // textos: Resources/idiomas/ui_<idioma>.txt (Loc)
        static string SpeedName(int i) => Loc.T("velocidade." + i);
        static string LayerName(int i) => Loc.T("camada." + i);
        const int LayerCount = 22;
        static string MonthName(int m) => Loc.T("mes." + (m + 1));
        static readonly int[] MonthStart = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334 };

        enum Param { Obliquity, Co2, Solar, Eccentricity }
        static string ParamName(int i) => Loc.T("parametro." + i);

        // ---------- Estado ----------
        PlanetData _earth;
        SimulationRunner _runner;
        ClimateModel _model;      // parâmetros (a física roda na thread do _runner)
        Snapshot _snap;
        CurrentParticles _particles;
        bool _errorLogged;
        GlobeRenderer _globe;
        SurfaceImagery _imagery;
        int _monthMode = -2;          // camada "Terra vista do espaço": -2 segue a simulação, -1 animação, 0..11 mês fixo
        float _animMonth;
        Transform _globeT, _rig, _sun;
        Camera _cam;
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
            Loc.Init();   // idioma salvo (antes da simulação: a thread dela também escreve textos)
            _earth = PlanetData.LoadEarth();
            _runner = SimulationRunner.ForEarth(_earth, SpinupYears);
            // partidas prontas: primeiro as que vêm com o jogo, depois as já calculadas neste PC
            _runner.BakedDir = System.IO.Path.Combine(Application.streamingAssetsPath, "partida");
            _runner.CacheDir = System.IO.Path.Combine(Application.persistentDataPath, "equilibrio");
            _model = _runner.Climate;

            BuildRig();
            BuildGlobe();
            BuildStars();
            BuildSun();
            BuildPanel();
            BuildHandMarkers();
            BuildParticles();
            BuildRelief();

            // a Terra começa do cenário pronto (oceano e atmosfera equilibrados), se houver
            PrepareStartState(Scenario.Earth, null);
            _runner.Start();
            if (Environment.GetEnvironmentVariable("PLANETA_ATMOSPHERE") == "1") UseAtmosphere = true;
            // testes: PLANETA_CENARIO = invertida | polo:lat,lon[,S]
            var sc = Scenario.Parse(Environment.GetEnvironmentVariable("PLANETA_CENARIO"));
            if (sc != null) ApplyScenario(sc);
            // testes: PLANETA_NOMES=1 liga os nomes no globo
            if (Environment.GetEnvironmentVariable("PLANETA_NOMES") == "1") SetShowNames(true);
        }

        void OnDestroy() { Application.onBeforeRender -= ApplyHeadPose; _runner?.Dispose(); _coupler?.Dispose(); }

        /// <summary>
        /// Em VR a câmera segue a cabeça (posição e rotação do Quest, relativas ao Rig). Feito à mão, sem
        /// TrackedPoseDriver: no Unity 6 com OpenXR a câmera não é rastreada sozinha. Chamado no Update e de
        /// novo logo antes de desenhar (pose mais recente, menos atraso).
        /// </summary>
        void ApplyHeadPose()
        {
            if (!_vr || _cam == null) return;
            if (!AppInput.HeadPose(out var p, out var q)) return;
            _cam.transform.localPosition = p;
            _cam.transform.localRotation = q;
        }

        void BuildParticles()
        {
            var go = new GameObject("Partículas das correntes");
            go.transform.SetParent(_globeT, false);
            go.transform.localRotation = Quaternion.Inverse(_frameQ);   // as correntes estão no referencial do eixo (novo polo)
            _particles = go.AddComponent<CurrentParticles>();
            _particles.Init(_runner.Ocean.Grid, _runner.Ocean.Ocean, new Material(Shader.Find("Planeta/Additive")));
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
            _imagery = go.AddComponent<SurfaceImagery>();
            _globe.SetGrids(_runner.Climate.Grid, _runner.Ocean.Grid);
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

            bool wasVr = _vr;
            _vr = AppInput.XRActive;
            if (_vr && !wasVr)
            {
                _cam.orthographic = false; _cam.ResetProjectionMatrix(); _cam.ResetAspect(); _cam.ResetWorldToCameraMatrix();
                _cam.transform.localPosition = Vector3.zero; _cam.transform.localRotation = Quaternion.identity;
                Application.onBeforeRender -= ApplyHeadPose; Application.onBeforeRender += ApplyHeadPose;
                Debug.Log("[VR] modo VR ligado");
            }
            ApplyHeadPose();
            LimitFrameRate();
            if (_vr) _input.UpdateXR();
            if (_vr) HandleVR(); else HandleDesktop();

            var s = _runner.TakeSnapshot();
            if (s != null) { InjectAtmosphere(s); _snap = s; _particles.SetSnapshot(s); if (_runner.Ready) _history.Add(s); }
            UpdateAtmosphere();
            UpdateKoppen();
            UpdateExtraLayers(s);

            // atraso máximo de meio segundo da velocidade escolhida: no limite do processador o excesso é
            // descartado, e ao pausar o planeta para logo (antes seguia gastando até 30 dias de atraso)
            if (_paused) _runner.ClearTime();
            // partida salva com atmosfera: o tempo só anda depois que ela voltar (senão o clima andaria sem ela)
            else if (_runner.Ready && !(_atmLoad != null && UseAtmosphere)) _runner.AddTime(Speeds[_speedIndex] * Time.deltaTime * 86400.0, Speeds[_speedIndex] * 0.5 * 86400.0);
            _runner.UpdateRate();
            _effectiveSpeed = _paused ? 0f : _runner.MeasuredDaysPerSecond;

            UpdateVisuals();
            ThrottleFrame();
        }

        /// <summary>
        /// Quadros por segundo no modo tela. Sem limite o Unity desenha centenas de quadros por segundo à toa (um núcleo
        /// inteiro e a placa no máximo), esquentando o PC. Com a atmosfera ligada fica sem limite, porque ela avança um
        /// pouco a cada quadro; sem ela a simulação anda pelo relógio e não depende dos quadros. No VR quem manda é o
        /// óculos (o limite não vale lá), então fica como antes.
        /// </summary>
        void LimitFrameRate()
        {
            int fps = _vr || _coupler != null ? -1 : (!_runner.Ready || _paused ? 30 : 120);
            if (Application.targetFrameRate != fps) Application.targetFrameRate = fps;
        }

        readonly System.Diagnostics.Stopwatch _frameClock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>
        /// Garante o limite de quadros também no editor (modo Play), onde o targetFrameRate nem sempre segura o laço (o
        /// Unity diz que o ignora no editor; com vSync ligado ele também é ignorado). No PC do Guilherme, o aquecimento de um
        /// cenário no editor ocupava ~5 núcleos e passava de 85 °C, enquanto a mesma física sem desenhar nada (partida em
        /// lote) ocupou 1,6 núcleo e não passou de 80 °C. Dorme o que falta para o quadro durar 1/limite; quando o Unity já
        /// segura o ritmo, o quadro já dura isso e nada muda.
        /// </summary>
        void ThrottleFrame()
        {
            int fps = Application.targetFrameRate;
            if (fps > 0 && !_vr)
            {
                double left = 1000.0 / fps - _frameClock.Elapsed.TotalMilliseconds;
                if (left >= 1.0) System.Threading.Thread.Sleep((int)left);
            }
            _frameClock.Restart();
        }

        int ShadeMode
        {
            get
            {
                if (_lightOverride >= 0) return _lightOverride;
                if (_editMode) return 2;   // editando: luz total, para esculpir também no lado da noite
                return (!_paused && Speeds[_speedIndex] >= 1f) ? 1 : 0;
            }
        }

        Vector3 SunDirLocal()
        {
            double day = _snap != null ? _snap.Day : 0.0;
            double doy = day - Math.Floor(day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            _model.SunPosition(doy, out double dec, out _);
            float subLon;
            double omega = _runner.Ocean.OmegaRadS;
            if (omega >= 0)
            {
                double hourUtc = (doy - Math.Floor(doy)) * 24.0;
                subLon = (float)((12.0 - hourUtc) * 15.0);
            }
            else
            {
                // girando ao contrário o Sol anda para leste, e o dia solar fica mais curto (|Ω| + movimento na órbita)
                double solarRate = omega * 86400.0 - 2.0 * Math.PI / ClimateModel.DaysPerYear;   // rad por dia
                double ang = -(solarRate * day + Math.PI);
                subLon = (float)((ang - Math.Floor(ang / (2 * Math.PI)) * 2 * Math.PI) * 180.0 / Math.PI - 180.0);
            }
            // o Sol está no referencial do eixo; a malha do globo, na geografia
            return Quaternion.Inverse(_frameQ) * GlobeRenderer.LatLonToLocal((float)(dec * 180.0 / Math.PI), subLon);
        }

        void UpdateVisuals()
        {
            var sunLocal = SunDirLocal();
            _globe.SetLayer(_layer);
            if (Ready) _globe.UpdateFromSnapshot(_snap, _layer, ShadeMode, sunLocal);
            if (_layer == DataLayer.RealEarth) UpdateSurfaceImages();
            _globe.SetLighting(ShadeMode, sunLocal);
            _particles.gameObject.SetActive(Ready && _layer == DataLayer.Currents);

            // Sol visível na direção real; escondido quando o tempo corre rápido demais para o ciclo dia/noite
            var sunWorld = _globeT.TransformDirection(sunLocal).normalized;
            _sun.position = _globeT.position + sunWorld * 60f;
            _sun.gameObject.SetActive(ShadeMode == 0);

            if (_showGrid) { _grid.SetObliquity(_model.ObliquityDeg); _grid.transform.localRotation = Quaternion.Inverse(_frameQ); }
            PlacePanel();
            DrawPanel();
            UpdatePickMarker();
            UpdateReliefVisuals();
        }

        /// <summary>Posição no ano em meses (0 a 12) para as imagens da superfície.</summary>
        float SurfaceMonthPos()
        {
            if (_monthMode >= 0) return _monthMode + 0.5f;
            if (_monthMode == -1) return _animMonth;
            double day = _snap != null ? _snap.Day : 0.0;
            double doy = day - Math.Floor(day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            return (float)(doy / ClimateModel.DaysPerYear * 12.0);
        }

        void UpdateSurfaceImages()
        {
            if (_monthMode == -1) _animMonth = Mathf.Repeat(_animMonth + Time.deltaTime, 12f);   // um ano em 12 s
            float pos = SurfaceMonthPos();
            _imagery.EnsureLoading(Mathf.FloorToInt(pos));
            _imagery.Pick(pos, out var a, out var b, out float blend);
            _globe.SetSurfaceImages(a, b, blend);
        }

        string Title()
        {
            if (!Ready)
            {
                // mostra o progresso (equilíbrio do oceano e do clima: alguns minutos num planeta novo ou editado)
                string st = _runner.Status;
                return string.IsNullOrEmpty(st) ? Loc.T("titulo.preparando") : char.ToUpper(st[0]) + st.Substring(1) + "...";
            }
            double doy = _snap.Day - Math.Floor(_snap.Day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            int d = (int)doy, mo = 11;
            for (int i = 11; i >= 0; i--) if (d >= MonthStart[i]) { mo = i; break; }
            int dayOfMonth = d - MonthStart[mo] + 1;
            int year = (int)(_snap.Day / ClimateModel.DaysPerYear) + 1;
            string speed = _paused ? Loc.T("titulo.pausado") : SpeedName(_speedIndex);
            string sc = _scenario.Type == Scenario.Kind.Earth ? "" : _scenario.Type == Scenario.Kind.ReversedRotation ? Loc.T("cenario.invertida") + " · " :
                _scenario.Type == Scenario.Kind.Era ? _scenario.Name + " · " : Loc.T("titulo.novo_polo") + " · ";
            return $"{sc}{Loc.T("titulo.data", dayOfMonth, MonthName(mo), year)}   ·   {speed}";
        }

        // ---------- Parâmetros ----------

        float _adjustHeld; int _adjustFrame = -10;
        void AdjustParam(float axis, float dt) => AdjustParam(_param, axis, dt);

        void AdjustParam(Param param, float axis, float dt)
        {
            if (Mathf.Abs(axis) < 0.15f || !Ready) return;
            // segurando o stick/tecla/botão o ajuste acelera: 1x no começo, até 4x depois de ~1,5 s
            if (Time.frameCount - _adjustFrame > 1) _adjustHeld = 0f;
            if (_adjustFrame != Time.frameCount) _adjustHeld += dt;
            _adjustFrame = Time.frameCount;
            axis *= 1f + 3f * Mathf.Clamp01(_adjustHeld / 1.5f);
            switch (param)
            {
                case Param.Obliquity:
                    float old = _model.ObliquityDeg;
                    _model.ObliquityDeg = Mathf.Clamp(old + axis * 10f * dt, 0f, 90f);
                    // no monitor o eixo do globo inclina junto; no VR o globo fica parado (o eixo sempre em pé)
                    if (!_vr) _globeT.rotation = Quaternion.AngleAxis(-(_model.ObliquityDeg - old), Vector3.forward) * _globeT.rotation;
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
            RestoreEarthParams();
            if (_vr) ResetVrOrientation();
            else _globeT.rotation = _scenario.Rotated ? GlobeBaseRotation() : Quaternion.Euler(0f, _globeT.eulerAngles.y, -_model.ObliquityDeg);
            // com cenário pronto (e o relevo original), recomeçar é abrir o cenário pronto de novo: na hora
            if (!NoPresets && (_relief == null || !_relief.HasEdits) && System.IO.File.Exists(PresetPath(_scenario))) { ApplyScenario(_scenario); return; }
            _snap = null;
            _history.Clear();
            _runner.RequestReset();
        }

        void RestoreEarthParams()
        {
            float old = _model.ObliquityDeg;
            // valores do cenário: os da Terra de hoje, ou os da época numa era
            _model.ObliquityDeg = DefObliquity;
            if (!_vr) _globeT.rotation = Quaternion.AngleAxis(-(_model.ObliquityDeg - old), Vector3.forward) * _globeT.rotation;
            _model.Eccentricity = DefEccentricity;
            _model.SolarConstant = DefSolar;
            _model.Co2Ppm = DefCo2;
            if (_scenario.Era != null) _model.PerihelionLonDeg = _scenario.Era.PerihelionLonDeg;
        }

        void NextLayer() => _layer = (DataLayer)(((int)_layer + 1) % LayerCount);
        void CycleLight() => _lightOverride = _lightOverride >= 2 ? -1 : _lightOverride + 1;
        void NextParam(int dir) => _param = (Param)((((int)_param + dir) % 4 + 4) % 4);

        // ---------- VR ----------

        float _stickCooldown;

        void HandleVR()
        {
            if (_xrStartTime < 0f) _xrStartTime = Time.time;
            if (!_centered && Time.time - _xrStartTime > 0.5f && AppInput.HeadPose(out _, out _)) { Recenter(); ResetVrOrientation(); _centered = true; }

            var L = _input.Left; var R = _input.Right;
            _leftMarker.gameObject.SetActive(L.Valid);
            _rightMarker.gameObject.SetActive(R.Valid);
            if (L.Valid) { _leftMarker.localPosition = L.Position; _leftMarker.localRotation = L.Rotation; }
            if (R.Valid) { _rightMarker.localPosition = R.Position; _rightMarker.localRotation = R.Rotation; }

            VRPointer(R);
            if (_editMode) VREdit(L, R);
            else
            {
                if (R.PrimaryDown) NextLayer();
                if (R.SecondaryDown) _paused = !_paused;
                if (L.PrimaryDown) NextParam(1);
            }
            if (L.SecondaryDown) { Recenter(); ResetVrOrientation(); }   // Y: à frente e com o norte para cima
            if (L.StickClickDown && !_editMode) ResetEarth();
            if (R.StickClickDown) CycleLight();

            // velocidade: empurrar o stick direito para os lados (editando, o stick muda o pincel)
            _stickCooldown -= Time.deltaTime;
            if (_stickCooldown <= 0f && !_editMode)
            {
                if (R.Stick.x > 0.7f) { _speedIndex = Mathf.Min(_speedIndex + 1, Speeds.Length - 1); _stickCooldown = 0.35f; }
                else if (R.Stick.x < -0.7f) { _speedIndex = Mathf.Max(_speedIndex - 1, 0); _stickCooldown = 0.35f; }
            }
            if (!_editMode) AdjustParam(L.Stick.x, Time.deltaTime);
            // stick esquerdo para cima/baixo: sobe ou desce o painel (35 cm/s), em qualquer modo
            if (Mathf.Abs(L.Stick.y) > 0.3f) _panelYOffset = Mathf.Clamp(_panelYOffset + L.Stick.y * 0.35f * Time.deltaTime, -0.8f, 0.8f);

            // editando, o grip direito inverte a ferramenta: só o esquerdo segura o globo
            if (_editMode) R.Grip = false;
            HandleGrab(L, R);
        }

        void HandleGrab(AppInput.Hand L, AppInput.Hand R)
        {
            bool gl = L.Valid && L.Grip, gr = R.Valid && R.Grip;
            Vector3 lw = _rig.TransformPoint(L.Position), rw = _rig.TransformPoint(R.Position);
            Quaternion lq = _rig.rotation * L.Rotation, rq = _rig.rotation * R.Rotation;

            if (gl && gr)
            {
                StopSpin();
                float dist = Vector3.Distance(lw, rw);
                if (!(_grabL && _grabR)) { _twoHandStartDist = Mathf.Max(dist, 0.01f); _twoHandStartScale = _globeT.localScale.x; }
                float s = Mathf.Clamp(_twoHandStartScale * dist / _twoHandStartDist, 0.08f, 3f);
                _globeT.localScale = Vector3.one * s;
            }
            else if (gl)
            {
                if (_grabL) DragSurface(_prevPosL, lw); else StopSpin();   // segurar para o giro
            }
            else if (gr)
            {
                if (_grabR) DragSurface(_prevPosR, rw); else StopSpin();
            }
            else SpinFree();
            if (_centered) ApplyVrOrientation();   // segue a cabeça mesmo parado (inclinação sempre em direção a quem olha)
            _grabL = gl; _grabR = gr;
            _prevRotL = lq; _prevRotR = rq;
            _prevPosL = lw; _prevPosR = rw;
        }

        Vector3 _prevPosL, _prevPosR;

        /// <summary>
        /// Segurar e arrastar a superfície, sem rolar o globo: mão para os lados gira em volta do eixo do
        /// planeta; mão para cima/baixo inclina o eixo para a frente ou para trás (para ver os polos), até
        /// 85° da vertical. O norte nunca vira de lado. O giro é ampliado (DragGain) porque a mão anda pouco.
        /// </summary>
        void DragSurface(Vector3 from, Vector3 to)
        {
            var c = _globeT.position;
            var a = from - c; var b = to - c;
            if (a.sqrMagnitude < 1e-6f || b.sqrMagnitude < 1e-6f) return;
            float dt = Mathf.Max(Time.deltaTime, 1e-3f);

            // 1) girar em volta do eixo do planeta
            var pole = PoleWorld();
            float yaw = Vector3.SignedAngle(Vector3.ProjectOnPlane(a, pole), Vector3.ProjectOnPlane(b, pole), pole);
            if (float.IsNaN(yaw)) yaw = 0f;
            yaw *= DragGain;

            // 2) inclinar em volta do eixo horizontal de quem olha
            var tiltAxis = TiltAxis();
            float tilt = Vector3.SignedAngle(Vector3.ProjectOnPlane(a, tiltAxis), Vector3.ProjectOnPlane(b, tiltAxis), tiltAxis);
            if (float.IsNaN(tilt)) tilt = 0f;
            tilt *= DragGain;

            ApplySpin(yaw, tilt);
            if (_vrTilt >= MaxTiltDeg || _vrTilt <= -MaxTiltDeg) tilt = 0f;
            _spinYaw = Mathf.Lerp(_spinYaw, yaw / dt, 0.5f);
            _spinTilt = Mathf.Lerp(_spinTilt, tilt / dt, 0.5f);
        }

        const float DragGain = 5f;
        float _spinYaw, _spinTilt;   // giro livre depois de soltar (graus/s)
        void StopSpin() { _spinYaw = 0f; _spinTilt = 0f; }

        /// <summary>
        /// No VR o globo começa com o eixo do planeta em pé (norte para cima), qualquer que seja a inclinação:
        /// assim girar no eixo (mão para os lados) e inclinar (mão para cima/baixo) são sempre movimentos
        /// diferentes. A inclinação em relação à órbita continua na física e na luz do Sol.
        /// </summary>
        Quaternion VrBaseRotation() => _frameQ;
        const float MaxTiltDeg = 85f;

        Vector3 PoleWorld() => (_globeT.rotation * Quaternion.Inverse(_frameQ) * Vector3.up).normalized;

        /// <summary>Eixo horizontal perpendicular à linha cabeça-globo.</summary>
        Vector3 TiltAxis()
        {
            Vector3 head = _cam.transform.position;
            if (AppInput.HeadPose(out var hp, out _)) head = _rig.TransformPoint(hp);
            var f = _globeT.position - head; f.y = 0f;
            if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
            return Vector3.Cross(Vector3.up, f.normalized).normalized;
        }

        // Orientação do globo no VR = dois ângulos: giro no eixo do planeta e inclinação do eixo em direção a
        // quem olha. A inclinação é refeita a cada quadro na direção atual da cabeça, então o eixo nunca fica
        // "de lado" para o jogador (andar em volta não deita o globo) e girar e inclinar nunca viram o mesmo
        // movimento. A inclinação do eixo do planeta (menu) não mexe nisso.
        float _vrSpin, _vrTilt;

        void ApplySpin(float yawDeg, float tiltDeg)
        {
            _vrSpin = Mathf.Repeat(_vrSpin + yawDeg, 360f);
            _vrTilt = Mathf.Clamp(_vrTilt + tiltDeg, -MaxTiltDeg, MaxTiltDeg);
            ApplyVrOrientation();
        }

        void ApplyVrOrientation()
        {
            _globeT.rotation = Quaternion.AngleAxis(_vrTilt, TiltAxis()) * Quaternion.AngleAxis(_vrSpin, Vector3.up) * VrBaseRotation();
        }

        void ResetVrOrientation() { _vrSpin = 0f; _vrTilt = 0f; StopSpin(); ApplyVrOrientation(); }

        /// <summary>Depois de soltar o grip o globo continua girando e desacelera aos poucos (~1,5 s).</summary>
        void SpinFree()
        {
            if (Mathf.Abs(_spinYaw) < 2f && Mathf.Abs(_spinTilt) < 2f) { _spinYaw = _spinTilt = 0f; return; }
            ApplySpin(_spinYaw * Time.deltaTime, _spinTilt * Time.deltaTime);
            float k = Mathf.Exp(-Time.deltaTime / 0.6f);
            _spinYaw *= k; _spinTilt *= k;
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
        /// <summary>
        /// Vista paralela (ortográfica), como um telescópio olhando de muito longe: os raios de visão
        /// são paralelos, então metade exata do globo aparece, com os dois polos na borda quando
        /// o equador está de frente. Só no monitor: em VR cada olho precisa de perspectiva.
        /// </summary>
        bool _parallelView;
        const float ParallelCamDist = 40f;
        /// <summary>Fração da altura da câmera que sobra a cada clique da roda (0,87 = aproxima 13%).</summary>
        const float ZoomStep = 0.87f;

        /// <summary>Meia altura da área visível na distância do globo (igual nos dois modos, para o tamanho não pular).</summary>
        float ViewHalfHeight => _camDist * Mathf.Tan(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad);

        void HandleDesktop()
        {
            bool scrollUsed = DesktopEditKeys();
            bool rotating = DesktopPointer();
            if (AppInput.KeyDown(AppInput.K.Panel)) _panelVisible = !_panelVisible;
            if (AppInput.KeyDown(AppInput.K.Pause)) _paused = !_paused;
            if (AppInput.KeyDown(AppInput.K.Layer)) NextLayer();
            if (AppInput.KeyDown(AppInput.K.Faster)) _speedIndex = Mathf.Min(_speedIndex + 1, Speeds.Length - 1);
            if (AppInput.KeyDown(AppInput.K.Slower)) _speedIndex = Mathf.Max(_speedIndex - 1, 0);
            if (AppInput.KeyDown(AppInput.K.NextParam)) NextParam(1);
            if (AppInput.KeyDown(AppInput.K.PrevParam)) NextParam(-1);
            if (AppInput.KeyDown(AppInput.K.Reset)) ResetEarth();
            if (AppInput.KeyDown(AppInput.K.Light)) CycleLight();
            if (AppInput.KeyDown(AppInput.K.Parallel)) _parallelView = !_parallelView;
            AdjustParam(AppInput.AdjustAxis(), Time.deltaTime);

            var drag = _editMode ? AppInput.MouseDragRight() : rotating ? AppInput.MouseDrag() : Vector2.zero;
            // "pega" a superfície: o ponto sob o cursor segue o mouse, como num globo de verdade.
            // A câmera orbita no sentido oposto ao que a superfície deve andar na tela:
            // yaw maior leva a câmera para a esquerda (superfície anda para a direita);
            // pitch maior leva a câmera para cima (superfície anda para baixo).
            if (drag != Vector2.zero)
            {
                float r = _globeT.lossyScale.x;   // malha de raio 1
                float halfH = _parallelView ? ViewHalfHeight : Mathf.Max(_camDist - r, 0.01f) * Mathf.Tan(_cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                float degPerPx = 2f * halfH / Mathf.Max(Screen.height, 1) / r * Mathf.Rad2Deg;
                float cosLat = Mathf.Max(Mathf.Cos(_camPitch * Mathf.Deg2Rad), 0.25f);
                _camYaw += drag.x * degPerPx / cosLat;
                _camPitch = Mathf.Clamp(_camPitch - drag.y * degPerPx, -85f, 85f);
            }
            // zoom proporcional à altura sobre a superfície: cada clique da roda aproxima ~13%
            if (!scrollUsed)
            {
                float sc = AppInput.MouseScroll();
                if (sc != 0f)
                {
                    float r = _globeT.lossyScale.x;
                    float alt = Mathf.Max(_camDist - r, 0.01f) * Mathf.Pow(ZoomStep, sc);
                    _camDist = Mathf.Clamp(r + alt, 0.5f, 5f);
                }
            }

            // a câmera gira em volta do eixo do próprio planeta (inclinado pela obliquidade), com o norte
            // para cima na tela: arrastar para os lados gira em volta dos polos de verdade
            var rot = _globeT.rotation * Quaternion.Inverse(_frameQ) * Quaternion.Euler(_camPitch, _camYaw, 0f);
            _cam.transform.position = _globeT.position + rot * (Vector3.back * (_parallelView ? ParallelCamDist : _camDist));
            // desloca a imagem (não a câmera) para o globo ficar no meio da parte da tela livre do painel;
            // mover a câmera de lado deixaria o globo achatado pela perspectiva
            Matrix4x4 proj;
            _cam.orthographic = _parallelView;
            if (_parallelView)
            {
                float hh = ViewHalfHeight;
                _cam.orthographicSize = hh;
                proj = Matrix4x4.Ortho(-hh * _cam.aspect, hh * _cam.aspect, -hh, hh, _cam.nearClipPlane, _cam.farClipPlane);
            }
            else proj = Matrix4x4.Perspective(_cam.fieldOfView, _cam.aspect, _cam.nearClipPlane, _cam.farClipPlane);
            proj.SetRow(0, proj.GetRow(0) - _panelScreenFraction * proj.GetRow(3));
            _cam.projectionMatrix = proj;
            _cam.transform.rotation = rot;
        }
    }
}
