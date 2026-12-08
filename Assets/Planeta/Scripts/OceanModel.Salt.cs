using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Planeta
{
    /// <summary>
    /// Sal, densidade, afundamento de água densa e estreitos mais finos que a malha.
    ///
    /// Salinidade S na camada de cima: levada pelas correntes; a evaporação concentra o sal e a
    /// chuva dilui (E - P mensal). Opcionalmente puxada devagar para a salinidade medida (WOA/NOAA),
    /// que faz o papel dos rios e do gelo que o modelo ainda não tem.
    /// Densidade: equação de estado simplificada (Vallis) com a temperatura do clima e S.
    /// Onde a água de cima fica mais densa que a água funda, ela afunda: a camada de cima perde
    /// água ali (a termoclina sobe) e o resto do oceano repõe, puxando correntes. A circulação
    /// de revolvimento (AMOC na Terra) sai disso; nada é marcado à mão.
    /// </summary>
    public partial class OceanModel
    {
        // ---------- Parâmetros ----------
        public float DeepSigma = 27.35f;          // densidade - 1000 da água funda (kg/m³): só afunda o que for mais denso
        public float SinkMax = 2.4e-5f;          // velocidade máxima de afundamento (m/s)
        public float SinkSigmaScale = 0.15f;     // quanto acima da água funda para afundar no máximo
        public float SaltRestoreYears = 3f;      // 0 = sem puxar para a salinidade medida
        public float StraitSpeed = 1.0f;         // m/s por metro de desnível da termoclina, por metro de largura
        public float StraitWidthM = 20000f;      // largura efetiva de um estreito

        const float S0 = 35f;
        /// <summary>Espessura mínima da camada que recebe chuva, rios e evaporação (m).</summary>
        public float MinThickForSalt = 200f;
        const float MaxThickForSalt = 1000f;

        // ---------- Estado ----------
        public float[] S;                        // salinidade (g/kg), por célula
        public float[] Sigma;                    // densidade - 1000 (kg/m³), por célula
        public float[] Sink;                     // afundamento (m/s), por célula
        readonly float[] _sN;

        /// <summary>Temperatura no nível do mar do modelo de clima, por célula da malha do clima.</summary>
        public float[] ClimateT;
        /// <summary>Temperatura média do último ano no clima (para saber onde o gelo marinho dura o ano todo).</summary>
        public float[] ClimateAnnualT;
        public Func<bool> ClimateAnnualReady;
        /// <summary>Para cada célula do oceano, a célula do clima que a contém.</summary>
        public int[] ClimateCell;

        float[][] _ep;          // E - P (m/s) por mês e célula, já sem a média global
        float[] _epAtm;         // E - P - rios (m/s) vindo da atmosfera, já sem a média global (usado se AtmosphereCoupled)
        float[] _sObs;          // salinidade medida (média anual), NaN = sem dado
        public bool HasSaltData => _sObs != null;

        // diagnósticos (Sv = 1e6 m³/s)
        public float SinkNorthSv, SinkSouthSv, Amoc26Sv;
        /// <summary>Devolver a água afundada por subida uniforme em todo o oceano (m/s em Upwell).</summary>
        public bool UniformUpwelling = true;
        public float Upwell { get; private set; }

        // ---------- Dados ----------

        /// <summary>
        /// evap, precip: m/s, 12 meses (grade lat-lon de 1°, linha 0 = norte). salt: WOA, camadas
        /// mês*8 + nível; usa o nível 0 (superfície). Qualquer um pode ser null.
        /// </summary>
        public void SetSaltData(NoaaField evap, NoaaField precip, NoaaField salt)
        {
            _ep = null;
            if (evap != null && precip != null && evap.N == 12 && precip.N == 12)
            {
                _ep = new float[12][];
                var river = RouteRunoff(precip);   // água doce dos rios, m/s em cada célula de mar
                for (int m = 0; m < 12; m++)
                {
                    var a = new float[Cells];
                    double sum = 0, area = 0;
                    for (int c = 0; c < Cells; c++)
                    {
                        if (!Ocean[c]) continue;
                        a[c] = Sample(evap, m, Grid.Lat[c], Grid.Lon[c]) - Sample(precip, m, Grid.Lat[c], Grid.Lon[c]) - river[c];
                        sum += a[c] * Grid.Area[c]; area += Grid.Area[c];
                    }
                    float mean = (float)(sum / Math.Max(area, 1e-9));
                    for (int c = 0; c < Cells; c++) if (Ocean[c]) a[c] -= mean;   // o sal total se conserva
                    _ep[m] = a;
                }
            }
            _sObs = null;
            if (salt != null && salt.N >= 96)
            {
                _sObs = new float[Cells];
                for (int c = 0; c < Cells; c++)
                {
                    double sum = 0; int n = 0;
                    for (int m = 0; m < 12; m++)
                    {
                        float v = SampleNearest(salt, m * 8, Grid.Lat[c], Grid.Lon[c]);
                        if (v > 5f) { sum += v; n++; }
                    }
                    _sObs[c] = n > 0 ? (float)(sum / n) : float.NaN;
                }
                FillGaps(_sObs);
            }
            ResetSalt();
        }

        /// <summary>Fração da chuva sobre a terra que chega ao mar pelos rios (0,6 com a chuva da NOAA dá ~1,2 Sv, como na Terra).</summary>
        public float RunoffFraction = 0.6f;
        /// <summary>Média anual (°C) abaixo da qual o gelo marinho começa a durar o ano todo, e a faixa até cobrir tudo.</summary>
        public float PerennialIceStartC = -2f, PerennialIceRangeC = 4f;
        /// <summary>Último cálculo: vazão total dos rios (Sv) e quanto vai para o mar ao norte de 65° N.</summary>
        public float RiverTotalSv, RiverArcticSv;

        /// <summary>
        /// Rios: a chuva que cai na terra (fração RunoffFraction da média anual) desce pelo relevo até o mar.
        /// Caminho pelo método de inundação por prioridade: a partir da costa, a terra é visitada da mais
        /// baixa para a mais alta, e cada célula drena para a vizinha de onde foi alcançada; depressões
        /// fechadas transbordam pelo ponto mais baixo. Genérico: depende só do relevo e da chuva.
        /// A vazão de cada foz é espalhada pelo mar a até 2 células dela.
        /// </summary>
        float[] RouteRunoff(NoaaField precip)
        {
            var g = Grid; float R = (float)RadiusM;
            var river = new float[Cells];
            RiverTotalSv = RiverArcticSv = 0f;
            if (precip == null || SurfaceElev == null || RunoffFraction <= 0f) return river;
            var landMs = new float[Cells];
            for (int c = 0; c < Cells; c++)
            {
                if (Ocean[c]) continue;
                double p = 0; for (int m = 0; m < 12; m++) p += Sample(precip, m, g.Lat[c], g.Lon[c]);
                landMs[c] = RunoffFraction * (float)Math.Max(0.0, p / 12.0);
            }
            _routeDown = null;   // relevo ou costa podem ter mudado
            return RouteLandWater(landMs);
        }

        int[] _routeDown; List<int> _routeOrder;

        /// <summary>
        /// Leva a água que sobra na terra (m/s por célula de terra) pelo relevo até o mar e devolve a
        /// vazão dos rios em m/s em cada célula de mar (espalhada a até 2 células da foz).
        /// </summary>
        public float[] RouteLandWater(float[] landMs)
        {
            var river = new float[Cells];
            RouteLandWater(landMs, river);
            return river;
        }

        double[] _flowBuf;

        /// <summary>Como RouteLandWater(landMs), escrevendo em river (zerado aqui), sem criar memória nova a cada hora.</summary>
        void RouteLandWater(float[] landMs, float[] river)
        {
            var g = Grid; float R = (float)RadiusM;
            Array.Clear(river, 0, Cells);
            RiverTotalSv = RiverArcticSv = 0f;
            if (SurfaceElev == null) return;
            if (_routeDown == null) BuildRouting();
            var down = _routeDown; var order = _routeOrder;
            // acumula do alto para o mar (ordem inversa da visita)
            if (_flowBuf == null || _flowBuf.Length != Cells) _flowBuf = new double[Cells];
            var flow = _flowBuf;   // m³/s
            Array.Clear(flow, 0, Cells);
            for (int c = 0; c < Cells; c++) if (!Ocean[c]) flow[c] = Math.Max(0f, landMs[c]) * g.Area[c] * R * R;
            for (int k = order.Count - 1; k >= 0; k--)
            {
                int c = order[k], d = down[c];
                if (d >= 0) flow[d] += flow[c];
            }
            // espalha cada foz pelo mar perto dela (vizinhança e área guardadas: só mudam com a costa)
            var mouths = MouthsFor(down, R);
            for (int k = 0; k < mouths.Cell.Length; k++)
            {
                int mouth = mouths.Cell[k];
                if (!Ocean[mouth] || flow[mouth] <= 0) continue;
                double area = mouths.Area[k];
                for (int q = mouths.Start[k]; q < mouths.Start[k + 1]; q++) river[mouths.Near[q]] += (float)(flow[mouth] / area);
                RiverTotalSv += (float)(flow[mouth] / 1e6);
                if (g.Lat[mouth] >= 65f) RiverArcticSv += (float)(flow[mouth] / 1e6);
            }
        }

        /// <summary>
        /// Fozes possíveis (células que recebem a água de alguma vizinha, em ordem de índice) com o mar a até 2 células de
        /// cada uma, na ordem da busca, e a área somada nessa mesma ordem. Antes isso era refeito a cada hora simulada
        /// (com listas e conjuntos novos); a conta é a mesma, então o resultado é idêntico.
        /// </summary>
        sealed class MouthCache { public int[] Down; public int MaskVersion; public float R; public int[] Cell, Start, Near; public double[] Area; }
        MouthCache _mouths;
        int _oceanMaskVersion;

        MouthCache MouthsFor(int[] down, float R)
        {
            var mc = _mouths;
            if (mc != null && mc.Down == down && mc.MaskVersion == _oceanMaskVersion && mc.R == R) return mc;
            var g = Grid;
            var isMouth = new bool[Cells];
            for (int c = 0; c < Cells; c++) if (down[c] >= 0) isMouth[down[c]] = true;
            var cells = new List<int>(); var start = new List<int>(); var nearAll = new List<int>(); var areas = new List<double>();
            var near = new List<int>(); var seen = new HashSet<int>();
            for (int mouth = 0; mouth < Cells; mouth++)
            {
                if (!isMouth[mouth] || !Ocean[mouth]) continue;
                near.Clear(); seen.Clear(); near.Add(mouth); seen.Add(mouth);
                for (int ring = 0, st = 0; ring < 2; ring++)
                {
                    int end = near.Count;
                    for (int i = st; i < end; i++)
                        for (int e = 0; e < 4; e++)
                        {
                            int n = g.Nb[4 * near[i] + e];
                            if (Ocean[n] && seen.Add(n)) near.Add(n);
                        }
                    st = end;
                }
                double area = 0; foreach (int n in near) area += g.Area[n] * R * R;
                cells.Add(mouth); start.Add(nearAll.Count); nearAll.AddRange(near); areas.Add(area);
            }
            start.Add(nearAll.Count);
            mc = new MouthCache { Down = down, MaskVersion = _oceanMaskVersion, R = R, Cell = cells.ToArray(), Start = start.ToArray(), Near = nearAll.ToArray(), Area = areas.ToArray() };
            _mouths = mc;
            return mc;
        }

        float[] _landBuf, _riverBuf;

        /// <summary>
        /// E - P vindo da atmosfera: evaporação e chuva (kg/m²/s) por célula do oceano, e a água que
        /// sobra no solo da terra (kg/m²/s por célula de terra), que desce pelos rios. A média global
        /// sai, para o sal se conservar.
        /// </summary>
        public void SetAtmosphereFreshwater(float[] evapKg, float[] precipKg, float[] landRunoffKg)
        {
            if (_landBuf == null || _landBuf.Length != Cells) { _landBuf = new float[Cells]; _riverBuf = new float[Cells]; }
            var land = _landBuf;
            for (int c = 0; c < Cells; c++) land[c] = Ocean[c] ? 0f : landRunoffKg[c] * 1e-3f;
            var river = _riverBuf;
            RouteLandWater(land, river);
            _epAtm ??= new float[Cells];
            double sum = 0, area = 0;
            for (int c = 0; c < Cells; c++)
            {
                if (!Ocean[c]) { _epAtm[c] = 0f; continue; }
                _epAtm[c] = (evapKg[c] - precipKg[c]) * 1e-3f - river[c];
                sum += _epAtm[c] * Grid.Area[c]; area += Grid.Area[c];
            }
            float mean = (float)(sum / Math.Max(area, 1e-9));
            for (int c = 0; c < Cells; c++) if (Ocean[c]) _epAtm[c] -= mean;
        }

        void BuildRouting()
        {
            var g = Grid;
            var down = new int[Cells];
            var done = new bool[Cells];
            var heap = new SortedSet<(float h, int c)>();
            for (int c = 0; c < Cells; c++)
            {
                down[c] = -1;
                if (!Ocean[c]) continue;
                done[c] = true;
                for (int e = 0; e < 4; e++)
                {
                    int n = g.Nb[4 * c + e];
                    if (Ocean[n] || done[n]) continue;
                    done[n] = true; down[n] = c; heap.Add((SurfaceElev[n], n));
                }
            }
            var order = new List<int>();
            while (heap.Count > 0)
            {
                var top = heap.Min; heap.Remove(top);
                int c = top.c; order.Add(c);
                for (int e = 0; e < 4; e++)
                {
                    int n = g.Nb[4 * c + e];
                    if (done[n]) continue;
                    done[n] = true; down[n] = c;
                    heap.Add((Math.Max(SurfaceElev[n], top.h), n));
                }
            }
            _routeDown = down; _routeOrder = order;
        }

        static float Sample(NoaaField f, int layer, float lat, float lon)
        {
            double fr = (90.0 - lat) / 180.0 * f.H - 0.5, fc = (lon + 180.0) / 360.0 * f.W - 0.5;
            int r0 = (int)Math.Floor(fr), c0 = (int)Math.Floor(fc);
            float tr = (float)(fr - r0), tc = (float)(fc - c0);
            int ra = Math.Max(0, Math.Min(f.H - 1, r0)), rb = Math.Max(0, Math.Min(f.H - 1, r0 + 1));
            int ca = ((c0 % f.W) + f.W) % f.W, cb = (ca + 1) % f.W;
            float a = f[layer, ra * f.W + ca], b = f[layer, ra * f.W + cb], c = f[layer, rb * f.W + ca], d = f[layer, rb * f.W + cb];
            return (a + (b - a) * tc) * (1 - tr) + (c + (d - c) * tc) * tr;
        }

        static float SampleNearest(NoaaField f, int layer, float lat, float lon)
        {
            int r = Math.Max(0, Math.Min(f.H - 1, (int)((90.0 - lat) / 180.0 * f.H)));
            int c = (((int)Math.Floor((lon + 180.0) / 360.0 * f.W)) % f.W + f.W) % f.W;
            return f[layer, r * f.W + c];
        }

        /// <summary>Células de oceano sem dado recebem a média dos vizinhos (repetido até preencher).</summary>
        void FillGaps(float[] a)
        {
            for (int it = 0; it < 200; it++)
            {
                bool any = false;
                var copy = (float[])a.Clone();
                for (int c = 0; c < Cells; c++)
                {
                    if (!Ocean[c] || !float.IsNaN(a[c])) continue;
                    double sum = 0; int n = 0;
                    for (int e = 0; e < 4; e++) { float v = copy[Grid.Nb[4 * c + e]]; if (!float.IsNaN(v)) { sum += v; n++; } }
                    if (n > 0) a[c] = (float)(sum / n); else any = true;
                }
                if (!any) break;
            }
            for (int c = 0; c < Cells; c++) if (float.IsNaN(a[c])) a[c] = S0;
        }

        void ResetSalt()
        {
            if (S == null) return;
            for (int c = 0; c < Cells; c++) S[c] = Ocean[c] ? (_sObs != null ? _sObs[c] : S0) : 0f;
        }

        // ---------- Densidade e afundamento ----------

        /// <summary>Densidade - 1000 (kg/m³) na superfície: equação simplificada de Vallis.</summary>
        public static float SigmaOf(float t, float s)
        {
            float dT = t - 10f;
            return 1027f * (1f - 1.67e-4f * dT - 0.5e-5f * dT * dT + 0.78e-3f * (s - 35f)) - 1000f;
        }

        float SeaTemperature(int c)
        {
            if (ClimateT == null || ClimateCell == null) return 10f;
            float t = ClimateT[ClimateCell[c]];
            return t < -1.8f ? -1.8f : t;
        }

        double[] _sinkQ;

        void UpdateDensityAndSinking()
        {
            float R = (float)RadiusM;
            bool annualOk = ClimateAnnualT != null && ClimateCell != null && ClimateAnnualReady != null && ClimateAnnualReady();
            if (_sinkQ == null || _sinkQ.Length != Cells) _sinkQ = new double[Cells];
            var q = _sinkQ;
            // cada célula em paralelo; as somas do hemisfério ficam fora, na mesma ordem de antes (resultado idêntico)
            SimParallel.For(Cells, (lo, hi) =>
            {
                for (int c = lo; c < hi; c++)
                {
                    if (!Ocean[c]) { Sigma[c] = 0f; Sink[c] = 0f; q[c] = 0; continue; }
                    float sig = SigmaOf(SeaTemperature(c), S[c]);
                    Sigma[c] = sig;
                    float x = (sig - DeepSigma) / SinkSigmaScale;
                    float thick = (H0 + Hd[c] - 50f) / 150f;
                    // a água densa só desce se houver mar fundo embaixo da camada de cima: em plataformas
                    // rasas (mar de Barents raso, golfos, canais) ela fica e se espalha pelo fundo
                    float deep = Bed != null ? Clamp01((-Bed[c] - H0) / SinkDepthRange) : 1f;
                    // gelo marinho o ano todo isola a água do ar frio: sem perda de calor forte, não há convecção funda
                    if (annualOk) deep *= 1f - Clamp01((PerennialIceStartC - ClimateAnnualT[ClimateCell[c]]) / PerennialIceRangeC);
                    // convecção funda só onde a termoclina está levantada (domo de giro ciclônico, estratificação fraca);
                    // no giro subtropical a camada quente é grossa e estável e a água não afunda (costa leste dos EUA, Biscaia)
                    float dome = ConvDomeM > 0f ? Clamp01(-Hd[c] / ConvDomeM) : 1f;
                    float w = SinkMax * Clamp01(x) * Clamp01(thick) * deep * dome;
                    Sink[c] = w;
                    q[c] = w * Grid.Area[c] * R * R;
                }
            });
            double north = 0, south = 0, area = 0;
            for (int c = 0; c < Cells; c++)
            {
                if (!Ocean[c]) continue;
                if (Grid.Lat[c] >= 0) north += q[c]; else south += q[c];
                area += Grid.Area[c] * R * R;
            }
            SinkNorthSv = (float)(north / 1e6); SinkSouthSv = (float)(south / 1e6);
            Upwell = UniformUpwelling && area > 0 ? (float)((north + south) / area) : 0f;
        }

        /// <summary>Fator de gelo perene (0 = mar aberto no ano, 1 = coberto o ano todo) numa célula, para testes.</summary>
        public float PerennialIce(int c)
        {
            if (ClimateAnnualT == null || ClimateCell == null || ClimateAnnualReady == null || !ClimateAnnualReady()) return 0f;
            return Clamp01((PerennialIceStartC - ClimateAnnualT[ClimateCell[c]]) / PerennialIceRangeC);
        }

        /// <summary>Salinidade observada (WOA) usada para a volta lenta, NaN se não houver.</summary>
        public float ObservedSalt(int c) => _sObs != null ? _sObs[c] : float.NaN;

        static float Clamp01(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);

        // ---------- Sal ----------

        float[] _saltAdvW;
        float _saltAdvR = float.NaN;

        /// <summary>
        /// Peso de cada aresta no transporte do sal (comprimento / área da célula, por metro de raio), calculado uma vez
        /// por raio do planeta em vez de a cada hora e aresta (mesma conta, mesmo resultado).
        /// </summary>
        float[] SaltAdvWeights(float R)
        {
            if (_saltAdvW != null && _saltAdvR == R) return _saltAdvW;
            var g = Grid;
            var w = new float[4 * Cells];
            for (int c = 0; c < Cells; c++)
                for (int e = 0; e < 4; e++) { int s = 4 * c + e; w[s] = (float)(g.EdgeLen[s] / (g.Area[c] * R)); }
            _saltAdvW = w; _saltAdvR = R;
            return w;
        }

        void StepSalt(float dt, double dayOfYear)
        {
            var g = Grid;
            float R = (float)RadiusM;
            float[] ep0 = null, ep1 = null; float tm = 0f;
            if (_ep != null)
            {
                double m = (dayOfYear - 15.2) / 30.44;
                int m0 = (((int)Math.Floor(m)) % 12 + 12) % 12;
                ep0 = _ep[m0]; ep1 = _ep[(m0 + 1) % 12]; tm = (float)(m - Math.Floor(m));
            }
            float relax = SaltRestoreYears > 0f && _sObs != null ? 1f / (SaltRestoreYears * 365f * 86400f) : 0f;
            var advW = SaltAdvWeights(R);
            SimParallel.For(Cells, (lo, hi) =>
            {
                // vetores em variáveis locais: o Mono do Unity relê campos a cada uso (mesma conta, mesmo resultado)
                bool[] ocean = Ocean; float[] sv = S, sN = _sN, hd = Hd, velX = VelX, velY = VelY, velZ = VelZ, epAtm = _epAtm, sObs = _sObs;
                int[] cellVert = g.CellVert, nb = g.Nb; float[] enx = g.ENx, eny = g.ENy, enz = g.ENz;
                bool atm = AtmosphereCoupled && epAtm != null;
                for (int c = lo; c < hi; c++)
                {
                    if (!ocean[c]) { sN[c] = 0f; continue; }
                    float sc = sv[c];
                    float adv = 0f;
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * c + e, j = nb[s];
                        if (!ocean[j]) continue;
                        int va = cellVert[s], vb = cellVert[4 * c + (e + 1) % 4];
                        float vn = 0.5f * ((velX[va] + velX[vb]) * enx[s] + (velY[va] + velY[vb]) * eny[s] + (velZ[va] + velZ[vb]) * enz[s]);
                        if (vn < 0f) adv += -vn * advW[s] * (sv[j] - sc);
                    }
                    float src = 0f;
                    if (atm || ep0 != null)
                    {
                        float ep = atm ? epAtm[c] : ep0[c] + tm * (ep1[c] - ep0[c]);
                        float thick = H0 + hd[c];
                        if (thick < MinThickForSalt) thick = MinThickForSalt; else if (thick > MaxThickForSalt) thick = MaxThickForSalt;
                        src = sc * ep / thick;
                    }
                    if (relax > 0f) src += (sObs[c] - sc) * relax;
                    float sn = sc + dt * (adv + src);
                    sN[c] = sn < 0f ? 0f : (sn > 45f ? 45f : sn);
                }
            });
            Array.Copy(_sN, S, Cells);
            StraitSalt(dt);
        }

        // ---------- Estreitos ----------

        struct Strait { public int A, B; }
        readonly List<Strait> _straits = new List<Strait>();
        readonly List<float> _straitQ = new List<float>();     // m³/s de A para B (último passo)
        public int StraitCount => _straits.Count;
        /// <summary>Quanto a termoclina precisa subir acima do repouso (m) para a convecção valer por inteiro (0 = desliga a condição).</summary>
        public float ConvDomeM = 100f;
        /// <summary>Metros abaixo de H0 até o afundamento valer por inteiro.</summary>
        public float SinkDepthRange = 600f;

        /// <summary>Células ligadas por estreito (pares), para testes de passagem.</summary>
        /// <summary>Soma de |vazão| (Sv) dos estreitos com as duas pontas dentro de uma caixa lat/lon, no último passo.</summary>
        public float StraitFlowSv(float lat0, float lat1, float lon0, float lon1)
        {
            double q = 0;
            for (int k = 0; k < _straits.Count; k++)
            {
                var s = _straits[k];
                bool In(int c) => Grid.Lat[c] >= lat0 && Grid.Lat[c] <= lat1 && Grid.Lon[c] >= lon0 && Grid.Lon[c] <= lon1;
                if (In(s.A) && In(s.B)) q += Math.Abs(_straitQ[k]);
            }
            return (float)(q / 1e6);
        }

        public IEnumerable<(int a, int b)> StraitCells()
        {
            foreach (var s in _straits) yield return (s.A, s.B);
        }

        /// <summary>Descrição dos estreitos achados (lat/lon das duas pontas), para testes.</summary>
        public IEnumerable<(float latA, float lonA, float latB, float lonB)> StraitList()
        {
            foreach (var s in _straits) yield return (Grid.Lat[s.A], Grid.Lon[s.A], Grid.Lat[s.B], Grid.Lon[s.B]);
        }

        /// <summary>
        /// Acha passagens mais finas que a malha: bacias que a malha separa, mas que o relevo fino
        /// liga por água (caminho curto, até ~3°). Cada par de bacias ganha uma ligação entre as
        /// células mais próximas dos dois lados. Genérico: depende só do relevo.
        /// </summary>
        int[] _basin;
        /// <summary>Bacia da malha de cada célula (para testes; -1 = terra).</summary>
        public int BasinOf(int c) => _basin != null ? _basin[c] : -1;

        void FindStraits()
        {
            _straits.Clear(); _straitQ.Clear();
            if (_hiSea == null) return;
            var g = Grid;

            // bacias da malha: células ligadas por arestas com algum vértice molhado
            var basin = new int[Cells];
            _basin = basin;
            for (int c = 0; c < Cells; c++) basin[c] = -1;
            int nb = 0;
            var stack = new Stack<int>();
            for (int c0 = 0; c0 < Cells; c0++)
            {
                if (!Ocean[c0] || basin[c0] >= 0) continue;
                basin[c0] = nb; stack.Push(c0);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    for (int e = 0; e < 4; e++)
                    {
                        int n = g.Nb[4 * c + e];
                        if (!Ocean[n] || basin[n] >= 0) continue;
                        int va = g.CellVert[4 * c + e], vb = g.CellVert[4 * c + (e + 1) % 4];
                        if (!Wet[va] && !Wet[vb]) continue;
                        basin[n] = nb; stack.Push(n);
                    }
                }
                nb++;
            }
            var basinSize = new int[nb];
            for (int c = 0; c < Cells; c++) if (basin[c] >= 0) basinSize[basin[c]]++;

            // busca em largura no relevo fino, saindo da água de todas as bacias ao mesmo tempo
            int W = _hiW, H = _hiH, np = W * H;
            var owner = new int[np];      // célula de origem (-1 = não visitado)
            var dist = new short[np];
            var queue = new Queue<int>();
            for (int r = 0; r < H; r++)
            {
                double lat = 90.0 - (r + 0.5) * 180.0 / H;
                for (int col = 0; col < W; col++)
                {
                    int p = r * W + col;
                    owner[p] = -1;
                    if (!_hiSea[p]) continue;
                    double lon = -180.0 + (col + 0.5) * 360.0 / W;
                    int c = g.LocateLatLon(lat, lon, out _, out _);
                    if (Ocean[c] && basin[c] >= 0) { owner[p] = c; dist[p] = 0; queue.Enqueue(p); }
                }
            }
            int maxSteps = Math.Max(4, (int)(3.0 / (360.0 / W)));   // ~3 graus
            // candidatos por par de bacias e célula do lado da bacia maior: um bolsão pequeno (ex.: o canal
            // de um estreito) pode tocar a mesma bacia grande dos dois lados e precisa de uma ligação em cada
            var found = new Dictionary<(int, int, int), (int a, int b, int d)>();
            while (queue.Count > 0)
            {
                int p = queue.Dequeue();
                int r = p / W, col = p % W;
                int o = owner[p];
                for (int k = 0; k < 4; k++)
                {
                    int rr = r, cc = col;
                    if (k == 0) rr--; else if (k == 1) rr++; else if (k == 2) cc = (col + W - 1) % W; else cc = (col + 1) % W;
                    if (rr < 0 || rr >= H) continue;
                    int q = rr * W + cc;
                    if (!_hiSea[q]) continue;
                    if (owner[q] < 0)
                    {
                        if (dist[p] >= maxSteps) continue;
                        owner[q] = o; dist[q] = (short)(dist[p] + 1); queue.Enqueue(q);
                    }
                    else
                    {
                        int ba = basin[o], bb = basin[owner[q]];
                        if (ba == bb) continue;
                        int big = basinSize[ba] >= basinSize[bb] ? o : owner[q];
                        var key = ba < bb ? (ba, bb, big) : (bb, ba, big);
                        int d = dist[p] + dist[q];
                        if (!found.TryGetValue(key, out var old) || d < old.d) found[key] = (o, owner[q], d);
                    }
                }
            }
            // por par: a melhor ligação sempre; num par com bolsão pequeno, também outras ligações a mais de
            // ~1,4 célula de distância das já aceitas (do lado da bacia grande; o canal de Bering tem ~1,7 entre os lados)
            const int PocketCells = 40;
            double minDot = Math.Cos(1.4 * (Math.PI / 2) / g.N);   // mais de ~1,4 célula de distância
            var byPair = new Dictionary<(int, int), List<(int a, int b, int d, int big)>>();
            foreach (var kv in found)
            {
                var pk = (kv.Key.Item1, kv.Key.Item2);
                if (!byPair.TryGetValue(pk, out var l)) byPair[pk] = l = new List<(int, int, int, int)>();
                l.Add((kv.Value.a, kv.Value.b, kv.Value.d, kv.Key.Item3));
            }
            foreach (var kv in byPair)
            {
                var l = kv.Value;
                l.Sort((x, y) => x.d.CompareTo(y.d));
                bool pocket = Math.Min(basinSize[kv.Key.Item1], basinSize[kv.Key.Item2]) <= PocketCells;
                var accepted = new List<int>();
                foreach (var cand in l)
                {
                    bool far = true;
                    foreach (int bc in accepted)
                        if (g.CX[bc] * g.CX[cand.big] + g.CY[bc] * g.CY[cand.big] + g.CZ[bc] * g.CZ[cand.big] > minDot) { far = false; break; }
                    if (!far) continue;
                    accepted.Add(cand.big);
                    _straits.Add(new Strait { A = cand.a, B = cand.b });
                    _straitQ.Add(0f);
                    if (!pocket) break;
                }
            }
        }

        /// <summary>Água passa do lado de termoclina mais funda (pressão maior) para o outro.</summary>
        void StepStraits(float dt)
        {
            float R = (float)RadiusM;
            for (int k = 0; k < _straits.Count; k++)
            {
                var s = _straits[k];
                float q = StraitWidthM * StraitSpeed * (Hd[s.A] - Hd[s.B]);   // m³/s, de A para B
                _straitQ[k] = q;
                Hd[s.A] -= dt * q / (float)(Grid.Area[s.A] * R * R);
                Hd[s.B] += dt * q / (float)(Grid.Area[s.B] * R * R);
            }
        }

        void StraitSalt(float dt)
        {
            float R = (float)RadiusM;
            for (int k = 0; k < _straits.Count; k++)
            {
                var s = _straits[k];
                float q = _straitQ[k];
                int from = q >= 0 ? s.A : s.B, to = q >= 0 ? s.B : s.A;
                float vol = (float)(Grid.Area[to] * R * R) * Math.Max(H0 + Hd[to], MinThickForSalt);
                float f = Math.Min(1f, dt * Math.Abs(q) / vol);
                S[to] += f * (S[from] - S[to]);
            }
        }

        // ---------- AMOC ----------

        /// <summary>
        /// Transporte da camada de cima para o norte através de uma latitude, entre duas longitudes
        /// (Sv). Na Terra, a 26,5° N no Atlântico isso é a AMOC (o giro do vento se cancela).
        /// </summary>
        public float NorthwardTransportSv(float lat, float lon0, float lon1)
        {
            var g = Grid;
            float R = (float)RadiusM;
            var edges = TransportEdges(lat, lon0, lon1);
            double sum = 0;
            // mesmas arestas e mesma ordem do laço por todas as células (a soma dá igual)
            for (int k = 0; k < edges.Length; k++)
            {
                int s = edges[k], c = s >> 2, e = s & 3, j = g.Nb[s];
                int va = g.CellVert[s], vb = g.CellVert[4 * c + (e + 1) % 4];
                float vn = 0.5f * ((VelX[va] + VelX[vb]) * g.ENx[s] + (VelY[va] + VelY[vb]) * g.ENy[s] + (VelZ[va] + VelZ[vb]) * g.ENz[s]);
                float thick = H0 + 0.5f * (Hd[c] + Hd[j]);
                if (thick < 0f) thick = 0f;
                sum += vn * g.EdgeLen[s] * R * thick;
            }
            return (float)(sum / 1e6);
        }

        // arestas que cruzam a latitude dentro da faixa de longitudes (só dependem da malha e da costa)
        float _teLat = float.NaN, _teLon0, _teLon1; int _teMask = -1; int[] _teEdges;

        int[] TransportEdges(float lat, float lon0, float lon1)
        {
            if (_teEdges != null && _teLat == lat && _teLon0 == lon0 && _teLon1 == lon1 && _teMask == _oceanMaskVersion) return _teEdges;
            var g = Grid;
            var list = new List<int>();
            for (int c = 0; c < Cells; c++)
            {
                if (!Ocean[c] || g.Lat[c] >= lat) continue;
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e, j = g.Nb[s];
                    if (!Ocean[j] || g.Lat[j] < lat) continue;
                    float lon = 0.5f * (g.Lon[c] + g.Lon[j]);
                    if (lon < lon0 || lon > lon1) continue;
                    list.Add(s);
                }
            }
            _teEdges = list.ToArray(); _teLat = lat; _teLon0 = lon0; _teLon1 = lon1; _teMask = _oceanMaskVersion;
            return _teEdges;
        }

        public void UpdateDiagnostics() => Amoc26Sv = NorthwardTransportSv(26.5f, -82f, -12f);
    }
}
