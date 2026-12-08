using System.Collections.Generic;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Linhas de latitude (a cada 10°, até 80°S/80°N) e meridianos (a cada 30°) sobre o globo, opcionais (aba Camadas).
    /// Equador, trópicos e círculos polares mais fortes; os trópicos e círculos seguem a inclinação do
    /// eixo do planeta (obliquidade), então mudam quando o jogador muda a inclinação.
    /// Segue o eixo físico do planeta (no cenário de novo polo, as latitudes são as do novo eixo).
    /// </summary>
    public class GlobeGrid : MonoBehaviour
    {
        const float R = 1.012f;   // um pouco acima do mar; montanhas altas (relevo exagerado) podem cobrir a linha
        Mesh _mesh;
        float _builtObliquity = float.NaN;

        public void Init(Material mat)
        {
            _mesh = new Mesh { name = "Linhas de latitude" };
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        public void SetObliquity(float obliquityDeg)
        {
            if (Mathf.Abs(obliquityDeg - _builtObliquity) < 0.05f) return;
            _builtObliquity = obliquityDeg;
            var v = new List<Vector3>(); var c = new List<Color>(); var idx = new List<int>();
            // Cores discretas (tênues): a grade não deve competir com o mapa; Equador e trópicos seguem distinguíveis.
            var faint = new Color(0.75f, 0.8f, 0.9f) * 0.28f;
            var equator = new Color(1f, 0.9f, 0.55f) * 0.6f;
            var special = new Color(0.95f, 0.7f, 0.45f) * 0.45f;
            var tropic = new Color(1f, 0.55f, 0.25f) * 0.6f;
            var polar = new Color(0.45f, 0.85f, 1f) * 0.6f;

            for (int lat = -80; lat <= 80; lat += 10) Circle(v, c, idx, lat, lat == 0 ? equator : faint);
            float ob = Mathf.Abs(obliquityDeg);
            if (ob > 90f) ob = 180f - ob;   // eixo além de 90° (rotação retrógrada): mesma geometria das estações
            if (ob > 0.5f && ob < 89.5f)
            {
                Circle(v, c, idx, ob, tropic); Circle(v, c, idx, -ob, tropic);              // trópicos (laranja)
                Circle(v, c, idx, 90f - ob, polar); Circle(v, c, idx, ob - 90f, polar);     // círculos polares (azul-gelo)
            }
            for (int lon = -180; lon < 180; lon += 30)
            {
                var col = lon == 0 ? special : faint;
                for (int i = 0; i < 64; i++)
                {
                    float a0 = -88f + 176f * i / 64f, a1 = -88f + 176f * (i + 1) / 64f;
                    Seg(v, c, idx, GlobeRenderer.LatLonToLocal(a0, lon) * R, GlobeRenderer.LatLonToLocal(a1, lon) * R, col);
                }
            }
            _mesh.Clear();
            _mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            _mesh.SetVertices(v); _mesh.SetColors(c);
            _mesh.SetIndices(idx, MeshTopology.Lines, 0);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2.2f);
        }

        static void Circle(List<Vector3> v, List<Color> c, List<int> idx, float lat, Color col)
        {
            const int n = 180;
            for (int i = 0; i < n; i++)
                Seg(v, c, idx, GlobeRenderer.LatLonToLocal(lat, i * 360f / n) * R, GlobeRenderer.LatLonToLocal(lat, (i + 1) * 360f / n) * R, col);
        }

        static void Seg(List<Vector3> v, List<Color> c, List<int> idx, Vector3 a, Vector3 b, Color col)
        {
            idx.Add(v.Count); v.Add(a); c.Add(col);
            idx.Add(v.Count); v.Add(b); c.Add(col);
        }
    }
}
