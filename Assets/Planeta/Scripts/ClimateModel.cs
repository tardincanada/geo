using System;

namespace Planeta
{
    /// <summary>
    /// Modelo de balanço de energia (EBM) 2D na malha de cubo esférico (N = 48, ~1,9°).
    ///
    ///   C dT/dt = Q (1 - albedo) - (A + B T) + div(D grad T)
    ///
    /// Q: insolação média diária (órbita, inclinação do eixo, excentricidade).
    /// Albedo: tipo de superfície + nuvens/ângulo solar (termo P2) + neve e gelo marinho.
    /// A + B T: radiação de onda longa emitida; o CO2 desloca A (forçante 5,35 ln(CO2/CO2ref)).
    /// D: transporte de calor pela atmosfera e oceano, como difusão na esfera.
    /// T é a temperatura no nível do mar; a superfície usa T - 6,5 K/km de altitude.
    ///
    /// Calibrado para a Terra atual: média global ~15 °C, equador ~29 °C, 50° N ~5 °C,
    /// Antártida ~ -22 °C (média da faixa), Ártico ~ -9 °C.
    /// </summary>
    public partial class ClimateModel
    {
        public const double DaysPerYear = 365.2422;
        public const float StepSeconds = 3600f; // passo de 1 hora

        // ---------- Parâmetros editáveis ----------
        public float ObliquityDeg = 23.44f;
        public float Eccentricity = 0.0167f;
        public float PerihelionLonDeg = 282.9f;   // longitude solar no periélio (~3 de janeiro)
        public float SolarConstant = 1361f;       // W/m²
        public float Co2Ppm = 420f;
        /// <summary>
        /// Ventos dominantes perto da superfície (m/s no máximo de cada faixa): alísios de leste até ~30°,
        /// ventos de oeste entre ~30° e ~60°, de leste perto dos polos. Levam o ar (e a temperatura do
        /// mar de onde ele vem) para cima da terra: é o que deixa a Islândia e a Europa amenas no inverno.
        /// O sentido depende da rotação (RotationSign = -1 inverte tudo). 0 desliga.
        /// </summary>
        public float WindSpeed = 3f;
        /// <summary>
        /// Quantas vezes a camada de mistura (60 m) é a espessura de água quente que as correntes carregam.
        /// As correntes levam toda a camada de cima (centenas de metros), não só a parte que troca calor com
        /// o ar; 1 = só a camada de mistura (subestima o calor levado ao norte).
        /// </summary>
        public float OceanHeatFactor = 6f;
        public float RotationSign = 1f;

        /// <summary>
        /// Com a atmosfera ligada (AtmosphereModel), o clima vira só a superfície: no mar, a camada de
        /// mistura recebe o fluxo de calor que a atmosfera calcula (AtmHeat, W/m²) e o transporte pelas
        /// correntes; na terra, a temperatura é a do ar a 2 m da atmosfera (AtmSurfaceTK). Saem o
        /// A + B T, a difusão e os ventos dominantes, que eram o papel da atmosfera.
        /// </summary>
        public bool AtmosphereFluxes;
        public float[] AtmHeat, AtmSurfaceTK;
        /// <summary>
        /// Com a atmosfera: calor que o oceano leva para os polos além das correntes de superfície
        /// (giros, redemoinhos e a circulação funda que o modelo de 1 camada não tem), como difusão
        /// só entre células de mar, em W/m²/K na esfera unitária (0,25 ~ 3e4 m²/s numa camada de 60 m).
        /// </summary>
        public float OceanDiffusion = 0.65f;
        /// <summary>
        /// Canal circumpolar (faixa de latitude só de mar, com terra mais perto do polo, como a Passagem de Drake):
        /// sem costas para apoiar correntes norte-sul, quase não passa calor através dela. Fração da difusão
        /// que o canal bloqueia (0 = nada, 1 = tudo). Calculado da geografia, vale para qualquer planeta.
        /// </summary>
        public float ChannelBlock = 1f;
        /// <summary>
        /// Sob o gelo marinho a água de cima é doce e fria (haloclina) e quase não se mistura com a de lado:
        /// fração da difusão bloqueada numa aresta em que uma das células tem gelo.
        /// </summary>
        public float IceDiffBlock = 0.95f;   // 2026-12-06: 0,7 deixava +25 W/m² chegarem sob o gelo a 85N (real 2-5) e o Ártico ficava sem gelo em setembro
        /// <summary>
        /// Idem para as correntes: sob o gelo a água quente que as correntes trazem passa por baixo da haloclina e quase
        /// não chega à camada de cima (no Ártico real o calor do mar para o gelo é só ~2-5 W/m²). Fração bloqueada
        /// do calor das correntes numa célula com gelo (0 = antigo).
        /// </summary>
        public float IceAdvBlock = 0.9f;   // 2026-12-06: com 0,95 na difusão, gelo de setembro no Norte 0 → 4,4 milhões de km² (real 3,6) no acoplado de 4 anos
        /// <summary>Largura extra do canal (graus de cada lado): a corrente circumpolar é mais larga que a faixa sem terra.</summary>
        public float ChannelWidenDeg = 6f;
        /// <summary>Depois da faixa bloqueada, a difusão volta aos poucos ao longo destes graus (sem degrau onde o calor se acumulava).</summary>
        public float ChannelTaperDeg = 0f;
        /// <summary>
        /// Profundidade (m) das soleiras que separam bacias: um mar ligado ao oceano só por passagens mais rasas
        /// (Mediterrâneo, Mar Negro, Cáspio) tem água funda própria, formada do seu inverno mais frio.
        /// 0 = desligado (todo o mar usa UpwellTAtm).
        /// </summary>
        public float BasinSillM = 0f;
        /// <summary>
        /// Com a atmosfera: temperatura da água funda que sobe (°C). Ela se forma da água mais fria e densa
        /// (perto do ponto de congelamento); 4 °C (o valor do modo simples) derretia o gelo antártico por baixo.
        /// </summary>
        public float UpwellTAtm = 0f;   // 2026-12-04: a água Circumpolar Profunda (~0-2 °C) mistura com a de inverno (−1,8); acoplado 4 anos: gelo sul de setembro 17,2 (real 16,9) contra 14,1 com 1,5
        /// <summary>
        /// Correção ASSUMIDA do oceano (só com atmosfera): calor tirado da água (W/m², positivo = tira) numa faixa de
        /// latitude de cada hemisfério, com rampa de 5° nas bordas. Faz o papel do que o oceano de 1 camada não tem:
        /// formação de água funda e de fundo (Antártica, Nórdicos), que leva calor da superfície para o fundo.
        /// Não restaura para dados: o cenário continua livre para mudar. 0 = desligado.
        /// </summary>
        public float PolarSinkS = 8.5f, PolarSinkN = 8f;   // 2026-12-07/08 acoplados: sul 15 dava gelo demais (set 27); 7 derretia devagar (set 14 no ano 12); 8,5: set 16,9, 55S 6,5 °C estável. Norte 5 perdia o gelo de setembro no ano 7-8; 8: N set 2,9 (real 3,6), terra 0,0, Winnipeg jul 26 (com 5: 31)
        public float PolarSinkSLat0 = 45f, PolarSinkSLat1 = 75f, PolarSinkNLat0 = 70f, PolarSinkNLat1 = 90f;
        float SinkAt(int i)
        {
            float lat = Grid.Lat[i];
            float amp = lat < 0f ? PolarSinkS : PolarSinkN;
            if (amp == 0f) return 0f;
            float a = Math.Abs(lat), l0 = lat < 0f ? PolarSinkSLat0 : PolarSinkNLat0, l1 = lat < 0f ? PolarSinkSLat1 : PolarSinkNLat1;
            if (a <= l0 || a >= l1 + 5f) return 0f;
            float w = Math.Min(1f, (a - l0) / 5f);
            if (l1 < 90f) w = Math.Min(w, Math.Max(0f, (l1 + 5f - a) / 5f));
            return amp * w;
        }
        bool[] _iceSnap;
        int[] _basin;            // bacia funda de cada célula de mar (-1 = rasa ou terra)
        float[] _deepT;          // temperatura da água funda que sobe em cada célula (°C)
        float[] _basinMinNow, _basinMinLast;   // menor T da superfície de cada bacia: no ano corrente e no anterior
        int _basinYear = -1, _basinCount;

