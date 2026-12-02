"""Cobertura vegetal real (NOAA NCEI, Historical Land-Cover Change, Ramankutty-Foley, ano 2007, 0,5°)
reduzida a 1° no formato "NOAA" de Tools/fetch_noaa.py: Assets/Planeta/Resources/noaa_veg.bytes com 4 camadas,
frações da terra (sem água): floresta, campo (inclui savana, arbustos, tundra, lavoura e pasto), chão nu
(deserto, rocha, gelo, cidade) e a parte humana (lavoura + pasto + cidade, para mostrar no globo).
Linha 0 = 89,5 N, coluna 0 = 179,5 W; NaN onde não há terra."""
import os, sys
import numpy as np

sys.path.insert(0, os.path.dirname(__file__))
from fetch_noaa import fetch, write_bytes, ROOT  # noqa: E402

CACHE = os.path.join(ROOT, "Tools", "noaa_cache")

URL = 'https://www.ncei.noaa.gov/data/landcover/access/RF_AREAVEG/land-cover_rf_landcover_yr2007.nc'

FOREST = {'TrpEBF': 1, 'TrpDBF': 1, 'TmpEBF': 1, 'TmpENF': 1, 'TmpDBF': 1, 'BorENF': 1, 'BorDNF': 1,
          'SecTrpEBF': 1, 'SecTrpDBF': 1, 'SecTmpEBF': 1, 'SecTmpENF': 1, 'SecTmpDBF': 1, 'SecBorENF': 1, 'SecBorDNF': 1,
          'Savanna': 0.3, 'Denseshrub': 0.5}
GRASS = {'Savanna': 0.7, 'C3grass': 1, 'C4grass': 1, 'Denseshrub': 0.5, 'Openshrub': 0.5, 'Tundra': 1,
         'C3crop': 1, 'C4crop': 1, 'C3past': 1, 'C4past': 1}
BARE = {'Desert': 1, 'PdRI': 1, 'Openshrub': 0.5, 'Urban': 1}
HUMAN = {'C3crop': 1, 'C4crop': 1, 'C3past': 1, 'C4past': 1, 'Urban': 1}


def main():
    import netCDF4
    path = fetch(URL, CACHE)
    with netCDF4.Dataset(path) as d:
        lat = np.asarray(d['latitude'][:], float)
        lon = np.asarray(d['longitude'][:], float)
        get = lambda k: np.ma.filled(d[k][0].astype('f8'), 0.0)
        water = get('Water')
        names = [k for k, v in d.variables.items() if v.dimensions == ('time', 'latitude', 'longitude') and k != 'Dominant_type']
        total = sum(get(k) for k in names)

        def comb(tab):
            return sum(w * get(k) for k, w in tab.items())
        f, g, b, h = comb(FOREST), comb(GRASS), comb(BARE), comb(HUMAN)
    land = total - water
    ok = land > 1.0
    out = []
    for a in (f, g, b, h):
        frac = np.where(ok, a / np.maximum(land, 1e-9), np.nan)
        # 0,5° -> 1°: média das subcélulas com terra; latitude para norte primeiro, longitude a partir de 180 W
        if lat[0] < lat[-1]:
            frac = frac[::-1]
        frac = np.roll(frac, -np.searchsorted(lon, 180.0), axis=1)
        q = frac.reshape(180, 2, 360, 2)
        with np.errstate(invalid='ignore'):
            out.append(np.nanmean(q, axis=(1, 3)))
    write_bytes('veg', np.stack(out).astype('f4'))
    s = out[0] + out[1] + out[2]
    print('soma floresta+campo+nu: min %.3f max %.3f' % (np.nanmin(s), np.nanmax(s)))


if __name__ == '__main__':
    main()
