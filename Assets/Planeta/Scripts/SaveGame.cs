using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Planeta
{
    /// <summary>
    /// Partida salva (do jogador) ou cenário pronto (que vem com o jogo): o estado completo da simulação num
    /// arquivo .plsav compacto.
    ///
    /// Formato: "PLSV", versão do formato (int32), cabeçalho (lido sem descompactar o resto: nome, data, cenário,
    /// dia, chaves) e o corpo comprimido (Deflate) com seções nomeadas (clima, oceano, atmosfera, zonas, relevo,
    /// controle). Cada seção guarda os próprios dados; uma seção que falta ou não serve é pulada e aquela parte
    /// recomeça (ex.: a atmosfera aquece de novo). Os números vão com os bytes separados por posição
    /// (todos os primeiros bytes, depois todos os segundos...): o Deflate comprime bem melhor assim, sem perder nada.
    ///
    /// Versões:
    /// - FormatVersion: muda quando o layout do arquivo muda (arquivos antigos deixam de abrir).
    /// - CodeHash: impressão digital do código da física e dos dados de partida (PhysicsCode). Um cenário pronto
    ///   com outro CodeHash é ignorado (é recalculado na hora); uma partida do jogador abre assim mesmo, com aviso
    ///   (o clima se reajusta à física nova).
    /// - StartKey: a configuração do planeta na partida (malhas, relevo, parâmetros do cenário). Um cenário pronto
    ///   só vale se for igual à do cenário que está sendo aberto.
    /// </summary>
    public sealed class SaveData
    {
        public const int FormatVersion = 1;
        public const string Extension = ".plsav";

        // ---------- cabeçalho ----------
        public string Name = "";
        public DateTime SavedUtc = DateTime.UtcNow;
        /// <summary>Cenário no formato de Scenario.Code ("terra", "invertida", "era:pangeia", "polo:lat,lon[,s]").</summary>
        public string ScenarioCode = "terra";
        public string ScenarioName = "";
        public double Day;
        public float GlobalT;
        public bool IsPreset;
        public uint StartKey;
        public string CodeHash = "";
        public int ClimateN, OceanN;

        /// <summary>Seções do corpo (vazias se o arquivo foi lido só com o cabeçalho).</summary>
        public readonly Dictionary<string, byte[]> Sections = new Dictionary<string, byte[]>();
        /// <summary>Arquivo de onde veio (ao ler).</summary>
        public string Path;
        public long FileBytes;

        public bool Has(string section) => Sections.ContainsKey(section);

        public BinaryReader Open(string section) =>
            Sections.TryGetValue(section, out var b) ? new BinaryReader(new MemoryStream(b)) : null;

        public void Put(string section, Action<BinaryWriter> write)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                write(w);
                w.Flush();
                Sections[section] = ms.ToArray();
            }
        }

        // ---------- arquivo ----------

        public void Write(string path)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = new BinaryWriter(fs))
            {
                w.Write("PLSV".ToCharArray());
                w.Write(FormatVersion);
                w.Write(Name ?? ""); w.Write(SavedUtc.Ticks); w.Write(ScenarioCode ?? "terra"); w.Write(ScenarioName ?? "");
                w.Write(Day); w.Write(GlobalT); w.Write(IsPreset); w.Write(StartKey); w.Write(CodeHash ?? "");
                w.Write(ClimateN); w.Write(OceanN);
                w.Flush();
                using (var z = new DeflateStream(fs, CompressionLevel.Optimal, true))
                using (var zw = new BinaryWriter(z))
                {
                    zw.Write(Sections.Count);
                    foreach (var kv in Sections) { zw.Write(kv.Key); zw.Write(kv.Value.Length); zw.Write(kv.Value); }
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            Path = path;
            FileBytes = new FileInfo(path).Length;
        }

        /// <summary>Lê um arquivo (só o cabeçalho, para listas, ou inteiro). null se não for uma partida desta versão.</summary>
        public static SaveData Read(string path, bool headerOnly = false)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var r = new BinaryReader(fs))
                {
                    if (new string(r.ReadChars(4)) != "PLSV" || r.ReadInt32() != FormatVersion) return null;
                    var s = new SaveData
                    {
                        Name = r.ReadString(), SavedUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc), ScenarioCode = r.ReadString(), ScenarioName = r.ReadString(),
                        Day = r.ReadDouble(), GlobalT = r.ReadSingle(), IsPreset = r.ReadBoolean(), StartKey = r.ReadUInt32(), CodeHash = r.ReadString(),
                        ClimateN = r.ReadInt32(), OceanN = r.ReadInt32(), Path = path, FileBytes = fs.Length,
                    };
                    if (headerOnly) return s;
                    using (var z = new DeflateStream(fs, CompressionMode.Decompress, true))
                    using (var zr = new BinaryReader(z))
                    {
                        int n = zr.ReadInt32();
                        for (int i = 0; i < n; i++) { string k = zr.ReadString(); int len = zr.ReadInt32(); s.Sections[k] = zr.ReadBytes(len); }
                    }
                    return s;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>Versão do formato num arquivo (0 se não for partida), para avisar de partidas de versões antigas.</summary>
        public static int PeekFormat(string path)
        {
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                    return new string(r.ReadChars(4)) == "PLSV" ? r.ReadInt32() : 0;
            }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>Gravação de vetores para as partidas salvas (bytes separados por posição: comprime melhor).</summary>
    public static class StateIO
    {
        static byte[] Shuffle(byte[] b, int k)
        {
            int n = b.Length / k;
            var o = new byte[b.Length];
            for (int j = 0; j < k; j++) { int o0 = j * n; for (int i = 0; i < n; i++) o[o0 + i] = b[i * k + j]; }
            return o;
        }

        static byte[] Unshuffle(byte[] b, int k)
        {
            int n = b.Length / k;
            var o = new byte[b.Length];
            for (int j = 0; j < k; j++) { int o0 = j * n; for (int i = 0; i < n; i++) o[i * k + j] = b[o0 + i]; }
            return o;
        }

        static void Raw(BinaryWriter w, Array a, int elemBytes, int k)
        {
            if (a == null) { w.Write(-1); return; }
            w.Write(a.Length);
            var b = new byte[a.Length * elemBytes];
            Buffer.BlockCopy(a, 0, b, 0, b.Length);
            w.Write(Shuffle(b, k));
        }

        /// <summary>Lê um vetor gravado por Raw. Copia para dest se o tamanho bater; devolve false se não bater (o vetor é pulado).</summary>
        static bool Raw(BinaryReader r, Array dest, int elemBytes, int k)
        {
            int n = r.ReadInt32();
            if (n < 0) return dest == null;
            var b = Unshuffle(r.ReadBytes(n * elemBytes), k);
            if (dest == null || dest.Length != n) return false;
            Buffer.BlockCopy(b, 0, dest, 0, b.Length);
            return true;
        }

        public static void Floats(BinaryWriter w, float[] a) => Raw(w, a, 4, 4);
        public static bool Floats(BinaryReader r, float[] dest) => Raw(r, dest, 4, 4);
        public static void Doubles(BinaryWriter w, double[] a) => Raw(w, a, 8, 8);
        public static bool Doubles(BinaryReader r, double[] dest) => Raw(r, dest, 8, 8);
        public static void Bools(BinaryWriter w, bool[] a) => Raw(w, a, 1, 1);
        public static bool Bools(BinaryReader r, bool[] dest) => Raw(r, dest, 1, 1);

        /// <summary>Lê um vetor de floats de tamanho livre (null se gravado como null).</summary>
        public static float[] FloatsNew(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0) return null;
            var a = new float[n];
            Buffer.BlockCopy(Unshuffle(r.ReadBytes(n * 4), 4), 0, a, 0, n * 4);
            return a;
        }
    }
}
