using System;

namespace Planeta
{
    /// <summary>
    /// Relevo novo (editado pelo jogador) aplicado à simulação em andamento: o clima segue do estado
    /// atual (escolha do Guilherme, 2026-12-03). Malhas, costas, passagens, bacias, rios e sal
    /// são recalculados do relevo novo; o estado (temperatura, gelo, correntes, termoclina, sal)
    /// continua onde o tipo de superfície não mudou. Mar novo nasce com a água dos mares vizinhos,
    /// parado; terra nova nasce sem gelo e com a temperatura que tinha.
    /// Para o equilíbrio do planeta editado, RequestReset recalcula (e guarda) a partida dele.
    /// </summary>
    public partial class SimulationRunner
    {
        /// <summary>Dados observados de sal e água doce (evaporação, chuva, salinidade) para refazer rios e E-P.</summary>
        public NoaaField SaltEvap, SaltPrecip, SaltObs;

        class TerrainRequest { public int W, H; public float[] Rock, Surface; public float SeaLevel; }
        TerrainRequest _terrainPending;
        volatile bool _startedOnce;

        /// <summary>Quantas vezes um relevo novo já entrou na física (o painel usa para mostrar "aplicado").</summary>
        public volatile int TerrainApplied;
        /// <summary>Resumo da última aplicação (células que viraram mar / terra).</summary>
        public volatile string TerrainReport = "";

        /// <summary>
        /// Pede para a simulação usar o relevo do mapa mestre (copiado agora; o jogador pode seguir editando).
        /// Vale na próxima volta da thread da simulação.
        /// </summary>
        public void RequestTerrain(ReliefMap map)
        {
            int n = map.W * map.H;
            var req = new TerrainRequest { W = map.W, H = map.H, Rock = new float[n], Surface = new float[n], SeaLevel = map.SeaLevel };
            for (int i = 0; i < n; i++) { req.Rock[i] = map.Rock(i) - map.SeaLevel; req.Surface[i] = map.Surface(i) - map.SeaLevel; }
            if (Scenario.Rotated)
            {
                // novo polo: o mapa do jogador está na geografia; a física usa o referencial do eixo novo
                var idx = Scenario.SourceIndex(map.W, map.H);
                req.Rock = Planeta.Scenario.Remap(req.Rock, idx); req.Surface = Planeta.Scenario.Remap(req.Surface, idx);
            }
            lock (_lock) _terrainPending = req;
        }

        public bool TerrainPending { get { lock (_lock) return _terrainPending != null; } }

