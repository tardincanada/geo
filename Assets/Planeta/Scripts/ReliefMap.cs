using System;
using System.Collections.Generic;

namespace Planeta
{
    /// <summary>
    /// Mapa mestre de altitudes que o jogador edita (grade lat-lon regular; linha 0 = norte,
    /// coluna 0 = 180° O, centro dos pixels). Guarda o relevo original e uma camada de diferenças
    /// (Delta, em metros): desfazer, comparar antes e depois e salvar só o que mudou.
    /// A edição move a rocha e a superfície juntas, então a espessura do gelo continental fica igual.
    /// Nada aqui é fixo para a Terra: raio e nível do mar são parâmetros.
    /// </summary>
    public class ReliefMap
    {
        public readonly int W, H;
        public readonly float[] BaseRock;      // rocha / fundo do mar original (m)
        public readonly float[] BaseSurface;   // superfície original (rocha + gelo; em lagos, o espelho d'água)
        public readonly float[] Delta;         // edição do jogador (m)
        public double PlanetRadiusM = GlobeRenderer.EarthRadiusM;
        public float SeaLevel = 0f;            // nível do mar do planeta (m)

        // seno e cosseno por linha e coluna, para distâncias na esfera
        readonly double[] _sinLat, _cosLat, _sinLon, _cosLon;

        public ReliefMap(int w, int h, float[] rock, float[] surface)
        {
            W = w; H = h; BaseRock = rock; BaseSurface = surface; Delta = new float[w * h];
            _sinLat = new double[h]; _cosLat = new double[h]; _sinLon = new double[w]; _cosLon = new double[w];
            for (int r = 0; r < h; r++) { double la = LatOfRow(r) * Math.PI / 180.0; _sinLat[r] = Math.Sin(la); _cosLat[r] = Math.Cos(la); }
            for (int c = 0; c < w; c++) { double lo = LonOfCol(c) * Math.PI / 180.0; _sinLon[c] = Math.Sin(lo); _cosLon[c] = Math.Cos(lo); }
        }

        /// <summary>
        /// Relevo a partir de um arquivo de superfície e rocha em Resources: o ETOPO de 1/4° (NOAA) da Terra atual
        /// ou o relevo de uma era. null se o arquivo não estiver lá.
        /// </summary>
        public static ReliefMap LoadEarth(string resource = "noaa_etopo")
        {
            var s = NoaaField.LoadInt16Layer(resource, 0, out int w, out int h);
            var r = NoaaField.LoadInt16Layer(resource, 1, out int rw, out int rh);
            if (s == null || r == null || rw != w || rh != h) return null;
            var rock = new float[w * h]; var surf = new float[w * h];
            for (int i = 0; i < rock.Length; i++) { rock[i] = r[i]; surf[i] = s[i]; }
            return new ReliefMap(w, h, rock, surf);
        }

        // ---------- Leitura ----------

        public double LatOfRow(int r) => 90.0 - (r + 0.5) * 180.0 / H;
        public double LonOfCol(int c) => -180.0 + (c + 0.5) * 360.0 / W;
        public double CellDeg => 180.0 / H;

        public float Rock(int i) => BaseRock[i] + Delta[i];
        public float Surface(int i) => BaseSurface[i] + Delta[i];
        public float Ice(int i) { float t = BaseSurface[i] - Math.Max(BaseRock[i], SeaLevel); return BaseSurface[i] > SeaLevel && t > 0f ? t : 0f; }
        /// <summary>Mar: superfície e rocha abaixo do nível do mar (lagos acima do nível do mar não contam).</summary>
        public bool IsSea(int i) => Surface(i) < SeaLevel && Rock(i) < SeaLevel;

        public int Index(int row, int col)
        {
            row = Math.Max(0, Math.Min(H - 1, row));
            col = ((col % W) + W) % W;
            return row * W + col;
        }

        public int IndexAt(double lat, double lon)
        {
            int r = (int)Math.Floor((90.0 - lat) / 180.0 * H);
            int c = (int)Math.Floor((lon + 180.0) / 360.0 * W);
            return Index(r, c);
        }

        /// <summary>Superfície interpolada (bilinear) em lat/lon, para a malha do globo.</summary>
        public float SurfaceBilinear(double lat, double lon)
        {
            double fr = (90.0 - lat) / 180.0 * H - 0.5, fc = (lon + 180.0) / 360.0 * W - 0.5;
            int r0 = (int)Math.Floor(fr), c0 = (int)Math.Floor(fc);
            float tr = (float)(fr - r0), tc = (float)(fc - c0);
            float a = Surface(Index(r0, c0)), b = Surface(Index(r0, c0 + 1));
            float c = Surface(Index(r0 + 1, c0)), e = Surface(Index(r0 + 1, c0 + 1));
            return (a + (b - a) * tc) * (1 - tr) + (c + (e - c) * tc) * tr;
        }

