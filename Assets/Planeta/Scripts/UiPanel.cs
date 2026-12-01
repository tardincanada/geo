using System.Collections.Generic;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Painel de interface desenhado no mundo 3D (serve igual no monitor e no Quest).
    /// Estilo "modo imediato": a cada quadro o conteúdo chama Box/Text/Button e o painel
    /// monta uma malha só para os retângulos e reaproveita os textos.
    /// Coordenadas em unidades do painel: x para a direita, y para baixo, origem no canto
    /// superior esquerdo. A escala do objeto define quantos metros vale uma unidade.
    /// </summary>
    public class UiPanel : MonoBehaviour
    {
        public float Width = 100f, Height = 140f;

        // ponteiro (mouse ou raio do controle), em unidades do painel
        public bool PointerValid;
        public Vector2 Pointer;
        public bool PressedThisFrame, Held;

        public static readonly Color Bg = new Color(0.05f, 0.07f, 0.11f);
        public static readonly Color BgLight = new Color(0.11f, 0.14f, 0.20f);
        public static readonly Color ButtonCol = new Color(0.16f, 0.20f, 0.28f);
        public static readonly Color ButtonHover = new Color(0.24f, 0.30f, 0.42f);
        public static readonly Color ButtonOn = new Color(0.20f, 0.45f, 0.70f);
        public static readonly Color TextCol = new Color(0.90f, 0.93f, 1f);
        public static readonly Color TextDim = new Color(0.62f, 0.68f, 0.78f);
        public static readonly Color Accent = new Color(1f, 0.88f, 0.55f);

        const int FontSize = 64;
        Mesh _mesh;
        readonly List<Vector3> _v = new List<Vector3>();
        readonly List<Color> _c = new List<Color>();
        readonly List<int> _t = new List<int>();
        readonly List<TextMesh> _texts = new List<TextMesh>();
        readonly List<string> _textCache = new List<string>();
        int _textUsed;
        Font _font;

        public void Init(Font font, Material quadMat)
        {
            _font = font;
            _mesh = new Mesh { name = "Painel" };
            _mesh.MarkDynamic();
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = quadMat;
        }

        public bool PointerOverPanel => PointerValid && Pointer.x >= 0 && Pointer.y >= 0 && Pointer.x <= Width && Pointer.y <= Height;

        /// <summary>Interseção de um raio (mundo) com o plano do painel.</summary>
        public bool Raycast(Ray ray, out Vector2 p, out float dist)
        {
            p = Vector2.zero; dist = 0f;
            var n = transform.forward;
            float den = Vector3.Dot(ray.direction, n);
            if (Mathf.Abs(den) < 1e-5f) return false;
            dist = Vector3.Dot(transform.position - ray.origin, n) / den;
            if (dist <= 0f) return false;
            var local = transform.InverseTransformPoint(ray.origin + ray.direction * dist);
            p = new Vector2(local.x + Width * 0.5f, Height * 0.5f - local.y);
            return p.x >= 0 && p.y >= 0 && p.x <= Width && p.y <= Height;
        }

        public void Begin()
        {
            _v.Clear(); _c.Clear(); _t.Clear();
            _textUsed = 0;
        }

        public void End()
        {
            _mesh.Clear();
            _mesh.SetVertices(_v);
            _mesh.SetColors(_c);
            _mesh.SetTriangles(_t, 0);
            _mesh.bounds = new Bounds(Vector3.zero, new Vector3(Width, Height, 10f));
            for (int i = _textUsed; i < _texts.Count; i++)
                if (_texts[i].gameObject.activeSelf) _texts[i].gameObject.SetActive(false);
        }

        Vector3 P(float x, float y, float z) => new Vector3(x - Width * 0.5f, Height * 0.5f - y, z);

        // ---------- Primitivas ----------

        public void Box(Rect r, Color c, float z = 0f)
        {
            int b = _v.Count;
            _v.Add(P(r.xMin, r.yMax, z)); _v.Add(P(r.xMin, r.yMin, z));
            _v.Add(P(r.xMax, r.yMin, z)); _v.Add(P(r.xMax, r.yMax, z));
            for (int i = 0; i < 4; i++) _c.Add(c);
            _t.Add(b); _t.Add(b + 1); _t.Add(b + 2);
            _t.Add(b); _t.Add(b + 2); _t.Add(b + 3);
        }

        /// <summary>Faixa horizontal com degradê entre as cores dadas (legenda).</summary>
        public void Gradient(Rect r, Color[] stops, float z = -0.1f)
        {
            int n = stops.Length - 1;
            for (int k = 0; k < n; k++)
            {
                float x0 = Mathf.Lerp(r.xMin, r.xMax, k / (float)n), x1 = Mathf.Lerp(r.xMin, r.xMax, (k + 1) / (float)n);
                int b = _v.Count;
                _v.Add(P(x0, r.yMax, z)); _v.Add(P(x0, r.yMin, z));
                _v.Add(P(x1, r.yMin, z)); _v.Add(P(x1, r.yMax, z));
                _c.Add(stops[k]); _c.Add(stops[k]); _c.Add(stops[k + 1]); _c.Add(stops[k + 1]);
                _t.Add(b); _t.Add(b + 1); _t.Add(b + 2);
                _t.Add(b); _t.Add(b + 2); _t.Add(b + 3);
            }
        }

        /// <summary>Segmento de reta com espessura (para gráficos).</summary>
        public void Segment(Vector2 a, Vector2 b, float width, Color c, float z = -0.2f)
        {
            var d = b - a;
            if (d.sqrMagnitude < 1e-8f) return;
            var nrm = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
            int k = _v.Count;
            _v.Add(P(a.x - nrm.x, a.y - nrm.y, z)); _v.Add(P(a.x + nrm.x, a.y + nrm.y, z));
            _v.Add(P(b.x + nrm.x, b.y + nrm.y, z)); _v.Add(P(b.x - nrm.x, b.y - nrm.y, z));
            for (int i = 0; i < 4; i++) _c.Add(c);
            // os dois sentidos, para não depender da orientação do segmento
            _t.Add(k); _t.Add(k + 1); _t.Add(k + 2); _t.Add(k); _t.Add(k + 2); _t.Add(k + 3);
            _t.Add(k); _t.Add(k + 2); _t.Add(k + 1); _t.Add(k); _t.Add(k + 3); _t.Add(k + 2);
        }

        /// <summary>Texto; size = altura da letra em unidades do painel.</summary>
        public void Text(Rect r, string s, float size, Color c, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            if (string.IsNullOrEmpty(s)) return;
            TextMesh tm;
            if (_textUsed < _texts.Count) tm = _texts[_textUsed];
            else
            {
                var go = new GameObject("Texto");
                go.transform.SetParent(transform, false);
                tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = FontSize;
                tm.richText = false;
                if (_font != null) go.GetComponent<MeshRenderer>().sharedMaterial = _font.material;
                _texts.Add(tm);
                _textCache.Add(null);
            }
            int idx = _textUsed++;
            if (!tm.gameObject.activeSelf) tm.gameObject.SetActive(true);
            if (!ReferenceEquals(_textCache[idx], s) && _textCache[idx] != s) { tm.text = s; _textCache[idx] = s; }
            tm.characterSize = size * 10f / FontSize;
            tm.color = c;
            tm.anchor = anchor;
            tm.alignment = anchor == TextAnchor.UpperCenter || anchor == TextAnchor.MiddleCenter || anchor == TextAnchor.LowerCenter
                ? TextAlignment.Center
                : (anchor == TextAnchor.UpperRight || anchor == TextAnchor.MiddleRight || anchor == TextAnchor.LowerRight ? TextAlignment.Right : TextAlignment.Left);
            float x = anchor switch
            {
                TextAnchor.UpperCenter or TextAnchor.MiddleCenter or TextAnchor.LowerCenter => r.center.x,
                TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => r.xMax,
                _ => r.xMin,
            };
            float y = anchor switch
            {
                TextAnchor.UpperLeft or TextAnchor.UpperCenter or TextAnchor.UpperRight => r.yMin,
                TextAnchor.LowerLeft or TextAnchor.LowerCenter or TextAnchor.LowerRight => r.yMax,
                _ => r.center.y,
            };
            tm.transform.localPosition = P(x, y, -0.5f);
        }

        public bool Hover(Rect r) => PointerValid && r.Contains(Pointer);

        /// <summary>Botão: devolve true no quadro em que é apertado.</summary>
        public bool Button(Rect r, string label, bool selected = false, float size = 3.6f)
        {
            bool hover = Hover(r);
            Box(r, selected ? ButtonOn : hover ? ButtonHover : ButtonCol, -0.1f);
            Text(r, label, size, selected ? Color.white : TextCol, TextAnchor.MiddleCenter);
            return hover && PressedThisFrame;
        }

        /// <summary>Botão de segurar: devolve true enquanto estiver apertado.</summary>
        public bool HoldButton(Rect r, string label, float size = 4.5f)
        {
            bool hover = Hover(r);
            bool on = hover && Held;
            Box(r, on ? ButtonOn : hover ? ButtonHover : ButtonCol, -0.1f);
            Text(r, label, size, TextCol, TextAnchor.MiddleCenter);
            return on;
        }
    }
}