        /// <summary>Número de bacias fundas separadas por soleiras e a água funda de cada uma (para o relatório).</summary>
        public string BasinReport()
        {
            UpdateBasinDeepT();
            if (_basinCount == 0) return "desligado";
            var area = new double[_basinCount];
            for (int i = 0; i < Count; i++) if (_basin[i] >= 0) area[_basin[i]] += Grid.Area[i];
            var sb = new System.Text.StringBuilder($"{_basinCount} bacias;");
            for (int b = 0; b < _basinCount; b++)
                if (area[b] > 0.01)
                {
                    int c0 = Array.IndexOf(_basin, b);
                    sb.Append($" ({Grid.Lat[c0]:0},{Grid.Lon[c0]:0}) {area[b] / (4 * Math.PI) * 100:0.0}% água funda {(_basinOpen[b] ? DeepFloor : Math.Max(DeepFloor, _basinMinLast[b])):0.0} °C;");
                }
            return sb.ToString();
        }

        void BuildBasins()
        {
            _basin = new int[Count]; _deepT = new float[Count];
            for (int i = 0; i < Count; i++) { _basin[i] = -1; _deepT[i] = DeepFloor; }
            _basinCount = 0;
            if (BasinSillM <= 0f) return;
            var stack = new System.Collections.Generic.Stack<int>();
            for (int i0 = 0; i0 < Count; i0++)
            {
                if (!_ocean[i0] || _depth[i0] < BasinSillM || _basin[i0] >= 0) continue;
                int id = _basinCount++;
                _basin[i0] = id; stack.Push(i0);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    for (int e = 0; e < 4; e++)
                    {
                        int j = Grid.Nb[4 * c + e];
                        if (_ocean[j] && _depth[j] >= BasinSillM && _basin[j] < 0) { _basin[j] = id; stack.Push(j); }
                    }
                }
            }
            // células rasas ficam com a bacia funda vizinha mais próxima (alcance de algumas células)
            for (int pass = 0; pass < 3; pass++)
            {
                var nb = (int[])_basin.Clone();
                for (int i = 0; i < Count; i++)
                    if (_ocean[i] && _basin[i] < 0)
                        for (int e = 0; e < 4; e++) { int j = Grid.Nb[4 * i + e]; if (_basin[j] >= 0) { nb[i] = _basin[j]; break; } }
                _basin = nb;
            }
            // a bacia maior (e qualquer uma com mais de BasinMaxFrac do planeta) é o oceano aberto: água funda = piso
            var bArea = new double[_basinCount]; double tot = 0;
            for (int i = 0; i < Count; i++) { tot += Grid.Area[i]; if (_basin[i] >= 0) bArea[_basin[i]] += Grid.Area[i]; }
            int big = 0; for (int b = 1; b < _basinCount; b++) if (bArea[b] > bArea[big]) big = b;
            _basinOpen = new bool[_basinCount];
            for (int b = 0; b < _basinCount; b++) _basinOpen[b] = b == big || bArea[b] > BasinMaxFrac * tot;
            _basinMinNow = new float[_basinCount]; _basinMinLast = new float[_basinCount];
            for (int b = 0; b < _basinCount; b++) { _basinMinNow[b] = 99f; _basinMinLast[b] = 99f; }
            _basinYear = -1;
        }

        /// <summary>Água funda do oceano aberto: UpwellTAtm com atmosfera, UpwellT no modo simples.</summary>
        float DeepFloor => AtmosphereFluxes ? UpwellTAtm : UpwellT;

        // ---------- Camada de mistura sazonal ----------
        /// <summary>
        /// Camada de mistura que muda com a estação: quando o mar ganha calor ela fica rasa (aquece rápido, como no verão
        /// real), quando perde ela afunda e mistura a água guardada embaixo (o frio do inverno passado). A coluna de
        /// MixDepth (60 m) guarda o calor total; só a parte de cima troca com o ar. Ligada por padrão (validada nos dois modos).
        /// </summary>
        public bool SeasonalMixedLayer = true;
        /// <summary>Espessura mínima da camada, como fração de MixDepth (0,7 = 42 m; 0,4 aquecia demais os verões do mar).</summary>
        public float MldMinFrac = 0.7f;
        /// <summary>Dias para a camada ficar rasa quando o mar aquece e para afundar quando esfria.</summary>
        public float MldShoalDays = 10f, MldDeepenDays = 30f;
        /// <summary>Temperatura (°C) a partir da qual o aquecimento estratifica por inteiro (em água mais fria a camada fica mais funda).</summary>
        public float MldStratT = 10f;
        float[] _mls;   // espessura da camada de mistura / MixDepth (MldMinFrac..1)
        float[] _tb;    // temperatura da água guardada embaixo da camada (°C)

        float MixScale(int i) => SeasonalMixedLayer && _mls != null ? _mls[i] : 1f;

        /// <summary>Depois do passo da água aberta: a camada fica rasa ou afunda e troca água com a de baixo (conserva o calor).</summary>
        float MixLayerStep(int i, float t, float tn, float dt, bool iced)
        {
            if (!SeasonalMixedLayer) return tn;
            if (_mls == null) { _mls = new float[Count]; _tb = new float[Count]; for (int k = 0; k < Count; k++) { _mls[k] = 1f; _tb[k] = T[k]; } }
            float s = _mls[i];
            if (iced) { _mls[i] = 1f; _tb[i] = tn; return tn; }
            bool warming = tn > t;
            // água fria quase não muda de densidade com o calor (expansão térmica ~0 perto de 0 °C): o aquecimento
            // não estratifica e a camada não fica rasa; o efeito cresce até MldStratT
            float strat = Clamp01(tn / MldStratT);
            float target = warming ? 1f - (1f - MldMinFrac) * strat : 1f;
            float tau = (warming ? MldShoalDays : MldDeepenDays) * 86400f;
            float sn = s + (target - s) * Math.Min(1f, dt / tau);
            if (sn > s)
            {
                // afunda: mistura a água de baixo
                tn = (s * tn + (sn - s) * _tb[i]) / sn;
                if (sn >= 0.999f) { sn = 1f; _tb[i] = tn; }
            }
            else if (sn < s)
            {
                // fica rasa: a água que sai da camada vai para baixo com a temperatura atual
                float below = 1f - s, add = s - sn;
                _tb[i] = (_tb[i] * below + tn * add) / (below + add);
            }
            _mls[i] = sn;
            return tn;
        }

