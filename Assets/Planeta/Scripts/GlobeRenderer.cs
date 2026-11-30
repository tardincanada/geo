using UnityEngine;
using UnityEngine.Rendering;

namespace Planeta
{
    public enum DataLayer { Natural = 0, Temperature = 1, AnnualTemperature = 2, Insolation = 3, Albedo = 4 }

    /// <summary>Malha do globo com relevo exagerado, textura do relevo e textura da simulação.</summary>
    public class GlobeRenderer : MonoBehaviour
    {
        public float ReliefExaggeration = 40f;
        public const float EarthRadiusM = 6371000f;

        Material _mat;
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
            _baseTex = BuildBaseTexture(data);
            _mat.SetTexture("_BaseTex", _baseTex);

            _simTex = new Texture2D(ClimateModel.W, ClimateModel.H, TextureFormat.RGBAFloat, false, true);
            _simTex.wrapModeU = TextureWrapMode.Repeat;
            _simTex.wrapModeV = TextureWrapMode.Clamp;
            _simTex.filterMode = FilterMode.Bilinear;
            _simPixels = new Color[ClimateModel.W * ClimateModel.H];
            _mat.SetTexture("_SimTex", _simTex);
        }

        // ---------- Malha ----------

        Mesh BuildMesh(PlanetData d)
        {
            int nLon = 360, nLat = 180;
            var verts = new Vector3[(nLon + 1) * (nLat + 1)];
            var uvs = new Vector2[verts.Length];
            int k = 0;
            for (int j = 0; j <= nLat; j++)
            {
                float lat = -90f + j;              // de sul para norte
                for (int i = 0; i <= nLon; i++, k++)
                {
                    float lon = -180f + i;
                    float h = SurfaceAtVertex(d, lat, lon);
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

        /// <summary>Altura média das 4 células de 1° em volta do vértice.</summary>
        static float SurfaceAtVertex(PlanetData d, float lat, float lon)
        {
            int rowN = Mathf.FloorToInt(90f - lat - 0.5f);   // célula ao norte do vértice
            int colW = Mathf.FloorToInt(lon + 180f - 0.5f);  // célula a oeste
            float s = 0f;
            for (int dr = 0; dr < 2; dr++)
            for (int dc = 0; dc < 2; dc++)
                s += d.Surface(d.Index(rowN + dr, colW + dc));
            return s * 0.25f;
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

        public void UpdateFromModel(ClimateModel m, DataLayer layer, int shadeMode, Vector3 sunDirLocal)
        {
            int W = ClimateModel.W, H = ClimateModel.H;
            float[] T = m.SurfaceT;
            float[] annual = m.HasAnnualMean ? m.AnnualMean : m.SurfaceT;
            for (int r = 0; r < H; r++)
            {
                float ins = m.RowInsolation[r];
                int dst = (H - 1 - r) * W;
                for (int c = 0; c < W; c++)
                {
                    int i = r * W + c;
                    float v;
                    switch (layer)
                    {
                        case DataLayer.Temperature: v = (T[i] + 40f) / 80f; break;
                        case DataLayer.AnnualTemperature: v = (annual[i] + 40f) / 80f; break;
                        case DataLayer.Insolation: v = ins / 550f; break;
                        case DataLayer.Albedo: v = m.Albedo[i]; break;
                        default: v = 0f; break;
                    }
                    // neve sazonal só sobre terra e gelo marinho; gelo continental já está no relevo
                    _simPixels[dst + c] = new Color(v, m.Frozen[i], ins / 500f, 1f);
                }
            }
            _simTex.SetPixels(_simPixels);
            _simTex.Apply(false);
            _mat.SetFloat("_Layer", (float)layer);
            _mat.SetFloat("_ShadeMode", shadeMode);
            _mat.SetVector("_SunDir", sunDirLocal);
        }
    }
}
