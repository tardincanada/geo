using System;
using System.IO;
using System.Threading;

namespace Planeta
{
    /// <summary>
    /// Partidas salvas na simulação: parar a thread num ponto seguro para gravar o estado, e começar de um
    /// estado gravado (partida do jogador ou cenário pronto) no lugar do equilíbrio calculado.
    /// A atmosfera (placa de vídeo) é gravada e lida pelo SimulationController, na thread do Unity.
    /// </summary>
    public partial class SimulationRunner
    {
        /// <summary>
        /// Estado para começar no próximo recomeço, no lugar do equilíbrio (configure antes de Start). Usado uma vez.
        /// Se não servir, o planeta é preparado como sempre (partida do disco ou equilíbrio calculado).
        /// </summary>
        public SaveData LoadOnReset;
        /// <summary>Cenário pronto: só vale com a mesma StartKey (mesma configuração do planeta). Partidas do jogador abrem sempre.</summary>
        public bool LoadRequiresKey;
        /// <summary>Partida do jogador com relevo editado: o relevo pedido (RequestTerrain) entra antes de ler o estado.</summary>
        public bool LoadTerrainFirst;
        /// <summary>O estado que entrou no último recomeço (null = preparado do jeito normal).</summary>
        public SaveData LoadedSave { get; private set; }
        /// <summary>Por que o estado pedido não entrou (vazio se entrou ou se nada foi pedido).</summary>
        public volatile string LoadProblem = "";
        /// <summary>StartKey no último recomeço (antes da atmosfera ligar), a que vai no cenário pronto.</summary>
        public uint ResetKey { get; private set; }

        volatile bool _holdReq, _holding;

        /// <summary>Para a simulação entre dois passos (para gravar). true quando parou; chame Release depois.</summary>
        public bool Hold(int timeoutMs = 3000)
        {
            _holdReq = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!_holding && sw.ElapsedMilliseconds < timeoutMs && _thread.IsAlive) Thread.Sleep(1);
            if (!_holding) { _holdReq = false; return false; }
            return true;
        }

        public void Release() => _holdReq = false;

        /// <summary>Na thread da simulação, no começo de cada volta: espera enquanto alguém grava.</summary>
        bool HoldPoint()
        {
            if (!_holdReq) return false;
            _holding = true;
            while (_holdReq && _running) Thread.Sleep(1);
            _holding = false;
            return true;
        }

        /// <summary>Grava clima, oceano e zonas (com a simulação parada por Hold, ou sem a thread rodando).</summary>
        public void WriteState(SaveData s)
        {
            s.Put("clima", Climate.WriteFullState);
            s.Put("oceano", Ocean.WriteFullState);
            s.Put("zonas", KoppenWrite);
            s.Day = Climate.Day;
            Climate.UpdateDiagnostics();
            s.GlobalT = Climate.GlobalMean(Climate.SurfaceT);
            s.ClimateN = Planet.ClimateGrid.N; s.OceanN = Planet.OceanGrid.N;
            s.StartKey = ResetKey;
            s.ScenarioCode = Scenario.Code; s.ScenarioName = Scenario.Name;
        }

        /// <summary>No recomeço: lê o estado pedido. false (e LoadProblem) se não serviu.</summary>
        bool TryLoadSave(SaveData save)
        {
            Status = Loc.T("status.abrindo_partida");
            if (save.ClimateN != Planet.ClimateGrid.N || save.OceanN != Planet.OceanGrid.N) { LoadProblem = "outra malha"; return false; }
            if (LoadTerrainFirst)
            {
                var req = TakeTerrainRequest();
                if (req != null) { ApplyTerrainGeometry(req); TerrainApplied++; }
            }
            LoadedStartFrom = null;
            Ocean.Setup(Planet.OceanTerrain);
            Climate.LoadSurface(Planet.ClimateTerrain);
            Climate.ResetTemperature();
            ResetKey = StartKey();
            if (LoadRequiresKey && save.StartKey != ResetKey) { LoadProblem = $"configuração diferente ({save.StartKey:x8} contra {ResetKey:x8})"; return false; }
            using (var r = save.Open("clima")) if (r == null || !Climate.ReadFullState(r)) { LoadProblem = "clima ilegível"; return false; }
            using (var r = save.Open("oceano")) if (r == null || !Ocean.ReadFullState(r)) { LoadProblem = "oceano ilegível"; return false; }
            KoppenReset();
            using (var r = save.Open("zonas")) if (r != null && !KoppenRead(r)) KoppenReset();   // as zonas recomeçam (o resto vale)
            SampleOcean();
            LoadedStartFrom = save.Path;
            LoadedSave = save;
            LoadProblem = "";
            Status = "";
            return true;
        }

        // ---------- zonas climáticas ----------

        void KoppenWrite(BinaryWriter w)
        {
            lock (_lock)
            {
                int n = Climate.Count;
                w.Write(1); w.Write(n); w.Write(_kMonth);
                if (_kSumT == null) { w.Write(false); return; }
                w.Write(true);
                for (int m = 0; m < 12; m++) { w.Write(_kValid[m]); w.Write(_kRingCount[m]); w.Write(_kHoursT[m]); w.Write(_kHoursP[m]); }
                // médias dos anos guardados (o anel de anos volta como esses anos todos iguais à média: o mapa é o mesmo)
                for (int m = 0; m < 12; m++) { StateIO.Floats(w, _kMonT[m]); StateIO.Floats(w, _kMonP[m]); }
                if (_kMonth >= 0) { StateIO.Doubles(w, _kSumT[_kMonth]); StateIO.Doubles(w, _kSumP[_kMonth]); }
            }
        }

        bool KoppenRead(BinaryReader r)
        {
            try
            {
                int n = Climate.Count;
                if (r.ReadInt32() != 1 || r.ReadInt32() != n) return false;
                int month = r.ReadInt32();
                if (!r.ReadBoolean()) return true;
                var valid = new bool[12]; var cnt = new int[12]; var hT = new double[12]; var hP = new double[12];
                for (int m = 0; m < 12; m++) { valid[m] = r.ReadBoolean(); cnt[m] = r.ReadInt32(); hT[m] = r.ReadDouble(); hP[m] = r.ReadDouble(); }
                lock (_lock)
                {
                    bool ok = true;
                    for (int m = 0; m < 12; m++) ok &= StateIO.Floats(r, _kMonT[m]) & StateIO.Floats(r, _kMonP[m]);
                    if (month >= 0 && month < 12) ok &= StateIO.Doubles(r, _kSumT[month]) & StateIO.Doubles(r, _kSumP[month]);
                    if (!ok) return false;
                    for (int m = 0; m < 12; m++)
                    {
                        int c = Math.Max(0, Math.Min(KoppenYears, cnt[m]));
                        _kValid[m] = valid[m] && c > 0;
                        _kRingCount[m] = _kValid[m] ? c : 0;
                        _kRingNext[m] = _kValid[m] ? c % KoppenYears : 0;
                        for (int y = 0; y < _kRingCount[m]; y++) { Array.Copy(_kMonT[m], _kRingT[m][y], n); Array.Copy(_kMonP[m], _kRingP[m][y], n); }
                        _kHoursT[m] = hT[m]; _kHoursP[m] = hP[m];
                    }
                    _kMonth = month >= 0 && month < 12 ? month : -1;
                }
                int ready = 0, yrs = KoppenYears;
                for (int m = 0; m < 12; m++) if (_kValid[m]) { ready++; yrs = Math.Min(yrs, _kRingCount[m]); }
                KoppenMonthsReady = ready;
                if (ready == 12) { KoppenYearsInMap = yrs; KoppenClassify(); }
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
