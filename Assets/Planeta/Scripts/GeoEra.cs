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
        // textos no arquivo de idioma (era.<Id>.nome, .quando, .nota)
        public string Name => Loc.T("era." + Id + ".nome");     // nome no painel
        public string When => Loc.T("era." + Id + ".quando");   // "250 milhões de anos" etc.
        public double AgeMa;         // idade em milhões de anos (0,021 = 21 mil anos)
        public string Resource;      // relevo em Resources
        public float Co2Ppm;
        public float DayHours;       // dia solar (h)
        public float ObliquityDeg = 23.44f, Eccentricity = 0.0167f, PerihelionLonDeg = 282.9f;
        public string Note => Loc.T("era." + Id + ".nota");     // uma linha para o painel
        /// <summary>
        /// Planeta em branco para o jogador esculpir: relevo todo numa altitude só (FlatElevationM; negativo = fundo do mar),
        /// sem arquivo; parâmetros da Terra de hoje.
        /// </summary>
        public bool Blank;
        public short FlatElevationM;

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
            new GeoEra { Id = "pangeia", AgeMa = 250, Resource = "paleo_250", Co2Ppm = 1500f, DayHours = 22.8f },
            new GeoEra { Id = "cretaceo", AgeMa = 90, Resource = "paleo_090", Co2Ppm = 1000f, DayHours = 23.4f },
            new GeoEra { Id = "eoceno", AgeMa = 50, Resource = "paleo_050", Co2Ppm = 1500f, DayHours = 23.6f },
            new GeoEra { Id = "glacial", AgeMa = 0.021, Resource = "paleo_lgm",
                Co2Ppm = 190f, DayHours = 24f, ObliquityDeg = 22.949f, Eccentricity = 0.018994f, PerihelionLonDeg = 294.42f },
        };

        /// <summary>
        /// Planetas em branco: só oceano com fundo plano (profundidade média do oceano da Terra, ~3,7 km) e só terra baixa
        /// e plana, sem mar nem montanhas. Sol, CO2, órbita e dia da Terra de hoje.
        /// </summary>
        public static readonly GeoEra[] Blanks =
        {
            new GeoEra { Id = "oceano", Blank = true, AgeMa = 0, Resource = FlatPrefix + "oceano", FlatElevationM = -3700, Co2Ppm = 420f, DayHours = 24f },
            new GeoEra { Id = "terras", Blank = true, AgeMa = 0, Resource = FlatPrefix + "terras", FlatElevationM = 200, Co2Ppm = 420f, DayHours = 24f },
        };

        /// <summary>Prefixo dos relevos gerados por código (planetas em branco), no lugar de um arquivo em Resources.</summary>
        public const string FlatPrefix = "plano_";

        /// <summary>Relevo plano de um planeta em branco (nome em Resource), ou false se o nome não for de um.</summary>
        public static bool TryFlatRelief(string resource, out short elevationM)
        {
            elevationM = 0;
            if (resource == null || !resource.StartsWith(FlatPrefix, StringComparison.Ordinal)) return false;
            foreach (var e in Blanks) if (e.Resource == resource) { elevationM = e.FlatElevationM; return true; }
            return false;
        }

        public static GeoEra Find(string id)
        {
            foreach (var e in All) if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
            foreach (var e in Blanks) if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }
    }
}