        public bool HasEdits { get { for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) return true; return false; } }

        // ---------- Salvar / carregar as edições ----------

        /// <summary>Edições dentro de uma partida salva: W, H, nível do mar, n, depois n pares (índice, metros).</summary>
        public void WriteEdits(System.IO.BinaryWriter w)
        {
            int n = 0;
            for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) n++;
            w.Write(W); w.Write(H); w.Write(SeaLevel); w.Write(n);
            for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) { w.Write(i); w.Write(Delta[i]); }
        }

        /// <summary>Troca as edições pelas de uma partida salva (null = relevo original). false se a grade não bate.</summary>
        public bool ReadEdits(System.IO.BinaryReader r)
        {
            if (r == null) { Array.Clear(Delta, 0, Delta.Length); SeaLevel = 0f; }
            else
            {
                if (r.ReadInt32() != W || r.ReadInt32() != H) return false;
                float sea = r.ReadSingle(); int n = r.ReadInt32();
                Array.Clear(Delta, 0, Delta.Length);
                for (int k = 0; k < n; k++) { int i = r.ReadInt32(); float v = r.ReadSingle(); if (i >= 0 && i < Delta.Length) Delta[i] = v; }
                SeaLevel = sea;
            }
            _undo.Clear(); _redo.Clear(); _current = null;
            Version++;
            MarkAllDirty();
            return true;
        }

        /// <summary>Grava só as diferenças: "RLV1", W, H, nível do mar, n, depois n pares (índice, metros).</summary>
        public void SaveEdits(string path)
        {
            int n = 0;
            for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) n++;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var w = new System.IO.BinaryWriter(System.IO.File.Create(path + ".tmp")))
            {
                w.Write("RLV1".ToCharArray()); w.Write(W); w.Write(H); w.Write(SeaLevel); w.Write(n);
                for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) { w.Write(i); w.Write(Delta[i]); }
            }
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            System.IO.File.Move(path + ".tmp", path);
        }

        /// <summary>Lê edições salvas (substitui as atuais, sem entrar no desfazer). false se o arquivo não serve.</summary>
        public bool LoadEdits(string path)
        {
            try
            {
                using (var r = new System.IO.BinaryReader(System.IO.File.OpenRead(path)))
                {
                    if (new string(r.ReadChars(4)) != "RLV1" || r.ReadInt32() != W || r.ReadInt32() != H) return false;
                    float sea = r.ReadSingle(); int n = r.ReadInt32();
                    Array.Clear(Delta, 0, Delta.Length);
                    for (int k = 0; k < n; k++) { int i = r.ReadInt32(); float v = r.ReadSingle(); if (i >= 0 && i < Delta.Length) Delta[i] = v; }
                    SeaLevel = sea;
                }
                _undo.Clear(); _redo.Clear(); _current = null;
                Version++;
                MarkAllDirty();
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---------- Faixa alterada (para atualizar textura e malha só onde mudou) ----------

        public int DirtyRowMin = int.MaxValue, DirtyRowMax = -1;
        public void MarkDirty(int r0, int r1) { DirtyRowMin = Math.Min(DirtyRowMin, r0); DirtyRowMax = Math.Max(DirtyRowMax, r1); }
        public void MarkAllDirty() => MarkDirty(0, H - 1);
        public bool TakeDirty(out int r0, out int r1)
        {
            r0 = DirtyRowMin; r1 = DirtyRowMax;
            DirtyRowMin = int.MaxValue; DirtyRowMax = -1;
            return r1 >= r0;
        }

        // ---------- Desfazer / refazer ----------

        class Stroke { public readonly Dictionary<int, float> Before = new Dictionary<int, float>(); public Dictionary<int, float> After; }
        readonly List<Stroke> _undo = new List<Stroke>(), _redo = new List<Stroke>();
        Stroke _current;
        const int MaxUndo = 200;

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;
        public bool InStroke => _current != null;

        public void BeginStroke() { if (_current == null) _current = new Stroke(); }

        public void EndStroke()
        {
            if (_current == null) return;
            if (_current.Before.Count > 0)
            {
                _current.After = new Dictionary<int, float>(_current.Before.Count);
                foreach (var k in _current.Before.Keys) _current.After[k] = Delta[k];
                _undo.Add(_current);
                if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
                _redo.Clear();
            }
            _current = null;
        }

        /// <summary>Aumenta a cada mudança no relevo (para saber se há edição ainda não aplicada à física).</summary>
        public int Version;

        void Set(int i, float v)
        {
            Version++;
            if (_current != null && !_current.Before.ContainsKey(i)) _current.Before[i] = Delta[i];
            Delta[i] = v;
        }

        public void Undo() { EndStroke(); if (_undo.Count == 0) return; var s = _undo[_undo.Count - 1]; _undo.RemoveAt(_undo.Count - 1); Restore(s.Before); _redo.Add(s); }
        public void Redo() { EndStroke(); if (_redo.Count == 0) return; var s = _redo[_redo.Count - 1]; _redo.RemoveAt(_redo.Count - 1); Restore(s.After); _undo.Add(s); }

        void Restore(Dictionary<int, float> values)
        {
            int r0 = int.MaxValue, r1 = -1;
            Version++;
            foreach (var kv in values) { Delta[kv.Key] = kv.Value; int r = kv.Key / W; if (r < r0) r0 = r; if (r > r1) r1 = r; }
            if (r1 >= r0) MarkDirty(r0, r1);
        }

        /// <summary>Volta ao relevo original (pode ser desfeito).</summary>
        public void ClearAll()
        {
            EndStroke();
            BeginStroke();
            for (int i = 0; i < Delta.Length; i++) if (Delta[i] != 0f) Set(i, 0f);
            EndStroke();
            MarkAllDirty();
        }

        // ---------- Pincéis ----------

        public enum Tool { Raise, Lower, Flatten, Smooth, Range }

        public struct Brush
        {
            public Tool Tool;
            public float RadiusKm;      // raio do pincel na superfície
            public float Strength;      // 0..1 (no Quest: quanto o gatilho está apertado)
            public float TargetHeight;  // aplainar: altura alvo (m)
            public float Noise;         // 0..1: irregularidade natural ao elevar/rebaixar
            public float PeakHeight;    // cordilheira: altura dos picos mais altos (m acima do nível do mar)
        }

        /// <summary>Metros por segundo no centro do pincel com intensidade 1 (elevar/rebaixar).</summary>
        public float RaiseRate = 2500f;

        /// <summary>Aplica o pincel centrado em lat/lon (graus) durante dt segundos.</summary>
        public void Apply(in Brush b, double lat, double lon, float dt)
        {
            if (b.Strength <= 0f || dt <= 0f) return;
            double ang = b.RadiusKm * 1000.0 / PlanetRadiusM;          // raio angular (rad)
            double angDeg = ang * 180.0 / Math.PI;
            int rc = (int)Math.Floor((90.0 - lat) / 180.0 * H);
            int dr = (int)Math.Ceiling(angDeg / CellDeg) + 1;
            int r0 = Math.Max(0, rc - dr), r1 = Math.Min(H - 1, rc + dr);
            double la = lat * Math.PI / 180.0, lo = lon * Math.PI / 180.0;
            double cx = Math.Cos(la) * Math.Cos(lo), cy = Math.Cos(la) * Math.Sin(lo), cz = Math.Sin(la);
            double cosAng = Math.Cos(ang);
            int cc = (int)Math.Floor((lon + 180.0) / 360.0 * W);
            bool capHasPole = Math.Abs(lat) + angDeg >= 90.0;   // o pincel cobre um polo: todas as longitudes

            // suavizar lê os vizinhos: calcula tudo antes de gravar
            List<(int, float)> pending = b.Tool == Tool.Smooth ? new List<(int, float)>() : null;
            float k = b.Strength * dt;

            for (int r = r0; r <= r1; r++)
            {
                // colunas alcançadas nesta linha (perto do polo, todas)
                double cl = _cosLat[r];
                int dc = cl < 1e-6 ? W : (int)Math.Min(W, Math.Ceiling(angDeg / cl / (360.0 / W)) + 1);
                bool allCols = capHasPole || dc * 2 + 1 >= W;
                int cStart = allCols ? 0 : cc - dc, cEnd = allCols ? W - 1 : cc + dc;
                for (int c0 = cStart; c0 <= cEnd; c0++)
                {
                    int c = ((c0 % W) + W) % W;
                    double px = cl * _cosLon[c], py = cl * _sinLon[c], pz = _sinLat[r];
                    double dot = px * cx + py * cy + pz * cz;
                    if (dot <= cosAng) continue;
                    double d = Math.Acos(Math.Min(1.0, dot)) / ang;        // 0 no centro, 1 na borda
                    float q = (float)(1.0 - d * d); float w = q * q;         // borda suave
                    int i = r * W + c;
                    switch (b.Tool)
                    {
                        case Tool.Raise:
                        case Tool.Lower:
                        {
                            float n = b.Noise > 0f ? 1f + b.Noise * (2f * Fbm(px, py, pz) - 1f) : 1f;
                            float dh = RaiseRate * k * w * Math.Max(0f, n);
                            Set(i, Delta[i] + (b.Tool == Tool.Raise ? dh : -dh));
                            break;
                        }
                        case Tool.Range:
                        {
                            // cristas e vales: ruído "ridged" (picos agudos, vales entre eles) e o
                            // crescimento freia perto da altura dos picos, então passar várias vezes
                            // não vira um muro liso
                            // borda irregular: a largura da cadeia varia ao longo dela (não fica uma faixa reta)
                            double dn = d * (0.35 + 1.3 * Fbm(px * 1.6 + 3.1, py * 1.6 + 1.7, pz * 1.6 + 4.2));
                            if (dn >= 1.0) break;
                            float qn = (float)(1.0 - dn * dn); w = qn * qn;
                            float ridge = Ridged(px, py, pz);
                            float peak = Math.Max(500f, b.PeakHeight);
                            float room = Math.Max(0f, 1f - (Surface(i) - SeaLevel) / (peak * (0.35f + 0.65f * ridge)));
                            float dh = RaiseRate * k * w * (0.2f + 1.6f * ridge * ridge) * room;
                            Set(i, Delta[i] + dh);
                            break;
                        }
                        case Tool.Flatten:
                        {
                            // aproxima da altura alvo: metade do caminho em ~0,3 s com intensidade 1
                            float f = 1f - (float)Math.Exp(-2.3 * k * w);
                            float s = Surface(i);
                            Set(i, Delta[i] + (b.TargetHeight - s) * f);
                            break;
                        }
                        case Tool.Smooth:
                        {
                            float avg = 0f;
                            for (int a = -1; a <= 1; a++) for (int e = -1; e <= 1; e++) avg += Surface(Index(r + a, c + e));
                            avg /= 9f;
                            float f = 1f - (float)Math.Exp(-6.0 * k * w);
                            pending.Add((i, Delta[i] + (avg - Surface(i)) * f));
                            break;
                        }
                    }
                }
            }
            if (pending != null) foreach (var (i, v) in pending) Set(i, v);
            MarkDirty(Math.Max(0, r0 - 1), Math.Min(H - 1, r1 + 1));
        }

        // ---------- Ruído fractal na esfera (determinístico, sem costura) ----------

        /// <summary>Ruído de cristas (0..1): linhas agudas que se ramificam, com escalas de ~300 a ~40 km na Terra.</summary>
        static float Ridged(double x, double y, double z)
        {
            double sum = 0, amp = 1, f = 20.0, norm = 0, weight = 1;
            for (int o = 0; o < 4; o++)
            {
                double v = 1.0 - Math.Abs(2.0 * ValueNoise(x * f + 17.3, y * f + 5.1, z * f + 9.7) - 1.0);
                v *= v * weight;
                weight = Math.Min(1.0, v * 1.5);   // detalhe fino só perto das cristas
                sum += amp * v; norm += amp; amp *= 0.5; f *= 2.0;
            }
            return (float)Math.Min(1.0, sum / norm * 1.6);
        }

        static float Fbm(double x, double y, double z)
        {
            double sum = 0, amp = 0.5, f = 6.0, norm = 0;
            for (int o = 0; o < 5; o++) { sum += amp * ValueNoise(x * f, y * f, z * f); norm += amp; amp *= 0.5; f *= 2.0; }
            return (float)(sum / norm);
        }

        static double ValueNoise(double x, double y, double z)
        {
            int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y), zi = (int)Math.Floor(z);
            double tx = x - xi, ty = y - yi, tz = z - zi;
            tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty); tz = tz * tz * (3 - 2 * tz);
            double L(double a, double b, double t) => a + (b - a) * t;
            return L(L(L(Hash(xi, yi, zi), Hash(xi + 1, yi, zi), tx), L(Hash(xi, yi + 1, zi), Hash(xi + 1, yi + 1, zi), tx), ty),
                     L(L(Hash(xi, yi, zi + 1), Hash(xi + 1, yi, zi + 1), tx), L(Hash(xi, yi + 1, zi + 1), Hash(xi + 1, yi + 1, zi + 1), tx), ty), tz);
        }

        static double Hash(int x, int y, int z)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (double)0xFFFFFF;
            }
        }
    }
}
