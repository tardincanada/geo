using System.Collections.Generic;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Camada didática: nomes das grandes formações (continentes, oceanos, mares, cordilheiras) presos ao globo.
    /// As posições estão na geografia do mapa (para uma era, nas coordenadas do mapa daquela época), então os nomes
    /// giram com o globo, inclusive com um novo polo. Cada nome fica de frente para quem olha e some quando está
    /// do outro lado do planeta.
    /// </summary>
    public class GlobeLabels : MonoBehaviour
    {
        /// <summary>Region: desertos, florestas, ilhas grandes e outras regiões conhecidas.</summary>
        public enum Kind { Continent, Ocean, Sea, Mountains, Region }

        public struct Label
        {
            public string Name; public float Lat, Lon; public Kind Kind;
            public Label(string name, float lat, float lon, Kind kind) { Name = name; Lat = lat; Lon = lon; Kind = kind; }
        }

        Font _font;
        Camera _cam;
        readonly List<TextMesh> _items = new List<TextMesh>();
        readonly List<Vector3> _normals = new List<Vector3>();
        string _setKey;

        public void Init(Font font, Camera cam) { _font = font; _cam = cam; }

        /// <summary>Troca o conjunto de nomes ("terra" ou o id da era). Sem conjunto, nada aparece.</summary>
        public void SetSet(string key)
        {
            if (key == _setKey) return;
            _setKey = key;
            foreach (var t in _items) if (t != null) Destroy(t.gameObject);
            _items.Clear(); _normals.Clear();
            if (_font == null || key == null || !Sets.TryGetValue(key, out var list)) return;
            foreach (var l in list)
            {
                var go = new GameObject("Nome: " + l.Name);
                go.transform.SetParent(transform, false);
                var n = GlobeRenderer.LatLonToLocal(l.Lat, l.Lon);
                // um pouco acima do relevo exagerado (montanhas chegam a ~3% do raio)
                go.transform.localPosition = n * (l.Kind == Kind.Mountains ? 1.05f : 1.035f);
                var tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = 64;
                tm.text = l.Name.Replace(' ', ' ');
                tm.anchor = TextAnchor.MiddleCenter;
                tm.alignment = TextAlignment.Center;
                tm.fontStyle = l.Kind == Kind.Continent || l.Kind == Kind.Ocean ? FontStyle.Bold : (l.Kind == Kind.Sea ? FontStyle.Italic : FontStyle.Normal);
                tm.color = ColorOf(l.Kind);
                // altura das letras em unidades do globo (raio = 1); como no painel, characterSize = altura * 10 / fontSize
                float h = l.Kind == Kind.Continent || l.Kind == Kind.Ocean ? 0.05f : 0.032f;
                tm.characterSize = h * 10f / tm.fontSize;
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = _font.material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                _items.Add(tm); _normals.Add(n);
            }
        }

        static Color ColorOf(Kind k)
        {
            switch (k)
            {
                case Kind.Continent: return new Color(1f, 0.96f, 0.85f);
                case Kind.Ocean: return new Color(0.70f, 0.86f, 1f);
                case Kind.Sea: return new Color(0.62f, 0.95f, 0.98f);
                case Kind.Region: return new Color(0.80f, 0.95f, 0.70f);
                default: return new Color(1f, 0.80f, 0.55f);
            }
        }

        void LateUpdate()
        {
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;
            var camPos = _cam.transform.position;
            var up = _cam.transform.up;
            for (int i = 0; i < _items.Count; i++)
            {
                var t = _items[i].transform;
                var nWorld = transform.TransformDirection(_normals[i]);
                var toCam = camPos - t.position;
                // só do lado de cá do globo (e não rente ao horizonte, onde o texto fica ilegível)
                bool visible = Vector3.Dot(nWorld.normalized, toCam.normalized) > 0.15f;
                if (t.gameObject.activeSelf != visible) t.gameObject.SetActive(visible);
                if (!visible) continue;
                t.rotation = Quaternion.LookRotation(-toCam, up);
            }
        }

        // ---------- Nomes por época (graus de latitude e longitude no mapa daquela época) ----------

        public static readonly Dictionary<string, Label[]> Sets = new Dictionary<string, Label[]>
        {
            ["terra"] = new[]
            {
                new Label("América do Sul", -15f, -58f, Kind.Continent),
                new Label("América do Norte", 45f, -100f, Kind.Continent),
                new Label("África", 5f, 20f, Kind.Continent),
                new Label("Europa", 52f, 20f, Kind.Continent),
                new Label("Ásia", 50f, 90f, Kind.Continent),
                new Label("Oceania", -25f, 134f, Kind.Continent),
                new Label("Antártida", -80f, 30f, Kind.Continent),
                new Label("Oceano Pacífico", 0f, -150f, Kind.Ocean),
                new Label("Oceano Pacífico", 20f, 165f, Kind.Ocean),
                new Label("Oceano Atlântico", 25f, -40f, Kind.Ocean),
                new Label("Oceano Atlântico", -25f, -15f, Kind.Ocean),
                new Label("Oceano Índico", -20f, 80f, Kind.Ocean),
                new Label("Oceano Antártico", -62f, -60f, Kind.Ocean),
                new Label("Oceano Ártico", 84f, 0f, Kind.Ocean),
                new Label("Mar Mediterrâneo", 35.5f, 18f, Kind.Sea),
                new Label("Mar do Caribe", 15f, -75f, Kind.Sea),
                new Label("Golfo do México", 25f, -90f, Kind.Sea),
                new Label("Mar Arábico", 15f, 63f, Kind.Sea),
                new Label("Baía de Bengala", 14f, 88f, Kind.Sea),
                new Label("Mar da China Meridional", 13f, 114f, Kind.Sea),
                new Label("Mar do Norte", 56f, 3f, Kind.Sea),
                new Label("Mar Báltico", 58f, 19.5f, Kind.Sea),
                new Label("Mar Negro", 43f, 34f, Kind.Sea),
                new Label("Mar Cáspio", 42f, 50.5f, Kind.Sea),
                new Label("Mar Vermelho", 20f, 38.5f, Kind.Sea),
                new Label("Baía de Hudson", 60f, -86f, Kind.Sea),
                new Label("Mar de Bering", 58f, -178f, Kind.Sea),
                new Label("Mar de Weddell", -72f, -45f, Kind.Sea),
                new Label("Andes", -20f, -68f, Kind.Mountains),
                new Label("Montanhas Rochosas", 43f, -110f, Kind.Mountains),
                new Label("Himalaia", 28.5f, 85f, Kind.Mountains),
                new Label("Planalto Tibetano", 33f, 88f, Kind.Mountains),
                new Label("Alpes", 46.3f, 9f, Kind.Mountains),
                new Label("Montes Urais", 58f, 59f, Kind.Mountains),
                new Label("Apalaches", 38f, -80f, Kind.Mountains),
                new Label("Grande Vale do Rift", 0f, 36f, Kind.Mountains),
                new Label("Groenlândia", 72f, -40f, Kind.Region),
                new Label("Saara", 22f, 8f, Kind.Region),
                new Label("Amazônia", -4f, -62f, Kind.Region),
            },
            // posições lidas dos mapas PALEOMAP (coordenadas da época)
            ["pangeia"] = new[]
            {
                new Label("Pangeia", 5f, -5f, Kind.Continent),
                new Label("Laurásia", 50f, 40f, Kind.Continent),
                new Label("Gondwana", -45f, 15f, Kind.Continent),
                new Label("Oceano Pantalassa", 0f, -120f, Kind.Ocean),
                new Label("Oceano Pantalassa", 15f, 160f, Kind.Ocean),
                new Label("Oceano Paleo-Tétis", 15f, 62f, Kind.Ocean),
                new Label("Neotétis", -18f, 52f, Kind.Sea),
                new Label("Cimméria", -5f, 66f, Kind.Region),
                new Label("Sibéria", 66f, 70f, Kind.Region),
                new Label("China do Norte", 33f, 100f, Kind.Region),
                new Label("China do Sul", 5f, 98f, Kind.Region),
                new Label("Montes Centrais da Pangeia", 22f, -8f, Kind.Mountains),
                new Label("Montes Urais", 52f, 58f, Kind.Mountains),
                new Label("Cordilheira Gondwânica", -38f, -40f, Kind.Mountains),
            },
            ["cretaceo"] = new[]
            {
                new Label("Laramídia", 70f, -125f, Kind.Continent),
                new Label("Apalachia", 55f, -38f, Kind.Continent),
                new Label("América do Sul", -15f, -42f, Kind.Continent),
                new Label("África", -22f, 24f, Kind.Continent),
                new Label("Eurásia", 52f, 100f, Kind.Continent),
                new Label("Europa (ilhas)", 50f, 18f, Kind.Region),
                new Label("Índia", -35f, 54f, Kind.Continent),
                new Label("Madagascar", -40f, 36f, Kind.Region),
                new Label("Austrália", -45f, 122f, Kind.Continent),
                new Label("Antártida", -76f, 30f, Kind.Continent),
                new Label("Oceano Pacífico", 5f, -150f, Kind.Ocean),
                new Label("Oceano Pacífico", 10f, 170f, Kind.Ocean),
                new Label("Mar de Tétis", 30f, 50f, Kind.Ocean),
                new Label("Atlântico Norte", 30f, -25f, Kind.Ocean),
                new Label("Atlântico Sul", -30f, -12f, Kind.Sea),
                new Label("Oceano Índico", -45f, 78f, Kind.Ocean),
                new Label("Mar Interior Ocidental", 40f, -69f, Kind.Sea),
                new Label("Mar Transaariano", 5f, 11f, Kind.Sea),
                new Label("Andes", -28f, -54f, Kind.Mountains),
                new Label("Cordilheira de Sevier", 45f, -82f, Kind.Mountains),
            },
            ["eoceno"] = new[]
            {
                new Label("América do Norte", 50f, -98f, Kind.Continent),
                new Label("América do Sul", -15f, -52f, Kind.Continent),
                new Label("África", 5f, 20f, Kind.Continent),
                new Label("Europa", 52f, 15f, Kind.Continent),
                new Label("Ásia", 58f, 95f, Kind.Continent),
                new Label("Índia", -3f, 72f, Kind.Continent),
                new Label("Austrália", -42f, 128f, Kind.Continent),
                new Label("Antártida (sem gelo)", -78f, 30f, Kind.Continent),
                new Label("Groenlândia", 67f, -15f, Kind.Region),
                new Label("Oceano Pacífico", 10f, -150f, Kind.Ocean),
                new Label("Oceano Pacífico", 10f, 170f, Kind.Ocean),
                new Label("Oceano Atlântico", 25f, -45f, Kind.Ocean),
                new Label("Oceano Atlântico", -30f, -15f, Kind.Ocean),
                new Label("Oceano Índico", -25f, 75f, Kind.Ocean),
                new Label("Oceano Ártico", 85f, 0f, Kind.Ocean),
                new Label("Mar de Tétis", 12f, 52f, Kind.Sea),
                new Label("Estreito de Turgai", 45f, 43f, Kind.Sea),
                new Label("Passagem de Drake (fechada)", -60f, -55f, Kind.Sea),
                new Label("Andes", -25f, -62f, Kind.Mountains),
                new Label("Montanhas Rochosas", 45f, -103f, Kind.Mountains),
            },
            ["glacial"] = new[]
            {
                new Label("América do Sul", -15f, -58f, Kind.Continent),
                new Label("América do Norte", 38f, -100f, Kind.Continent),
                new Label("África", 5f, 20f, Kind.Continent),
                new Label("Europa", 48f, 20f, Kind.Continent),
                new Label("Ásia", 50f, 95f, Kind.Continent),
                new Label("Antártida", -80f, 30f, Kind.Continent),
                new Label("Manto de gelo Laurentide", 60f, -90f, Kind.Region),
                new Label("Manto da Cordilheira", 56f, -125f, Kind.Region),
                new Label("Manto Fenoscandinavo", 68f, 25f, Kind.Region),
                new Label("Manto de Barents-Kara", 74f, 50f, Kind.Region),
                new Label("Beríngia", 65f, -170f, Kind.Region),
                new Label("Sunda", 3f, 108f, Kind.Region),
                new Label("Sahul", -15f, 135f, Kind.Continent),
                new Label("Doggerland", 55f, 3f, Kind.Region),
                new Label("Oceano Pacífico", 0f, -150f, Kind.Ocean),
                new Label("Oceano Pacífico", 20f, 165f, Kind.Ocean),
                new Label("Oceano Atlântico", 25f, -40f, Kind.Ocean),
                new Label("Oceano Atlântico", -25f, -15f, Kind.Ocean),
                new Label("Oceano Índico", -20f, 80f, Kind.Ocean),
                new Label("Oceano Antártico", -60f, -60f, Kind.Ocean),
                new Label("Mar Mediterrâneo", 35.5f, 18f, Kind.Sea),
                new Label("Andes", -20f, -68f, Kind.Mountains),
                new Label("Himalaia", 28.5f, 85f, Kind.Mountains),
                new Label("Planalto Tibetano", 33f, 88f, Kind.Mountains),
            },
        };
    }
}
