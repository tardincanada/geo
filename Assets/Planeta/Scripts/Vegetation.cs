using System;
using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Ponto de partida da vegetação da atmosfera. Na Terra vem da cobertura real (NOAA NCEI, Ramankutty-Foley 2007,
    /// Tools/fetch_vegetation.py), com a chuva (GPCP) e o ar (GHCN) observados como médias iniciais do clima.
    /// Em planetas inventados parte de um palpite pela temperatura; depois de um ano de médias a vegetação passa a
    /// seguir o clima do modelo (floresta onde chove e o verão é quente, campo onde é seco, chão nu no deserto).
    /// Lavoura, pasto e cidade (uso humano) ficam fixos: o clima não os transforma em floresta.
    /// </summary>
    public static class Vegetation
    {
        /// <summary>Cobertura observada da Terra. Devolve false (e não muda nada) se os arquivos faltarem.</summary>
        public static bool StartObserved(AtmosphereModel atm, float[] tAnnFallbackC = null)
        {
            var veg = ObsGrid.Load("noaa_veg");
            if (veg == null) return false;
            var g = atm.Grid;
            int nc = atm.NC;
            Func<int, bool> land = c => atm.SurfaceKind[c] > 0.5f && atm.SurfaceKind[c] < 1.5f;
            var forest = ObsClimatology.Bin(g, veg, 0, land);
            var grass = ObsClimatology.Bin(g, veg, 1, land);
            var human = veg.N > 3 ? ObsClimatology.Bin(g, veg, 3, land) : new float[nc];   // lavoura + pasto + cidade (fica fixo)

            var precip = new float[nc];
            var pr = ObsGrid.Load("noaa_precip");
            if (pr != null)
            {
                var mean = pr.MeanOfLayers(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 });
                var p = ObsClimatology.Bin(g, pr, mean, land);
                for (int c = 0; c < nc; c++) precip[c] = float.IsNaN(p[c]) ? float.NaN : p[c] * 86400f * 1000f;
            }
            else for (int c = 0; c < nc; c++) precip[c] = float.NaN;

            var tAnn = new float[nc]; var tWarm = new float[nc];
            for (int c = 0; c < nc; c++) { tAnn[c] = 0f; tWarm[c] = float.NegativeInfinity; }
            var t2 = ObsGrid.Load("obs_t2m_terra");
            int nm = 0;
            if (t2 != null)
            {
                for (int m = 0; m < 12; m++)
                {
                    var tm = ObsClimatology.Bin(g, t2, m, land);
                    for (int c = 0; c < nc; c++)
                    {
                        float v = tm[c] - 0.0065f * Mathf.Max(atm.SurfaceElevM[c], 0f);   // do nível do mar para o chão
                        tAnn[c] += v / 12f; tWarm[c] = Mathf.Max(tWarm[c], v);
                    }
                }
                nm = 12;
            }

            int obs = 0;
            for (int c = 0; c < nc; c++)
            {
                if (float.IsNaN(human[c])) human[c] = 0f;
                if (!land(c)) { forest[c] = 0f; grass[c] = 0f; human[c] = 0f; precip[c] = 0f; tAnn[c] = 0f; tWarm[c] = 0f; continue; }
                float fb = tAnnFallbackC != null ? tAnnFallbackC[c] : 10f;
                if (nm == 0 || float.IsNaN(tAnn[c]) || float.IsInfinity(tWarm[c]) || float.IsNaN(tWarm[c])) { tAnn[c] = fb; tWarm[c] = fb + 10f; }
                if (float.IsNaN(precip[c])) precip[c] = 1.5f;
                if (float.IsNaN(forest[c]) || float.IsNaN(grass[c])) Guess(tAnn[c], out forest[c], out grass[c]);
                else obs++;
            }
            atm.SetVegetation(forest, grass, precip, tAnn, tWarm, human);
            atm.VegetationOn = true;
            Debug.Log($"[Vegetação] cobertura real em {obs} células de terra");
            return true;
        }

        /// <summary>Palpite pela temperatura do ano (°C) por célula, para planetas sem mapa.</summary>
        public static void StartGuess(AtmosphereModel atm, float[] tAnnC)
        {
            int nc = atm.NC;
            var f = new float[nc]; var gr = new float[nc]; var p = new float[nc]; var tw = new float[nc];
            for (int c = 0; c < nc; c++)
            {
                Guess(tAnnC[c], out f[c], out gr[c]);
                p[c] = 1.5f; tw[c] = tAnnC[c] + 10f;
            }
            atm.SetVegetation(f, gr, p, tAnnC, tw);
            atm.VegetationOn = true;
        }

        static void Guess(float tAnn, out float forest, out float grass)
        {
            float warm = Mathf.Clamp01((tAnn + 5f) / 15f);
            forest = 0.3f * warm; grass = 0.5f * Mathf.Clamp01((tAnn + 15f) / 10f);
        }
    }
}
