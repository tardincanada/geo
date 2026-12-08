using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Atmosfera na placa de vídeo: equações primitivas hidrostáticas em coordenada sigma,
    /// 8 camadas, na malha de cubo esférico (grade B: pressão e temperatura nas células,
    /// vento nos vértices). O cálculo fica no compute shader Resources/AtmosphereDynamics.
    ///
    /// Tudo vem dos parâmetros do planeta: raio, rotação (com sinal: negativo = gira ao contrário),
    /// gravidade, gás (R, cp) e relevo. Nada é específico da Terra.
    ///
    /// Física: sol diário pela órbita, radiação cinza no infravermelho (gases, CO2, vapor e nuvens),
    /// nuvens pela umidade relativa, calor sensível e evaporação, solo com balde de água, neve,
    /// condensação e convecção úmida (Manabe) e seca, atrito e camada limite. HeldSuarez = true troca isso pelo teste padrão de núcleos dinâmicos.
    /// Próxima etapa: acoplamento com o oceano.
    /// </summary>
    public class AtmosphereModel : IDisposable
    {
        // ---------- Planeta ----------
        public double RadiusM = 6.371e6;
        public double OmegaRadS = 7.292e-5;   // positivo = gira de oeste para leste como a Terra
        public float Gravity = 9.81f;
        public float Rd = 287.04f;            // constante do gás (J/kg/K)
        public float Cp = 1004.6f;
        public float P0 = 1e5f;               // pressão de referência da temperatura potencial (Pa)

        // ---------- Numérica ----------
        public float StepSeconds = 240f;
        public float Visc = 2e4f;             // viscosidade do vento (m²/s)
        public float Visc4 = 1e16f;           // hiperviscosidade do vento (m⁴/s para o raio da Terra; cresce com o raio⁴, como a malha); 0 desliga
        public float DiffT = 5e4f;            // difusão de theta (m²/s)
        public float DiffPs = 5e4f;           // difusão da pressão reduzida (m²/s)
        public float TrefPs = 260f;
        /// <summary>Pressão ao nível do mar da partida em repouso (Pa); define a massa da atmosfera (Terra: média ~1011 hPa).</summary>
        public float StartSlp = 101325f;

        // ---------- Sol e órbita (como no ClimateModel) ----------
        public float SolarConstant = 1361f;
        /// <summary>Ciclo de noite e dia: o sol segue a hora local (atualizado a cada hora) em vez da média do dia.</summary>
        public bool Diurnal;
        public float ObliquityDeg = 23.44f, Eccentricity = 0.0167f, PerihelionLonDeg = 282.9f;
        public float Co2Ppm = 420f;

        // ---------- Radiação, superfície, água, convecção ----------
        public float Lv = 2.501e6f, Ls = 2.834e6f, Lf = 3.34e5f, Rv = 461.5f;
        public float RefClear = 0.08f;        // sol refletido pelo ar limpo
        public float CloudAlb = 0.32f;        // refletividade de uma cobertura total de nuvens (2026-12-04: 0,32 com RhCloudHigh 0,80, OLR e SW perto do CERES)
        public float AbsSwDry = 0.12f, AbsSwVap = 0.28f;   // calibrado contra o CERES; 0,12 com a água de nuvem e as reflexões múltiplas (sol no chão 187 contra 186 W/m², 2026-12-06)
        public float TauDry = 1.0f;           // infravermelho dos gases bem misturados com CO2 de 280 ppm (1,0 com DryPresN 1 e faixa forte 0,4: OLR de céu limpo perto do CERES clr_t, 2026-12-06)
        public float TauCo2PerLn = 0.24f;     // acréscimo por ln(CO2/280); 0,24 (2026-12-06): AMIP com CO2 x2 dá ~3,9 W/m² no topo (0,2 dava 3,3; real ~3,7-4)
        public float KappaVap = 0.04f;        // m²/kg de vapor (0,04 em 2026-12-04: o ar úmido perto do mar devolve o infravermelho real)
        public float CloudTau = 1.5f;
        public float RhCloud = 0.80f, RhCloudHigh = 0.80f, RhConv = 1.0f;   // RhConv 1: Manabe desligado (esquentava 500 hPa); baixas 0,75 com BmOffFree 1 (camada de baixo úmida como a real, 2026-12-05)
        public float CdSea = 1.3e-3f, CdLand = 3e-3f, Gust = 2f;
        /// <summary>Multiplica o arrasto só no vento de baixo (calor e evaporação ficam com o coeficiente cheio).</summary>
        public float DragScale = 1f;
        /// <summary>Evaporação da chuva ao cair (fração por 0,1 de sigma de ar seco); 0 desliga.</summary>
        public float ReEvap = 0.3f;

        // vegetação por célula de terra: (floresta, campo natural, uso humano, -) e as médias do clima que ela segue
        // (chuva mm/dia no ano, T °C no ano, T °C no mês, T do mês mais quente °C)
        public readonly Vector4[] Veg, VegClim;
        /// <summary>Liga a vegetação (sem ela toda a terra é igual: albedo AlbLand, balde BucketCap, arrasto CdLand).</summary>
        public bool VegetationOn;
        /// <summary>A vegetação só começa a mudar depois de um ano de médias do clima (o jogo liga quando já tem).</summary>
        public bool VegetationDynamic;
        /// <summary>Anos para surgir floresta, vegetação rala (campo) e para perder vegetação na seca (Guilherme: 25, 5 e bem mais rápido).</summary>
        /// <summary>A vegetação muda pela diferença do clima desde a âncora (ver AnchorVegetation), não pelo clima absoluto.</summary>
        public bool VegetationAnchored;
        Vector4[] _vegStart;
        double _vegStartDay = double.NaN;   // dia em que as médias da vegetação começaram (anos contados daqui, em double)
        float VegYearNo()
        {
            if (!VegetationOn) return 0f;
            if (double.IsNaN(_vegStartDay)) _vegStartDay = Day;
            return (float)Math.Floor((Day - _vegStartDay) / 365.25);
        }
        public float VegYears = 25f, VegGrassYears = 5f, VegLossYears = 1.5f;
        public float AlbBare = 0.30f, AlbGrass = 0.20f, AlbForest = 0.13f, AlbSnowOpen = 0.60f, AlbSnowForest = 0.30f;
        /// <summary>Janela do infravermelho (8-12 µm): fração da emissão nela (0 desliga), contínuo do vapor (m²/kg com q = 0,01) e gases (ozônio).</summary>
        /// <summary>Expoente do alargamento pela pressão na absorção do vapor fora da janela (0 desliga; 1 é o usual).</summary>
        public float VapPresN = 1f;   // 2026-12-04: com a faixa forte, evita que ela sature no alto úmido dos trópicos
        /// <summary>Nuvens frias são finas no infravermelho: a espessura óptica cai como (qsat(T)/qsat(0 °C))^CloudCold (0 = desligado).</summary>
        public float CloudCold = 0.5f;   // 2026-12-06: com a saturação no gelo, nuvens frias finas no IV (Ártico de inverno menos coberto de "cobertor")
        /// <summary>
        /// &gt;0: nuvem fria fina pela lei de Beer em vez da potência: emissividade (1 − e^(−τ0·r))/(1 − e^(−τ0)) com
        /// r = qsat(T)/qsat(0 °C) e τ0 = CloudColdTau (espessura óptica de uma nuvem a 0 °C). A nuvem de água espessa
        /// das latitudes médias continua quase negra até ~−10 °C; só as muito frias (inverno polar) afinam. 0 = usa CloudCold.
        /// </summary>
        public float CloudColdTau = 0f;
        /// <summary>
        /// 1: água de nuvem prognóstica. A água condensada é uma variável própria (viaja com o vento, evapora, vira chuva):
        /// fração e água da nuvem pela distribuição da água total dentro da célula (Smith 1990, largura pelo RhCloud),
        /// chuva por autoconversão com coleta e Bergeron (Sundqvist 1989), e a nuvem reflete o sol e segura o
        /// infravermelho conforme a água que tem (gotas e cristais pelo raio efetivo). Substitui o freeze-dry e a
        /// nuvem fria nas nuvens das camadas. 0 = nuvens pela umidade relativa (como antes).
        /// </summary>
        public float CloudWater = 1f;   // 2026-12-06: padrão (lotes AMIP a-d contra o CERES com céu limpo)
        public float CwReLiq = 14f, CwReIce = 30f;       // raio efetivo das gotas e dos cristais (µm); gotas 14 µm: média das nuvens baixas (MODIS)
        public float CwRhoLiq = 1000f, CwRhoIce = 917f;  // densidade do líquido e do gelo da nuvem (kg/m³): outros líquidos, outros valores
        public float CwKLw = 1.3f;                       // absorção no infravermelho: k (m²/g) = CwKLw / raio (µm); 0,13 m²/g para gotas de 10 µm
        public float CwAutoC0 = 1e-4f, CwQcrit = 1.5e-4f;  // autoconversão (Sundqvist): taxa (1/s) e água na nuvem onde a chuva começa (kg/kg)
        public float CwInhom = 0.35f;    // nuvem desigual por dentro reflete como homogênea de espessura x CwInhom (Cahalan 1994: ~0,7 numa camada fina; nas camadas grossas do modelo, menos)
        public float CwIceFall = 0.5f;     // queda do gelo da nuvem: fator da velocidade de Heymsfield-Donner (1 = fórmula, ~0,3-0,8 m/s); o gelo desce para a camada de baixo. 0 = só autoconversão
        /// <summary>1: reflexões múltiplas do sol entre o chão e a atmosfera (nuvens). A luz refletida pelo chão volta em parte para
        /// baixo (refletividade da atmosfera) e só o resto sai para o espaço: sobre neve e gelo as nuvens clareiam pouco o planeta e o
        /// chão recebe mais sol (série geométrica, energia conservada). 0 = a luz refletida pelo chão sai toda (antes).</summary>
        public float SwMultiRef = 0.3f;   // 2026-12-07: 1 tirava todo o gelo de verão no acoplado; 0 deixava a terra 2 °C fria; 0,3 + DissHeat + PolarSink = melhor acoplado (S3)
        /// <summary>1: a energia cinética que o atrito com o chão, o bloqueio das montanhas, a esponja do topo e a mistura da camada
        /// limite tiram do vento volta ao ar como calor, na mesma camada (o ar real devolve ~2 W/m²). 0 = some (antes).</summary>
        public float DissHeat = 1f;   // 2026-12-07: sem ela a atmosfera perdia 2,2 W/m² (fecho de energia do acoplado); com ela, 0,2
        public float CwDetrain = 0.2f;     // fração da água condensada na convecção profunda que fica no topo como nuvem (bigorna); 0 = tudo vira chuva
        public float CwAreaPow = 0.5f;     // camadas grossas: cobertura = fração em volume ^ CwAreaPow (1 = igual; <1 = nuvem mais larga e fina)
        /// <summary>
        /// Montanhas menores que a célula: as camadas de baixo perdem vento na proporção da área da célula com
        /// relevo acima delas (pela curva de altitudes do CubeTerrain), taxa = BlockScale · fração · |u| / lado da célula.
        /// Represa o ar frio atrás das cordilheiras e freia o vento. 0 = desligado.
        /// </summary>
        public float BlockScale = 3f;
        /// <summary>Desvio-padrão do relevo dentro de cada célula (m), da curva de altitudes.</summary>
        public float[] SubgridStdM;
        /// <summary>
        /// Chuva orográfica das montanhas menores que a célula: o ar das duas camadas de baixo que cruza o relevo
        /// (taxa |u| · fração montanhosa / lado da célula) sobe OroLift desvios-padrão e perde o vapor que passa da
        /// saturação. O ar sai mais seco: a sombra de chuva aparece a sotavento pelo próprio transporte. 0 = desligado.
        /// </summary>
        public float OroScale = 0f, OroLift = 1.5f;
        /// <summary>Estratos sobre o mar frio pela estabilidade da baixa troposfera (Klein e Hartmann 1993):
        /// nuvem baixa = LtsCloud · (0,057 · (θ700 − θ do ar de baixo) − 0,5573). 0 = desligado.</summary>
        public float LtsCloud = 1f;
        /// <summary>"Freeze-dry" (Vavrus e Waliser 2008): no ar muito seco e frio, as nuvens baixas e médias caem como
        /// max(0,15, q / FreezeDryQ). Corrige o céu fechado demais do inverno polar. 0 = desligado (o artigo usa 0,003 kg/kg).</summary>
        /// <summary>Rugosidade do mar (m) para o atrito do vento. O CdSea vale para o vento a 10 m; a camada de baixo do
        /// modelo fica a centenas de metros, onde o vento é mais forte e o coeficiente certo é menor:
        /// Cd(z) = CdSea · [ln(10/z0) / ln(z/z0)]² (perfil logarítmico, neutro). A altura z vem de Rd, gravidade e sigma,
        /// então vale para outros planetas. 0 = usa CdSea direto (antigo: ventos de oeste do sul com ~40% do real).</summary>
        public float SeaZ0 = 2e-4f;
        /// <summary>Mistura de calor (theta) na camada limite, com a mesma taxa da umidade vezes este fator, só onde o ar
        /// de baixo tem mais energia estática úmida que o de cima (convecção rasa). Antes só o vapor subia: 850 hPa
        /// ficava úmido e frio demais e a baixa troposfera estável demais. 0 desliga.</summary>
        public float PblHeat = 0f;   // testado 2026-12-03: leva calor para baixo (theta cresce com a altura), piora tudo
        /// <summary>Entranhamento da parcela da convecção profunda (1/m): a cada camada a parcela mistura 1-exp(-e·dz) com o ar
        /// de fora. Parcela pura (0) deixa a média troposfera tropical 4-5 °C quente (AMIP: sigma 0,51 a -0,3 °C contra -5).</summary>
        public float BmEntrain = 2e-3f;     // 2026-12-04, com o vapor sem vazamento: sigma 0,51 −1 a −2 do ERA5, estabilidade 500→340 hPa no ERA5, nuvens 65%
        /// <summary>Com entranhamento: 1 = o topo da convecção vem da parcela pura (o perfil, da misturada). Com a misturada
        /// decidindo o topo, a convecção parava em sigma 0,51 e a umidade sobrava lá (nuvens demais).</summary>
        public float BmTopPure = 1f;
        /// <summary>1 = a correção de energia do Betts-Miller vai só para as camadas da nuvem, não para a camada de baixo
        /// (de onde a parcela sai). Com 0 essa camada esquentava 6-7 K/dia nos trópicos com entranhamento.</summary>
        public float BmOffFree = 1f;   // 2026-12-05: a camada de origem só perde vapor; sem isso o ar sobre o mar tropical ficava com UR 0,56 (real ~0,78)
        /// <summary>Diagnóstico: soma o aquecimento de cada camada por processo (radiação, chão e camada limite,
        /// condensação, Betts-Miller, Manabe, convecção seca, reevaporação). Ler com ReadHeatBudget.</summary>
        public bool HeatDiag;

        /// <summary>Aquecimento médio (K/dia) por camada e célula: [(k*2+0)*NC+c] = (radiação, chão/camada limite,
        /// condensação, Betts-Miller), [(k*2+1)*NC+c] = (Manabe, convecção seca, reevaporação, nº de passos).</summary>
        public Vector4[] ReadHeatBudget()
        {
            var a = new Vector4[2 * Layers * NC];
            _heat.GetData(a);
            for (int k = 0; k < Layers; k++)
                for (int c = 0; c < NC; c++)
                {
                    int i0 = (k * 2) * NC + c, i1 = (k * 2 + 1) * NC + c;
                    float n = Mathf.Max(a[i1].w, 1f), f = 86400f / StepSeconds / n;
                    a[i0] *= f; a[i1] = new Vector4(a[i1].x * f, a[i1].y * f, a[i1].z * f, n);
                }
            return a;
        }

        public void ClearHeatBudget() => _heat.SetData(new Vector4[2 * Layers * NC]);
        public float FreezeDryQ = 0.003f;   // ligado: inverno polar com céu aberto (AMIP: RMS terra DJF 5,5 → 4,1)
        CubeTerrain _terrain;
        ComputeBuffer _block, _oro;
        public float WinFrac = 0.12f, WinKappa = 0.1f, WinTauDry = 0.05f;
        /// <summary>Faixa forte do vapor no infravermelho: fração do espectro (0 desliga) e absorção (m²/kg). Leva o resfriamento para o meio da troposfera.</summary>
        public float StrFrac = 0.4f, StrKappa = 1f;   // 2026-12-04: resfriamento a 500 hPa nas latitudes médias, tempestades do sul +25%; 0,4 em 2026-12-06 (OLR de céu limpo)
        /// <summary>Multiplica a evaporação da superfície (0 = atmosfera seca, para testes de diagnóstico).</summary>
        /// <summary>Expoente do alargamento pela pressão só na faixa forte do vapor (0 = linhas opacas até no alto).</summary>
        public float StrPresN = 0f;
        /// <summary>Transporte vertical da umidade: 0 = contra o vento (vaza vapor para cima com poucas camadas), 1 = van Leer.</summary>
        public float QAdvV = 1f;
        /// <summary>Opacidade dos gases bem misturados por camada proporcional a sigma^DryPresN (0 = uniforme em sigma).</summary>
        public float DryPresN = 1f;
        /// <summary>Calor sensível e evaporação do mar: CdSea (de 10 m) vezes [ln(10/z0)/ln(z/z0)]^n com o vento da camada de baixo (0 = sem correção).</summary>
        public float SeaHeatLogN = 2f;
        /// <summary>Betts-Miller: 1 = a camada de baixo (origem da parcela) também relaxa para BmRh; 0 = só as de cima (a camada de mistura fica úmida como a real).</summary>
        public float BmSrcDry = 1f;
        /// <summary>Estratos pela estabilidade (LtsCloud) só sobre mar com chuva média abaixo disto (mm/dia). 1,5 = antigo (subtrópicos); maior inclui as latitudes médias.</summary>
        public float LtsRainMax = 1.5f;
        /// <summary>Refletividade das nuvens pelo ângulo do sol (duas correntes): CloudAlb vale para μ = 0,5; cada nuvem reflete
        /// t/(t + 2μ) com t = CloudMuK. 0 = desligado (refletividade fixa).</summary>
        public float CloudMuK = 1f;
        /// <summary>1 = estratos pela inversão estimada (EIS = LTS − Γm·(z700 − zLCL), Wood-Bretherton 2006: nuvem baixa
        /// 0,06·EIS + 0,14) em vez da LTS; acerta os estratos do ar frio (latitudes altas). 0 = LTS (antigo).</summary>
        public float LtsEis = 1f;   // 2026-12-06: estratos do Peru e da Califórnia certos com a água de nuvem
        /// <summary>Nuvem baixa do ar frio sobre mar mais quente: CaoCloud · (0,5 + M/8), M = θ(TSM) − θ(800 hPa) (K).
        /// Pega os estratocúmulos do Oceano Austral e das saídas de ar frio, que a LTS não vê. 0 = desligado.</summary>
        public float CaoCloud = 0.5f;
        /// <summary>Nuvens baixas espessas: a espessura óptica cresce com a espessura da camada nublada (Σ cobertura·Δσ),
        /// relativa a esta espessura de referência em sigma. Várias camadas nubladas (frentes) refletem mais. 0 = desligado.</summary>
        public float CloudDepth = 0f;
        /// <summary>Refletividade relativa da nuvem dos cúmulos de chuva (ConvCloud): campo quebrado e desigual reflete menos que
        /// uma camada homogênea (viés plano-paralelo). 1 = igual às outras nuvens (antigo).</summary>
        public float ConvAlb = 1f;
        /// <summary>Refletividade relativa da nuvem baixa/média de gelo: abaixo de −20 °C a nuvem vira gelo (cristais grandes,
        /// menos espessura óptica com a mesma água) e reflete menos. 1 = sem diferença de fase (antigo).</summary>
        public float IceAlb = 1f;
        /// <summary>Saturação sobre gelo abaixo do congelamento (1) ou só sobre água (0, antigo). Pressão de vapor do gelo pela
        /// Clausius-Clapeyron com o calor de fusão Lf (genérico para outros líquidos), fase mista linear em IceSatSpan kelvins.</summary>
        public float IceSat = 1f;   // 2026-12-06: ligado (AMIP: UR polar 0,9 → 0,66, OLR 85N +12 W/m², topo +4,5 → +3,3)
        public float IceSatSpan = 23f;
        public float EvapScale = 1f;
        /// <summary>Teste híbrido: o ar relaxa para o perfil do Held-Suarez em vez de receber a radiação (a superfície continua com a radiação). Só diagnóstico.</summary>
        public bool HsRad;
        public float CLand = 1e6f, CIce = 2e6f;
        /// <summary>Capacidade térmica da superfície coberta de neve funda (a neve isola o solo).</summary>
        public float CSnow = 2e5f;
        /// <summary>Ar estável (chão mais frio que o ar): turbulência cai como 1/(1 + StableK·Ri), até StableMin.</summary>
        public float StableK = 5f, StableMin = 0.1f;
        /// <summary>Condutividade do gelo marinho (W/m/K). O mar perde calor através do gelo como KIce/espessura.</summary>
        public float KIce = 2f;
        /// <summary>Convecção profunda Betts-Miller: tempo de relaxação (s; 0 = só Manabe) e umidade relativa de referência.</summary>
        public float BmTau = 7200f, BmRh = 0.7f;
        /// <summary>Nuvens de convecção pela chuva (escala; 0 = desligadas).</summary>
        public float ConvCloud = 1f;
        public float AlbSea = 0.07f, AlbSeaIce = 0.55f, AlbLand = 0.22f, AlbSnow = 0.45f, AlbSheet = 0.75f;   // neve 0,45: média de neve aberta e floresta com neve (testado contra a NOAA: viés da terra -0,1 °C)
        public float SeaIceT = 271.35f;
        public float BucketCap = 150f;        // kg/m² de água que o solo guarda
        public float PblSigma = 0.8f, PblRatePerDay = 4f;
        public float SpongePerDay = 1f / 30f;  // freio na camada do topo

        /// <summary>true = forçamento de teste de Held-Suarez; false = radiação e superfície.</summary>
        public bool HeldSuarez = false;

        // ---------- Held-Suarez ----------
        public float HsT0 = 315f, HsDTy = 60f, HsDThz = 10f, HsSigmaB = 0.7f;
        public float HsKaPerDay = 1f / 40f, HsKsPerDay = 1f / 4f, HsKfPerDay = 1f;

        /// <summary>Interfaces sigma, do topo (0) ao chão (1); 8 camadas, como no SPEEDY.</summary>
        public static readonly float[] SigmaInt = { 0f, 0.05f, 0.14f, 0.26f, 0.42f, 0.60f, 0.77f, 0.90f, 1f };
        public const int Layers = 8;
        public static float SigmaMid(int k) => 0.5f * (SigmaInt[k] + SigmaInt[k + 1]);
        public static float DSigmaOf(int k) => SigmaInt[k + 1] - SigmaInt[k];

        public readonly CubeGrid Grid;
        public readonly int NC, NV;
        public readonly float[] SurfaceElevM;
        public double Day;

        // estado lido da placa (ReadBack)
        public readonly float[] Ps;           // Pa, por célula
        public readonly float[] PT;           // ps * theta, camada * NC + célula
        public readonly Vector3[] Vel;        // m/s, camada * NV + vértice
        public readonly Vector4[] SfcDiag;    // por célula: Ts (K), radiação que sai no topo (W/m²), albedo da superfície, ar a 2 m (K)
        public readonly Vector4[] SfcDiag2;   // sol absorvido na superfície, infravermelho líquido, fluxo líquido para a superfície, sol refletido ao espaço
        public readonly float[] PQ;           // ps * umidade específica, camada * NC + célula; camadas Layers..2·Layers-1: ps * água de nuvem (CloudWater)
        public readonly Vector4[] SfcDiag3;   // chuva+neve (kg/m²/s), evaporação (kg/m²/s), cobertura de nuvens, água na coluna (kg/m²)
        public readonly Vector4[] SfcDiag4;   // diagnóstico: OLR de céu limpo, sol refletido de céu limpo (W/m²), nuvens baixas, nuvens altas (fração)
        public readonly Vector4[] Land;       // água no solo, neve, escoamento acumulado (kg/m²), temperatura da superfície (K)
        public readonly Vector3[] Stress;     // tensão do vento na superfície (N/m²) por vértice
        public readonly float[] InsolationTop;  // W/m², média do dia, por célula
        public readonly float[] SeaTempK;       // temperatura do mar usada (K) por célula
        public readonly float[] SeaIceH;        // espessura do gelo marinho (m); sem oceano do jogo, 1,5 m onde o mar está congelado
        /// <summary>Cosseno do zênite médio pesado pela insolação, por célula (para a refletividade das nuvens).</summary>
        public float[] MuSun;
        public readonly float[] SurfaceKind;    // 0 mar, 1 terra, 2 manto de gelo
        double _insolDay = -1;
        float[][] _sstMonths;

        readonly ComputeShader _cs;
        readonly int _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV, _kUpd, _kClr, _kLap;
        readonly int _gC, _gV, _gA;

        // estados: 0 = início do passo, A e B = estágios, C = fim (troca com 0)
        ComputeBuffer _ps0, _psA, _psB, _psC, _pt0, _ptA, _ptB, _ptC, _v0, _vA, _vB, _vC, _pq0, _pqA, _pqB, _pqC;
        ComputeBuffer _dpq, _land, _acc, _stressAcc, _veg, _vegBase, _heat, _diss;
        Vector4[] _accRead;
        int _accSteps;

        // ---------- Médias desde a última troca com o oceano (TakeCouplingAverages) ----------
        /// <summary>Calor que entra no mar (W/m²; sob gelo marinho, negativo = o mar perde para o gelo), por célula.</summary>
        public readonly float[] CoupleHeat;
        /// <summary>Chuva + neve, evaporação e escoamento do solo (kg/m²/s = mm/s), por célula.</summary>
        public readonly float[] CouplePrecip, CoupleEvap, CoupleRunoff;
        /// <summary>Tensão do vento na superfície (N/m², vetor 3D tangente), por vértice da malha da atmosfera.</summary>
        public readonly Vector3[] CoupleStress;
        ComputeBuffer _dps, _dpt, _diag, _sdot, _dv, _lapV;
        ComputeBuffer _cellVert, _cellNb, _edgeLen, _diffW, _edgeN, _edgeT, _area, _phiS, _cellPos;
        ComputeBuffer _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig, _sigInt;
        ComputeBuffer _iceH;
        ComputeBuffer _insol, _muSun, _kind, _sst, _sfcDiag, _stress;   // _sfcDiag: 4 blocos de NC (SfcDiag, SfcDiag2, SfcDiag3, SfcDiag4)

        public static bool Supported => SystemInfo.supportsComputeShaders;

        public AtmosphereModel(CubeGrid grid, CubeTerrain terrain, ComputeShader shader = null)
        {
            Grid = grid; NC = grid.CellCount; NV = grid.VertexCount;
            _cs = shader != null ? shader : Resources.Load<ComputeShader>("AtmosphereDynamics");
            if (_cs == null) throw new Exception("compute shader AtmosphereDynamics não encontrado");
            _kCell = _cs.FindKernel("CellColumn"); _kVert = _cs.FindKernel("VertexMomentum");
            _kUpdC = _cs.FindKernel("UpdateCells"); _kUpdV = _cs.FindKernel("UpdateVerts");
            _kHsC = _cs.FindKernel("HeldSuarezCells"); _kHsV = _cs.FindKernel("HeldSuarezVerts");
            _kPhC = _cs.FindKernel("PhysicsCells"); _kPhV = _cs.FindKernel("PhysicsVerts"); _kUpd = _cs.FindKernel("UpdateAll"); _kClr = _cs.FindKernel("ClearAcc"); _kLap = _cs.FindKernel("VertexLap");
            _gC = (NC + 63) / 64; _gV = (NV + 63) / 64; _gA = (Math.Max(NC, NV) + 63) / 64;
            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV, _kUpd, _kClr, _kLap })
                if (!_cs.IsSupported(k)) throw new Exception("o compute shader AtmosphereDynamics não compilou nesta placa (veja os erros de shader no log)");

            SurfaceElevM = new float[NC]; SubgridStdM = new float[NC]; _terrain = terrain;
            for (int c = 0; c < NC; c++) { SurfaceElevM[c] = terrain != null ? terrain.Surface(c) : 0f; SubgridStdM[c] = terrain != null ? terrain.SubgridStd(c) : 0f; }
            _block = new ComputeBuffer(Layers * grid.VertexCount, 4); _oro = new ComputeBuffer(NC, 8);
            Ps = new float[NC]; PT = new float[Layers * NC]; Vel = new Vector3[Layers * NV];
            PQ = new float[2 * Layers * NC]; SfcDiag3 = new Vector4[NC]; SfcDiag4 = new Vector4[NC]; Land = new Vector4[NC];
            SfcDiag = new Vector4[NC]; SfcDiag2 = new Vector4[NC]; Stress = new Vector3[NV];
            InsolationTop = new float[NC]; SeaTempK = new float[NC]; SurfaceKind = new float[NC]; SeaIceH = new float[NC]; for (int i = 0; i < NC; i++) SeaIceH[i] = 1.5f;
            for (int c = 0; c < NC; c++)
            {
                SurfaceKind[c] = terrain == null || terrain.IsOcean(c) ? 0f : (terrain.Ice[c] > 100f ? 2f : 1f);
                SeaTempK[c] = 273.15f + 28f - 30f * (float)(grid.CZ[c] * grid.CZ[c]);
            }

            int L = Layers;
            ComputeBuffer F(int n) => new ComputeBuffer(n, 4);
            ComputeBuffer F3(int n) => new ComputeBuffer(n, 12);
            _ps0 = F(NC); _psA = F(NC); _psB = F(NC); _psC = F(NC);
            _pt0 = F(L * NC); _ptA = F(L * NC); _ptB = F(L * NC); _ptC = F(L * NC);
            _pq0 = F(2 * L * NC); _pqA = F(2 * L * NC); _pqB = F(2 * L * NC); _pqC = F(2 * L * NC); _dpq = F(2 * L * NC);   // vapor e água de nuvem
            _land = new ComputeBuffer(NC, 16);
            _veg = new ComputeBuffer(3 * NC, 16); _vegBase = new ComputeBuffer(NC, 16);
            Veg = new Vector4[NC]; VegClim = new Vector4[NC];
            _v0 = F3(L * NV); _vA = F3(L * NV); _vB = F3(L * NV); _vC = F3(L * NV);
            _dps = F(NC); _dpt = F(L * NC); _diag = new ComputeBuffer(L * NC, 16); _sdot = F((L - 1) * NC); _dv = F3(L * NV); _lapV = F3(L * NV);
            _cellVert = new ComputeBuffer(NC, 16); _cellNb = new ComputeBuffer(NC, 16);
            _edgeLen = new ComputeBuffer(NC, 16); _diffW = new ComputeBuffer(NC, 16);
            _edgeN = F3(4 * NC); _edgeT = F3(4 * NC); _area = F(NC); _phiS = F(NC); _cellPos = F3(NC);
            _vertCells = new ComputeBuffer(NV, 16); _vertNb = new ComputeBuffer(NV, 16);
            _gw = F3(4 * NV); _lapW = new ComputeBuffer(NV, 16); _vertPos = F3(NV); _cor = F(NV);
            _sigMid = F(L); _dSig = F(L); _sigInt = F(L + 1);
            // insolação e mar mudam a cada hora: memória que a CPU escreve direto (SetData repetido vazava memória temporária da placa)
            _insol = new ComputeBuffer(NC, 4, ComputeBufferType.Structured, ComputeBufferMode.SubUpdates);
            _muSun = new ComputeBuffer(NC, 4, ComputeBufferType.Structured, ComputeBufferMode.SubUpdates); MuSun = new float[NC]; for (int i = 0; i < NC; i++) MuSun[i] = 0.5f; Upload(_muSun, MuSun);
            _sst = new ComputeBuffer(NC, 4, ComputeBufferType.Structured, ComputeBufferMode.SubUpdates);
            _iceH = new ComputeBuffer(NC, 4, ComputeBufferType.Structured, ComputeBufferMode.SubUpdates);
            _kind = F(NC);
            _sfcDiag = new ComputeBuffer(4 * NC, 16); _stress = F3(NV);   // um buffer só (SfcDiag, 2, 3, 4): o D3D11 aceita no máximo 8 buffers de escrita por kernel
            _acc = new ComputeBuffer(NC, 16); _stressAcc = F3(NV);
            _heat = new ComputeBuffer(2 * Layers * NC, 16); _heat.SetData(new Vector4[2 * Layers * NC]);
            _diss = F(Layers * NV); _diss.SetData(new float[Layers * NV]);
            CoupleHeat = new float[NC]; CouplePrecip = new float[NC]; CoupleEvap = new float[NC]; CoupleRunoff = new float[NC];
            CoupleStress = new Vector3[NV]; _accRead = new Vector4[NC];
            ClearAccumulators();
            Setup();
        }

        /// <summary>Envia a geometria em metros (depende do raio, da rotação e da gravidade). Chame de novo se mudarem.</summary>
        public void Setup()
        {
            var g = Grid;
            double R = RadiusM;
            _cellVert.SetData(g.CellVert);
            _cellNb.SetData(g.Nb);
            var len = new float[4 * NC]; var dw = new float[4 * NC];
            var en = new Vector3[4 * NC]; var et = new Vector3[4 * NC];
            var area = new float[NC]; var phis = new float[NC]; var cpos = new Vector3[NC];
            for (int c = 0; c < NC; c++)
            {
                area[c] = (float)(g.Area[c] * R * R);
                phis[c] = Gravity * Math.Max(SurfaceElevM[c], 0f);
                cpos[c] = new Vector3((float)g.CX[c], (float)g.CY[c], (float)g.CZ[c]);
                for (int e = 0; e < 4; e++)
                {
                    int s = 4 * c + e;
                    len[s] = (float)(g.EdgeLen[s] * R);
                    dw[s] = (float)(g.EdgeLen[s] / (g.EdgeDist[s] * g.Area[c] * R * R));
                    var n = new Vector3(g.ENx[s], g.ENy[s], g.ENz[s]);
                    int va = g.CellVert[s], vb = g.CellVert[4 * c + (e + 1) % 4];
                    var mid = new Vector3((float)(g.VX[va] + g.VX[vb]), (float)(g.VY[va] + g.VY[vb]), (float)(g.VZ[va] + g.VZ[vb])).normalized;
                    en[s] = n;
                    et[s] = Vector3.Cross(mid, n).normalized;   // anti-horária vista de fora
                }
            }
            _edgeLen.SetData(len); _diffW.SetData(dw); _edgeN.SetData(en); _edgeT.SetData(et);
            _area.SetData(area); _phiS.SetData(phis); _cellPos.SetData(cpos);

            _vertCells.SetData(g.VCells); _vertNb.SetData(g.VNb);
            var gw = new Vector3[4 * NV]; var lap = new float[4 * NV]; var vpos = new Vector3[NV]; var cor = new float[NV];
            for (int v = 0; v < NV; v++)
            {
                vpos[v] = new Vector3((float)g.VX[v], (float)g.VY[v], (float)g.VZ[v]);
                cor[v] = (float)(2.0 * OmegaRadS * g.VZ[v]);
                int n = 0;
                for (int k = 0; k < 4; k++) if (g.VNb[4 * v + k] >= 0) n++;
                for (int k = 0; k < 4; k++)
                {
                    int s = 4 * v + k;
                    gw[s] = new Vector3((float)(g.GWx[s] / R), (float)(g.GWy[s] / R), (float)(g.GWz[s] / R));
                    lap[s] = g.VNb[s] < 0 ? 0f : (float)(4.0 / n / (g.VNbDist[s] * R * g.VNbDist[s] * R));
                }
            }
            _gw.SetData(gw); _lapW.SetData(lap); _vertPos.SetData(vpos); _cor.SetData(cor);
            var sm = new float[Layers]; var ds = new float[Layers];
            for (int k = 0; k < Layers; k++) { sm[k] = SigmaMid(k); ds[k] = SigmaInt[k + 1] - SigmaInt[k]; }
            _sigMid.SetData(sm); _dSig.SetData(ds); _sigInt.SetData(SigmaInt);
            _kind.SetData(SurfaceKind); Upload(_sst, SeaTempK); Upload(_iceH, SeaIceH);

            foreach (int k in new[] { _kCell, _kVert, _kUpdC, _kUpdV, _kHsC, _kHsV, _kPhC, _kPhV, _kUpd })
            {
                _cs.SetBuffer(k, "SigmaMid", _sigMid); _cs.SetBuffer(k, "DSigma", _dSig); _cs.SetBuffer(k, "SigmaInt", _sigInt);
            }
            Bind(_kPhC, "MuSun", _muSun);
            Bind(_kPhC, "CellVert", _cellVert, "Insol", _insol, "SfcKind", _kind, "SstIn", _sst, "IceH", _iceH,
                 "SfcDiagW", _sfcDiag, "LandRW", _land);
            Bind(_kPhC, "VegRW", _veg, "VegBaseR", _vegBase);
            Bind(_kPhV, "VegR", _veg);
            // bloqueio pelas montanhas dentro das células: fração da área acima de cada camada / lado da célula, por vértice
            var blk = new float[Layers * NV];
            if (_terrain != null)
                for (int k = 0; k < Layers; k++)
                {
                    double dz = Rd * 255.0 / Gravity * Math.Log(1.0 / SigmaMid(k));   // altura da camada acima do chão médio
                    if (dz > 6000) continue;
                    for (int v = 0; v < NV; v++)
                    {
                        double sum = 0; int m = 0;
                        for (int j = 0; j < 4; j++)
                        {
                            int c = g.VCells[4 * v + j];
                            if (c < 0) continue;
                            double side = Math.Sqrt(g.Area[c]) * R;
                            sum += _terrain.FracAbove(c, SurfaceElevM[c] + (float)dz) / side; m++;
                        }
                        blk[k * NV + v] = m > 0 ? (float)(sum / m) : 0f;
                    }
                }
            _block.SetData(blk);
            Bind(_kPhV, "BlockR", _block);
            // chuva orográfica: desvio-padrão do relevo e fração montanhosa (acima de média + 1 desvio) / lado da célula
            var oro = new Vector2[NC];
            if (_terrain != null)
                for (int c = 0; c < NC; c++)
                {
                    float sd = SubgridStdM[c];
                    if (sd < 30f) continue;
                    oro[c] = new Vector2(sd, _terrain.FracAbove(c, SurfaceElevM[c] + sd) / (float)(Math.Sqrt(g.Area[c]) * R));
                }
            _oro.SetData(oro);
            Bind(_kPhC, "OroR", _oro);
            UploadVeg(); _vegBase.SetData(new Vector4[NC]);
            Bind(_kPhV, "VertCells", _vertCells, "SfcKind", _kind, "SstIn", _sst, "StressW", _stress, "StressAccW", _stressAcc);
            _cs.SetBuffer(_kPhV, "DissW", _diss); _cs.SetBuffer(_kPhC, "DissR", _diss);
            _cs.SetBuffer(_kPhC, "AccW", _acc); _cs.SetBuffer(_kPhC, "HeatW", _heat);
            Bind(_kCell, "CellVert", _cellVert, "CellNb", _cellNb, "EdgeLenM", _edgeLen, "DiffW", _diffW,
                 "EdgeN", _edgeN, "EdgeT", _edgeT, "AreaM", _area, "PhiS", _phiS,
                 "DPsW", _dps, "DPTW", _dpt, "DPQW", _dpq, "CellDiagW", _diag, "SdotW", _sdot);
            Bind(_kVert, "VertCells", _vertCells, "VertNb", _vertNb, "GW", _gw, "LapW", _lapW, "VertPos", _vertPos, "Cor", _cor,
                 "CellDiagR", _diag, "SdotR", _sdot, "DVW", _dv, "LapVR", _lapV);
            Bind(_kLap, "VertNb", _vertNb, "LapW", _lapW, "VertPos", _vertPos, "LapVW", _lapV);
            Bind(_kUpdC, "DPsR", _dps, "DPTR", _dpt, "DPQR", _dpq);
            Bind(_kUpdV, "DVR", _dv, "VertPos", _vertPos);
            Bind(_kUpd, "DPsR", _dps, "DPTR", _dpt, "DPQR", _dpq, "DVR", _dv, "VertPos", _vertPos);
            Bind(_kHsC, "CellPos", _cellPos);
        }

        void Bind(int kernel, params object[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2) _cs.SetBuffer(kernel, (string)pairs[i], (ComputeBuffer)pairs[i + 1]);
        }

        /// <summary>
        /// Estado inicial em repouso, com a temperatura de equilíbrio de Held-Suarez e a pressão
        /// em equilíbrio com o relevo, mais um ruído pequeno (determinístico) para quebrar a simetria.
        /// </summary>
        public void ResetRest(int seed = 1)
        {
            float kappa = Rd / Cp;
            var rnd = new System.Random(seed);
            for (int c = 0; c < NC; c++)
            {
                float ps = StartSlp * Mathf.Exp(-Gravity * Math.Max(SurfaceElevM[c], 0f) / (Rd * 280f));
                Ps[c] = ps;
                float s = (float)Grid.CZ[c], c2 = 1 - s * s;
                for (int k = 0; k < Layers; k++)
                {
                    float pr = SigmaMid(k) * ps / P0, ex = Mathf.Pow(pr, kappa);
                    float teq = Mathf.Max(200f, (HsT0 - HsDTy * s * s - HsDThz * Mathf.Log(pr) * c2) * ex);
                    if (k == Layers - 1) teq += 0.1f * (float)(rnd.NextDouble() - 0.5);
                    PT[k * NC + c] = ps * teq / ex;
                    float es = 610.78f * Mathf.Exp(17.27f * (teq - 273.15f) / (teq - 35.86f));
                    PQ[k * NC + c] = HeldSuarez ? 0f : ps * 0.5f * 0.622f * es / (SigmaMid(k) * ps);
                }
            }
            Array.Clear(Vel, 0, Vel.Length);
            Array.Clear(PQ, Layers * NC, Layers * NC);   // sem água de nuvem na partida
            _ps0.SetData(Ps); _pt0.SetData(PT); _v0.SetData(Vel); _pq0.SetData(PQ);
            for (int c = 0; c < NC; c++)
            {
                float ts = SurfaceKind[c] < 0.5f ? SeaTempK[c] : 273.15f + 25f - 50f * (float)(Grid.CZ[c] * Grid.CZ[c]) - 0.0065f * SurfaceElevM[c];
                Land[c] = new Vector4((VegetationOn ? 0.7f : 0.5f) * SoilCap(c), 0f, 0f, ts);   // w: temperatura da superfície (K)
            }
            _land.SetData(Land);
            Day = 0; _insolDay = -1;
        }

        /// <summary>
        /// Um passo de tempo (StepSeconds): 3 estágios de Runge-Kutta e depois o forçamento.
        /// Os comandos da placa ficam gravados num CommandBuffer (um para cada paridade dos
        /// buffers de estado), regravado só quando algum parâmetro muda: assim o custo na CPU
        /// por passo é quase nada.
        /// </summary>
        public void Step() => Advance(1);

        /// <summary>
        /// Avança n passos. Blocos de StepsPerCommand passos vão num só CommandBuffer (menos
        /// trabalho na CPU e menos idas e vindas com a placa); a insolação e o mar são atualizados
        /// entre os blocos.
        /// </summary>
        public void Advance(int n)
        {
            var key = ParamValues();
            if (_cb0 == null || !SameParams(key, _cbKey)) RebuildCommands(key);
            while (n > 0)
            {
                if (!HeldSuarez) UpdateBoundary();
                bool big = n >= StepsPerCommand;
                int m = big ? StepsPerCommand : 1;
                Graphics.ExecuteCommandBuffer(big ? (_parity == 0 ? _cbBig0 : _cbBig1) : (_parity == 0 ? _cb0 : _cb1));
                for (int i = 0; i < m; i++) SwapState();
                _parity ^= m & 1;
                if (!HeldSuarez) _accSteps += m;
                Day += m * StepSeconds / 86400.0;
                n -= m;
            }
        }

        /// <summary>Passos gravados juntos num bloco (15 x 240 s = 1 hora simulada).</summary>
        public int StepsPerCommand = 15;

        UnityEngine.Rendering.CommandBuffer _cb0, _cb1, _cbBig0, _cbBig1;
        float[] _cbKey;
        int _parity;

        void SwapState()
        {
            (_ps0, _psC) = (_psC, _ps0); (_pt0, _ptC) = (_ptC, _pt0); (_v0, _vC) = (_vC, _v0); (_pq0, _pqC) = (_pqC, _pq0);
        }

        static bool SameParams(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>Todos os parâmetros que vão para a placa, na ordem de ParamNames.</summary>
        float[] ParamValues()
        {
            const float day = 86400f;
            return new[]
            {
                NC, NV, Rd, Rd / Cp, P0, Visc, DiffT, DiffPs, TrefPs, StepSeconds,
                Gravity, Cp, 5.670374e-8f, Lv, Ls, Lf, Rv, RefClear, CloudAlb, AbsSwDry, AbsSwVap,
                TauDry + TauCo2PerLn * Mathf.Log(Mathf.Max(Co2Ppm, 1f) / 280f), KappaVap, CloudTau,
                RhCloud, RhCloudHigh, RhConv, Gravity / Cp, CdSea, CdLand, Gust, CLand, CIce,
                AlbSea, AlbSeaIce, AlbLand, AlbSnow, AlbSheet, SeaIceT, BucketCap,
                PblSigma, PblRatePerDay / day, SpongePerDay / day,
                HsT0, HsDTy, HsDThz, HsKaPerDay / day, HsKsPerDay / day, HsKfPerDay / day, HsSigmaB,
                HeldSuarez ? 1f : 0f, CSnow, StableK, StableMin, KIce, BmTau, BmRh, ConvCloud, Visc4 * Mathf.Pow((float)(RadiusM / 6.371e6), 4f), DragScale, ReEvap, WinFrac, WinKappa, WinTauDry, VapPresN,
                VegetationOn ? 1f : 0f, VegetationDynamic ? VegYears : 0f, VegGrassYears, VegLossYears, VegYearNo(), VegetationAnchored ? 1f : 0f, AlbBare, AlbGrass, AlbForest, AlbSnowOpen, AlbSnowForest, CloudCold, BlockScale, OroScale, OroLift, LtsCloud, FreezeDryQ, SeaZ0, PblHeat, BmEntrain, HeatDiag ? 1f : 0f, BmTopPure, BmOffFree, StrFrac, StrKappa, EvapScale, HsRad ? 1f : 0f, StrPresN, QAdvV, DryPresN, SeaHeatLogN, BmSrcDry, LtsRainMax, CloudMuK, LtsEis, CaoCloud, CloudDepth, ConvAlb, IceAlb, IceSat, IceSatSpan, CloudColdTau,
                CloudWater, CwReLiq, CwReIce, CwRhoLiq, CwRhoIce, CwKLw, CwAutoC0, CwQcrit, CwInhom, CwAreaPow, CwIceFall, CwDetrain, SwMultiRef, DissHeat
            };
        }

        static readonly string[] ParamNames =
        {
            "NC", "NV", "Rd", "Kappa", "P0", "Visc", "DiffT", "DiffPs", "TrefPs", "Dt",
            "Grav", "Cpd", "SigmaSB", "Lv", "Ls", "Lf", "Rv", "RefClear", "CloudAlb", "AbsSwDry", "AbsSwVap",
            "TauDry", "KappaVap", "CloudTau",
            "RhCloud", "RhCloudHigh", "RhConv", "DryLapse", "CdSea", "CdLand", "Gust", "CLand", "CIce",
            "AlbSea", "AlbSeaIce", "AlbLand", "AlbSnow", "AlbSheet", "SeaIceT", "BucketCap",
            "PblSigma", "PblRate", "SpongeRate",
            "HsT0", "HsDTy", "HsDThz", "HsKa", "HsKs", "HsKf", "HsSigmaB",
            null, "CSnow", "StableK", "StableMin", "KIce", "BmTau", "BmRh", "ConvCloud", "Visc4", "DragScale", "ReEvap", "WinFrac", "WinKappa", "WinTauDry", "VapPresN",
            "VegOn", "VegYears", "VegGrassYears", "VegLossYears", "VegYearNo", "VegAnchor", "AlbBare", "AlbGrass", "AlbForest", "AlbSnowOpen", "AlbSnowForest", "CloudCold", "BlockScale", "OroScale", "OroLift", "LtsCloud", "FreezeDryQ", "SeaZ0", "PblHeat", "BmEntrain", "HeatDiag", "BmTopPure", "BmOffFree", "StrFrac", "StrKappa", "EvapScale", "HsRad", "StrPresN", "QAdvV", "DryPresN", "SeaHeatLogN", "BmSrcDry", "LtsRainMax", "CloudMuK", "LtsEis", "CaoCloud", "CloudDepth", "ConvAlb", "IceAlb", "IceSat", "IceSatSpan", "CloudColdTau",
            "CloudWater", "CwReLiq", "CwReIce", "CwRhoLiq", "CwRhoIce", "CwKLw", "CwAutoC0", "CwQcrit", "CwInhom", "CwAreaPow", "CwIceFall", "CwDetrain", "SwMultiRef", "DissHeat"
        };

        void RebuildCommands(float[] key)
        {
            _cb0?.Release(); _cb1?.Release(); _cbBig0?.Release(); _cbBig1?.Release();
            // os gravadores usam as referências atuais; a paridade 1 é o estado depois de uma troca
            int steps = Math.Max(1, StepsPerCommand);
            _cb0 = Record(key, "Atmosfera (par)", 1);
            _cbBig0 = Record(key, "Atmosfera, bloco (par)", steps);
            SwapState();
            _cb1 = Record(key, "Atmosfera (ímpar)", 1);
            _cbBig1 = Record(key, "Atmosfera, bloco (ímpar)", steps);
            SwapState();
            _parity = 0;
            _cbKey = key;
        }

        /// <summary>Grava n passos a partir das referências atuais (e as devolve como estavam).</summary>
        UnityEngine.Rendering.CommandBuffer Record(float[] key, string name, int n)
        {
            var cb = new UnityEngine.Rendering.CommandBuffer { name = name };
            for (int i = 0; i < ParamNames.Length; i++)
            {
                if (ParamNames[i] == null) continue;
                if (i < 2) cb.SetComputeIntParam(_cs, ParamNames[i], (int)key[i]);
                else cb.SetComputeFloatParam(_cs, ParamNames[i], key[i]);
            }
            float dt = StepSeconds;
            for (int step = 0; step < n; step++)
            {
            Stage(cb, _ps0, _pt0, _pq0, _v0, _psA, _ptA, _pqA, _vA, dt / 3f);
            Stage(cb, _psA, _ptA, _pqA, _vA, _psB, _ptB, _pqB, _vB, dt / 2f);
            Stage(cb, _psB, _ptB, _pqB, _vB, _psC, _ptC, _pqC, _vC, dt);
            // depois do passo o estado novo está em C (que vira 0 na troca)
            if (!HeldSuarez)
            {
                cb.SetComputeBufferParam(_cs, _kPhC, "PsIn", _psC); cb.SetComputeBufferParam(_cs, _kPhC, "PTRW", _ptC);
                cb.SetComputeBufferParam(_cs, _kPhC, "PQRW", _pqC); cb.SetComputeBufferParam(_cs, _kPhC, "VIn", _vC);
                cb.DispatchCompute(_cs, _kPhC, _gC, 1, 1);
                cb.SetComputeBufferParam(_cs, _kPhV, "PsIn", _psC); cb.SetComputeBufferParam(_cs, _kPhV, "VRW", _vC);
                cb.DispatchCompute(_cs, _kPhV, _gV, 1, 1);
                if (HsRad)
                {
                    cb.SetComputeBufferParam(_cs, _kHsC, "PsIn", _psC); cb.SetComputeBufferParam(_cs, _kHsC, "PTRW", _ptC);
                    cb.DispatchCompute(_cs, _kHsC, _gC, 1, 1);
                }
            }
            else
            {
                cb.SetComputeBufferParam(_cs, _kHsC, "PsIn", _psC); cb.SetComputeBufferParam(_cs, _kHsC, "PTRW", _ptC);
                cb.DispatchCompute(_cs, _kHsC, _gC, 1, 1);
                cb.SetComputeBufferParam(_cs, _kHsV, "VRW", _vC);
                cb.DispatchCompute(_cs, _kHsV, _gV, 1, 1);
            }
            SwapState();
            }
            for (int s = 0; s < n; s++) SwapState();
            return cb;
        }

        /// <summary>Média de max(0, a + b·cos h) para h de h1 a h1 + dh (dh pode ser negativo).</summary>
        static double HourMeanCosZ(double a, double b, double h1, double dh)
        {
            if (Math.Abs(dh) < 1e-9) return Math.Max(0.0, a + b * Math.Cos(h1));
            if (dh < 0) { h1 += dh; dh = -dh; }
            if (b < 1e-9) return Math.Max(0.0, a);
            double x = -a / b;
            if (x >= 1) return 0.0;
            double h0 = x <= -1 ? Math.PI : Math.Acos(x);   // sol acima do horizonte para |h| < h0
            double t = 2.0 * Math.PI;
            h1 -= Math.Floor((h1 + Math.PI) / t) * t;       // h1 em [-pi, pi)
            double h2 = h1 + dh, sum = 0;
            for (int n = -1; n <= 2; n++)
            {
                double lo = Math.Max(h1, n * t - h0), hi = Math.Min(h2, n * t + h0);
                if (hi > lo) sum += a * (hi - lo) + b * (Math.Sin(hi) - Math.Sin(lo));
            }
            return sum / dh;
        }

        /// <summary>Insolação (do dia, ou da hora local com Diurnal) e temperatura do mar (uma vez por hora simulada).</summary>
        void UpdateBoundary()
        {
            if (_insolDay >= 0 && Day - _insolDay < 1.0 / 24.0) return;
            _insolDay = Day;
            double doy = Day - Math.Floor(Day / ClimateModel.DaysPerYear) * ClimateModel.DaysPerYear;
            double e = Eccentricity;
            double M = 2.0 * Math.PI * (doy - 3.0) / ClimateModel.DaysPerYear;
            double nu = M + 2.0 * e * Math.Sin(M) + 1.25 * e * e * Math.Sin(2.0 * M);
            double lambda = nu + PerihelionLonDeg * Math.PI / 180.0;
            double dec = Math.Asin(Math.Sin(ObliquityDeg * Math.PI / 180.0) * Math.Sin(lambda));
            double r = (1.0 - e * e) / (1.0 + e * Math.Cos(nu));
            double k = SolarConstant / Math.PI / (r * r);
            if (Diurnal)
            {
                // sol da hora local: média exata de cos(zênite) na próxima hora; o dia solar vem da rotação e da órbita
                // a órbita é sempre no mesmo sentido: girando ao contrário, o dia solar fica mais curto (|Ω| + n)
                double solarRate = OmegaRadS * 86400.0 - 2.0 * Math.PI / ClimateModel.DaysPerYear;   // rad por dia (negativo: o Sol anda para leste)
                double h1Base = solarRate * Day + Math.PI, dh = solarRate / 24.0;
                for (int c = 0; c < NC; c++)
                {
                    double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, Grid.CZ[c])));
                    double lon = Grid.Lon[c] * Math.PI / 180.0;   // ângulo horário = taxa solar x tempo + longitude (o sinal já está na taxa)
                    InsolationTop[c] = (float)(Math.PI * k * HourMeanCosZ(Math.Sin(lat) * Math.Sin(dec), Math.Cos(lat) * Math.Cos(dec), h1Base + lon, dh));
                    MuSun[c] = (float)Math.Max(0.05, HourMeanCosZ(Math.Sin(lat) * Math.Sin(dec), Math.Cos(lat) * Math.Cos(dec), h1Base + lon, dh));
                }
            }
            else
            for (int c = 0; c < NC; c++)
            {
                double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, Grid.CZ[c])));
                InsolationTop[c] = (float)ClimateModel.DailyInsolation(lat, dec, k);
                MuSun[c] = (float)SunWeightedMu(lat, dec);
            }
            Upload(_insol, InsolationTop);
            Upload(_muSun, MuSun);
            if (_sstMonths != null)
            {
                double m = (doy - 15.2) / 30.44;
                int m0 = (((int)Math.Floor(m)) % 12 + 12) % 12, m1 = (m0 + 1) % 12;
                float t = (float)(m - Math.Floor(m));
                for (int c = 0; c < NC; c++) SeaTempK[c] = _sstMonths[m0][c] + t * (_sstMonths[m1][c] - _sstMonths[m0][c]);
                Upload(_sst, SeaTempK);
            }
        }

        /// <summary>
        /// Temperatura do mar prescrita (°C, 12 meses, grade lat-lon; NOAA OISST), como nos testes
        /// "AMIP" de modelos de atmosfera. Depois o oceano do jogo assume esse papel (SetSeaTemperature).
        /// </summary>
        /// <summary>Teste de sensibilidade: soma isto (K) ao mar aberto prescrito (o gelo marinho fica como está).</summary>
        public float SstPlusK;

        public void SetObservedSst(NoaaField sst)
        {
            if (sst == null || sst.N != 12) { _sstMonths = null; return; }
            _sstMonths = new float[12][];
            int w = sst.W, h = sst.H;
            for (int m = 0; m < 12; m++)
            {
                var a = new float[NC];
                for (int c = 0; c < NC; c++)
                {
                    // média das amostras de mar perto do centro da célula; sem mar por perto: gelo (-1,8 °C)
                    double sum = 0; int n = 0;
                    int r0 = (int)((90.0 - Grid.Lat[c]) / 180.0 * h), c0 = (int)Math.Floor((Grid.Lon[c] + 180.0) / 360.0 * w);
                    for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int rr = Math.Max(0, Math.Min(h - 1, r0 + dr)), cc = (((c0 + dc) % w) + w) % w;
                        float v = sst[m, rr * w + cc];
                        if (v != 0f) { sum += v; n++; }
                    }
                    float tC = n > 0 ? (float)(sum / n) : -1.8f;
                    if (tC > -1.75f) tC += SstPlusK;   // teste de sensibilidade (Cess): o mar aberto esquenta, o gelo fica
                    a[c] = 273.15f + tC;
                }
                _sstMonths[m] = a;
            }
            _insolDay = -1;
        }

        /// <summary>
        /// Mantos de gelo que mudaram (o clima derrete ou forma gelo): a terra vira manto (2) ou volta a ser
        /// terra (1). O relevo da atmosfera fica o do início.
        /// </summary>
        public void UpdateSheets(Func<int, bool> isSheet)
        {
            bool changed = false;
            for (int c = 0; c < NC; c++)
            {
                if (SurfaceKind[c] < 0.5f) continue;
                float k = isSheet(c) ? 2f : 1f;
                if (k != SurfaceKind[c]) { SurfaceKind[c] = k; changed = true; }
            }
            if (changed && _kind != null) _kind.SetData(SurfaceKind);
        }

        /// <summary>Temperatura do mar vinda do oceano do jogo (K, por célula).</summary>
        public void SetSeaTemperature(float[] kelvin)
        {
            _sstMonths = null;
            Array.Copy(kelvin, SeaTempK, NC);
            Upload(_sst, SeaTempK);
        }

        /// <summary>Espessura do gelo marinho vinda do clima do jogo (m, por célula; 0 sem gelo).</summary>
        /// <summary>
        /// Põe a vegetação (frações de floresta e de campo por célula, com o uso humano dentro do campo; o resto é chão nu) e o ponto de partida
        /// das médias do clima que ela segue. Chuva em mm/dia, temperaturas em °C; null deixa o que está.
        /// </summary>
        public void SetVegetation(float[] forest, float[] grass, float[] precipMmDay = null, float[] tAnnC = null, float[] tWarmC = null, float[] human = null)
        {
            for (int c = 0; c < NC; c++)
            {
                // uso humano (lavoura, pasto, cidade) sai do campo; floresta e campo natural ficam com o resto
                float h = human != null ? Mathf.Clamp01(human[c]) : 0f;
                float f = Mathf.Clamp01(Mathf.Min(forest[c], 1f - h)), g = Mathf.Clamp01(Mathf.Min(grass[c] - h, 1f - f - h));
                Veg[c] = new Vector4(f, Mathf.Max(g, 0f), h, 0f);   // w: dias de médias do clima (recomeçam aqui)
                var v = VegClim[c];
                if (precipMmDay != null) v.x = precipMmDay[c];
                if (tAnnC != null) { v.y = tAnnC[c]; v.z = tAnnC[c]; }
                if (tWarmC != null) v.w = tWarmC[c];
                VegClim[c] = v;
            }
            UploadVeg();
            // o solo começa a 70% do que as raízes guardam de cada célula (senão as florestas levam anos para encher e o clima deriva)
            _land.GetData(Land);
            for (int c = 0; c < NC; c++) if (SurfaceKind[c] > 0.5f && SurfaceKind[c] < 1.5f) Land[c].x = 0.7f * SoilCap(c);
            _land.SetData(Land);
            _vegStart = (Vector4[])Veg.Clone();
        }

        /// <summary>
        /// Prende a vegetação ao mapa de partida: daqui em diante ela muda pela diferença entre o clima do modelo
        /// e o deste momento (chame depois de um ano de médias). Assim a Terra fica com a vegetação real enquanto o
        /// clima não muda, e os erros do modelo não viram desmatamento; um planeta alterado muda a vegetação.
        /// </summary>
        public void AnchorVegetation()
        {
            if (_vegStart == null) return;
            ReadVegetation();
            var b = new Vector4[NC];
            for (int c = 0; c < NC; c++)
            {
                VegetationTarget(VegClim[c], out float ft, out float fg);
                float nat = Mathf.Max(1f - Veg[c].z, 0f);
                b[c] = new Vector4(_vegStart[c].x, _vegStart[c].y, ft * nat, fg * nat);
            }
            _vegBase.SetData(b);
            VegetationAnchored = true;
        }

        /// <summary>Floresta e campo que um clima pede (mesma regra do shader): aridez chuva/evaporação possível e o mês mais quente.</summary>
        public static void VegetationTarget(Vector4 clim, out float forest, out float grass)
        {
            float pet = Mathf.Max(0.15f * (clim.y + 5f), 0.1f), ai = clim.x / pet;
            forest = Mathf.Clamp01((ai - 0.5f) / 0.6f) * Mathf.Clamp01((clim.w - 8f) / 6f);
            grass = (1 - forest) * Mathf.Clamp01((ai - 0.08f) / 0.25f) * Mathf.Clamp01(clim.w / 6f);
        }

        /// <summary>Lê a vegetação e as médias do clima dela da placa (espera a placa).</summary>
        /// <summary>Água que o solo da célula guarda (kg/m²): com vegetação, pelas raízes (mesma conta do shader).</summary>
        public float SoilCap(int c)
        {
            if (!VegetationOn || Veg == null) return BucketCap;
            var v = Veg[c];
            float fg = v.y + v.z, fb = Mathf.Max(1f - v.x - fg, 0f);
            return BucketCap * (0.5f * fb + 1.0f * fg + 3.0f * v.x);
        }

        public void ReadVegetation()
        {
            var a = new Vector4[3 * NC];
            _veg.GetData(a);
            Array.Copy(a, 0, Veg, 0, NC); Array.Copy(a, NC, VegClim, 0, NC);
        }

        void UploadVeg()
        {
            var a = new Vector4[3 * NC];
            Array.Copy(Veg, 0, a, 0, NC); Array.Copy(VegClim, 0, a, NC, NC);
            for (int c = 0; c < NC; c++) a[2 * NC + c] = new Vector4(-999f, 0f, 0f, 0f);
            _vegStartDay = double.NaN;
            _veg.SetData(a);
        }

        public void SetSeaIce(float[] meters)
        {
            Array.Copy(meters, SeaIceH, NC);
            Upload(_iceH, SeaIceH);
        }

        void Stage(UnityEngine.Rendering.CommandBuffer cb, ComputeBuffer psIn, ComputeBuffer ptIn, ComputeBuffer pqIn, ComputeBuffer vIn,
                   ComputeBuffer psOut, ComputeBuffer ptOut, ComputeBuffer pqOut, ComputeBuffer vOut, float stageDt)
        {
            cb.SetComputeFloatParam(_cs, "StageDt", stageDt);
            cb.SetComputeBufferParam(_cs, _kCell, "PsIn", psIn); cb.SetComputeBufferParam(_cs, _kCell, "PTIn", ptIn);
            cb.SetComputeBufferParam(_cs, _kCell, "PQIn", pqIn); cb.SetComputeBufferParam(_cs, _kCell, "VIn", vIn);
            cb.DispatchCompute(_cs, _kCell, _gC, 1, 1);
            if (Visc4 > 0f)
            {
                cb.SetComputeBufferParam(_cs, _kLap, "VIn", vIn);
                cb.DispatchCompute(_cs, _kLap, _gV, 1, 1);
            }
            cb.SetComputeBufferParam(_cs, _kVert, "PsIn", psIn); cb.SetComputeBufferParam(_cs, _kVert, "VIn", vIn);
            cb.DispatchCompute(_cs, _kVert, _gV, 1, 1);
            cb.SetComputeBufferParam(_cs, _kUpd, "Ps0", _ps0); cb.SetComputeBufferParam(_cs, _kUpd, "PT0", _pt0);
            cb.SetComputeBufferParam(_cs, _kUpd, "PQ0", _pq0); cb.SetComputeBufferParam(_cs, _kUpd, "V0", _v0);
            cb.SetComputeBufferParam(_cs, _kUpd, "PsOut", psOut); cb.SetComputeBufferParam(_cs, _kUpd, "PTOut", ptOut);
            cb.SetComputeBufferParam(_cs, _kUpd, "PQOut", pqOut); cb.SetComputeBufferParam(_cs, _kUpd, "VOut", vOut);
            cb.DispatchCompute(_cs, _kUpd, _gA, 1, 1);
        }

        /// <summary>Copia o estado da placa para Ps, PT e Vel (espera a placa terminar).</summary>
        public void ReadBack()
        {
            _ps0.GetData(Ps); _pt0.GetData(PT); _v0.GetData(Vel);
            _pq0.GetData(PQ); _land.GetData(Land);
            ReadSurface(); _stress.GetData(Stress);
        }

        /// <summary>Só o vento (espera a placa), para diagnósticos leves.</summary>
        public void ReadVel() => _v0.GetData(Vel);

        /// <summary>
        /// Para os mapas do jogo, sem travar: pede à placa o ar a 2 m (°C), a umidade relativa da camada de baixo
        /// (0..1) e o vapor na coluna (kg/m²) e chama done na thread do Unity, alguns quadros depois.
        /// </summary>
        public void RequestDisplay(Action<float[], float[], float[]> done)
        {
            var t2m = new float[NC]; var rh = new float[NC]; var pw = new float[NC];
            var ps = new float[NC]; var pt = new float[NC]; var pq = new float[NC];
            int pending = 5; bool failed = false;
            int k = Layers - 1;
            float sig = SigmaMid(k), kap = Rd / Cp;
            void Finish()
            {
                if (--pending > 0 || failed) return;
                for (int c = 0; c < NC; c++)
                {
                    float p = sig * ps[c];
                    float T = pt[c] / ps[c] * Mathf.Pow(p / P0, kap);
                    float es = 610.94f * Mathf.Exp(17.625f * (T - 273.15f) / (T - 30.11f));
                    float qs = 0.622f * es / Mathf.Max(p - 0.378f * es, 1f);
                    rh[c] = Mathf.Clamp01(pq[c] / ps[c] / qs);
                }
                done(t2m, rh, pw);
            }
            UnityEngine.Rendering.AsyncGPUReadback.Request(_sfcDiag, NC * 16, 0, r => { if (r.hasError) failed = true; else { var a = r.GetData<Vector4>(); for (int c = 0; c < NC; c++) t2m[c] = a[c].w - 273.15f; } Finish(); });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_sfcDiag, NC * 16, 2 * NC * 16, r => { if (r.hasError) failed = true; else { var a = r.GetData<Vector4>(); for (int c = 0; c < NC; c++) pw[c] = a[c].w; } Finish(); });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_ps0, r => { if (r.hasError) failed = true; else r.GetData<float>().CopyTo(ps); Finish(); });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_pt0, NC * 4, k * NC * 4, r => { if (r.hasError) failed = true; else r.GetData<float>().CopyTo(pt); Finish(); });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_pq0, NC * 4, k * NC * 4, r => { if (r.hasError) failed = true; else r.GetData<float>().CopyTo(pq); Finish(); });
        }

        /// <summary>Ar a 2 m (K) por célula, lido da placa agora (espera a placa terminar).</summary>
        public void ReadSurfaceT(float[] kelvin)
        {
            _sfcDiag.GetData(SfcDiag, 0, 0, NC);
            for (int c = 0; c < NC; c++) kelvin[c] = SfcDiag[c].w;
        }

        /// <summary>Cosseno do zênite médio no dia, pesado pela própria insolação (∫μ² dh / ∫μ dh): sol alto nos trópicos (~0,7),
        /// baixo nas latitudes altas (~0,3-0,4). As nuvens refletem mais com o sol baixo.</summary>
        static double SunWeightedMu(double lat, double dec)
        {
            double a = Math.Sin(lat) * Math.Sin(dec), b = Math.Cos(lat) * Math.Cos(dec);
            double x = b > 1e-9 ? -a / b : (a > 0 ? -2 : 2);
            if (x >= 1) return 0.05;
            double h0 = x <= -1 ? Math.PI : Math.Acos(x);
            double i1 = a * h0 + b * Math.Sin(h0);
            double i2 = a * a * h0 + 2 * a * b * Math.Sin(h0) + b * b * (h0 / 2 + Math.Sin(2 * h0) / 4);
            return i1 > 1e-9 ? Math.Max(0.05, i2 / i1) : 0.05;
        }

        static void Upload(ComputeBuffer b, float[] data)
        {
            var na = b.BeginWrite<float>(0, data.Length);
            na.CopyFrom(data);
            b.EndWrite<float>(data.Length);
        }

        /// <summary>Lê a água no solo e a neve (espera a placa).</summary>
        public void ReadLand() => _land.GetData(Land);

        /// <summary>Lê só os diagnósticos da superfície (leve; para testes que olham todo dia).</summary>
        public void ReadSurface()
        {
            _sfcDiag.GetData(SfcDiag, 0, 0, NC); _sfcDiag.GetData(SfcDiag2, 0, NC, NC); _sfcDiag.GetData(SfcDiag3, 0, 2 * NC, NC); _sfcDiag.GetData(SfcDiag4, 0, 3 * NC, NC);
        }

        Vector4[] _zero4; Vector3[] _zero3;

        void ClearAccumulators()
        {
            _zero4 ??= new Vector4[NC]; _zero3 ??= new Vector3[NV];
            {
                _cs.SetInt("NC", NC); _cs.SetInt("NV", NV);
                _cs.SetBuffer(_kClr, "AccW", _acc); _cs.SetBuffer(_kClr, "StressAccW", _stressAcc);
                _cs.Dispatch(_kClr, _gA, 1, 1);
            }
            _accSteps = 0;
        }

        /// <summary>Médias dos fluxos de superfície num intervalo (para o oceano e o clima de superfície).</summary>
        public class CouplingData
        {
            public double Day;                 // fim do intervalo
            public float[] Heat, Precip, Evap, Runoff;   // por célula (W/m², kg/m²/s)
            public float[] SurfaceT;           // ar a 2 m no fim (K), por célula (o que as estações medem)
            public Vector3[] Stress;           // N/m² por vértice da atmosfera
            public CouplingData(int nc, int nv)
            {
                Heat = new float[nc]; Precip = new float[nc]; Evap = new float[nc]; Runoff = new float[nc];
                SurfaceT = new float[nc]; Stress = new Vector3[nv];
            }
        }

        /// <summary>
        /// Versão sem espera de TakeCouplingAverages: pede à placa as médias desde a última troca
        /// e chama done (na thread do Unity, alguns quadros depois) quando chegarem. Não trava o VR.
        /// </summary>
        public bool RequestCouplingAverages(Action<CouplingData> done, CouplingData reuse = null)
        {
            if (_accSteps == 0) return false;
            float inv = 1f / _accSteps;
            // reuse: um pacote já devolvido pela simulação (todos os campos são reescritos abaixo); sem ele, um novo
            var d = reuse != null && reuse.Heat.Length == NC && reuse.Stress.Length == NV ? reuse : new CouplingData(NC, NV);
            d.Day = Day;
            int pending = 3;
            bool failed = false;
            void Finish() { if (--pending == 0 && !failed) done(d); }
            UnityEngine.Rendering.AsyncGPUReadback.Request(_acc, r =>
            {
                if (r.hasError) { failed = true; Finish(); return; }
                var a = r.GetData<Vector4>();
                for (int c = 0; c < NC; c++) { var v = a[c]; d.Heat[c] = v.x * inv; d.Precip[c] = v.y * inv; d.Evap[c] = v.z * inv; d.Runoff[c] = v.w * inv; }
                Finish();
            });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_stressAcc, r =>
            {
                if (r.hasError) { failed = true; Finish(); return; }
                var a = r.GetData<Vector3>();
                for (int v = 0; v < NV; v++) d.Stress[v] = a[v] * inv;
                Finish();
            });
            UnityEngine.Rendering.AsyncGPUReadback.Request(_sfcDiag, NC * 16, 0, r =>
            {
                if (r.hasError) { failed = true; Finish(); return; }
                var a = r.GetData<Vector4>();
                for (int c = 0; c < NC; c++) d.SurfaceT[c] = a[c].w;
                Finish();
            });
            ClearAccumulators();
            return true;
        }

        /// <summary>
        /// Lê as médias dos fluxos de superfície desde a última chamada (calor para o mar, chuva,
        /// evaporação, escoamento, tensão do vento) para CoupleHeat etc., e zera as somas.
        /// Devolve false se nenhum passo com física rodou.
        /// </summary>
        public bool TakeCouplingAverages()
        {
            if (_accSteps == 0) return false;
            _acc.GetData(_accRead); _stressAcc.GetData(CoupleStress);
            float inv = 1f / _accSteps;
            for (int c = 0; c < NC; c++)
            {
                var a = _accRead[c];
                CoupleHeat[c] = a.x * inv; CouplePrecip[c] = a.y * inv; CoupleEvap[c] = a.z * inv; CoupleRunoff[c] = a.w * inv;
            }
            for (int v = 0; v < NV; v++) CoupleStress[v] *= inv;
            ClearAccumulators();
            return true;
        }

        /// <summary>
        /// Tensão do vento (leste, norte; N/m²) num ponto qualquer, interpolando os vértices da
        /// malha da atmosfera (para levar ao oceano, que tem outra malha).
        /// </summary>
        public void StressAt(double x, double y, double z, out float east, out float north) => StressAt(CoupleStress, x, y, z, out east, out north);

        public void StressAt(Vector3[] stress, double x, double y, double z, out float east, out float north)
        {
            int c = Grid.Locate(x, y, z, out float fi, out float fj);
            float w0 = (1 - fi) * (1 - fj), w1 = fi * (1 - fj), w2 = fi * fj, w3 = (1 - fi) * fj;
            var g = Grid;
            Vector3 s = w0 * stress[g.CellVert[4 * c]] + w1 * stress[g.CellVert[4 * c + 1]]
                      + w2 * stress[g.CellVert[4 * c + 2]] + w3 * stress[g.CellVert[4 * c + 3]];
            CubeGrid.Basis(x, y, z, out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
            east = (float)(s.x * ex + s.y * ey + s.z * ez);
            north = (float)(s.x * nx + s.y * ny + s.z * nz);
        }

        // ---------- Consultas (sobre o último ReadBack) ----------

        public float Theta(int k, int c) => PT[k * NC + c] / Ps[c];
        public float Temperature(int k, int c) => Theta(k, c) * Mathf.Pow(SigmaMid(k) * Ps[c] / P0, Rd / Cp);

        /// <summary>Pressão reduzida ao nível do mar (hPa) da célula, com o ar a 2 m e meia queda padrão até o chão.</summary>
        public float SeaLevelHpa(int c)
        {
            float z = Mathf.Max(SurfaceElevM[c], 0f), tv = SfcDiag[c].w + 0.00325f * z;
            return Ps[c] * Mathf.Exp(Gravity * z / (Rd * tv)) / 100f;
        }

        /// <summary>Componentes leste e norte do vento da camada k no vértice v.</summary>
        public void WindEN(int k, int v, out float east, out float north)
        {
            var u = Vel[k * NV + v];
            CubeGrid.Basis(Grid.VX[v], Grid.VY[v], Grid.VZ[v], out double ex, out double ey, out double ez, out double nx, out double ny, out double nz);
            east = (float)(u.x * ex + u.y * ey + u.z * ez);
            north = (float)(u.x * nx + u.y * ny + u.z * nz);
        }

        /// <summary>Massa total da atmosfera (kg), para verificar a conservação.</summary>
        public double TotalMass()
        {
            double m = 0, R2 = RadiusM * RadiusM;
            for (int c = 0; c < NC; c++) m += Ps[c] * Grid.Area[c] * R2;
            return m / Gravity;
        }

        // ---------- Partida salva ----------

        /// <summary>
        /// Memória da placa que passa de um passo para o outro (o resto é refeito a cada passo). Um buffer novo que
        /// guarde estado entra aqui; o tamanho é gravado junto, então mudar o tamanho (ex.: mais camadas no PQ) só faz
        /// as partidas antigas aquecerem a atmosfera de novo, sem erro.
        /// </summary>
        (string, ComputeBuffer)[] StateBuffers() => new[]
        {
            ("ps", _ps0), ("pt", _pt0), ("v", _v0), ("pq", _pq0), ("land", _land), ("veg", _veg), ("vegBase", _vegBase), ("sfcDiag", _sfcDiag),
        };

        /// <summary>Conteúdo de um buffer como floats (lido com o tipo do passo do buffer: float, Vector2, Vector3 ou Vector4).</summary>
        static float[] Grab(ComputeBuffer b)
        {
            int n = b.count, k = b.stride / 4;
            var o = new float[n * k];
            switch (k)
            {
                case 1: b.GetData(o); break;
                case 2: { var a = new Vector2[n]; b.GetData(a); for (int i = 0; i < n; i++) { o[2 * i] = a[i].x; o[2 * i + 1] = a[i].y; } break; }
                case 3: { var a = new Vector3[n]; b.GetData(a); for (int i = 0; i < n; i++) { o[3 * i] = a[i].x; o[3 * i + 1] = a[i].y; o[3 * i + 2] = a[i].z; } break; }
                case 4: { var a = new Vector4[n]; b.GetData(a); for (int i = 0; i < n; i++) { o[4 * i] = a[i].x; o[4 * i + 1] = a[i].y; o[4 * i + 2] = a[i].z; o[4 * i + 3] = a[i].w; } break; }
                default: throw new Exception("buffer com passo " + b.stride);
            }
            return o;
        }

        static void Put(ComputeBuffer b, float[] o)
        {
            int n = b.count, k = b.stride / 4;
            switch (k)
            {
                case 1: b.SetData(o); break;
                case 2: { var a = new Vector2[n]; for (int i = 0; i < n; i++) a[i] = new Vector2(o[2 * i], o[2 * i + 1]); b.SetData(a); break; }
                case 3: { var a = new Vector3[n]; for (int i = 0; i < n; i++) a[i] = new Vector3(o[3 * i], o[3 * i + 1], o[3 * i + 2]); b.SetData(a); break; }
                case 4: { var a = new Vector4[n]; for (int i = 0; i < n; i++) a[i] = new Vector4(o[4 * i], o[4 * i + 1], o[4 * i + 2], o[4 * i + 3]); b.SetData(a); break; }
                default: throw new Exception("buffer com passo " + b.stride);
            }
        }

        /// <summary>Grava o estado (lê a placa agora: chame na thread do Unity).</summary>
        public void WriteFullState(System.IO.BinaryWriter w)
        {
            w.Write(1); w.Write(NC); w.Write(NV);
            w.Write(Day); w.Write(VegetationOn); w.Write(VegetationDynamic); w.Write(VegetationAnchored); w.Write(_vegStartDay);
            var bufs = StateBuffers();
            w.Write(bufs.Length);
            foreach (var (name, b) in bufs) { w.Write(name); w.Write(b.stride); StateIO.Floats(w, Grab(b)); }
            var vs = _vegStart != null ? new float[4 * NC] : null;
            if (vs != null) for (int c = 0; c < NC; c++) { vs[4 * c] = _vegStart[c].x; vs[4 * c + 1] = _vegStart[c].y; vs[4 * c + 2] = _vegStart[c].z; vs[4 * c + 3] = _vegStart[c].w; }
            StateIO.Floats(w, vs);
        }

        /// <summary>
        /// Lê o estado gravado por WriteFullState (depois de Setup e da vegetação inicial). false se não serve
        /// (outra malha, outro número de camadas): aí a atmosfera fica como estava e o jogo a aquece do repouso.
        /// </summary>
        public bool ReadFullState(System.IO.BinaryReader r)
        {
            try
            {
                if (r.ReadInt32() != 1 || r.ReadInt32() != NC || r.ReadInt32() != NV) return false;
                double day = r.ReadDouble(); bool vegOn = r.ReadBoolean(), vegDyn = r.ReadBoolean(), vegAnch = r.ReadBoolean(); double vegStartDay = r.ReadDouble();
                var bufs = StateBuffers();
                int n = r.ReadInt32();
                if (n != bufs.Length) return false;
                var data = new float[n][];
                for (int i = 0; i < n; i++)
                {
                    string name = r.ReadString(); int stride = r.ReadInt32(); var a = StateIO.FloatsNew(r);
                    var (bn, b) = bufs[i];
                    if (name != bn || stride != b.stride || a == null || a.Length != b.count * b.stride / 4) return false;
                    data[i] = a;
                }
                var vs = StateIO.FloatsNew(r);
                // tudo conferido: só agora escreve na placa
                for (int i = 0; i < n; i++) Put(bufs[i].Item2, data[i]);
                Day = day; VegetationOn = vegOn; VegetationDynamic = vegDyn; VegetationAnchored = vegAnch; _vegStartDay = vegStartDay;
                if (vs != null && vs.Length == 4 * NC)
                {
                    _vegStart = new Vector4[NC];
                    for (int c = 0; c < NC; c++) _vegStart[c] = new Vector4(vs[4 * c], vs[4 * c + 1], vs[4 * c + 2], vs[4 * c + 3]);
                }
                if (VegetationOn) ReadVegetation();
                _land.GetData(Land);
                _insolDay = -1;
                ClearAccumulators();
                return true;
            }
            catch (Exception) { return false; }
        }

        public void Dispose()
        {
            _cb0?.Release(); _cb1?.Release(); _cbBig0?.Release(); _cbBig1?.Release(); _cb0 = _cb1 = _cbBig0 = _cbBig1 = null;
            foreach (var b in new[] { _ps0, _psA, _psB, _psC, _pt0, _ptA, _ptB, _ptC, _v0, _vA, _vB, _vC, _dps, _dpt, _diag, _sdot, _dv, _lapV,
                                      _cellVert, _cellNb, _edgeLen, _diffW, _edgeN, _edgeT, _area, _phiS, _cellPos,
                                      _vertCells, _vertNb, _gw, _lapW, _vertPos, _cor, _sigMid, _dSig, _sigInt,
                                      _insol, _muSun, _kind, _sst, _iceH, _sfcDiag, _stress,
                                      _pq0, _pqA, _pqB, _pqC, _dpq, _land, _acc, _stressAcc, _veg, _vegBase, _block, _oro, _heat, _diss })
                b?.Release();
        }
    }
}
