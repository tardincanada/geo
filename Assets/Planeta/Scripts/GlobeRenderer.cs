using UnityEngine;
using UnityEngine.Rendering;

namespace Planeta
{
    public enum DataLayer { Natural = 0, Temperature = 1, AnnualTemperature = 2, Insolation = 3, Albedo = 4, Currents = 5, Thermocline = 6, Salinity = 7, Density = 8,
        SeaTemperature = 9, AirTemperature = 10, RelativeHumidity = 11, ColumnWater = 12,
        KoppenObserved = 13, RealEarth = 14, KoppenModel = 15, KoppenChange = 16,
        WindSpeed = 17, AnnualRange = 18, SeaLevelPressure = 19, AnnualPrecip = 20, RecentPrecip = 21 }

    /// <summary>Malha do globo com relevo exagerado, textura do relevo e textura da simulação.</summary>
    public partial class GlobeRenderer : MonoBehaviour
    {
        public float ReliefExaggeration = 30f;
        public const float EarthRadiusM = 6371000f;

        const float MinRedrawSeconds = 1f / 30f;
        float _lastRedraw = float.NegativeInfinity;
        const int TexW = 360, TexH = 180;   // textura lat-lon que o shader lê; cada texel aponta para uma célula
        Material _mat;
        int[] _texClimate, _texOcean, _texV;   // por texel: célula do clima, célula do oceano, 4 vértices do oceano
        int[] _texCV; float[] _texCW;          // por texel: 4 vértices do clima e pesos (neve e gelo interpolados, sem a malha)
        CubeGrid _climateGrid;
        float[] _vSnow, _vMelt;
        int[] _texClimateGeo;                  // por texel: célula do clima na geografia de sempre (sem girar o eixo), para comparar com a Terra
        float[] _texW;                         // 4 pesos por texel
        double _lastDay = -1; DataLayer _lastLayer; bool _lastAnnual;
        Texture2D _baseTex;
        Texture2D _simTex;
        Color[] _simPixels;
        MeshFilter _mf;

        public void Build(PlanetData data)
        {
            _mf = gameObject.AddComponent<MeshFilter>();
            var mr = gameObject.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var shader = Shader.Find("Planeta/Globe");
            _mat = new Material(shader);
            mr.sharedMaterial = _mat;

            _mf.sharedMesh = BuildMesh(data);
            _baseTex = LoadHighResTexture() ?? BuildBaseTexture(data);
            _mat.SetTexture("_BaseTex", _baseTex);

            _simTex = new Texture2D(TexW, TexH, TextureFormat.RGBAFloat, false, true);
            _simTex.wrapModeU = TextureWrapMode.Repeat;
            _simTex.wrapModeV = TextureWrapMode.Clamp;
            _simTex.filterMode = FilterMode.Bilinear;
            _simPixels = new Color[TexW * TexH];
            _mat.SetTexture("_SimTex", _simTex);
        }

        // ---------- Malha ----------

