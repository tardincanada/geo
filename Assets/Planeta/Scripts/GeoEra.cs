using System;

namespace Planeta
{
    /// <summary>
    /// A Terra em outra era: relevo da época (altitude e profundidade do mar, mantos de gelo) e os
    /// parâmetros que mudam o clima (CO2, Sol mais fraco no passado, duração do dia, órbita).
    /// Tudo aqui é dado de entrada: a física é a mesma de qualquer planeta.
    ///
    /// Relevo: arquivo "NOAA" de duas camadas int16 (superfície e rocha, metros acima do nível do mar
    /// da época), grade lat-lon, linha 0 = norte, coluna 0 = 180° O, gerado por Tools/make_paleo.py.
    /// Fontes: PALEOMAP PaleoDEMs (Scotese e Wright 2018, doi:10.5281/zenodo.5460860) para as eras
    /// antigas; ETOPO 2022 (NOAA) + ICE-6G_C (Peltier, Argus e Drummond 2015) para a era glacial.
    /// </summary>
    public sealed class GeoEra
    {
        public string Id;            // chave curta (arquivos, testes)
        public string Name;          // nome no painel
        public string When;          // "250 milhões de anos" etc.
        public double AgeMa;         // idade em milhões de anos (0,021 = 21 mil anos)
        public string Resource;      // relevo em Resources
        public float Co2Ppm;
        public float DayHours;       // dia solar (h)
        public float ObliquityDeg = 23.44f, Eccentricity = 0.0167f, PerihelionLonDeg = 282.9f;
        public string Note;          // uma linha para o painel

        /// <summary>Constante solar da época: o Sol brilha menos no passado (Gough 1981).</summary>
        public float SolarConstant => (float)SolarAt(AgeMa, 1361.0, 4570.0);

        /// <summary>
        /// Luminosidade de uma estrela tipo Sol há ageMa milhões de anos (Gough 1981):
        /// S(t) = S_hoje / (1 + 0,4 (1 - t / t_hoje)), t = idade da estrela na época. Vale para qualquer estrela
        /// de sequência principal parecida (s0 e starAgeMa são parâmetros).
        /// </summary>
        public static double SolarAt(double ageMa, double s0, double starAgeMa)
        {
            double t = Math.Max(0.0, starAgeMa - ageMa) / starAgeMa;
            return s0 / (1.0 + 0.4 * (1.0 - t));
        }

        /// <summary>Velocidade de rotação (rad/s) para um dia solar dado e um ano dado (segundos), girando no sentido da órbita.</summary>
        public static double OmegaFromSolarDay(double solarDaySeconds, double yearSeconds)
        {
            // 1/dia sideral = 1/dia solar + 1/ano
            return 2.0 * Math.PI * (1.0 / solarDaySeconds + 1.0 / yearSeconds);
        }

        // Valores (escolhas centrais; as faixas na literatura são largas):
        // CO2: Joachimski et al. 2022 (Triássico Inferior, ~1000-2600 ppm); Cretáceo médio ~1000 ppm (Bice e Norris 2002 e outros);
        // Eoceno: CenCO2PIP 2023 (~1600 ppm em 51 Ma) e Anagnostou et al. 2016 (~1470 ppm); LGM: PMIP4 (190 ppm).
        // Dia: ritmitos de maré e conchas (Williams 2000; de Winter et al. 2020: ~23,5 h há 70 Ma).
        // Órbita do LGM: PMIP4 (Kageyama et al. 2017): excentricidade 0,018994, obliquidade 22,949°, periélio 114,42° + 180°.
        public static readonly GeoEra[] All =
        {
            new GeoEra { Id = "pangeia", Name = "Pangeia", When = "250 milhões de anos (Triássico)", AgeMa = 250, Resource = "paleo_250",
                Co2Ppm = 1500f, DayHours = 22.8f, Note = "Um supercontinente só, interior seco, sem gelo nos polos." },
            new GeoEra { Id = "cretaceo", Name = "Cretáceo", When = "90 milhões de anos", AgeMa = 90, Resource = "paleo_090",
                Co2Ppm = 1000f, DayHours = 23.4f, Note = "Mar alto e quente; mar raso no meio da América do Norte." },
            new GeoEra { Id = "eoceno", Name = "Eoceno", When = "50 milhões de anos", AgeMa = 50, Resource = "paleo_050",
                Co2Ppm = 1500f, DayHours = 23.6f, Note = "Estufa: Antártida sem gelo, Índia chegando à Ásia." },
            new GeoEra { Id = "glacial", Name = "Era glacial", When = "21 mil anos (Último Máximo Glacial)", AgeMa = 0.021, Resource = "paleo_lgm",
                Co2Ppm = 190f, DayHours = 24f, ObliquityDeg = 22.949f, Eccentricity = 0.018994f, PerihelionLonDeg = 294.42f,
                Note = "Mantos de gelo no Canadá e na Europa, mar 120 m mais baixo." },
        };

        public static GeoEra Find(string id)
        {
            foreach (var e in All) if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }
    }
}
