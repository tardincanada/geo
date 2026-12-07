using System;

namespace Planeta
{
    /// <summary>
    /// Cenários "E se...?" sobre a Terra: rotação invertida e eixo de rotação em outro lugar da geografia.
    ///
    /// Novo polo: a física não muda. A geografia (relevo, mares, gelo, dados de partida) é girada para o
    /// "referencial físico", em que o eixo de rotação é o eixo z da malha de cubo. O globo é desenhado na
    /// geografia de sempre e girado como um todo; os campos da simulação vão para o globo pela rotação
    /// inversa. Nada aqui é fixo para a Terra: serve para qualquer relevo em grade lat-lon.
    /// </summary>
    public sealed class Scenario
    {
        public enum Kind { Earth, ReversedRotation, NewPole, Era }

        public Kind Type = Kind.Earth;
        /// <summary>Ponto geográfico (graus) que vira polo norte (ou sul, com PoleIsSouth).</summary>
        public float PoleLat, PoleLon;
        public bool PoleIsSouth;
        /// <summary>Era geológica (Kind.Era): relevo e parâmetros da época.</summary>
        public GeoEra Era;

        /// <summary>Recurso do relevo (superfície e rocha em grade lat-lon de 1/4°).</summary>
        public string ReliefResource => Type == Kind.Era && Era != null ? Era.Resource : "noaa_etopo";
        /// <summary>A geografia é a da Terra atual (vale o que foi medido nela: vegetação, ventos, sal).</summary>
        public bool PresentGeography => Type != Kind.Era && !Rotated;

        public static readonly Scenario Earth = new Scenario();

        public bool Rotated => Type == Kind.NewPole && !(PoleLat > 89.999f && !PoleIsSouth);
        public bool Reversed => Type == Kind.ReversedRotation;

        public string Name
        {
            get
            {
                switch (Type)
                {
                    case Kind.ReversedRotation: return Loc.T("cenario.invertida");
                    case Kind.NewPole: return Loc.T(PoleIsSouth ? "cenario.polo_sul_em" : "cenario.polo_norte_em", LatLonText(PoleLat, PoleLon));
                    case Kind.Era: return Era != null ? Era.Name : Loc.T("cenario.era");
                    default: return Loc.T("cenario.terra");
                }
            }
        }

        public static string LatLonText(float lat, float lon) =>
            $"{Loc.Num(Math.Abs(lat), "0.0")}° {Loc.T(lat >= 0 ? "dir.n" : "dir.s")}, {Loc.Num(Math.Abs(lon), "0.0")}° {Loc.T(lon >= 0 ? "dir.l" : "dir.o")}";

        /// <summary>Texto de teste: "invertida", "polo:lat,lon" (",S" = polo sul) ou "era:id" (GeoEra). null se vazio ou inválido.</summary>
        public static Scenario Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().ToLowerInvariant();
            if (s == "invertida") return new Scenario { Type = Kind.ReversedRotation };
            if (s.StartsWith("era:")) { var e = GeoEra.Find(s.Substring(4).Trim()); return e != null ? new Scenario { Type = Kind.Era, Era = e } : null; }
            if (!s.StartsWith("polo:")) return null;
            var p = s.Substring(5).Split(',');
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (p.Length < 2 || !float.TryParse(p[0], System.Globalization.NumberStyles.Float, ci, out float lat) ||
                !float.TryParse(p[1], System.Globalization.NumberStyles.Float, ci, out float lon)) return null;
            return new Scenario { Type = Kind.NewPole, PoleLat = lat, PoleLon = lon, PoleIsSouth = p.Length > 2 && p[2].Trim() == "s" };
        }

        // ---------- Rotação geografia -> referencial físico ----------

        double[,] _m;   // linha i: componente i do vetor físico = soma_j m[i,j] * geo[j] (coordenadas de CubeGrid: z = norte)

        /// <summary>Matriz geo -> físico. Identidade fora do cenário de novo polo.</summary>
        public double[,] Matrix
        {
            get
            {
                if (_m != null) return _m;
                _m = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
                if (Type != Kind.NewPole) return _m;
                // o polo escolhido (norte) ou o antípoda do escolhido (sul) vai para +z, pela menor rotação
                double lat = PoleIsSouth ? -PoleLat : PoleLat, lon = PoleIsSouth ? PoleLon + 180.0 : PoleLon;
                CubeGrid.FromLatLon(lat, lon, out double px, out double py, out double pz);
                // eixo = p x z, ângulo = acos(p.z)
                double ax = py, ay = -px, az = 0.0;
                double s = Math.Sqrt(ax * ax + ay * ay), c = pz;
                if (s < 1e-12)
                {
                    if (c < 0) _m = new double[3, 3] { { 1, 0, 0 }, { 0, -1, 0 }, { 0, 0, -1 } };   // polo sul -> norte: meia volta em x
                    return _m;
                }
                ax /= s; ay /= s;
                double t = 1 - c;
                // Rodrigues
                _m = new double[3, 3]
                {
                    { c + ax * ax * t,       ax * ay * t - az * s, ax * az * t + ay * s },
                    { ay * ax * t + az * s,  c + ay * ay * t,      ay * az * t - ax * s },
                    { az * ax * t - ay * s,  az * ay * t + ax * s, c + az * az * t },
                };
                return _m;
            }
        }

        public void GeoToPhys(double lat, double lon, out double plat, out double plon)
        {
            if (!Rotated) { plat = lat; plon = lon; return; }
            var m = Matrix;
            CubeGrid.FromLatLon(lat, lon, out double x, out double y, out double z);
            Apply(m, false, x, y, z, out plat, out plon);
        }

