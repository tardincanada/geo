using UnityEngine;
using UnityEngine.Rendering;

namespace Planeta
{
    public enum DataLayer { Natural = 0, Temperature = 1, AnnualTemperature = 2, Insolation = 3, Albedo = 4, Currents = 5, Thermocline = 6 }

    /// <summary>Malha do globo com relevo exagerado, textura do relevo e textura da simulação.</summary>
    public class GlobeRenderer : MonoBehaviour
    {
        public float ReliefExaggeration = 30f;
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
            _baseTex = LoadHighResTexture() ?? BuildBaseTexture(data);
            _mat.SetTexture("_BaseTex", _baseTex);

            _simTex = new Texture2D(OceanModel.W, OceanModel.H, TextureFormat.RGBAFloat, false, true);
            _simTex.wrapModeU = TextureWrapMode.Repeat;
            _simTex.wrapModeV = TextureWrapMode.Clamp;
            _simTex.filterMode = FilterMode.Bilinear;
            _simPixels = new Color[OceanModel.W * OceanModel.H];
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

        public void UpdateFromSnapshot(Snapshot m, DataLayer layer, int shadeMode, Vector3 sunDirLocal)
        {
            // textura de 1° (360x180); campos do clima (2°) repetidos em blocos 2x2
            int W = OceanModel.W, H = OceanModel.H, CW = ClimateModel.W;
            float[] T = m.SurfaceT;
            float[] annual = m.HasAnnualMean ? m.AnnualMean : m.SurfaceT;
            for (int r = 0; r < H; r++)
            {
                int cr = r >> 1;
                float ins = m.RowInsolation[cr];
                int dst = (H - 1 - r) * W;
                for (int c = 0; c < W; c++)
                {
                    int i = cr * CW + (c >> 1);
                    float v;
                    switch (layer)
                    {
                        case DataLayer.Temperature: v = (T[i] + 40f) / 80f; break;
                        case DataLayer.AnnualTemperature: v = (annual[i] + 40f) / 80f; break;
                        case DataLayer.Insolation: v = ins / 550f; break;
                        case DataLayer.Albedo: v = m.Albedo[i]; break;
                        case DataLayer.Currents:
                        {
                            int cw = c == 0 ? W - 1 : c - 1;
                            float uu = m.OceanU[r * W + c] + m.OceanU[r * W + cw], vv = m.OceanV[r * W + c] + m.OceanV[r * W + cw];
                            if (r > 0) { uu += m.OceanU[(r - 1) * W + c] + m.OceanU[(r - 1) * W + cw]; vv += m.OceanV[(r - 1) * W + c] + m.OceanV[(r - 1) * W + cw]; }
                            v = Mathf.Sqrt(Mathf.Sqrt(uu * uu + vv * vv) * 0.25f / 0.5f);   // raiz: correntes fracas ficam visíveis; 0,5 m/s = cor máxima
                            break;
                        }
                        case DataLayer.Thermocline: v = 0.5f + m.OceanH[r * W + c] / 300f; break;   // ±150 m
                        default: v = 0f; break;
                    }
                    // g = neve sobre terra, a = gelo sobre o mar; o shader escolhe pela máscara de alta resolução
                    _simPixels[dst + c] = new Color(v, m.SnowLand[i], ins / 500f, m.IceSea[i]);
                }
            }
            _simTex.SetPixels(_simPixels);
            _simTex.Apply(false);
            _mat.SetFloat("_Layer", (float)layer);
        }

        public void SetLighting(int shadeMode, Vector3 sunDirLocal)
        {
            _mat.SetFloat("_ShadeMode", shadeMode);
            _mat.SetVector("_SunDir", sunDirLocal);
        }
    }
}