        Mesh BuildMesh(PlanetData d)
        {
            const float step = 0.5f;
            int nLon = 720, nLat = 360;
            var verts = new Vector3[(nLon + 1) * (nLat + 1)];
            var uvs = new Vector2[verts.Length];
            int k = 0;
            for (int j = 0; j <= nLat; j++)
            {
                float lat = -90f + j * step;       // de sul para norte
                for (int i = 0; i <= nLon; i++, k++)
                {
                    float lon = -180f + i * step;
                    float h = SurfaceBilinear(d, lat, lon);
                    float r = 1f + ReliefExaggeration * h / EarthRadiusM;
                    verts[k] = LatLonToLocal(lat, lon) * r;
                    uvs[k] = new Vector2(i / (float)nLon, j / (float)nLat);
                }
            }
            var tris = new int[nLon * nLat * 6];
            int t = 0;
            for (int j = 0; j < nLat; j++)
            for (int i = 0; i < nLon; i++)
            {
                int a = j * (nLon + 1) + i, b = a + 1, c = a + nLon + 1, e = c + 1;
                tris[t++] = a; tris[t++] = c; tris[t++] = b;
                tris[t++] = b; tris[t++] = c; tris[t++] = e;
            }
            var m = new Mesh { name = "Globo" };
            m.indexFormat = IndexFormat.UInt32;
            m.vertices = verts;
            m.uv = uvs;
            m.triangles = tris;
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>Altura da superfície interpolada entre os centros das células de 1°.</summary>
        static float SurfaceBilinear(PlanetData d, float lat, float lon)
        {
            float fr = 89.5f - lat, fc = lon + 179.5f;
            int r0 = Mathf.FloorToInt(fr), c0 = Mathf.FloorToInt(fc);
            float tr = fr - r0, tc = fc - c0;
            float a = d.Surface(d.Index(r0, c0)), b = d.Surface(d.Index(r0, c0 + 1));
            float c = d.Surface(d.Index(r0 + 1, c0)), e = d.Surface(d.Index(r0 + 1, c0 + 1));
            return Mathf.Lerp(Mathf.Lerp(a, b, tc), Mathf.Lerp(c, e, tc), tr);
        }

        /// <summary>
        /// Textura de 5400x2700 (cerca de 7 km por pixel): cores de relevo e batimetria (ETOPO1)
        /// e, no canal alfa, a máscara terra/mar de alta resolução (GSHHS).
        /// </summary>
        static Texture2D LoadHighResTexture()
        {
            var colorAsset = Resources.Load<TextAsset>("earth_color");
            var maskAsset = Resources.Load<TextAsset>("earth_mask");
            if (colorAsset == null || maskAsset == null) return null;

            var color = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var mask = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!color.LoadImage(colorAsset.bytes) || !mask.LoadImage(maskAsset.bytes)) return null;
            if (color.width != mask.width || color.height != mask.height) return null;

            int w = color.width, h = color.height;
            var cp = color.GetPixels32();
            var mp = mask.GetPixels32();
            for (int i = 0; i < cp.Length; i++) cp[i].a = mp[i].r;   // 255 = terra
            _hiResPixels = cp; _hiResW = w; _hiResH = h;   // para as cores do relevo editado combinarem com a imagem (AttachRelief)
            Destroy(mask);
            Destroy(color);

            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true);
            tex.SetPixels32(cp);
            tex.wrapModeU = TextureWrapMode.Repeat;
            tex.wrapModeV = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 8;
            tex.Apply(true, true);
            return tex;
        }

        /// <summary>Latitude/longitude (graus) para um ponto na esfera unitária (Y = polo norte).</summary>
        public static Vector3 LatLonToLocal(float latDeg, float lonDeg)
        {
            float la = latDeg * Mathf.Deg2Rad, lo = lonDeg * Mathf.Deg2Rad;
            // longitude 0 aponta para -Z (de frente para quem olha do lado padrão), leste para +X
            return new Vector3(Mathf.Cos(la) * Mathf.Sin(lo), Mathf.Sin(la), -Mathf.Cos(la) * Mathf.Cos(lo));
        }

        // ---------- Textura do relevo ----------

