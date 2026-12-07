using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Atmosfera no jogo (experimental): equações primitivas na placa de vídeo, trocando calor, vento e água
    /// com o oceano e o clima a cada hora simulada. Ligada pelo botão do painel ou por PLANETA_ATMOSPHERE=1.
    /// A placa dita a velocidade: a simulação espera os fluxos de cada hora.
    /// </summary>
    public partial class SimulationController
    {
        /// <summary>Liga a atmosfera assim que o planeta estiver pronto.</summary>
        public bool UseAtmosphere;
        /// <summary>Horas de atmosfera por quadro (cada hora custa alguns milissegundos de placa).</summary>
        public int AtmosphereHoursPerFrame = 2;
        /// <summary>Vegetação na atmosfera: real na Terra, palpite em planetas inventados; passa a seguir o clima depois de três anos.</summary>
        public bool AtmosphereVegetation = true;
        const int AtmSpinDays = 60;   // a atmosfera sai do repouso sobre o mar atual antes de entrar no jogo

        AtmosphereCoupler _coupler;
        int _atmSpinLeft;
        float _atmDisplayTimer;
        float[] _atmAirT, _atmRh, _atmPw;
        double _atmVegDay;   // dia em que a vegetação passa a seguir o clima (as médias já têm três verões)

        int _atmSheetSeen = -1;
        bool AtmosphereOn => _coupler != null;
        bool AtmosphereWarming => _coupler != null && _atmSpinLeft > 0;

        void StartAtmosphere()
        {
            if (_coupler != null) return;
            var climate = _runner.Climate;
            var atm = new AtmosphereModel(_runner.Planet.ClimateGrid, _runner.Planet.ClimateTerrain);
            atm.OmegaRadS = _runner.Ocean.OmegaRadS; atm.RadiusM = _runner.Ocean.RadiusM;
            SyncAtmosphereParams(atm);
            atm.Setup();
            // leitura do clima fora da thread dele: só para o ponto de partida, um descompasso de uma hora não importa
            var sst = new float[atm.NC];
            AtmosphereCoupler.SeaTemperatureFromClimate(climate, sst);
            atm.SetSeaTemperature(sst);
            atm.SetSeaIce((float[])climate.IceThick.Clone());
            atm.ResetRest();
            if (AtmosphereVegetation)
            {
                var tAnn = (float[])climate.AnnualMean.Clone();
                if (!(_runner.IsEarth && Vegetation.StartObserved(atm, tAnn))) Vegetation.StartGuess(atm, tAnn);
            }
            atm.Day = climate.Day - AtmSpinDays;
            _atmVegDay = climate.Day + 1100.0;   // três verões de médias antes de prender ao mapa real
            // partida salva ou cenário pronto: a atmosfera volta como estava (sem aquecer do repouso)
            bool fromSave = TryLoadAtmosphere(atm);
            _coupler = new AtmosphereCoupler(atm);
            _atmSheetSeen = -1;
            _atmSpinLeft = fromSave ? 0 : AtmSpinDays;
            if (fromSave) _runner.AttachAtmosphere(_coupler);
        }

        void StopAtmosphere()
        {
            if (_coupler == null) return;
            _runner.DetachAtmosphere();
            _coupler.Dispose();
            _coupler = null;
            _atmAirT = _atmRh = _atmPw = null;
        }

        void SyncAtmosphereParams(AtmosphereModel atm)
        {
            atm.SolarConstant = _model.SolarConstant; atm.Co2Ppm = _model.Co2Ppm;
            atm.ObliquityDeg = _model.ObliquityDeg; atm.Eccentricity = _model.Eccentricity; atm.PerihelionLonDeg = _model.PerihelionLonDeg;
        }

        void UpdateAtmosphere()
        {
            if (_coupler == null)
            {
                if (UseAtmosphere && _runner.Ready) StartAtmosphere();
                return;
            }
            if (!UseAtmosphere) { StopAtmosphere(); return; }
            var atm = _coupler.Atm;
            SyncAtmosphereParams(atm);
            // mantos de gelo que nasceram ou sumiram
            int sv = _runner.Climate.SheetVersion;
            if (sv != _atmSheetSeen) { _atmSheetSeen = sv; var cl = _runner.Climate; atm.UpdateSheets(cl.IsSheet); }
            if (_atmSpinLeft > 0)
            {
                // um dia por quadro (a placa só recicla a memória temporária no fim do quadro)
                atm.Advance(Mathf.RoundToInt(86400f / atm.StepSeconds));
                if (--_atmSpinLeft == 0)
                {
                    atm.TakeCouplingAverages();   // descarta as médias do aquecimento
                    _runner.AttachAtmosphere(_coupler);
                }
                return;
            }
            if (atm.VegetationOn && !atm.VegetationDynamic && atm.Day >= _atmVegDay)
            {
                if (_runner.Scenario.Type == Scenario.Kind.Earth) atm.AnchorVegetation();   // a Terra parte do mapa real: só a mudança do clima mexe nele (nos cenários a vegetação segue o clima novo)
                atm.VegetationDynamic = true;
            }
            _coupler.Update(AtmosphereHoursPerFrame);
            _atmDisplayTimer -= Time.deltaTime;
            if (_atmDisplayTimer <= 0f)
            {
                _atmDisplayTimer = 0.5f;
                var c = _coupler;
                atm.RequestDisplay((t, rh, pw) => { if (_coupler == c) { _atmAirT = t; _atmRh = rh; _atmPw = pw; } });
            }
        }

        /// <summary>Põe no retrato da simulação os campos que só a atmosfera tem (para os mapas e a aba Ponto).</summary>
        void InjectAtmosphere(Snapshot s)
        {
            bool on = _coupler != null && _atmSpinLeft == 0 && _runner.AtmosphereActive;
            s.AirT = on ? _atmAirT : null;
            s.RelHumidity = on ? _atmRh : null;
            s.ColumnWater = on ? _atmPw : null;
        }
    }
}
