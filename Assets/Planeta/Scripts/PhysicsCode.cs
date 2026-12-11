using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Planeta
{
    /// <summary>
    /// Impressão digital do código da física e dos dados que entram na partida dos cenários. Muda sozinha quando
    /// alguém mexe na física (não precisa lembrar de aumentar um número de versão): os cenários prontos calculados
    /// com o código antigo deixam de valer e o jogo recalcula o equilíbrio, até que sejam preparados de novo
    /// (Planeta > Preparar cenários prontos).
    ///
    /// Entra: todo .cs de Scripts menos os de tela (globo, painel, controles, partículas, imagens, nomes) e o
    /// arquivo de partidas; o compute shader da atmosfera; os dados de Resources usados na partida (relevo, vento,
    /// sal, chuva, mar e gelo observados, vegetação, eras). Comentários e espaços não contam: mexer só no texto
    /// das explicações não invalida nada.
    ///
    /// No editor é calculada dos arquivos; no executável vem de StreamingAssets/cenarios/codigo.txt (gravado por
    /// BuildGame). Sem esse arquivo (jogo antigo), Current é null e os cenários prontos valem como estão.
    /// </summary>
    public static class PhysicsCode
    {
        /// <summary>Arquivos de Scripts que não são física (prefixos do nome).</summary>
        static readonly string[] ScreenOnly =
        {
            "GlobeRenderer", "GlobeLabels", "GlobeGrid", "UiPanel", "AppInput", "CurrentParticles", "SurfaceImagery", "KoppenRaster",
            "SimulationController.cs", "SimulationController.Panel", "SimulationController.Relief", "SimulationController.Scenario",
            "SimulationController.SaveGame", "SaveGame", "PhysicsCode", "ReliefMap", "VrSetup",
            "SimulationController.Layers", "WindParticles",
        };

        /// <summary>Dados de Resources que entram na partida (prefixos).</summary>
        static readonly string[] DataFiles =
        {
            "noaa_etopo", "noaa_evap", "noaa_precip", "noaa_sst", "noaa_taux", "noaa_tauy", "noaa_veg", "noaa_woa_salt",
            "obs_gelo", "obs_t2m_terra", "earth_1deg", "paleo_",
        };

        public const string FileName = "codigo.txt";
        static string _cached;
        static bool _done;

        /// <summary>Impressão digital atual (16 dígitos hexadecimais), ou null se não der para saber.</summary>
        public static string Current
        {
            get
            {
                if (_done) return _cached;
                _done = true;
#if UNITY_EDITOR
                try { _cached = Compute(UnityEngine.Application.dataPath); } catch (Exception e) { UnityEngine.Debug.LogWarning("Planeta: impressão digital da física: " + e.Message); }
#else
                try
                {
                    string p = Path.Combine(UnityEngine.Application.streamingAssetsPath, "cenarios", FileName);
                    if (File.Exists(p)) _cached = File.ReadAllText(p).Trim();
                }
                catch (Exception) { }
#endif
                return _cached;
            }
        }

        /// <summary>Esquece o valor guardado (depois de recompilar no editor ele é recalculado sozinho).</summary>
        public static void Invalidate() { _done = false; _cached = null; }

        /// <summary>Calcula a partir da pasta Assets do projeto.</summary>
        public static string Compute(string assetsDir)
        {
            ulong h = 14695981039346656037UL;
            void Add(byte b) { h ^= b; h *= 1099511628211UL; }
            void AddStr(string s) { foreach (var b in Encoding.UTF8.GetBytes(s)) Add(b); Add(0); }

            string scripts = Path.Combine(assetsDir, "Planeta", "Scripts");
            foreach (var f in Directory.GetFiles(scripts, "*.cs").OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
            {
                string name = Path.GetFileName(f);
                if (ScreenOnly.Any(p => name.StartsWith(p, StringComparison.Ordinal))) continue;
                AddStr(name); AddStr(Normalize(File.ReadAllText(f)));
            }
            string res = Path.Combine(assetsDir, "Planeta", "Resources");
            string cs = Path.Combine(res, "AtmosphereDynamics.compute");
            if (File.Exists(cs)) { AddStr("AtmosphereDynamics.compute"); AddStr(Normalize(File.ReadAllText(cs))); }
            foreach (var f in Directory.GetFiles(res, "*.bytes").OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
            {
                string name = Path.GetFileName(f);
                if (!DataFiles.Any(p => name.StartsWith(p, StringComparison.Ordinal))) continue;
                AddStr(name);
                foreach (var b in File.ReadAllBytes(f)) Add(b);
            }
            return h.ToString("x16");
        }

        /// <summary>Tira comentários (// e /* */) e todos os espaços; o que está entre aspas fica como está.</summary>
        public static string Normalize(string src)
        {
            var sb = new StringBuilder(src.Length);
            int i = 0, n = src.Length;
            while (i < n)
            {
                char c = src[i];
                if (c == '/' && i + 1 < n && src[i + 1] == '/') { while (i < n && src[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < n && src[i + 1] == '*') { i += 2; while (i + 1 < n && !(src[i] == '*' && src[i + 1] == '/')) i++; i += 2; continue; }
                if (c == '"' || c == '\'')
                {
                    bool verbatim = c == '"' && i > 0 && src[i - 1] == '@';
                    sb.Append(c); i++;
                    while (i < n)
                    {
                        char d = src[i];
                        sb.Append(d); i++;
                        if (!verbatim && d == '\\' && i < n) { sb.Append(src[i]); i++; continue; }
                        if (d == c)
                        {
                            if (verbatim && i < n && src[i] == '"') { sb.Append('"'); i++; continue; }   // "" dentro de @"..."
                            break;
                        }
                        if (d == '\n' && c == '\'') break;
                    }
                    continue;
                }
                if (!char.IsWhiteSpace(c)) sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }
}
