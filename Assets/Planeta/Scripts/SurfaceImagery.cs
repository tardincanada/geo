using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace Planeta
{
    /// <summary>
    /// Imagens da superfície vista do espaço, uma por mês (12), lidas de StreamingAssets/&lt;pasta&gt;/mes_01.jpg ... mes_12.jpg.
    /// Para a Terra: NASA Blue Marble Next Generation (2004), gerado por Tools/fetch_camadas_reais.py.
    ///
    /// As imagens são lidas só quando a camada é escolhida pela primeira vez, e a decodificação do JPEG
    /// acontece fora da thread principal (UnityWebRequestTexture), para não travar o VR.
    /// No futuro, a aparência reinterpretada a partir do clima e da vegetação simulados pode entregar
    /// texturas pelo mesmo caminho (GlobeRenderer.SetSurfaceImages), sem mudar o shader.
    /// </summary>
    public class SurfaceImagery : MonoBehaviour
    {
        public string Folder = "terra_real";
        public const int Months = 12;

        readonly Texture2D[] _tex = new Texture2D[Months];
        bool _started;
        int _loaded, _failed;

        public bool Available => File.Exists(PathOf(0));
        public int Loaded => _loaded;
        public bool Failed => _failed > 0;

        string PathOf(int m) => Path.Combine(Application.streamingAssetsPath, Folder, $"mes_{m + 1:00}.jpg");

        /// <summary>Começa a carregar (primeiro o mês pedido e o seguinte).</summary>
        public void EnsureLoading(int firstMonth)
        {
            if (_started) return;
            _started = true;
            if (!Available)
            {
                Debug.LogWarning($"[Imagens] {PathOf(0)} não encontrado (rode Tools/fetch_camadas_reais.py).");
                _failed = Months;
                return;
            }
            StartCoroutine(LoadAll(((firstMonth % Months) + Months) % Months));
        }

        IEnumerator LoadAll(int first)
        {
            // até 3 pedidos ao mesmo tempo: a memória de decodificação fica limitada
            int next = 0, running = 0;
            while (next < Months || running > 0)
            {
                while (running < 3 && next < Months)
                {
                    int m = (first + next) % Months;
                    next++; running++;
                    StartCoroutine(LoadOne(m, () => running--));
                }
                yield return null;
            }
        }

        IEnumerator LoadOne(int m, System.Action done)
        {
            var p = DownloadedTextureParams.Default;
            p.readable = false;          // só a placa de vídeo guarda a imagem
            p.mipmapChain = true;        // sem mipmaps o globo cintila de longe
            p.linearColorSpace = false;  // foto em sRGB
            using (var req = UnityWebRequestTexture.GetTexture(new System.Uri(PathOf(m)).AbsoluteUri, p))
            {
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogError($"[Imagens] mês {m + 1}: {req.error}");
                    _failed++;
                }
                else
                {
                    var t = DownloadHandlerTexture.GetContent(req);
                    t.wrapModeU = TextureWrapMode.Repeat;
                    t.wrapModeV = TextureWrapMode.Clamp;
                    t.filterMode = FilterMode.Trilinear;
                    t.anisoLevel = 8;
                    t.name = $"{Folder}_{m + 1:00}";
                    _tex[m] = t;
                    _loaded++;
                }
            }
            done();
        }

        /// <summary>
        /// Posição no ano em meses (0 = início de janeiro, 12 = fim de dezembro). Cada imagem vale para o
        /// meio do seu mês; entre dois meios, mistura as duas. Devolve falso se nada carregou ainda.
        /// </summary>
        public bool Pick(float monthPos, out Texture a, out Texture b, out float blend)
        {
            float x = monthPos - 0.5f;
            int i0 = Mathf.FloorToInt(x);
            blend = x - i0;
            i0 = ((i0 % Months) + Months) % Months;
            int i1 = (i0 + 1) % Months;
            a = _tex[i0]; b = _tex[i1];
            if (a == null && b == null)
            {
                // mês ainda carregando: mostra o mais próximo que já existe
                for (int d = 1; d < Months && a == null; d++)
                    a = _tex[(i0 + d) % Months] ?? _tex[(i0 - d + Months) % Months];
                b = null; blend = 0f;
            }
            else if (a == null) { a = b; b = null; blend = 0f; }
            else if (b == null) blend = 0f;
            return a != null;
        }

        void OnDestroy()
        {
            foreach (var t in _tex) if (t != null) Destroy(t);
        }
    }
}