        /// <summary>
        /// Relevo novo nas malhas (alturas relativas ao nível do mar) e no oceano: costas, passagens, rios e E-P.
        /// O estado das variáveis fica com quem chama (seguir do estado atual ou ler uma partida salva).
        /// </summary>
        void ApplyTerrainGeometry(TerrainRequest req)
        {
            int w = req.W, h = req.H;
            var rock = req.Rock; var surf = req.Surface;
            var oceanTerrain = CubeTerrain.FromLatLon(Planet.OceanGrid, w, h,
                i => rock[i],
                i => surf[i] > 0f && surf[i] > rock[i] ? surf[i] - Math.Max(rock[i], 0f) : 0f,
                i => surf[i] < 0f && rock[i] < 0f);
            var climateTerrain = oceanTerrain.Coarsen(Planet.OceanGrid, Planet.ClimateGrid);
            var hi = new short[w * h];
            for (int i = 0; i < hi.Length; i++) hi[i] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(surf[i])));
            Planet.OceanTerrain = oceanTerrain;
            Planet.ClimateTerrain = climateTerrain;
            Planet.HiResSurface = hi; Planet.HiW = w; Planet.HiH = h;
            Ocean.Setup(oceanTerrain);
            Ocean.SetHighResElevation(hi, w, h);                 // costas finas, istmos, passagens
            if (SaltEvap != null || SaltObs != null) Ocean.SetSaltData(SaltEvap, SaltPrecip, SaltObs);   // rios e E-P com as costas novas
        }

        /// <summary>Tira o relevo pedido (para aplicar já, sem seguir do estado atual).</summary>
        TerrainRequest TakeTerrainRequest() { lock (_lock) { var r = _terrainPending; _terrainPending = null; return r; } }

        /// <summary>Na thread da simulação. Devolve true se aplicou um relevo novo.</summary>
        bool ApplyPendingTerrain()
        {
            TerrainRequest req;
            lock (_lock) { req = _terrainPending; _terrainPending = null; }
            if (req == null) return false;
            string prevStatus = Status;
            Status = "aplicando o relevo novo";

            // ---------- guarda o estado atual ----------
            var O = Ocean;
            var oldOcean = (bool[])O.Ocean.Clone();
            var oldWet = (bool[])O.Wet.Clone();
            var oldHd = (float[])O.Hd.Clone();
            var oldS = O.S != null ? (float[])O.S.Clone() : null;
            var oldVx = (float[])O.VelX.Clone(); var oldVy = (float[])O.VelY.Clone(); var oldVz = (float[])O.VelZ.Clone();
            var climateState = Climate.SaveState();
            var oldClimOcean = new bool[Climate.Count];
            for (int i = 0; i < Climate.Count; i++) oldClimOcean[i] = Climate.IsOcean(i);

            // ---------- recalcula o que depende do relevo ----------
            ApplyTerrainGeometry(req);
            var climateTerrain = Planet.ClimateTerrain;

            // ---------- devolve o estado onde a superfície não mudou ----------
            int toSea = 0, toLand = 0;
            var keep = new bool[O.Cells];
            for (int c = 0; c < O.Cells; c++)
            {
                if (O.Ocean[c] && oldOcean[c]) { keep[c] = true; O.Hd[c] = oldHd[c]; if (oldS != null) O.S[c] = oldS[c]; }
                else if (O.Ocean[c]) { toSea++; O.Hd[c] = 0f; }
                else { if (oldOcean[c]) toLand++; O.Hd[c] = 0f; if (O.S != null) O.S[c] = 0f; }
            }
            // mar novo: a água (sal) vem dos mares vizinhos
            if (oldS != null) FillFromNeighbors(Planet.OceanGrid, O.S, keep, O.Ocean);
            for (int v = 0; v < O.Verts; v++)
            {
                if (O.Wet[v] && oldWet[v]) { O.VelX[v] = oldVx[v]; O.VelY[v] = oldVy[v]; O.VelZ[v] = oldVz[v]; }
                else { O.VelX[v] = O.VelY[v] = O.VelZ[v] = 0f; }
            }

            Climate.LoadSurface(climateTerrain);
            Climate.ResetBasins();
            Climate.LoadState(climateState);
            var keepC = new bool[Climate.Count]; var isSeaC = new bool[Climate.Count];
            for (int i = 0; i < Climate.Count; i++)
            {
                isSeaC[i] = Climate.IsOcean(i);
                keepC[i] = isSeaC[i] == oldClimOcean[i];
                if (!keepC[i]) Climate.IceThick[i] = 0f;   // superfície nova começa sem gelo; o clima decide se congela
            }
            // mar novo: temperatura da água dos mares vizinhos (a terra mantém a que tinha)
            var seaKnown = new bool[Climate.Count];
            for (int i = 0; i < Climate.Count; i++) seaKnown[i] = !isSeaC[i] || keepC[i];
            FillFromNeighbors(Planet.ClimateGrid, Climate.T, seaKnown, isSeaC, onlyFromTarget: true);
            for (int i = 0; i < Climate.Count; i++) if (isSeaC[i] && Climate.T[i] < -1.8f) Climate.T[i] = -1.8f;

            SampleOcean();
            TerrainReport = toSea + toLand == 0 ? "o relevo mudou, sem mudar costas na malha do oceano"
                : $"{toSea} células viraram mar e {toLand} viraram terra (malha do oceano)";
            TerrainApplied++;
            Status = prevStatus == "aplicando o relevo novo" ? "" : prevStatus;
            return true;
        }

        /// <summary>
        /// Preenche as células alvo ainda desconhecidas com a média dos vizinhos conhecidos, em ondas
        /// (de fora para dentro). onlyFromTarget: só vizinhos que também são alvo (ex.: água só de mar).
        /// </summary>
        static void FillFromNeighbors(CubeGrid g, float[] a, bool[] known, bool[] target, bool onlyFromTarget = true)
        {
            int n = g.CellCount;
            var k = (bool[])known.Clone();
            var next = new float[n];
            for (int pass = 0; pass < 4 * g.N; pass++)
            {
                bool any = false, missing = false;
                var newly = new System.Collections.Generic.List<int>();
                for (int c = 0; c < n; c++)
                {
                    if (!target[c] || k[c]) continue;
                    double sum = 0; int m = 0;
                    for (int e = 0; e < 4; e++)
                    {
                        int nb = g.Nb[4 * c + e];
                        if (nb < 0 || !k[nb] || (onlyFromTarget && !target[nb])) continue;
                        sum += a[nb]; m++;
                    }
                    if (m > 0) { next[c] = (float)(sum / m); newly.Add(c); any = true; }
                    else missing = true;
                }
                foreach (int c in newly) { a[c] = next[c]; k[c] = true; }
                if (!missing || !any) break;
            }
        }
    }
}
