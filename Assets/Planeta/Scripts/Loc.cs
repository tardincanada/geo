using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Idiomas do jogo. Todo texto da interface vem de Resources/idiomas/ui_&lt;idioma&gt;.txt (formato "chave = texto",
    /// "\n" no texto vira quebra de linha) e os nomes no globo de nomes_&lt;idioma&gt;.txt (ver GlobeLabels).
    /// Para acrescentar um idioma basta copiar ui_pt-BR.txt e nomes_pt-BR.txt com o código novo (ex.: ui_es.txt,
    /// nomes_es.txt) e traduzir o que vem depois do '='; ele aparece sozinho no seletor (aba Tempo).
    /// Chave sem tradução cai no pt-BR; sem nenhuma, aparece a própria chave (fácil de achar o que falta).
    /// A escolha fica salva entre as sessões (PlayerPrefs "idioma").
    /// </summary>
    public static class Loc
    {
        public const string Base = "pt-BR";
        const string PrefKey = "idioma";

        static volatile Dictionary<string, string> _dict;
        static string _lang;
        static List<(string code, string name)> _languages;

        /// <summary>Muda a cada troca de idioma (quem guarda texto pronto compara para refazer).</summary>
        public static int Version { get; private set; }

        public static string Language { get { Ensure(); return _lang ?? Base; } }

        /// <summary>Separador decimal do idioma (vírgula em pt-BR, ponto em inglês).</summary>
        public static char DecimalSep { get; private set; } = ',';

        /// <summary>Carrega o idioma salvo (ou o do sistema, na primeira vez). Chamar no início, na thread principal.</summary>
        public static void Init()
        {
            if (_dict != null) return;
            string code = null;
            try { code = PlayerPrefs.GetString(PrefKey, ""); } catch { }
            if (string.IsNullOrEmpty(code))
                code = Application.systemLanguage == SystemLanguage.Portuguese ? Base : "en";
            Load(code);
        }

        static void Ensure()
        {
            if (_dict != null) return;
            try { Init(); } catch { }   // fora da thread principal o Unity não deixa carregar: devolve as chaves
        }

        /// <summary>Troca o idioma e guarda a escolha.</summary>
        public static void SetLanguage(string code)
        {
            Load(code);
            try { PlayerPrefs.SetString(PrefKey, _lang); PlayerPrefs.Save(); } catch { }
        }

        static void Load(string code)
        {
            var d = new Dictionary<string, string>();
            ReadFile("idiomas/ui_" + Base, d);
            if (code != Base && !ReadFile("idiomas/ui_" + code, d)) code = Base;   // idioma que não existe: fica no pt-BR
            _lang = code;
            DecimalSep = d.TryGetValue("idioma.decimal", out var sep) && sep.Length > 0 ? sep[0] : '.';
            _dict = d;
            Version++;
        }

        /// <summary>Idiomas disponíveis (código, nome no próprio idioma), o pt-BR primeiro.</summary>
        public static List<(string code, string name)> Languages
        {
            get
            {
                if (_languages != null) return _languages;
                var list = new List<(string, string)>();
                foreach (var a in Resources.LoadAll<TextAsset>("idiomas"))
                {
                    if (!a.name.StartsWith("ui_")) continue;
                    string code = a.name.Substring(3);
                    var d = new Dictionary<string, string>();
                    Parse(a.text, d);
                    list.Add((code, d.TryGetValue("idioma.nome", out var n) ? n : code));
                }
                list.Sort((x, y) => x.Item1 == Base ? -1 : y.Item1 == Base ? 1 : string.CompareOrdinal(x.Item1, y.Item1));
                return _languages = list;
            }
        }

        /// <summary>Texto da chave no idioma atual.</summary>
        public static string T(string key)
        {
            Ensure();
            var d = _dict;
            return d != null && d.TryGetValue(key, out var s) ? s : key;
        }

        /// <summary>Texto com valores: {0}, {1}... no arquivo de idioma.</summary>
        public static string T(string key, params object[] args)
        {
            string f = T(key);
            try { return string.Format(CultureInfo.InvariantCulture, f, args); }
            catch (FormatException) { return f; }
        }

        /// <summary>Número com o separador decimal do idioma.</summary>
        public static string Num(float v, string fmt)
        {
            Ensure();
            var s = v.ToString(fmt, CultureInfo.InvariantCulture);
            return DecimalSep == '.' ? s : s.Replace('.', DecimalSep);
        }

        public static string Num(double v, string fmt) => Num((float)v, fmt);

        /// <summary>Lê um arquivo "chave = texto" de Resources para o dicionário (o que já existir é substituído).</summary>
        public static bool ReadFile(string resource, Dictionary<string, string> into)
        {
            var a = Resources.Load<TextAsset>(resource);
            if (a == null) { Debug.LogWarning($"Planeta: arquivo de idioma {resource} não encontrado."); return false; }
            Parse(a.text, into);
            return true;
        }

        static void Parse(string text, Dictionary<string, string> into)
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                into[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim().Replace("\\n", "\n");
            }
        }
    }
}
