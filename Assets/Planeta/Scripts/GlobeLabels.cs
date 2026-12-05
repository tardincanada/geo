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
            /// <summary>Código do nome; o texto vem do arquivo de idioma (Resources/idiomas/nomes_&lt;idioma&gt;.txt).</summary>
            public string Id; public float Lat, Lon; public Kind Kind;
            public Label(string id, float lat, float lon, Kind kind) { Id = id; Lat = lat; Lon = lon; Kind = kind; }
        }

        Font _font;
        Camera _cam;
        readonly List<TextMesh> _items = new List<TextMesh>();
        readonly List<Vector3> _normals = new List<Vector3>();
        string _setKey, _setLang;

        public void Init(Font font, Camera cam) { _font = font; _cam = cam; }

        /// <summary>Troca o conjunto de nomes ("terra" ou o id da era). Sem conjunto, nada aparece.</summary>
        public void SetSet(string key)
        {
            if (key == _setKey && _setLang == Language) return;
            _setLang = Language;
            _setKey = key;
            foreach (var t in _items) if (t != null) Destroy(t.gameObject);
            _items.Clear(); _normals.Clear();
            if (_font == null || key == null || !Sets.TryGetValue(key, out var list)) return;
            foreach (var l in list)
            {
                string text = Text(l.Id);
                var go = new GameObject("Nome: " + text);
                go.transform.SetParent(transform, false);
                var n = GlobeRenderer.LatLonToLocal(l.Lat, l.Lon);
                // um pouco acima do relevo exagerado (montanhas chegam a ~3% do raio)
                go.transform.localPosition = n * (l.Kind == Kind.Mountains ? 1.05f : 1.035f);
                var tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = 64;
                tm.text = text.Replace(' ', '\u00A0');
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

        // ---------- Idioma ----------

        /// <summary>Idioma dos nomes (arquivo Resources/idiomas/nomes_&lt;Language&gt;.txt); cai no pt-BR se faltar.</summary>
        public static string Language = "pt-BR";
        static Dictionary<string, string> _texts;
        static string _textsLang;

        /// <summary>Texto do nome no idioma escolhido; sem tradução, o do pt-BR; sem nenhum, o próprio código.</summary>
        public static string Text(string id)
        {
            if (_texts == null || _textsLang != Language)
            {
                _textsLang = Language;
                _texts = new Dictionary<string, string>();
                Read("pt-BR", _texts);
                if (Language != "pt-BR") Read(Language, _texts);   // a tradução substitui o que tiver
            }
            return _texts.TryGetValue(id, out var t) ? t : id;
        }

        static void Read(string lang, Dictionary<string, string> into)
        {
            var a = Resources.Load<TextAsset>("idiomas/nomes_" + lang);
            if (a == null) { Debug.LogWarning($"Planeta: arquivo de nomes idiomas/nomes_{lang} não encontrado."); return; }
            foreach (var raw in a.text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                into[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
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
                new Label("america_do_sul", -15f, -58f, Kind.Continent),
                new Label("america_do_norte", 45f, -100f, Kind.Continent),
                new Label("africa", 5f, 20f, Kind.Continent),
                new Label("europa", 52f, 20f, Kind.Continent),
                new Label("asia", 50f, 90f, Kind.Continent),
                new Label("oceania", -25f, 134f, Kind.Continent),
                new Label("antartida", -80f, 30f, Kind.Continent),
                new Label("oceano_pacifico", 0f, -150f, Kind.Ocean),
                new Label("oceano_pacifico", 20f, 165f, Kind.Ocean),
                new Label("oceano_atlantico", 25f, -40f, Kind.Ocean),
                new Label("oceano_atlantico", -25f, -15f, Kind.Ocean),
                new Label("oceano_indico", -20f, 80f, Kind.Ocean),
                new Label("oceano_antartico", -62f, -60f, Kind.Ocean),
                new Label("oceano_artico", 84f, 0f, Kind.Ocean),
                new Label("mar_mediterraneo", 35.5f, 18f, Kind.Sea),
                new Label("mar_do_caribe", 15f, -75f, Kind.Sea),
                new Label("golfo_do_mexico", 25f, -90f, Kind.Sea),
                new Label("mar_arabico", 15f, 63f, Kind.Sea),
                new Label("baia_de_bengala", 14f, 88f, Kind.Sea),
                new Label("mar_da_china_meridional", 13f, 114f, Kind.Sea),
                new Label("mar_do_norte", 56f, 3f, Kind.Sea),
                new Label("mar_baltico", 58f, 19.5f, Kind.Sea),
                new Label("mar_negro", 43f, 34f, Kind.Sea),
                new Label("mar_caspio", 42f, 50.5f, Kind.Sea),
                new Label("mar_vermelho", 20f, 38.5f, Kind.Sea),
                new Label("baia_de_hudson", 60f, -86f, Kind.Sea),
                new Label("mar_de_bering", 58f, -178f, Kind.Sea),
                new Label("mar_de_weddell", -72f, -45f, Kind.Sea),
                new Label("andes", -20f, -68f, Kind.Mountains),
                new Label("montanhas_rochosas", 43f, -110f, Kind.Mountains),
                new Label("himalaia", 28.5f, 85f, Kind.Mountains),
                new Label("planalto_tibetano", 33f, 88f, Kind.Mountains),
                new Label("alpes", 46.3f, 9f, Kind.Mountains),
                new Label("montes_urais", 58f, 59f, Kind.Mountains),
                new Label("apalaches", 38f, -80f, Kind.Mountains),
                new Label("grande_vale_do_rift", 0f, 36f, Kind.Mountains),
                new Label("groenlandia", 72f, -40f, Kind.Region),
                new Label("saara", 22f, 8f, Kind.Region),
                new Label("amazonia", -4f, -62f, Kind.Region),
            },
            // posições lidas dos mapas PALEOMAP (coordenadas da época)
            ["pangeia"] = new[]
            {
                new Label("pangeia", 5f, -5f, Kind.Continent),
                new Label("laurasia", 50f, 40f, Kind.Continent),
                new Label("gondwana", -45f, 15f, Kind.Continent),
                new Label("oceano_pantalassa", 0f, -120f, Kind.Ocean),
                new Label("oceano_pantalassa", 15f, 160f, Kind.Ocean),
                new Label("oceano_paleo_tetis", 15f, 62f, Kind.Ocean),
                new Label("neotetis", -18f, 52f, Kind.Sea),
                new Label("cimmeria", -5f, 66f, Kind.Region),
                new Label("siberia", 66f, 70f, Kind.Region),
                new Label("china_do_norte", 33f, 100f, Kind.Region),
                new Label("china_do_sul", 5f, 98f, Kind.Region),
                new Label("montes_centrais_da_pangeia", 22f, -8f, Kind.Mountains),
                new Label("montes_urais", 52f, 58f, Kind.Mountains),
                new Label("cordilheira_gondwanica", -38f, -40f, Kind.Mountains),
            },
            ["cretaceo"] = new[]
            {
                new Label("laramidia", 70f, -125f, Kind.Continent),
                new Label("apalachia", 55f, -38f, Kind.Continent),
                new Label("america_do_sul", -15f, -42f, Kind.Continent),
                new Label("africa", -22f, 24f, Kind.Continent),
                new Label("eurasia", 52f, 100f, Kind.Continent),
                new Label("europa_ilhas", 50f, 18f, Kind.Region),
                new Label("india", -35f, 54f, Kind.Continent),
                new Label("madagascar", -40f, 36f, Kind.Region),
                new Label("australia", -45f, 122f, Kind.Continent),
                new Label("antartida", -76f, 30f, Kind.Continent),
                new Label("oceano_pacifico", 5f, -150f, Kind.Ocean),
                new Label("oceano_pacifico", 10f, 170f, Kind.Ocean),
                new Label("mar_de_tetis", 30f, 50f, Kind.Ocean),
                new Label("atlantico_norte", 30f, -25f, Kind.Ocean),
                new Label("atlantico_sul", -30f, -12f, Kind.Sea),
                new Label("oceano_indico", -45f, 78f, Kind.Ocean),
                new Label("mar_interior_ocidental", 40f, -69f, Kind.Sea),
                new Label("mar_transaariano", 5f, 11f, Kind.Sea),
                new Label("andes", -28f, -54f, Kind.Mountains),
                new Label("cordilheira_de_sevier", 45f, -82f, Kind.Mountains),
            },
            ["eoceno"] = new[]
            {
                new Label("america_do_norte", 50f, -98f, Kind.Continent),
                new Label("america_do_sul", -15f, -52f, Kind.Continent),
                new Label("africa", 5f, 20f, Kind.Continent),
                new Label("europa", 52f, 15f, Kind.Continent),
                new Label("asia", 58f, 95f, Kind.Continent),
                new Label("india", -3f, 72f, Kind.Continent),
                new Label("australia", -42f, 128f, Kind.Continent),
                new Label("antartida_sem_gelo", -78f, 30f, Kind.Continent),
                new Label("groenlandia", 67f, -15f, Kind.Region),
                new Label("oceano_pacifico", 10f, -150f, Kind.Ocean),
                new Label("oceano_pacifico", 10f, 170f, Kind.Ocean),
                new Label("oceano_atlantico", 25f, -45f, Kind.Ocean),
                new Label("oceano_atlantico", -30f, -15f, Kind.Ocean),
                new Label("oceano_indico", -25f, 75f, Kind.Ocean),
                new Label("oceano_artico", 85f, 0f, Kind.Ocean),
                new Label("mar_de_tetis", 12f, 52f, Kind.Sea),
                new Label("estreito_de_turgai", 45f, 43f, Kind.Sea),
                new Label("passagem_de_drake_fechada", -60f, -55f, Kind.Sea),
                new Label("andes", -25f, -62f, Kind.Mountains),
                new Label("montanhas_rochosas", 45f, -103f, Kind.Mountains),
            },
            ["glacial"] = new[]
            {
                new Label("america_do_sul", -15f, -58f, Kind.Continent),
                new Label("america_do_norte", 38f, -100f, Kind.Continent),
                new Label("africa", 5f, 20f, Kind.Continent),
                new Label("europa", 48f, 20f, Kind.Continent),
                new Label("asia", 50f, 95f, Kind.Continent),
                new Label("antartida", -80f, 30f, Kind.Continent),
                new Label("manto_de_gelo_laurentide", 60f, -90f, Kind.Region),
                new Label("manto_da_cordilheira", 56f, -125f, Kind.Region),
                new Label("manto_fenoscandinavo", 68f, 25f, Kind.Region),
                new Label("manto_de_barents_kara", 74f, 50f, Kind.Region),
                new Label("beringia", 65f, -170f, Kind.Region),
                new Label("sunda", 3f, 108f, Kind.Region),
                new Label("sahul", -15f, 135f, Kind.Continent),
                new Label("doggerland", 55f, 3f, Kind.Region),
                new Label("oceano_pacifico", 0f, -150f, Kind.Ocean),
                new Label("oceano_pacifico", 20f, 165f, Kind.Ocean),
                new Label("oceano_atlantico", 25f, -40f, Kind.Ocean),
                new Label("oceano_atlantico", -25f, -15f, Kind.Ocean),
                new Label("oceano_indico", -20f, 80f, Kind.Ocean),
                new Label("oceano_antartico", -60f, -60f, Kind.Ocean),
                new Label("mar_mediterraneo", 35.5f, 18f, Kind.Sea),
                new Label("andes", -20f, -68f, Kind.Mountains),
                new Label("himalaia", 28.5f, 85f, Kind.Mountains),
                new Label("planalto_tibetano", 33f, 88f, Kind.Mountains),
            },
        };
    }
}