        static Texture2D BuildBaseTexture(PlanetData d)
        {
            int w = d.Width, h = d.Height;
            var px = new Color[w * h];
            for (int row = 0; row < h; row++)
            for (int col = 0; col < w; col++)
            {
                int i = d.Index(row, col);
                float bed = d.Bed[i];
                Color c;
                if (d.Ice[i] > 100f) c = new Color(0.90f, 0.93f, 0.97f);
                else if (bed < 0f)
                {
                    float depth = Mathf.Clamp01(-bed / 6000f);
                    c = Color.Lerp(new Color(0.16f, 0.42f, 0.62f), new Color(0.02f, 0.08f, 0.24f), Mathf.Sqrt(depth));
                }
                else
                {
                    float e = bed;
                    if (e < 300f) c = Color.Lerp(new Color(0.24f, 0.42f, 0.20f), new Color(0.40f, 0.50f, 0.26f), e / 300f);
                    else if (e < 1500f) c = Color.Lerp(new Color(0.40f, 0.50f, 0.26f), new Color(0.58f, 0.48f, 0.32f), (e - 300f) / 1200f);
                    else c = Color.Lerp(new Color(0.58f, 0.48f, 0.32f), new Color(0.75f, 0.72f, 0.68f), Mathf.Clamp01((e - 1500f) / 3000f));

                    // sombreamento do relevo (luz vinda do noroeste)
                    float eW = Mathf.Max(0f, d.Bed[d.Index(row, col - 1)]);
                    float eE = Mathf.Max(0f, d.Bed[d.Index(row, col + 1)]);
                    float eN = Mathf.Max(0f, d.Bed[d.Index(row - 1, col)]);
                    float eS = Mathf.Max(0f, d.Bed[d.Index(row + 1, col)]);
                    float slope = ((eW - eE) + (eN - eS)) / 4000f;
                    c *= Mathf.Clamp(1f + slope, 0.7f, 1.3f);
                }
                c.a = bed >= 0f || d.Ice[i] > 100f ? 1f : 0f;
                // a textura vai de sul (v=0) para norte (v=1)
                px[(h - 1 - row) * w + col] = c;
            }
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true);
            tex.wrapModeU = TextureWrapMode.Repeat;
            tex.wrapModeV = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 4;
            tex.SetPixels(px);
            tex.Apply(true);
            return tex;
        }

        // ---------- Atualização a partir do modelo ----------

        /// <summary>
        /// Liga cada texel da textura lat-lon às células e vértices das malhas de cubo esférico.
        /// Com um novo polo (cenário), o texel (geografia) vai para o referencial físico da simulação.
        /// </summary>
        public void SetGrids(CubeGrid climate, CubeGrid ocean, Scenario scenario = null)
        {
            int n = TexW * TexH;
            _climateGrid = climate; _texCV = new int[4 * n]; _texCW = new float[4 * n];
            _vSnow = new float[climate.VertexCount]; _vMelt = new float[climate.VertexCount];
            _texClimate = new int[n]; _texOcean = new int[n]; _texV = new int[4 * n]; _texW = new float[4 * n]; _texClimateGeo = new int[n];
            for (int r = 0; r < TexH; r++)
            for (int c = 0; c < TexW; c++)
            {
                // a textura vai de sul (linha 0) para norte
                double glat = -90.0 + (r + 0.5) * 180.0 / TexH, glon = -180.0 + (c + 0.5) * 360.0 / TexW;
                double lat = glat, lon = glon;
                if (scenario != null) scenario.GeoToPhys(glat, glon, out lat, out lon);
                int k = r * TexW + c;
                int cc = climate.LocateLatLon(lat, lon, out float ci, out float cj);
                _texClimate[k] = cc;
                for (int q = 0; q < 4; q++) _texCV[4 * k + q] = climate.CellVert[4 * cc + q];
                _texCW[4 * k] = (1 - ci) * (1 - cj); _texCW[4 * k + 1] = ci * (1 - cj); _texCW[4 * k + 2] = ci * cj; _texCW[4 * k + 3] = (1 - ci) * cj;
                _texClimateGeo[k] = climate.LocateLatLon(glat, glon, out _, out _);
                int oc = ocean.LocateLatLon(lat, lon, out float fi, out float fj);
                _texOcean[k] = oc;
                for (int q = 0; q < 4; q++) _texV[4 * k + q] = ocean.CellVert[4 * oc + q];
                _texW[4 * k] = (1 - fi) * (1 - fj); _texW[4 * k + 1] = fi * (1 - fj); _texW[4 * k + 2] = fi * fj; _texW[4 * k + 3] = (1 - fi) * fj;
            }
            _lastDay = -1; _lastRedraw = float.NegativeInfinity;
            _windX = _windY = _windZ = null; _windVer++;
            foreach (var f in _cellFields.Values) { f.Vtx = null; f.Ver++; }
            ClearKoppenModel();
        }

        // ---------- Camadas fixas (não dependem da simulação) ----------

        Texture2D _koppenTex;
        bool _koppenTried;

        /// <summary>Escolhe a camada; vale também antes de a simulação estar pronta.</summary>
        public void SetLayer(DataLayer layer)
        {
            int shaderLayer = (int)layer;
            if (layer == DataLayer.KoppenObserved)
            {
                if (!_koppenTried)
                {
                    _koppenTried = true;
                    var map = KoppenGeiger.Observed;
                    if (map != null) SetKoppen(map);
                }
                _mat.SetTexture("_KoppenTex", _koppenTex != null ? _koppenTex : Texture2D.blackTexture);
            }
            else if (layer == DataLayer.KoppenModel || layer == DataLayer.KoppenChange)
            {
                // mesmas cores e o mesmo caminho do shader do mapa real
                shaderLayer = (int)DataLayer.KoppenObserved;
                var t = layer == DataLayer.KoppenModel ? _koppenModelTex : _koppenChangeTex;
                _mat.SetTexture("_KoppenTex", t != null ? t : Texture2D.blackTexture);
            }
            _mat.SetFloat("_Layer", shaderLayer);
        }

        /// <summary>Mapa de zonas de Köppen real (Beck et al. 2023).</summary>
        public void SetKoppen(KoppenGeiger.Map map)
        {
            if (_koppenTex != null) Destroy(_koppenTex);
            _koppenTex = map.ToTexture();
        }

        // ---------- Zonas calculadas pelo modelo ----------

        Texture2D _koppenModelTex, _koppenChangeTex;
        byte[] _koppenTexelModel, _koppenTexelBase;

        public bool HasKoppenModel => _koppenModelTex != null;
        /// <summary>Fração da terra (por área) cuja zona mudou em relação à referência; -1 sem mapa.</summary>
        public float KoppenChangedFraction { get; private set; } = -1f;

        public void ClearKoppenModel()
        {
            if (_koppenModelTex != null) Destroy(_koppenModelTex);
            if (_koppenChangeTex != null) Destroy(_koppenChangeTex);
            _koppenModelTex = _koppenChangeTex = null;
            _koppenTexelModel = _koppenTexelBase = null;
            KoppenChangedFraction = -1f;
        }

        int _kW, _kH;

        /// <summary>Classe calculada e de referência no ponto (graus, geografia); 0 = sem dado.</summary>
        public void KoppenAt(float latDeg, float lonDeg, out int model, out int baseline)
        {
            model = baseline = 0;
            if (_koppenTexelModel == null) return;
            int r = Mathf.Clamp((int)((latDeg + 90f) / 180f * _kH), 0, _kH - 1);
            int c = ((int)Mathf.Floor((lonDeg + 180f) / 360f * _kW) % _kW + _kW) % _kW;
            model = _koppenTexelModel[r * _kW + c];
            baseline = _koppenTexelBase != null ? _koppenTexelBase[r * _kW + c] : 0;
        }

        /// <summary>
        /// Zonas calculadas na grade fina (KoppenRaster, linha 0 no sul) e a referência na mesma grade (a Terra
        /// atual no modelo ou o mapa real; null = sem destaque de mudança).
        /// </summary>
        public void SetKoppenRaster(byte[] model, byte[] baseline, int w, int h)
        {
            ClearKoppenModel();
            if (model == null) return;
            int n = w * h;
            var mPx = new Color32[n]; var cPx = new Color32[n];
            double landW = 0, changedW = 0;
            const float a = 0.35f; byte gray = (byte)(0.45f * a * 255f);
            var same = new Color32(gray, gray, gray, (byte)(a * 255f));   // sem mudança: cinza apagado (pré-multiplicado)
            for (int r = 0; r < h; r++)
            {
                float wt = Mathf.Cos((-90f + (r + 0.5f) * 180f / h) * Mathf.Deg2Rad);
                for (int c = 0; c < w; c++)
                {
                    int k = r * w + c;
                    int cls = model[k];
                    if (cls <= 0 || cls > KoppenGeiger.ClassCount) continue;
                    var col = KoppenGeiger.Color(cls);
                    mPx[k] = col;
                    landW += wt;
                    int bas = baseline != null ? baseline[k] : 0;
                    if (bas > 0 && bas != cls) { changedW += wt; cPx[k] = col; }
                    else cPx[k] = same;
                }
            }
            _kW = w; _kH = h;
            _koppenTexelModel = model; _koppenTexelBase = baseline;
            KoppenChangedFraction = baseline != null && landW > 0 ? (float)(changedW / landW) : -1f;
            _koppenModelTex = MakeClassTexture(mPx, w, h);
            _koppenChangeTex = MakeClassTexture(cPx, w, h);
        }

        static Texture2D MakeClassTexture(Color32[] px, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true);
            tex.SetPixels32(px);
            tex.wrapModeU = TextureWrapMode.Repeat;
            tex.wrapModeV = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 4;
            tex.Apply(true, true);
            return tex;
        }

        public bool HasKoppen => _koppenTex != null;

        /// <summary>Superfície vista do espaço: mistura de duas imagens (meses vizinhos).</summary>
        public void SetSurfaceImages(Texture a, Texture b, float blend)
        {
            _mat.SetTexture("_SurfA", a);
            _mat.SetTexture("_SurfB", b != null ? b : a);
            _mat.SetFloat("_SurfBlend", b != null ? blend : 0f);
            _mat.SetFloat("_SurfReady", a != null ? 1f : 0f);
        }

        public void UpdateFromSnapshot(Snapshot m, DataLayer layer, int shadeMode, Vector3 sunDirLocal)
        {
            SetLayer(layer);
            if (_texClimate == null) return;
            bool extraDirty = (layer == DataLayer.WindSpeed && _windVer != _windDrawn) || (_cellFields.TryGetValue(layer, out var ef) && ef.Ver != ef.Drawn);
            if (!extraDirty && m.Day == _lastDay && layer == _lastLayer && m.HasAnnualMean == _lastAnnual) return;
            // quando só o dia mudou, refaz a textura no máximo 30 vezes por segundo: a conta é toda da CPU (65 mil texels)
            // e acima disso o olho não vê diferença; o retrato mais novo é desenhado no próximo quadro liberado
            float now = Time.unscaledTime;
            if (layer == _lastLayer && m.HasAnnualMean == _lastAnnual && now - _lastRedraw < MinRedrawSeconds) return;
            _lastRedraw = now;
            _lastDay = m.Day; _lastLayer = layer; _lastAnnual = m.HasAnnualMean;
            if (layer == DataLayer.WindSpeed) _windDrawn = _windVer;
            if (_cellFields.TryGetValue(layer, out var ef2)) ef2.Drawn = ef2.Ver;
            var extra = _cellFields.TryGetValue(layer, out var ef3) ? ef3.Vtx : null;
            float[] T = m.SurfaceT;
            float[] annual = m.HasAnnualMean ? m.AnnualMean : m.SurfaceT;
            // neve e manto que derreteu: das células para os vértices, interpolados em cada texel (bordas sem blocos)
            var cg = _climateGrid;
            for (int v = 0; v < cg.VertexCount; v++)
            {
                float ss = 0f, sm = 0f; int nk = 0;
                for (int q = 0; q < 4; q++)
                {
                    int c = cg.VCells[4 * v + q]; if (c < 0) continue;
                    ss += m.SnowLand[c];
                    sm += m.Ice0[c] > 100f ? Mathf.Clamp01(1f - m.IceH[c] / 100f) : 0f;
                    nk++;
                }
                _vSnow[v] = nk > 0 ? ss / nk : 0f; _vMelt[v] = nk > 0 ? sm / nk : 0f;
            }
            for (int k = 0; k < _simPixels.Length; k++)
            {
                int i = _texClimate[k];
                float ins = m.Insolation[i];
                float v;
                switch (layer)
                {
                    case DataLayer.Temperature: v = (T[i] + 40f) / 80f; break;
                    case DataLayer.AnnualTemperature: v = (annual[i] + 40f) / 80f; break;
                    case DataLayer.Insolation: v = ins / 550f; break;
                    case DataLayer.Albedo: v = m.Albedo[i]; break;
                    case DataLayer.Currents:
                    {
                        float ux = 0, uy = 0, uz = 0;
                        for (int q = 0; q < 4; q++)
                        {
                            int vv = _texV[4 * k + q]; float w = _texW[4 * k + q];
                            ux += w * m.OceanVX[vv]; uy += w * m.OceanVY[vv]; uz += w * m.OceanVZ[vv];
                        }
                        v = Mathf.Sqrt(Mathf.Sqrt(ux * ux + uy * uy + uz * uz) / 0.5f);   // raiz: correntes fracas ficam visíveis; 0,5 m/s = cor máxima
                        break;
                    }
                    case DataLayer.Thermocline: v = 0.5f + m.OceanH[_texOcean[k]] / 300f; break;   // ±150 m
                    case DataLayer.Salinity: v = (m.OceanS[_texOcean[k]] - 32f) / 6f; break;     // 32 a 38 g/kg
                    case DataLayer.Density:
                    {
                        int oc = _texOcean[k];
                        // 0..1 = densidade (sigma 24 a 28,5); acima de 1 = água afundando
                        v = m.OceanSink[oc] > 0f ? 1.05f + Mathf.Clamp01(m.OceanSink[oc] / 1.2e-5f) : Mathf.Clamp01((m.OceanSigma[oc] - 24f) / 4.5f);
                        break;
                    }
                    case DataLayer.SeaTemperature: v = (T[i] + 2f) / 34f; break;                     // -2 a 32 °C
                    case DataLayer.AirTemperature: v = ((m.AirT ?? T)[i] + 40f) / 80f; break;
                    case DataLayer.RelativeHumidity: v = m.RelHumidity != null ? m.RelHumidity[i] : -1f; break;   // -1 = sem dado
                    case DataLayer.ColumnWater: v = m.ColumnWater != null ? m.ColumnWater[i] / 70f : -1f; break;    // 0 a 70 kg/m²
                    case DataLayer.WindSpeed:
                    {
                        if (_windX == null) { v = -1f; break; }
                        float wx = 0, wy = 0, wz = 0;
                        for (int q = 0; q < 4; q++) { float w = _texCW[4 * k + q]; int vv = _texCV[4 * k + q]; wx += w * _windX[vv]; wy += w * _windY[vv]; wz += w * _windZ[vv]; }
                        v = Mathf.Sqrt(wx * wx + wy * wy + wz * wz) / WindMaxMs;
                        break;
                    }
                    case DataLayer.AnnualRange:
                    case DataLayer.SeaLevelPressure:
                    case DataLayer.AnnualPrecip:
                    case DataLayer.RecentPrecip:
                    {
                        if (extra == null) { v = -1f; break; }
                        float rr = 0f;
                        for (int q = 0; q < 4; q++) rr += _texCW[4 * k + q] * extra[_texCV[4 * k + q]];
                        v = Normalize(layer, rr);
                        break;
                    }
                    default: v = 0f; break;
                }
                // g = neve sobre terra, a = gelo sobre o mar; o shader escolhe pela máscara de alta resolução
                // manto de gelo que derreteu: a imagem do relevo ainda mostra gelo; g < 0 pede rocha exposta
                float g = 0f, melt = 0f;
                for (int q = 0; q < 4; q++) { float w = _texCW[4 * k + q]; int vv = _texCV[4 * k + q]; g += w * _vSnow[vv]; melt += w * _vMelt[vv]; }
                if (melt > 0.05f && g < 0.05f) g = -melt;
                _simPixels[k] = new Color(v, g, ins / 500f, m.IceSea[i]);
            }
            _simTex.SetPixels(_simPixels);
            _simTex.Apply(false);
        }

        // ---------- Vento perto do chão e amplitude térmica (vêm do controlador, não do retrato) ----------

        /// <summary>Vento (m/s) que dá a cor máxima.</summary>
        public const float WindMaxMs = 20f;
        /// <summary>Amplitude (°C) que dá a cor máxima.</summary>
        public const float RangeMaxC = 64f;
        /// <summary>Pressão ao nível do mar (hPa) nas pontas da escala: 1013 fica no meio.</summary>
        public const float PressureLoHpa = 976f, PressureHiHpa = 1050f;
        /// <summary>Chuva que dá a cor máxima: por ano (mm) e média recente (mm/dia).</summary>
        public const float PrecipYearMaxMm = 4000f, PrecipDayMaxMm = 20f;
        float[] _windX, _windY, _windZ;
        int _windVer, _windDrawn = -1;

        sealed class CellField { public float[] Vtx; public int Ver, Drawn = -1; }
        readonly System.Collections.Generic.Dictionary<DataLayer, CellField> _cellFields = new System.Collections.Generic.Dictionary<DataLayer, CellField>();

        /// <summary>Valor de 0 a 1 para a paleta da camada (as escalas em raiz mostram melhor os valores pequenos).</summary>
        static float Normalize(DataLayer layer, float x)
        {
            switch (layer)
            {
                case DataLayer.AnnualRange: return Mathf.Sqrt(Mathf.Max(x, 0f) / RangeMaxC);   // 1, 4, 16, 36 e 64 °C caem em 1/8, 1/4, 1/2, 3/4 e 1
                case DataLayer.SeaLevelPressure: return Mathf.Clamp01((x - PressureLoHpa) / (PressureHiHpa - PressureLoHpa));
                case DataLayer.AnnualPrecip: return Mathf.Sqrt(Mathf.Max(x, 0f) / PrecipYearMaxMm);   // 1.000 mm no meio
                case DataLayer.RecentPrecip: return Mathf.Sqrt(Mathf.Max(x, 0f) / PrecipDayMaxMm);    // 5 mm/dia no meio
                default: return x;
            }
        }

        /// <summary>Vento da camada mais baixa do ar por vértice da malha do clima (cartesiano, m/s); null = sem atmosfera.</summary>
        public void SetWind(float[] x, float[] y, float[] z)
        {
            _windX = x; _windY = y; _windZ = z; _windVer++;
        }

        /// <summary>
        /// Campo por célula do clima para uma camada que não vem no retrato (amplitude térmica, pressão, chuva);
        /// passado para os vértices e interpolado em cada texel. null = sem dado (a camada fica sem cor).
        /// </summary>
        public void SetCellField(DataLayer layer, float[] perCell)
        {
            if (!_cellFields.TryGetValue(layer, out var f)) _cellFields[layer] = f = new CellField();
            f.Ver++;
            if (perCell == null || _climateGrid == null) { f.Vtx = null; return; }
            var g = _climateGrid;
            var vtx = new float[g.VertexCount];
            for (int v = 0; v < g.VertexCount; v++)
            {
                float s = 0f; int n = 0;
                for (int q = 0; q < 4; q++) { int c = g.VCells[4 * v + q]; if (c < 0) continue; s += perCell[c]; n++; }
                vtx[v] = n > 0 ? s / n : 0f;
            }
            f.Vtx = vtx;
        }

        public void SetLighting(int shadeMode, Vector3 sunDirLocal)
        {
            _mat.SetFloat("_ShadeMode", shadeMode);
            _mat.SetVector("_SunDir", sunDirLocal);
        }
    }
}