        // ---------- Advecção conservativa ----------
        /// <summary>
        /// Calor das correntes em forma de fluxo pelas arestas (velocidade da aresta = média das duas células; o que sai de
        /// uma entra na outra), troca vertical neutra onde a corrente converge ou diverge, e o resto que não fecha na malha
        /// do clima devolvido igual a todo o mar. As correntes só movem calor: a soma no globo é zero.
        /// A forma antiga (upwind com a velocidade da célula) criava ou sumia calor onde a corrente não fecha na malha do clima.
        /// </summary>
        public bool ConservativeAdvection = false;
        /// <summary>Com a atmosfera ligada usa sempre a forma conservativa (validada no acoplado: termo global das correntes 0).
        /// No modo simples a forma antiga fica, porque a calibração dele contava com o sumidouro (sem ele: +0,7 °C, menos gelo sul).</summary>
        public bool ConservativeInAtmosphere = true;
        bool ConsAtm => ConservativeAdvection || ConservativeInAtmosphere;
        float[] _advC, _divC;

        void ComputeConservativeAdv()
        {
            if (_advC == null) { _advC = new float[Count]; _divC = new float[Count]; }
            for (int i = 0; i < Count; i++)
            {
                _advC[i] = 0f; _divC[i] = 0f;
                if (!_ocean[i]) continue;
                float ti = IceThick[i] > 0f ? Tf : T[i];
                float h = 0f, dv = 0f;
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * i + e, j = Grid.Nb[s];
                    if (!_ocean[j]) continue;
                    float un = 0.5f * ((OceanVX[i] + OceanVX[j]) * Grid.ENx[s] + (OceanVY[i] + OceanVY[j]) * Grid.ENy[s] + (OceanVZ[i] + OceanVZ[j]) * Grid.ENz[s]);
                    float c = OceanHeatFactor * Math.Min(_carryFrac[i], _carryFrac[j]);
                    float f = un * c * _advW[s];          // taxa de volume (1/s, numa coluna de 60 m) saindo pela aresta
                    float tj = IceThick[j] > 0f ? Tf : T[j];
                    h -= f * (un >= 0f ? ti : tj);
                    dv += f;
                }
                _advC[i] = h; _divC[i] = dv;
            }
            // troca vertical neutra (a água que afunda ou sobe tem a T da própria célula: campo uniforme não muda);
            // o que sobra no globo (a corrente da malha do clima não fecha) volta espalhado por todo o mar
            double sum = 0, area = 0;
            for (int i = 0; i < Count; i++)
            {
                if (!_ocean[i]) continue;
                float ti = IceThick[i] > 0f ? Tf : T[i];
                _advC[i] += _divC[i] * ti;
                sum += _advC[i] * Grid.Area[i]; area += Grid.Area[i];
            }
            float fix = area > 0 ? (float)(sum / area) : 0f;
            for (int i = 0; i < Count; i++) if (_ocean[i]) _advC[i] -= fix;
            AdvFixLast = fix;
        }
        /// <summary>Correção global do último passo (K/s numa coluna de 60 m; vezes COcean = W/m²), para diagnóstico.</summary>
        public float AdvFixLast;

        int _basinDay = -1;
        bool[] _basinOpen;
        /// <summary>Bacias maiores que esta fração da superfície contam como oceano aberto (só mares fechados têm água funda própria).</summary>
        public float BasinMaxFrac = 0.05f;
        /// <summary>Fração mais fria da área de cada bacia cuja média dá a água funda (a água densa se forma nos cantos mais frios).</summary>
        public float BasinColdFrac = 0.25f;

        /// <summary>Média da área mais fria (BasinColdFrac) de cada bacia agora.</summary>
        void BasinColdMean(float[] result)
        {
            var lists = new System.Collections.Generic.List<(float t, double a)>[_basinCount];
            for (int b = 0; b < _basinCount; b++) lists[b] = new System.Collections.Generic.List<(float, double)>();
            for (int i = 0; i < Count; i++) if (_basin[i] >= 0) lists[_basin[i]].Add((Math.Max(Tf, T[i]), Grid.Area[i]));
            for (int b = 0; b < _basinCount; b++)
            {
                var l = lists[b]; l.Sort((x, y) => x.t.CompareTo(y.t));
                double tot = 0; foreach (var x in l) tot += x.a;
                double want = Math.Max(1e-12, tot * BasinColdFrac), acc = 0, sum = 0;
                foreach (var x in l) { double a = Math.Min(x.a, want - acc); if (a <= 0) break; sum += x.t * a; acc += a; }
                result[b] = acc > 0 ? (float)(sum / acc) : 99f;
            }
        }

        void UpdateBasinDeepT()
        {
            if (_basin == null) BuildBasins();
            if (_basinCount == 0) return;
            int year = (int)Math.Floor(Day / DaysPerYear);
            int day = (int)Math.Floor(Day);
            var now = new float[_basinCount];
            if (_basinYear < 0)
            {
                BasinColdMean(now);
                for (int b = 0; b < _basinCount; b++) _basinMinLast[b] = Math.Min(_basinMinLast[b], now[b]);
                _basinYear = year; _basinDay = day;
            }
            else if (year != _basinYear)
            {
                for (int b = 0; b < _basinCount; b++) { _basinMinLast[b] = _basinMinNow[b]; _basinMinNow[b] = 99f; }
                _basinYear = year;
            }
            if (day != _basinDay)
            {
                _basinDay = day;
                BasinColdMean(now);
                for (int b = 0; b < _basinCount; b++) if (now[b] < _basinMinNow[b]) _basinMinNow[b] = now[b];
            }
            for (int i = 0; i < Count; i++)
            {
                int b = _basin[i];
                // a água funda vem do inverno mais frio da bacia (média dos cantos mais frios); no oceano aberto isso é o gelo (fica o piso)
                _deepT[i] = b < 0 || _basinOpen[b] ? DeepFloor : Math.Max(DeepFloor, _basinMinLast[b]);
            }
        }
        float[] _channel;    // por aresta: 1 se toca o canal (em todas as direções: na malha de cubo as arestas
                             // cortam a latitude na diagonal, e um bloqueio só norte-sul deixava o calor passar em zigue-zague)

        // ---------- Constantes calibradas ----------
        const float A0 = 201f;          // W/m² (T em °C) para CO2 = 420 ppm
        const float Co2Ref = 420f;
        const float B = 2.09f;          // W/m²/K
        const float D = 0.65f;          // W/m²/K (difusão na esfera unitária)
        const float CLand = 1.0e7f;     // J/m²/K (solo + coluna de ar)
        const float COcean = 4.0e6f * 60f; // camada de mistura de 60 m
        const float AlbedoFrozen = 0.62f;
        const float Lapse = 0.0065f;    // K/m
        const float CAir = 1.0e7f;      // J/m²/K: coluna de ar que o vento carrega
        const float MaxNeighbourWeight = 0.22f;
        const float MaxTotalWeight = 0.8f;
        // gelo marinho termodinâmico
        const float Tf = -1.8f;          // congelamento da água do mar
        const float KIce = 2.0f;         // condutividade do gelo (W/m/K)
        const float RhoLIce = 3.0e8f;    // calor latente por m³ de gelo (J/m³)
        const float IceFullM = 0.5f;     // a partir dessa espessura o gelo cobre a célula toda
        /// <summary>Calor que sobe do oceano fundo para a camada de cima sob o gelo (W/m²).</summary>
        public float DeepOceanHeat = 2f; // estabilidade da difusão explícita nas células menores
        /// <summary>
        /// Inversão sobre neve no inverno: ar frio e parado junto ao chão isola a superfície do ar mais quente que
        /// passa por cima. A troca de calor (difusão e vento) numa aresta com terra coberta de neve cai por este
        /// fator (0 = sem efeito). Simétrico nas duas células, então conserva energia.
        /// </summary>
        public float InversionDecoupling = 0f;
        /// <summary>
        /// Difusão entre terra e mar aberto (fração da difusão normal). Aqui o ar e a superfície são uma
        /// variável só; numa costa, o ar quente da terra sobre mar frio (ou o contrário) fica estável e troca
        /// pouco calor com a água. Sem isso o verão da terra aquecia o Mar do Labrador e a Baía de Hudson
        /// (~200 a 400 W/m²) e o mar aquecia o inverno do Canadá. Simétrico na aresta, conserva energia.
        /// </summary>
        public float CoastDiffFactor = 1f;
        /// <summary>
        /// Inversão de superfície (diagnóstico): T é a temperatura da coluna de ar que irradia para o espaço; sobre
        /// neve, sem sol, o ar junto ao chão fica até este tanto (K) mais frio que a coluna (Canadá, Sibéria, Alasca no inverno).
        /// Não muda a energia do planeta, só a temperatura do ar a 2 m que o jogador vê e o validador compara.
        /// </summary>
        public float SurfaceInversionK = 10f;
        /// <summary>Sol absorvido (W/m²) a partir do qual a inversão some (a superfície se aquece de dia).</summary>
        public float InversionSunWm2 = 80f;

        /// <summary>Temperatura da água que sobe de baixo da termoclina (°C).</summary>
        public float UpwellT = 4f;
        /// <summary>
        /// Escala (m) da termoclina para a água que sobe: ela chega com T = tw + (UpwellT - tw)·exp(-D/escala),
        /// D = profundidade da termoclina. Termoclina rasa (Pacífico leste, costas) traz água fria; funda quase não muda nada.
        /// </summary>
        public float UpwellScaleM = 100f;
        /// <summary>Multiplica a subida de Ekman no calor (0 desliga).</summary>
        public float UpwellFactor = 1f;
        const float MixDepth = 60f;     // camada de mistura (m), a mesma de COcean
        const float MinSeaDepth = 15f;
        readonly float[] _depth;   // profundidade do mar (m)
        readonly float[] _mixFrac, _carryFrac, _deepFrac;   // por célula: fração da camada de mistura, da camada das correntes e água funda abaixo

        public readonly CubeGrid Grid;
        public readonly int Count;
        public double RadiusM = 6.371e6;

        // ---------- Estado ----------
        /// <summary>
        /// Diagnóstico (só se RecordTerms): calor recebido no último passo por célula (W/m²): sol menos
        /// radiação para o espaço, difusão, ar trazido pelo vento, correntes do oceano e água que sobe (no mar).
        /// </summary>
        public bool RecordTerms;
        public float[] QRad, QDiff, QAir, QCurr, QUp;

        /// <summary>Ar a 2 m reduzido ao nível do mar (°C): T menos a inversão de superfície.</summary>
        public float[] AirT;
        public float[] T, SurfaceT, Albedo, Frozen, SnowLand, IceSea, AnnualMean, Insolation;
        /// <summary>Espessura do gelo marinho (m). Com gelo, T é a temperatura da superfície do gelo; a água embaixo fica em -1,8 °C.</summary>
        public float[] IceThick;
        public double Day;                             // dias desde 1 de janeiro do ano 0
        public int CompletedYears;
        public bool HasAnnualMean;

        /// <summary>Correntes do oceano no centro de cada célula (vetor 3D tangente, m/s). Transportam calor no mar.</summary>
        public float[] OceanVX, OceanVY, OceanVZ;
        /// <summary>Subida de água por Ekman na base da camada de mistura (m/s, positiva = sobe), do oceano.</summary>
        public float[] Upwelling;
        /// <summary>Profundidade da termoclina do oceano (m).</summary>
        public float[] ThermoclineDepth;

        readonly float[] _next, _annualAcc, _snowCov, _openSea;
        double _annualSeconds;
        int _accYear;
        readonly bool[] _ocean, _sheet;
        readonly float[] _lapse, _baseAlbedo, _sinLat, _cosLat;
        readonly float[] _diffW;     // 4 por célula: D * L / (d * A) (W/m²/K por K de diferença)
        readonly float[] _advW;      // 4 por célula: L / A (1/m), vezes a velocidade normal = taxa
        readonly float[] _windN;     // 4 por célula: componente do vento dominante (por m/s de WindSpeed) na normal da aresta
        // insolação por faixa de latitude (0,25°), interpolada para cada célula
        const int QBins = 721;
        readonly float[] _qBand = new float[QBins];

        public bool IsOcean(int i) => _ocean[i];
        /// <summary>Temperatura na altitude da superfície (°C; T é reduzida ao nível do mar).</summary>
        public float LocalT(int i) => T[i] - _lapse[i];
        /// <summary>Altitude da superfície agora (m; com o manto de gelo atual).</summary>
        public float SurfaceElev(int i) => _lapse[i] / Lapse;
        public const float LapseRate = Lapse;

        public ClimateModel(CubeGrid grid, CubeTerrain terrain)
        {
            Grid = grid; Count = grid.CellCount;
            T = new float[Count]; SurfaceT = new float[Count]; AirT = new float[Count]; Albedo = new float[Count]; Frozen = new float[Count];
            SnowLand = new float[Count]; IceSea = new float[Count]; IceThick = new float[Count]; AnnualMean = new float[Count]; Insolation = new float[Count];
            OceanVX = new float[Count]; OceanVY = new float[Count]; OceanVZ = new float[Count]; Upwelling = new float[Count]; ThermoclineDepth = new float[Count];
            for (int c = 0; c < Count; c++) ThermoclineDepth[c] = 400f;
            _next = new float[Count]; _annualAcc = new float[Count]; _snowCov = new float[Count]; _openSea = new float[Count];
            _mixFrac = new float[Count]; _carryFrac = new float[Count]; _deepFrac = new float[Count]; _depth = new float[Count];
            _ocean = new bool[Count]; _sheet = new bool[Count];
            _lapse = new float[Count]; _lapse0 = new float[Count]; _baseAlbedo = new float[Count];
            _sinLat = new float[Count]; _cosLat = new float[Count];
            _diffW = new float[4 * Count]; _advW = new float[4 * Count]; _windN = new float[4 * Count];
            for (int c = 0; c < Count; c++)
            {
                _sinLat[c] = (float)grid.CZ[c];
                _cosLat[c] = (float)Math.Sqrt(Math.Max(0.0, 1.0 - grid.CZ[c] * grid.CZ[c]));
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    _diffW[s] = (float)(D * grid.EdgeLen[s] / (grid.EdgeDist[s] * grid.Area[c]));
                    _advW[s] = (float)(grid.EdgeLen[s] / (grid.Area[c] * RadiusM));
                }
                // vento de leste-oeste em função da latitude: -sen(6|lat|) dá leste (-) em 15°, oeste (+) em 45°, leste em 75°
                double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, grid.CZ[c])));
                double u = -Math.Sin(6.0 * Math.Abs(lat));
                double cl = Math.Sqrt(grid.CX[c] * grid.CX[c] + grid.CY[c] * grid.CY[c]);
                double ex = cl > 1e-9 ? -grid.CY[c] / cl : 0, ey = cl > 1e-9 ? grid.CX[c] / cl : 0;
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    _windN[s] = (float)(u * (ex * grid.ENx[s] + ey * grid.ENy[s]));
                }
            }
            LoadSurface(terrain);
            ResetTemperature();
        }

        /// <summary>Recalcula o canal circumpolar (depois de mudar ChannelWidenDeg).</summary>
        public void UpdateChannels() => ComputeChannels();
        /// <summary>Refaz as bacias fundas (depois de mudar BasinSillM).</summary>
        public void ResetBasins() => _basin = null;

        public void LoadSurface(CubeTerrain t)
        {
            for (int i = 0; i < Count; i++)
            {
                _sheet[i] = t.Ice[i] > 100f;
                _ocean[i] = t.IsOcean(i);
                // profundidade do mar: em mares rasos (Baía de Hudson, Mar do Norte) a camada de mistura e a camada
                // que as correntes carregam não podem ser mais fundas que o fundo
                float depth = _ocean[i] ? Math.Max(MinSeaDepth, -t.Bed[i]) : 0f;
                _depth[i] = depth;
                _mixFrac[i] = _ocean[i] ? Math.Min(1f, depth / MixDepth) : 1f;
                _carryFrac[i] = _ocean[i] ? Math.Min(1f, depth / (MixDepth * Math.Max(1f, OceanHeatFactor))) : 1f;
                _deepFrac[i] = _ocean[i] ? Clamp01((depth - MixDepth) / 100f) : 0f;
                _lapse[i] = Lapse * t.Surface(i);
                _lapse0[i] = _lapse[i];
                float p2 = 0.5f * (3f * _sinLat[i] * _sinLat[i] - 1f);
                _baseAlbedo[i] = (_ocean[i] ? 0.29f : 0.30f) + 0.07f * p2;
            }
            ComputeChannels();
            InitIce(t);
        }

        void ComputeChannels()
        {
            // faixas de 2° de latitude: aberta = (quase) sem terra; é canal se houver terra mais perto do polo
            const int nBins = 90;
            var land = new double[nBins]; var all = new double[nBins];
            for (int i = 0; i < Count; i++)
            {
                int b = Math.Max(0, Math.Min(nBins - 1, (int)((Grid.Lat[i] + 90f) / 2f)));
                all[b] += Grid.Area[i]; if (!_ocean[i]) land[b] += Grid.Area[i];
            }
            var open = new float[nBins];
            for (int b = 0; b < nBins; b++)
            {
                if (all[b] <= 0 || land[b] / all[b] > 0.01) continue;
                bool south = b < nBins / 2, poleLand = false;
                for (int k = south ? b - 1 : b + 1; k >= 0 && k < nBins; k += south ? -1 : 1)
                    if (land[k] > 0) { poleLand = true; break; }
                if (poleLand) open[b] = 1f;
            }
            int widen = (int)Math.Round(ChannelWidenDeg / 2f), taper = (int)Math.Round(ChannelTaperDeg / 2f);
            if (widen > 0 || taper > 0)
            {
                var o2 = (float[])open.Clone();
                for (int b = 0; b < nBins; b++)
                    if (open[b] > 0f)
                        for (int k = Math.Max(0, b - widen - taper); k <= Math.Min(nBins - 1, b + widen + taper); k++)
                        {
                            int d = Math.Abs(k - b) - widen;
                            float f = d <= 0 ? 1f : 1f - d / (float)(taper + 1);
                            if (f > o2[k]) o2[k] = f;
                        }
                open = o2;
            }
            _channel = new float[4 * Count];
            for (int i = 0; i < Count; i++)
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * i + e, j = Grid.Nb[s];
                    int bi = Math.Max(0, Math.Min(nBins - 1, (int)((Grid.Lat[i] + 90f) / 2f)));
                    int bj = Math.Max(0, Math.Min(nBins - 1, (int)((Grid.Lat[j] + 90f) / 2f)));
                    _channel[s] = Math.Max(open[bi], open[bj]);
                }
        }

        /// <summary>Faixas de latitude que são canal circumpolar (para o relatório): lista "de..até" em graus.</summary>
        public string ChannelBands()
        {
            var sb = new System.Text.StringBuilder();
            float lo = float.NaN, last = float.NaN;
            var lats = new System.Collections.Generic.SortedSet<float>();
            for (int i = 0; i < Count; i++)
                for (int e = 0; e < 4; e++)
                    if (_channel[4 * i + e] > 0.5f) lats.Add((float)Math.Round(Grid.Lat[i]));
            foreach (float l in lats)
            {
                if (float.IsNaN(lo)) lo = l;
                else if (l > last + 2.5f) { sb.Append($"{lo:0}..{last:0} "); lo = l; }
                last = l;
            }
            if (!float.IsNaN(lo)) sb.Append($"{lo:0}..{last:0}");
            return sb.Length > 0 ? sb.ToString() : "nenhuma";
        }

        /// <summary>
        /// Partida observada (1º de janeiro): temperatura ao nível do mar (°C, NaN = sem dado) e espessura do gelo
        /// marinho (m). Null = partida inventada (curva por latitude, sem gelo), para planetas sem observações.
        /// </summary>
        public float[] StartT, StartIce;

        public void ResetTemperature()
        {
            for (int i = 0; i < Count; i++)
            {
                T[i] = 28f - 45f * _sinLat[i] * _sinLat[i];
                if (StartT != null && !float.IsNaN(StartT[i])) T[i] = StartT[i];
            }
            for (int i = 0; i < Count; i++)
            {
                IceThick[i] = _ocean[i] && StartIce != null ? StartIce[i] : 0f;
                if (_ocean[i] && T[i] < Tf) T[i] = Tf;
            }
            ResetIce();
            Day = 0; CompletedYears = 0; HasAnnualMean = false;
            Array.Clear(_annualAcc, 0, _annualAcc.Length);
            _annualSeconds = 0; _accYear = 0;
            ComputeInsolation(0);
            UpdateDiagnostics();
        }

        /// <summary>
        /// Versão da física do clima: aumentar sempre que uma mudança no código alterar o resultado,
        /// para que partidas salvas em disco sejam recalculadas.
        /// </summary>
        public const int PhysicsVersion = 10;   // 10 = difusão reduzida entre terra e mar aberto; 9 = mares rasos (fundo limita camada de mistura e correntes); 8 = inversão sobre neve; 7 = subida de Ekman traz água de baixo; 6 = gelo marinho com espessura e calor latente   // 3 = ventos dominantes com passo estável

        /// <summary>Impressão digital dos parâmetros que mudam o clima equilibrado.</summary>
        public uint ParamKey()
        {
            uint h = 2166136261u;
            void Add(float x) { foreach (var b in BitConverter.GetBytes(x)) { h ^= b; h *= 16777619u; } }
            Add(PhysicsVersion); Add(Grid.N); Add(ObliquityDeg); Add(Eccentricity); Add(PerihelionLonDeg);
            Add(SolarConstant); Add(Co2Ppm); Add((float)RadiusM); Add(WindSpeed); Add(RotationSign); Add(OceanHeatFactor); Add(DeepOceanHeat); Add(UpwellT); Add(UpwellScaleM); Add(StartT != null ? 1f : 0f); Add(InversionDecoupling); Add(CoastDiffFactor); Add(SurfaceInversionK); Add(InversionSunWm2); Add(UpwellFactor);
            if (ConservativeAdvection) Add(4f);   // só na chave quando ligada
            if (SeasonalMixedLayer) { Add(3f); Add(MldMinFrac); Add(MldShoalDays); Add(MldDeepenDays); Add(MldStratT); }   // só na chave quando ligada
            if (BasinSillM > 0f) { Add(2f); Add(BasinSillM); Add(BasinColdFrac); Add(BasinMaxFrac); }   // bacias no modo simples (só na chave quando ligado)
            if (AtmosphereFluxes) { Add(1f); Add(OceanDiffusion); Add(ChannelBlock); Add(IceDiffBlock); if (IceAdvBlock > 0f) Add(IceAdvBlock + 10f); Add(ChannelWidenDeg); Add(UpwellTAtm); Add(ChannelTaperDeg); Add(BasinSillM); if (ConsAtm) Add(4f); if (PolarSinkS != 0f || PolarSinkN != 0f) { Add(5f); Add(PolarSinkS); Add(PolarSinkN); Add(PolarSinkSLat0); Add(PolarSinkSLat1); Add(PolarSinkNLat0); Add(PolarSinkNLat1); } }   // só entra na chave quando ligado: não invalida as partidas salvas sem atmosfera
            // relevo e mantos de gelo do início (os mantos mudam com o clima; a chave é a do planeta como começou)
            for (int i = 0; i < Count; i++) { Add(_lapse0[i]); h ^= (byte)((_ocean[i] ? 1 : 0) | (_ice0[i] > 100f ? 2 : 0)); h *= 16777619u; }
            return h;
        }

        /// <summary>Estado completo (temperatura, calendário e médias anuais), para salvar a partida.</summary>
        public byte[] SaveState()
        {
            using (var ms = new System.IO.MemoryStream())
            using (var w = new System.IO.BinaryWriter(ms))
            {
                w.Write(Count); w.Write(Day); w.Write(CompletedYears); w.Write(HasAnnualMean);
                w.Write(_annualSeconds); w.Write(_accYear);
                foreach (var arr in new[] { T, AnnualMean, _annualAcc, IceThick }) foreach (float x in arr) w.Write(x);
                w.Flush();
                return ms.ToArray();
            }
        }

        public bool LoadState(byte[] b)
        {
            try
            {
                using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(b)))
                {
                    if (r.ReadInt32() != Count) return false;
                    Day = r.ReadDouble(); CompletedYears = r.ReadInt32(); HasAnnualMean = r.ReadBoolean();
                    _annualSeconds = r.ReadDouble(); _accYear = r.ReadInt32();
                    foreach (var arr in new[] { T, AnnualMean, _annualAcc, IceThick }) for (int i = 0; i < Count; i++) arr[i] = r.ReadSingle();
                }
                ComputeInsolation(DayOfYear);
                UpdateDiagnostics();
                return true;
            }
            catch (Exception) { return false; }
        }

        public void Spinup(int years)
        {
            int steps = (int)(years * DaysPerYear * 86400.0 / StepSeconds);
            for (int s = 0; s < steps; s++) Step();
        }

        // ---------- Órbita ----------

        /// <summary>Declinação solar (rad) e distância ao Sol (UA) para um dia do ano.</summary>
        public void SunPosition(double dayOfYear, out double declination, out double distance)
        {
            double e = Eccentricity;
            double M = 2.0 * Math.PI * (dayOfYear - 3.0) / DaysPerYear;
            double nu = M + 2.0 * e * Math.Sin(M) + 1.25 * e * e * Math.Sin(2.0 * M);
            double lambda = nu + PerihelionLonDeg * Math.PI / 180.0;
            declination = Math.Asin(Math.Sin(ObliquityDeg * Math.PI / 180.0) * Math.Sin(lambda));
            distance = (1.0 - e * e) / (1.0 + e * Math.Cos(nu));
        }

        public double DayOfYear => Day - Math.Floor(Day / DaysPerYear) * DaysPerYear;

        /// <summary>Insolação média do dia numa latitude (W/m²).</summary>
        public static double DailyInsolation(double latRad, double dec, double k)
        {
            double x = -Math.Tan(latRad) * Math.Tan(dec);
            if (x > 1) x = 1; else if (x < -1) x = -1;
            double h0 = Math.Acos(x);
            return Math.Max(0.0, k * (h0 * Math.Sin(latRad) * Math.Sin(dec) + Math.Cos(latRad) * Math.Cos(dec) * Math.Sin(h0)));
        }

        // entrada do último ComputeInsolation: com a atmosfera ele era chamado duas vezes por hora com o mesmo dia
        double _insDay = double.NaN;
        float _insS, _insE, _insO, _insP;

        void ComputeInsolation(double dayOfYear)
        {
            if (dayOfYear == _insDay && SolarConstant == _insS && Eccentricity == _insE && ObliquityDeg == _insO && PerihelionLonDeg == _insP) return;
            _insDay = dayOfYear; _insS = SolarConstant; _insE = Eccentricity; _insO = ObliquityDeg; _insP = PerihelionLonDeg;
            SunPosition(dayOfYear, out double dec, out double r);
            double k = SolarConstant / Math.PI / (r * r);
            for (int b = 0; b < QBins; b++)
                _qBand[b] = (float)DailyInsolation((-90.0 + b * 0.25) * Math.PI / 180.0, dec, k);
            for (int i = 0; i < Count; i++)
            {
                float x = (Grid.Lat[i] + 90f) * 4f;
                int b = (int)x; if (b >= QBins - 1) b = QBins - 2;
                float t = x - b;
                Insolation[i] = _qBand[b] + t * (_qBand[b + 1] - _qBand[b]);
            }
        }

        // ---------- Passo de tempo ----------

        public void Step()
        {
            float dt = StepSeconds;
            ComputeInsolation(DayOfYear);
            float A = A0 - 5.35f * (float)Math.Log(Math.Max(Co2Ppm, 1f) / Co2Ref);
            var nb = Grid.Nb;
            float windU = WindSpeed * (RotationSign < 0f ? -1f : 1f);
            if (IceActive) IceHour(dt);
            if (AtmosphereFluxes && AtmHeat != null && AtmSurfaceTK != null) { StepWithAtmosphere(dt); return; }
            if (BasinSillM > 0f) UpdateBasinDeepT();
            if (ConservativeAdvection) ComputeConservativeAdv();
            // neve na terra (do estado atual, antes do passo), para a inversão nas arestas
            for (int i = 0; i < Count; i++)
            {
                _snowCov[i] = _ocean[i] ? 0f : Clamp01((0f - (T[i] - _lapse[i])) / 10f);
                _openSea[i] = _ocean[i] ? Clamp01(1f - IceThick[i] / IceFullM) : 0f;
            }
            for (int i = 0; i < Count; i++)
            {
                float t = T[i];
                bool ocean = _ocean[i];
                float ts = t - _lapse[i];

                float ice = ocean ? IceThick[i] : 0f;
                // terra: neve conforme a temperatura; mar: fração coberta pelo gelo (pela espessura)
                float frozen = ocean ? Clamp01(ice / IceFullM) : Clamp01((0f - ts) / 10f);
                if (_sheet[i]) frozen = 1f;
                float a = _baseAlbedo[i] + frozen * (AlbedoFrozen - _baseAlbedo[i]);
                if (_sheet[i] && a < AlbedoFrozen) a = AlbedoFrozen;

                // mar aberto guarda calor na camada de mistura; o gelo isola conforme cobre a célula
                float cOc = COcean * _mixFrac[i] * (ocean ? MixScale(i) : 1f);
                float cap = ocean ? cOc + frozen * (CLand - cOc) : CLand;
                float oht = OceanHeatFactor * _carryFrac[i];   // calor levado pelas correntes, limitado pelo fundo
                float k0 = dt / cap;

                // difusão (calor levado pela atmosfera e pelo oceano) e advecção pelas correntes
                float diff = 0f, adv = 0f, air = 0f, wsum = 0f;
                float airK = dt * Math.Min(1f, CAir / cap);
                float vx = OceanVX[i], vy = OceanVY[i], vz = OceanVZ[i];
                // com gelo, a água embaixo está em Tf e as correntes trazem calor que derrete o gelo por baixo
                float tw = ice > 0f ? Tf : t;
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * i + e, j = nb[s];
                    float inv = 1f - InversionDecoupling * Math.Max(_snowCov[i], _snowCov[j]);
                    float w = _diffW[s] * k0;
                    if (w > MaxNeighbourWeight) w = MaxNeighbourWeight;
                    w *= inv * (1f - (1f - CoastDiffFactor) * Math.Abs(_openSea[i] - _openSea[j]));
                    diff += w * (T[j] - t); wsum += w;
                    // ar chegando com o vento dominante traz a temperatura de onde veio (upwind)
                    float wn = windU * _windN[s];
                    if (wn < 0f) { float wa = -wn * _advW[s] * airK * inv; air += wa * (T[j] - t); wsum += wa; }
                    if (ocean && _ocean[j])
                    {
                        // água entrando por esta aresta traz a temperatura da água do vizinho (upwind)
                        float un = vx * Grid.ENx[s] + vy * Grid.ENy[s] + vz * Grid.ENz[s];
                        float twj = IceThick[j] > 0f ? Tf : T[j];
                        if (un < 0f) adv += -un * _advW[s] * (twj - tw);
                    }
                }

                if (ConservativeAdvection && ocean) { adv = _advC[i]; oht = 1f; }
                float net = Insolation[i] * (1f - a) - (A + B * t);
                // água fria (ou, no Oceano Austral, mais quente que o gelo) subindo onde o vento afasta a água de cima
                float up = 0f;
                if (ocean && UpwellFactor > 0f)
                {
                    float wu = Upwelling[i] * UpwellFactor;
                    if (wu > 0f && _deepFrac[i] > 0f)
                    {
                        float dep = Math.Max(50f, ThermoclineDepth[i]);
                        up = _deepFrac[i] * wu / MixDepth * (float)Math.Exp(-dep / UpwellScaleM) * ((BasinSillM > 0f ? _deepT[i] : UpwellT) - tw);   // K/s numa camada de 60 m
                    }
                }
                // passo explícito: a soma dos pesos dos vizinhos precisa ficar abaixo de 1 (senão vira xadrez
                // que explode); nas células de terra pequenas, difusão + vento passavam disso
                if (wsum > MaxTotalWeight) { float k = MaxTotalWeight / wsum; diff *= k; air *= k; }
                if (RecordTerms)
                {
                    if (QRad == null) { QRad = new float[Count]; QDiff = new float[Count]; QAir = new float[Count]; QCurr = new float[Count]; QUp = new float[Count]; }
                    QRad[i] = net; QDiff[i] = diff * cap / dt; QAir[i] = air * cap / dt;
                    QCurr[i] = ocean ? (ice <= 0f ? adv * oht * COcean : Math.Max(0f, adv) * oht * COcean) : 0f;
                    QUp[i] = ocean ? (ice <= 0f ? up * COcean : Math.Max(0f, up) * COcean) : 0f;
                }
                float tn;
                if (!ocean)
                    tn = t + net * k0 + diff + air;
                else if (ice <= 0f)
                {
                    // mar aberto; abaixo de Tf, o frio extra vira gelo (calor latente), e a água fica em Tf
                    tn = t + net * k0 + diff + dt * (adv * oht + up) * COcean / cap + air;
                    if (tn < Tf) { IceThick[i] = (Tf - tn) * cap / RhoLIce; tn = Tf; }
                    tn = MixLayerStep(i, t, tn, dt, IceThick[i] > 0f);
                }
                else
                {
                    // gelo: a superfície recebe o calor conduzido pelo gelo desde a água (Tf);
                    // embaixo, o gelo cresce com o que é conduzido e derrete com o calor do oceano
                    float fc = KIce * (Tf - t) / Math.Max(ice, 0.1f);
                    float fo = DeepOceanHeat + Math.Max(0f, adv) * oht * COcean + Math.Max(0f, up) * COcean;
                    tn = t + (net + fc * frozen) * k0 + diff + air;
                    ice += dt * (fc - fo) / RhoLIce;
                    if (tn > 0f) { ice -= (tn - 0f) * cap / RhoLIce; tn = 0f; }   // derrete por cima
                    if (ice <= 0f) { tn = Tf + (-ice) * RhoLIce / cOc; ice = 0f; }   // sobra aquece a água
                    IceThick[i] = ice;
                    if (SeasonalMixedLayer && _mls != null) { _mls[i] = 1f; _tb[i] = tn; }
                }
                _next[i] = tn;
                Albedo[i] = a;
                Frozen[i] = frozen;
            }
            Array.Copy(_next, T, Count);

            for (int i = 0; i < Count; i++) _annualAcc[i] += (T[i] - _lapse[i]) * dt;
            _annualSeconds += dt;
            Day += dt / 86400.0;
            int year = (int)Math.Floor(Day / DaysPerYear);
            if (year != _accYear)
            {
                float inv = (float)(1.0 / _annualSeconds);
                for (int i = 0; i < Count; i++) { AnnualMean[i] = _annualAcc[i] * inv; _annualAcc[i] = 0f; }
                _annualSeconds = 0; _accYear = year; CompletedYears++; HasAnnualMean = true;
            }
        }

        /// <summary>
        /// Diagnóstico (só com atmosfera): calor acumulado na água por célula, J/m², em 4 termos
        /// [4i] atmosfera, [4i+1] difusão, [4i+2] correntes, [4i+3] água que sobe. Null = desligado.
        /// </summary>
        public double[] Budget;

        void StepWithAtmosphere(float dt)
        {
            var nb = Grid.Nb;
            // no modo antigo T sob o gelo é a superfície do gelo; aqui é a água (a superfície fica com a atmosfera)
            for (int i = 0; i < Count; i++) if (_ocean[i] && (IceThick[i] > 0f || T[i] < Tf)) T[i] = Tf;
            if (_iceSnap == null) _iceSnap = new bool[Count];
            UpdateBasinDeepT();
            if (ConsAtm) ComputeConservativeAdv();
            for (int i = 0; i < Count; i++) _iceSnap[i] = IceThick[i] > 0f;   // gelo no começo do passo (o laço muda IceThick)
            for (int i = 0; i < Count; i++)
            {
                float t = T[i];
                if (!_ocean[i])
                {
                    // terra e gelo continental: a atmosfera já calcula a superfície (no nível do mar = + lapse)
                    // (a atmosfera tem o relevo do início: volta ao nível do mar com a altitude dela)
                    _next[i] = AtmSurfaceTK[i] - 273.15f + _lapse0[i];
                }
                else
                {
                    float adv = 0f, diff = 0f;
                    bool iceI = _iceSnap[i];
                    float vx = OceanVX[i], vy = OceanVY[i], vz = OceanVZ[i];
                    for (int e = 0; e < 4; e++)
                    {
                        int s = 4 * i + e, j = nb[s];
                        if (!_ocean[j]) continue;
                        diff += _diffW[s] * (OceanDiffusion / D) * (1f - ChannelBlock * _channel[s]) * (iceI || _iceSnap[j] ? 1f - IceDiffBlock : 1f) * (T[j] - t);   // conserva: mesmo peso dos dois lados da aresta
                        float un = vx * Grid.ENx[s] + vy * Grid.ENy[s] + vz * Grid.ENz[s];
                        if (un < 0f) adv += -un * _advW[s] * (T[j] - t);
                    }
                    // água fria subindo (Ekman), como no modo sem atmosfera
                    float up = 0f;
                    if (UpwellFactor > 0f && Upwelling[i] > 0f)
                        up = _deepFrac[i] * Upwelling[i] * UpwellFactor / MixDepth * (float)Math.Exp(-Math.Max(50f, ThermoclineDepth[i]) / UpwellScaleM) * ((_basinCount > 0 ? _deepT[i] : DeepFloor) - t);
                    // calor que chega à água (W/m²): atmosfera (sob o gelo, o que o gelo conduz para cima e o
                    // derretimento por cima), vizinhos, correntes e água que sobe
                    // mar raso: camada de mistura e correntes limitadas pelo fundo (como no modo sem atmosfera)
                    float cOc = COcean * Math.Max(0.25f, _mixFrac[i]) * MixScale(i);
                    float oht = OceanHeatFactor * _carryFrac[i];
                    if (ConsAtm) { adv = _advC[i]; oht = 1f; }
                    if (iceI && IceAdvBlock > 0f) adv *= 1f - IceAdvBlock;
                    float sink = SinkAt(i);
                    float q = AtmHeat[i] + diff + COcean * (adv * oht + up) - sink;
                    if (Budget != null)
                    {
                        Budget[4 * i] += AtmHeat[i] * dt; Budget[4 * i + 1] += diff * dt;
                        Budget[4 * i + 2] += COcean * adv * oht * dt; Budget[4 * i + 3] += (COcean * up - sink) * dt;
                    }
                    float ice = IceThick[i];
                    float tn;
                    if (ice > 0f)
                    {
                        // com gelo a água fica no ponto de congelamento: o calor derrete ou engrossa o gelo
                        ice -= q * dt / RhoLIce;
                        if (ice <= 0f) { tn = Tf + (-ice) * RhoLIce / cOc; ice = 0f; } else tn = Tf;
                    }
                    else
                    {
                        tn = t + q * dt / cOc;
                        if (tn < Tf) { ice = (Tf - tn) * cOc / RhoLIce; tn = Tf; }   // o frio extra vira gelo
                    }
                    IceThick[i] = ice;
                    tn = MixLayerStep(i, t, tn, dt, ice > 0f);
                    _next[i] = tn;
                }
                float ts = _next[i] - _lapse[i];
                bool ocean = _ocean[i];
                float frozen = ocean ? (IceThick[i] > 0f ? 1f : 0f) : Clamp01((0f - ts) / 10f);
                if (_sheet[i]) frozen = 1f;
                Frozen[i] = frozen;
                Albedo[i] = _baseAlbedo[i] + frozen * (AlbedoFrozen - _baseAlbedo[i]);
            }
            Array.Copy(_next, T, Count);
            ComputeInsolation(DayOfYear);
            for (int i = 0; i < Count; i++) _annualAcc[i] += (T[i] - _lapse[i]) * dt;
            _annualSeconds += dt;
            Day += dt / 86400.0;
            int year = (int)Math.Floor(Day / DaysPerYear);
            if (year != _accYear)
            {
                float inv = (float)(1.0 / _annualSeconds);
                for (int i = 0; i < Count; i++) { AnnualMean[i] = _annualAcc[i] * inv; _annualAcc[i] = 0f; }
                _annualSeconds = 0; _accYear = year; CompletedYears++; HasAnnualMean = true;
            }
        }

        public void UpdateDiagnostics()
        {
            for (int i = 0; i < Count; i++)
            {
                float ts = T[i] - _lapse[i];
                SnowLand[i] = _sheet[i] ? 1f : Clamp01(-ts / 10f);
                float inv = 0f;
                IceSea[i] = _ocean[i] ? Clamp01(IceThick[i] / IceFullM) : 0f;
                // sobre neve na terra ou gelo marinho (o mar aberto aquece o ar por baixo e não deixa inversão)
                float cover = _ocean[i] ? IceSea[i] : SnowLand[i];
                // com a atmosfera, T na terra já é o ar a 2 m calculado por ela (com a camada estável)
                if (SurfaceInversionK > 0f && !AtmosphereFluxes)
                    inv = SurfaceInversionK * cover * Clamp01(1f - Insolation[i] * (1f - Albedo[i]) / InversionSunWm2);
                AirT[i] = T[i] - inv;
                SurfaceT[i] = ts - inv;
            }
        }

        /// <summary>Média global ponderada por área.</summary>
        public float GlobalMean(float[] field)
        {
            double s = 0, w = 0;
            for (int i = 0; i < Count; i++) { s += field[i] * Grid.Area[i]; w += Grid.Area[i]; }
            return (float)(s / w);
        }

        /// <summary>Fração da área de um hemisfério coberta de neve/gelo (0..1).</summary>
        public float FrozenFraction(bool north)
        {
            double s = 0, w = 0;
            for (int i = 0; i < Count; i++)
            {
                if ((Grid.Lat[i] >= 0f) != north) continue;
                s += Frozen[i] * Grid.Area[i]; w += Grid.Area[i];
            }
            return (float)(s / w);
        }

        /// <summary>Valor de um campo (por célula) num ponto lat/lon, célula mais próxima.</summary>
        public float At(float[] field, double lat, double lon) => field[Grid.LocateLatLon(lat, lon, out _, out _)];

        static float Clamp01(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);
    }
}