        public void PhysToGeo(double plat, double plon, out double lat, out double lon)
        {
            if (!Rotated) { lat = plat; lon = plon; return; }
            var m = Matrix;
            CubeGrid.FromLatLon(plat, plon, out double x, out double y, out double z);
            Apply(m, true, x, y, z, out lat, out lon);
        }

        /// <summary>Gira um vetor (coordenadas de CubeGrid). inverse: físico -> geo.</summary>
        public void RotateVector(bool inverse, double x, double y, double z, out double ox, out double oy, out double oz)
        {
            var m = Matrix;
            if (!inverse)
            {
                ox = m[0, 0] * x + m[0, 1] * y + m[0, 2] * z;
                oy = m[1, 0] * x + m[1, 1] * y + m[1, 2] * z;
                oz = m[2, 0] * x + m[2, 1] * y + m[2, 2] * z;
            }
            else
            {
                ox = m[0, 0] * x + m[1, 0] * y + m[2, 0] * z;
                oy = m[0, 1] * x + m[1, 1] * y + m[2, 1] * z;
                oz = m[0, 2] * x + m[1, 2] * y + m[2, 2] * z;
            }
        }

        static void Apply(double[,] m, bool inverse, double x, double y, double z, out double lat, out double lon)
        {
            double ox, oy, oz;
            if (!inverse)
            {
                ox = m[0, 0] * x + m[0, 1] * y + m[0, 2] * z;
                oy = m[1, 0] * x + m[1, 1] * y + m[1, 2] * z;
                oz = m[2, 0] * x + m[2, 1] * y + m[2, 2] * z;
            }
            else
            {
                ox = m[0, 0] * x + m[1, 0] * y + m[2, 0] * z;
                oy = m[0, 1] * x + m[1, 1] * y + m[2, 1] * z;
                oz = m[0, 2] * x + m[1, 2] * y + m[2, 2] * z;
            }
            lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, oz))) * 180.0 / Math.PI;
            lon = Math.Atan2(oy, ox) * 180.0 / Math.PI;
        }

        // ---------- Grades lat-lon (linha 0 = norte, coluna 0 = 180° O, centro dos pixels) ----------

        /// <summary>
        /// Para cada pixel da grade no referencial físico, o pixel da grade geográfica de origem (vizinho mais próximo).
        /// null sem rotação. Serve para girar qualquer camada da mesma grade.
        /// </summary>
        public int[] SourceIndex(int w, int h)
        {
            if (!Rotated) return null;
            var idx = new int[w * h];
            for (int r = 0; r < h; r++)
            {
                double plat = 90.0 - (r + 0.5) * 180.0 / h;
                for (int c = 0; c < w; c++)
                {
                    double plon = -180.0 + (c + 0.5) * 360.0 / w;
                    PhysToGeo(plat, plon, out double lat, out double lon);
                    int sr = Math.Max(0, Math.Min(h - 1, (int)Math.Floor((90.0 - lat) / 180.0 * h)));
                    int sc = (int)Math.Floor((lon + 180.0) / 360.0 * w);
                    sc = ((sc % w) + w) % w;
                    idx[r * w + c] = sr * w + sc;
                }
            }
            return idx;
        }

        public static T[] Remap<T>(T[] src, int[] idx)
        {
            if (src == null || idx == null) return src;
            var o = new T[idx.Length];
            for (int i = 0; i < idx.Length; i++) o[i] = src[idx[i]];
            return o;
        }

        /// <summary>Gira todas as camadas de um campo NOAA (grandezas escalares; vetores não).</summary>
        public NoaaField Remap(NoaaField f)
        {
            if (f == null || !Rotated) return f;
            var idx = SourceIndex(f.W, f.H);
            int n = f.W * f.H;
            var o = new NoaaField { W = f.W, H = f.H, N = f.N, Data = new float[f.Data.Length] };
            for (int l = 0; l < f.N; l++)
                for (int i = 0; i < n; i++) o.Data[l * n + i] = f.Data[l * n + idx[i]];
            return o;
        }

        /// <summary>Texto que Parse lê de volta (partidas salvas): "terra", "invertida", "era:id" ou "polo:lat,lon[,s]".</summary>
        public string Code
        {
            get
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                switch (Type)
                {
                    case Kind.ReversedRotation: return "invertida";
                    case Kind.Era: return "era:" + (Era != null ? Era.Id : "");
                    case Kind.NewPole: return "polo:" + PoleLat.ToString("R", ci) + "," + PoleLon.ToString("R", ci) + (PoleIsSouth ? ",s" : "");
                    default: return "terra";
                }
            }
        }

        /// <summary>Lê Code (ou o texto dos testes); "terra" e vazio dão a Terra atual.</summary>
        public static Scenario FromCode(string s) =>
            string.IsNullOrWhiteSpace(s) || s.Trim().ToLowerInvariant() == "terra" ? new Scenario() : Parse(s);

        /// <summary>Chave curta para nomes de arquivos (partidas, mapas de clima).</summary>
        public string FileTag
        {
            get
            {
                switch (Type)
                {
                    case Kind.ReversedRotation: return "invertida";
                    case Kind.Era: return "era_" + (Era != null ? Era.Id : "x");
                    case Kind.NewPole: return $"polo{(PoleIsSouth ? "S" : "N")}_{Math.Round(PoleLat * 10):0}_{Math.Round(PoleLon * 10):0}";
                    default: return "terra";
                }
            }
        }
    }
}
