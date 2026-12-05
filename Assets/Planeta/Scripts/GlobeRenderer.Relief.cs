using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Planeta
{
    /// <summary>
    /// Globo com o relevo editado pelo jogador: textura hipsométrica do mapa mestre (cores por altitude,
    /// sombra do relevo, linha de costa), máscara de onde houve edição, malha com o relevo novo
    /// e o círculo do pincel.
    /// </summary>
    public partial class GlobeRenderer
    {
        ReliefMap _relief;
        Texture2D _editTex, _natTex, _editMask;
        Color32[] _editPx, _natPx; byte[] _maskPx;

        // imagem de alta resolução lida no início: dela sai a cor média por altitude (fora do modo de edição,
        // o relevo editado usa essas cores para não destoar da imagem em volta)
        static Color32[] _hiResPixels; static int _hiResW, _hiResH;
        const float LutMin = -11000f, LutStep = 100f; const int LutN = 201;
        Color[] _lutLand, _lutSea; Color _lutIce = new Color(0.92f, 0.94f, 0.97f);
        Vector3[] _verts;
        const int MeshLon = 720, MeshLat = 360;   // mesma malha de BuildMesh (passo de 0,5°)

        LineRenderer _cursor;
        const int CursorPts = 72;

        /// <summary>
        /// Relevo todo diferente da imagem de alta resolução (outra era): o globo inteiro usa as cores por altitude,
        /// não só onde houve edição.
        /// </summary>
        bool _fullRelief;

        /// <summary>Liga o mapa mestre: a partir daqui a textura e a malha seguem as edições.
        /// fullRelief: o mapa não é a Terra da imagem (era geológica), então o globo inteiro usa as cores do relevo.</summary>
        public void AttachRelief(ReliefMap map, bool fullRelief = false)
        {
            _relief = map;
            _fullRelief = fullRelief;
            if (_natTex != null) Destroy(_natTex);
            if (_editTex != null) Destroy(_editTex);
            if (_editMask != null) Destroy(_editMask);
            int w = map.W, h = map.H;
            _editPx = new Color32[w * h];
            _natPx = new Color32[w * h];
            _maskPx = new byte[w * h];
            BuildLut(map);
            _natTex = new Texture2D(w, h, TextureFormat.RGBA32, true)
            { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
            _mat.SetTexture("_NatTex", _natTex);
            _editTex = new Texture2D(w, h, TextureFormat.RGBA32, true)
            { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
            _editMask = new Texture2D(w, h, TextureFormat.R8, false, true)
            { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            _mat.SetTexture("_EditTex", _editTex);
            _mat.SetTexture("_EditMask", _editMask);
            map.MarkAllDirty();
            RefreshRelief(true);
        }

        /// <summary>0 = visual normal (imagem de alta resolução, edições por cima); 1 = mapa hipsométrico no globo todo.</summary>
        public void SetEditView(bool on) => _mat.SetFloat("_EditView", on ? 1f : 0f);

        /// <summary>Atualiza textura (e, se pedido, a malha) nas linhas que mudaram desde a última chamada.</summary>
        public void RefreshRelief(bool mesh)
        {
            if (_relief == null || !_relief.TakeDirty(out int r0, out int r1)) { if (mesh) FlushMesh(); return; }
            var m = _relief;
            int w = m.W, h = m.H;
            for (int r = r0; r <= r1; r++)
            {
                int ty = h - 1 - r;   // a textura vai de sul (v=0) para norte
                for (int c = 0; c < w; c++)
                {
                    int i = r * w + c;
                    float shade = HillShade(m, r, c, out bool isSea);
                    _editPx[ty * w + c] = Hypsometric(m, r, c, i, isSea, shade);
                    _natPx[ty * w + c] = Natural(m, i, isSea, shade);
                    // peso da edição: cresce com o tamanho da mudança, para a borda do pincel sumir suave na imagem
                    _maskPx[ty * w + c] = _fullRelief ? (byte)255 : (byte)Mathf.Clamp(Mathf.Abs(m.Delta[i]) / 300f * 255f, 0f, 255f);
                }
            }
            _editTex.SetPixelData(_editPx, 0);
            _editTex.Apply(true);
            _natTex.SetPixelData(_natPx, 0);
            _natTex.Apply(true);
            _editMask.SetPixelData(_maskPx, 0);
            _editMask.Apply(false);
            _meshRowMin = Mathf.Min(_meshRowMin, r0); _meshRowMax = Mathf.Max(_meshRowMax, r1);
            if (mesh) FlushMesh();
        }

        int _meshRowMin = int.MaxValue, _meshRowMax = -1;

        void FlushMesh()
        {
            if (_relief == null || _meshRowMax < _meshRowMin) return;
            var m = _relief;
            var mesh = _mf.sharedMesh;
            if (_verts == null) _verts = mesh.vertices;
            // linhas do mapa (norte = 0) para linhas da malha (sul = 0), com margem para a interpolação
            double latN = m.LatOfRow(_meshRowMin) + 2 * m.CellDeg, latS = m.LatOfRow(_meshRowMax) - 2 * m.CellDeg;
            int j0 = Mathf.Clamp(Mathf.FloorToInt((float)((latS + 90.0) / 0.5)), 0, MeshLat);
            int j1 = Mathf.Clamp(Mathf.CeilToInt((float)((latN + 90.0) / 0.5)), 0, MeshLat);
            for (int j = j0; j <= j1; j++)
            {
                float lat = -90f + j * 0.5f;
                for (int i = 0; i <= MeshLon; i++)
                {
                    float lon = -180f + i * 0.5f;
                    float s = Mathf.Max(m.SurfaceBilinear(lat, lon), m.SeaLevel);
                    float rr = 1f + ReliefExaggeration * s / (float)m.PlanetRadiusM;
                    _verts[j * (MeshLon + 1) + i] = LatLonToLocal(lat, lon) * rr;
                }
            }
            mesh.vertices = _verts;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _meshRowMin = int.MaxValue; _meshRowMax = -1;
        }

        // ---------- Cores ----------

        /// <summary>Sombra do relevo, luz do noroeste; no mar, mais fraca (relevo do fundo).</summary>
        static float HillShade(ReliefMap m, int r, int c, out bool isSea)
        {
            int i = r * m.W + c;
            isSea = m.IsSea(i);
            float hW, hE, hN, hS;
            if (isSea) { hW = m.Rock(m.Index(r, c - 1)); hE = m.Rock(m.Index(r, c + 1)); hN = m.Rock(m.Index(r - 1, c)); hS = m.Rock(m.Index(r + 1, c)); }
            else { hW = m.Surface(m.Index(r, c - 1)); hE = m.Surface(m.Index(r, c + 1)); hN = m.Surface(m.Index(r - 1, c)); hS = m.Surface(m.Index(r + 1, c)); }
            float slope = ((hW - hE) + (hN - hS)) / (isSea ? 8000f : 3000f);
            return Mathf.Clamp(1f + slope, 0.6f, 1.4f);
        }

        /// <summary>Cor média da imagem real para esta altitude (combina com o globo fora do modo de edição).</summary>
        Color32 Natural(ReliefMap m, int i, bool isSea, float shade)
        {
            if (_lutLand == null) return Hypsometric(m, i / m.W, i % m.W, i, isSea, shade);
            Color col = isSea ? _lutSea[LutBin(m.Rock(i) - m.SeaLevel)] : m.Ice(i) > 100f ? _lutIce : _lutLand[LutBin(m.Surface(i) - m.SeaLevel)];
            col *= Mathf.Lerp(1f, shade, 0.6f);
            col.a = isSea ? 0f : 1f;
            return col;
        }

        static int LutBin(float e) => Mathf.Clamp(Mathf.RoundToInt((e - LutMin) / LutStep), 0, LutN - 1);

        /// <summary>Cor média da imagem de alta resolução por faixa de altitude (terra e mar separados).</summary>
        void BuildLut(ReliefMap m)
        {
            if (_hiResPixels == null) return;
            var land = new Vector4[LutN]; var sea = new Vector4[LutN]; var ice = Vector4.zero;
            for (int r = 0; r < m.H; r++)
            {
                int py = _hiResH - 1 - Mathf.Min(_hiResH - 1, (int)((r + 0.5) * _hiResH / m.H));
                for (int c = 0; c < m.W; c++)
                {
                    int px = Mathf.Min(_hiResW - 1, (int)((c + 0.5) * _hiResW / m.W));
                    var p = _hiResPixels[py * _hiResW + px];
                    int i = r * m.W + c;
                    bool imgLand = p.a > 127, isSea = m.IsSea(i);
                    if (imgLand == isSea) continue;   // imagem e mapa discordam (costa): fora da média
                    var v = new Vector4(p.r / 255f, p.g / 255f, p.b / 255f, 1f);
                    if (isSea) sea[LutBin(m.Rock(i) - m.SeaLevel)] += v;
                    else if (m.Ice(i) > 100f) ice += v;
                    else land[LutBin(m.Surface(i) - m.SeaLevel)] += v;
                }
            }
            _lutLand = Finish(land); _lutSea = Finish(sea);
            if (ice.w > 0) _lutIce = new Color(ice.x / ice.w, ice.y / ice.w, ice.z / ice.w);
            _hiResPixels = null;   // libera a memória

            static Color[] Finish(Vector4[] acc)
            {
                var o = new Color[LutN];
                for (int b = 0; b < LutN; b++)
                {
                    // faixas com poucos pixels: usa a mais próxima com dados suficientes
                    int best = -1;
                    for (int d = 0; d < LutN && best < 0; d++)
                    {
                        if (b - d >= 0 && acc[b - d].w >= 20) best = b - d;
                        else if (b + d < LutN && acc[b + d].w >= 20) best = b + d;
                    }
                    var a = best >= 0 ? acc[best] : new Vector4(0.5f, 0.5f, 0.5f, 1f);
                    o[b] = new Color(a.x / a.w, a.y / a.w, a.z / a.w, 1f);
                }
                return o;
            }
        }

        static Color32 Hypsometric(ReliefMap m, int r, int c, int i, bool isSea, float shade)
        {
            float s = m.Surface(i), sea = m.SeaLevel;
            Color col;
            if (isSea)
            {
                float depth = Mathf.Clamp01((sea - m.Rock(i)) / 6500f);
                col = Color.Lerp(new Color(0.40f, 0.70f, 0.85f), new Color(0.03f, 0.10f, 0.32f), Mathf.Sqrt(depth));
            }
            else
            {
                float e = s - sea;
                if (m.Ice(i) > 100f) col = new Color(0.92f, 0.95f, 0.99f);
                else if (e < 200f) col = Color.Lerp(new Color(0.20f, 0.45f, 0.22f), new Color(0.45f, 0.60f, 0.30f), e / 200f);
                else if (e < 1000f) col = Color.Lerp(new Color(0.45f, 0.60f, 0.30f), new Color(0.80f, 0.72f, 0.42f), (e - 200f) / 800f);
                else if (e < 2500f) col = Color.Lerp(new Color(0.80f, 0.72f, 0.42f), new Color(0.58f, 0.40f, 0.25f), (e - 1000f) / 1500f);
                else if (e < 4500f) col = Color.Lerp(new Color(0.58f, 0.40f, 0.25f), new Color(0.62f, 0.60f, 0.58f), (e - 2500f) / 2000f);
                else col = Color.Lerp(new Color(0.62f, 0.60f, 0.58f), Color.white, Mathf.Clamp01((e - 4500f) / 2500f));
            }
            col *= shade;
            // linha de costa: pixel de terra com mar ao lado
            if (!isSea && (m.IsSea(m.Index(r, c - 1)) || m.IsSea(m.Index(r, c + 1)) || m.IsSea(m.Index(r - 1, c)) || m.IsSea(m.Index(r + 1, c))))
                col = Color.Lerp(col, new Color(0.12f, 0.10f, 0.08f), 0.45f);
            col.a = isSea ? 0f : 1f;
            return col;
        }

        // ---------- Círculo do pincel ----------

        /// <summary>Mostra o pincel como um círculo na superfície (raio angular em radianos).</summary>
        public void ShowBrush(bool show, float latDeg = 0f, float lonDeg = 0f, float angRad = 0f, Color color = default)
        {
            if (_cursor == null)
            {
                var go = new GameObject("Pincel");
                go.transform.SetParent(transform, false);
                _cursor = go.AddComponent<LineRenderer>();
                _cursor.useWorldSpace = false;
                _cursor.loop = true;
                _cursor.positionCount = CursorPts;
                _cursor.material = new Material(Shader.Find("Planeta/Unlit"));
                _cursor.material.SetFloat("_Cull", 0f);   // a fita do anel vira de lado em metade da volta: desenha as duas faces
                _cursor.shadowCastingMode = ShadowCastingMode.Off;
                _cursor.receiveShadows = false;
            }
            _cursor.gameObject.SetActive(show);
            if (!show) return;
            _cursor.startColor = _cursor.endColor = color;
            _cursor.widthMultiplier = 0.007f * transform.lossyScale.x;   // largura em metros do mundo, proporcional ao globo
            var center = LatLonToLocal(latDeg, lonDeg);
            var t1 = Vector3.Cross(center, Mathf.Abs(center.y) < 0.99f ? Vector3.up : Vector3.right).normalized;
            var t2 = Vector3.Cross(center, t1);
            float ca = Mathf.Cos(angRad), sa = Mathf.Sin(angRad);
            // o anel fica acima das montanhas dentro e em volta do pincel (para não sumir atrás delas)
            float top = 0f;
            if (_relief != null)
                for (int k = 0; k <= 12; k++)
                {
                    float rr0 = angRad * k / 12f;
                    for (int q = 0; q < (k == 0 ? 1 : 12); q++)
                    {
                        float a0 = q * Mathf.PI * 2f / 12f;
                        var p0 = (center * Mathf.Cos(rr0) + (t1 * Mathf.Cos(a0) + t2 * Mathf.Sin(a0)) * Mathf.Sin(rr0)).normalized;
                        top = Mathf.Max(top, _relief.SurfaceBilinear(Mathf.Asin(p0.y) * Mathf.Rad2Deg, Mathf.Atan2(p0.x, -p0.z) * Mathf.Rad2Deg));
                    }
                }
            float ringR = 1f + ReliefExaggeration * Mathf.Max(top, 0f) / GlobeRenderer.EarthRadiusM + 0.006f;
            for (int k = 0; k < CursorPts; k++)
            {
                float a = k * Mathf.PI * 2f / CursorPts;
                var p = (center * ca + (t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a)) * sa).normalized;
                _cursor.SetPosition(k, p * ringR);
            }
        }
    }
}
