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
        Texture2D _editTex, _editMask;
        Color32[] _editPx; byte[] _maskPx;
        Vector3[] _verts;
        const int MeshLon = 720, MeshLat = 360;   // mesma malha de BuildMesh (passo de 0,5°)

        LineRenderer _cursor;
        const int CursorPts = 72;

        /// <summary>Liga o mapa mestre: a partir daqui a textura e a malha seguem as edições.</summary>
        public void AttachRelief(ReliefMap map)
        {
            _relief = map;
            int w = map.W, h = map.H;
            _editPx = new Color32[w * h];
            _maskPx = new byte[w * h];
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
                    _editPx[ty * w + c] = Hypsometric(m, r, c, i);
                    _maskPx[ty * w + c] = m.Delta[i] != 0f ? (byte)255 : (byte)0;
                }
            }
            _editTex.SetPixelData(_editPx, 0);
            _editTex.Apply(true);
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

        static Color32 Hypsometric(ReliefMap m, int r, int c, int i)
        {
            float s = m.Surface(i), sea = m.SeaLevel;
            bool isSea = m.IsSea(i);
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
            // sombra do relevo, luz do noroeste; no mar, mais fraca (relevo do fundo)
            float hW = m.Surface(m.Index(r, c - 1)), hE = m.Surface(m.Index(r, c + 1));
            float hN = m.Surface(m.Index(r - 1, c)), hS = m.Surface(m.Index(r + 1, c));
            if (isSea) { hW = m.Rock(m.Index(r, c - 1)); hE = m.Rock(m.Index(r, c + 1)); hN = m.Rock(m.Index(r - 1, c)); hS = m.Rock(m.Index(r + 1, c)); }
            float slope = ((hW - hE) + (hN - hS)) / (isSea ? 8000f : 3000f);
            col *= Mathf.Clamp(1f + slope, 0.6f, 1.4f);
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
            for (int k = 0; k < CursorPts; k++)
            {
                float a = k * Mathf.PI * 2f / CursorPts;
                var p = (center * ca + (t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a)) * sa).normalized;
                // acima do relevo local (sem afundar em montanhas)
                float s = _relief != null ? Mathf.Max(_relief.SurfaceBilinear(Mathf.Asin(p.y) * Mathf.Rad2Deg, Mathf.Atan2(p.x, -p.z) * Mathf.Rad2Deg), 0f) : 0f;
                float rr = 1f + ReliefExaggeration * s / GlobeRenderer.EarthRadiusM + 0.004f;
                _cursor.SetPosition(k, p * Mathf.Max(rr, 1.004f));
            }
        }
    }
}
