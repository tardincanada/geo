"""Climatologia mensal do ERA5 (ECMWF), para a validação
da atmosfera (Planeta.Validacao). Grava em Assets/Planeta/Resources/obs_era5_<nome>.bytes no
mesmo formato "NOAA" de fetch_noaa.py, mas em grade de 2 graus (W=180, H=90; linha 0 = 89N,
coluna 0 = 179W; centro das células). NaN = sem dado.

  obs_era5_sup    : camada = mês * 6 + k, k = 0 pressão ao nível do mar (hPa), 1 ar a 2 m na
                    altitude real (°C), 2 ar a 2 m levado ao nível do mar com 6,5 K/km (°C),
                    3 vento a 10 m para leste (m/s), 4 para norte (m/s), 5 chuva (mm/dia).
                    Camada 72 = altitude da superfície do ERA5 (m).
  obs_era5_niveis : camada = (mês * 3 + n) * 5 + k, níveis n = 850, 500, 200 hPa;
                    k = 0 temperatura (°C), 1 vento para leste (m/s), 2 para norte (m/s),
                    3 umidade específica (g/kg), 4 altura geopotencial (m).
                    NaN onde o nível fica abaixo do chão (pressão na superfície menor que o nível).

Também escreve Tools/data/era5_resumo.txt: valores de referência em pontos que importam
(altas e baixas de inverno e de verão, cidades, jato, monções), para ler sem abrir o Unity.

Fonte padrão (--fonte wb2): climatologia ERA5 1990-2019 de 6 em 6 horas do WeatherBench 2
(gs://weatherbench2, acesso anônimo, sem fila), média por mês. Alternativa (--fonte cds):
ERA5 monthly averaged data (Hersbach et al. 2020), Copernicus Climate Change Service.
Precisa de: requests, netCDF4, numpy; chave do CDS em CDSAPI_KEY (ou ~/.cdsapirc) e a licença
"Licence to use Copernicus Products" aceita no site do CDS.

Uso: python Tools/fetch_era5.py [--cache PASTA] [--anos 1991-2020]
"""
import argparse
import concurrent.futures as cf
import glob
import os
import sys
import time
import zipfile

import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'Assets', 'Planeta', 'Resources')
LAPSE = 0.0065
G = 9.80665
LEVELS = [850, 500, 200]
SUP = ['msl', 't2m', 't2m_nm', 'u10', 'v10', 'tp']
NIV = ['t', 'u', 'v', 'q', 'z']
W, H = 180, 90


def _api():
    url = os.environ.get('CDSAPI_URL', 'https://cds.climate.copernicus.eu/api').rstrip('/')
    key = os.environ.get('CDSAPI_KEY')
    if not key:
        rc = os.path.expanduser('~/.cdsapirc')
        for line in open(rc):
            if line.startswith('key:'):
                key = line.split(':', 1)[1].strip()
    return url + '/retrieve/v1', {'PRIVATE-TOKEN': key}


def retrieve(dataset, req, path):
    """Pede ao CDS e baixa. O número do pedido fica em <path>.job, então se o script for
    interrompido, rodar de novo continua esperando o mesmo pedido (a fila do CDS pode levar horas)."""
    import requests
    if os.path.exists(path) and os.path.getsize(path) > 0:
        return path
    base, hdr = _api()
    jobf = path + '.job'
    jid = open(jobf).read().strip() if os.path.exists(jobf) else None
    if jid:
        st = requests.get('%s/jobs/%s' % (base, jid), headers=hdr, timeout=120).json().get('status')
        if st not in ('accepted', 'running', 'successful'):
            jid = None
    if not jid:
        while True:
            r = requests.post('%s/processes/%s/execution' % (base, dataset), json={'inputs': req}, headers=hdr, timeout=120)
            if r.status_code < 300:
                break
            msg = r.text[:300]
            if 'licen' in msg.lower():
                sys.exit('licença do CDS não aceita: ' + msg)
            print('  CDS recusou (%d), tento de novo em 5 min: %s' % (r.status_code, msg), flush=True)
            time.sleep(300)
        jid = r.json()['jobID']
        with open(jobf, 'w') as f:
            f.write(jid)
        print('pedido', os.path.basename(path), jid, flush=True)
    t0 = time.time(); last = None
    while True:
        st = requests.get('%s/jobs/%s' % (base, jid), headers=hdr, timeout=120).json().get('status')
        if st != last:
            print('  %s: %s' % (os.path.basename(path), st), flush=True); last = st
        if st == 'successful':
            break
        if st in ('failed', 'rejected', 'dismissed'):
            os.remove(jobf)
            raise RuntimeError('pedido %s %s' % (jid, st))
        time.sleep(60 if time.time() - t0 < 600 else 180)
    href = requests.get('%s/jobs/%s/results' % (base, jid), headers=hdr, timeout=120).json()['asset']['value']['href']
    tmp = path + '.part'
    with requests.get(href, stream=True, timeout=600) as r, open(tmp, 'wb') as f:
        r.raise_for_status()
        for b in r.iter_content(1 << 20):
            f.write(b)
    os.replace(tmp, path)
    print('  pronto', os.path.basename(path), '%.0f MB' % (os.path.getsize(path) / 1e6), flush=True)
    return path


def open_all(path):
    """Devolve os .nc de um download (zip ou netCDF direto)."""
    import netCDF4
    if zipfile.is_zipfile(path):
        d = path + '.d'
        if not os.path.isdir(d):
            with zipfile.ZipFile(path) as z:
                z.extractall(d)
        return [netCDF4.Dataset(p) for p in sorted(glob.glob(os.path.join(d, '*.nc')))]
    return [netCDF4.Dataset(path)]


def months_of(ds):
    import netCDF4
    tv = ds['valid_time'] if 'valid_time' in ds.variables else ds['time']
    t = netCDF4.num2date(tv[:], tv.units)
    return np.array([x.month - 1 for x in t])


def to_cells(a):
    """Grade de 1 grau em pontos (lat 90..-90, lon 0..359) -> células de 2 graus centradas
    (lat 89..-89, lon -179..179), média com pesos 1/4, 1/2, 1/4 em cada direção."""
    a = np.asarray(a, dtype=np.float64)
    assert a.shape[-2:] == (181, 360), a.shape
    a = np.roll(a, 180, axis=-1)                       # coluna 0 = 180W
    a = np.concatenate([a, a[..., :1]], axis=-1)       # 361 colunas, a última = 180E
    lat = 0.25 * a[..., 0:-1:2, :] + 0.5 * a[..., 1::2, :] + 0.25 * a[..., 2::2, :]
    out = 0.25 * lat[..., 0:-1:2] + 0.5 * lat[..., 1::2] + 0.25 * lat[..., 2::2]
    return out                                          # (..., 90, 180)


def write_bytes(name, layers):
    a = np.asarray(layers, dtype='<f4')
    n, h, w = a.shape
    path = os.path.join(OUT, 'obs_%s.bytes' % name)
    with open(path, 'wb') as f:
        f.write(b'NOAA')
        f.write(np.array([w, h, n], '<i4').tobytes())
        f.write(a.tobytes())
    print('gravado %s  %dx%dx%d  %.1f MB' % (path, w, h, n, os.path.getsize(path) / 1e6))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', default=os.path.join(ROOT, 'Tools', 'era5_cache'))
    ap.add_argument('--anos', default='1991-2020', help='só para --fonte cds')
    ap.add_argument('--fonte', default='wb2', choices=['wb2', 'cds'],
                    help='wb2 = climatologia 1990-2019 pronta do WeatherBench 2 no Google Cloud (rápida, sem fila); '
                         'cds = médias mensais do Copernicus CDS (precisa de chave e licença; a fila pode levar horas)')
    a = ap.parse_args()
    os.makedirs(OUT, exist_ok=True)
    if a.fonte == 'wb2':
        supC, nivC, oroC = wb2_cells()
        finish(supC, nivC, oroC)
        return
    y0, y1 = (int(x) for x in a.anos.split('-'))
    os.makedirs(a.cache, exist_ok=True); os.makedirs(OUT, exist_ok=True)
    blocks = [(s, min(s + 9, y1)) for s in range(y0, y1 + 1, 10)]
    base = {'product_type': ['monthly_averaged_reanalysis'], 'month': ['%02d' % m for m in range(1, 13)],
            'time': ['00:00'], 'grid': [1.0, 1.0], 'data_format': 'netcdf', 'download_format': 'zip'}
    jobs = []
    for b0, b1 in blocks:
        yrs = [str(y) for y in range(b0, b1 + 1)]
        jobs.append(('reanalysis-era5-single-levels-monthly-means',
                     dict(base, year=yrs, variable=['mean_sea_level_pressure', '2m_temperature', '10m_u_component_of_wind',
                                                   '10m_v_component_of_wind', 'total_precipitation', 'surface_pressure']),
                     os.path.join(a.cache, 'sup_%d_%d.zip' % (b0, b1))))
        jobs.append(('reanalysis-era5-pressure-levels-monthly-means',
                     dict(base, year=yrs, pressure_level=[str(p) for p in LEVELS],
                          variable=['temperature', 'u_component_of_wind', 'v_component_of_wind', 'specific_humidity', 'geopotential']),
                     os.path.join(a.cache, 'niv_%d_%d.zip' % (b0, b1))))
    jobs.append(('reanalysis-era5-single-levels-monthly-means', dict(base, year=['2020'], month=['01'], variable=['geopotential']),
                 os.path.join(a.cache, 'orografia.zip')))
    # o CDS aceita poucos pedidos na fila por conjunto de dados: um de cada vez por conjunto
    groups = {}
    for j in jobs:
        groups.setdefault(j[0], []).append(j)
    with cf.ThreadPoolExecutor(len(groups)) as ex:
        futs = [ex.submit(lambda js: [retrieve(*j) for j in js], js) for js in groups.values()]
        for f in futs:
            f.result()

    # orografia
    oro = None
    for ds in open_all(jobs[-1][2]):
        if 'z' in ds.variables:
            oro = np.ma.filled(ds['z'][0], np.nan) / G
    assert oro is not None

    # somas por mês
    names_sup = {'msl': 'msl', 't2m': 't2m', 'u10': 'u10', 'v10': 'v10', 'tp': 'tp', 'sp': 'sp'}
    ssum = {k: np.zeros((12, 181, 360)) for k in names_sup}; scnt = {k: np.zeros(12) for k in names_sup}
    nsum = {k: np.zeros((12, len(LEVELS), 181, 360)) for k in NIV}; ncnt = {k: np.zeros(12) for k in NIV}
    for _, _, path in jobs[:-1]:
        for ds in open_all(path):
            mo = months_of(ds)
            for k in names_sup:
                if k in ds.variables:
                    v = np.ma.filled(ds[k][:], np.nan)
                    for m in range(12):
                        sel = mo == m
                        ssum[k][m] += v[sel].sum(axis=0); scnt[k][m] += sel.sum()
            if 'pressure_level' in ds.variables:
                lev = [int(round(x)) for x in ds['pressure_level'][:]]
                idx = [lev.index(p) for p in LEVELS]
                for k in NIV:
                    if k in ds.variables:
                        v = np.ma.filled(ds[k][:], np.nan)[:, idx]
                        for m in range(12):
                            sel = mo == m
                            nsum[k][m] += v[sel].sum(axis=0); ncnt[k][m] += sel.sum()
    nyr = y1 - y0 + 1
    for d in (scnt, ncnt):
        for k, c in d.items():
            assert (c == nyr).all(), (k, c)
    S = {k: ssum[k] / scnt[k][:, None, None] for k in ssum}
    N = {k: nsum[k] / ncnt[k][:, None, None, None] for k in nsum}

    sup = np.zeros((12, len(SUP), 181, 360))
    sup[:, 0] = S['msl'] / 100.0
    sup[:, 1] = S['t2m'] - 273.15
    sup[:, 2] = S['t2m'] - 273.15 + LAPSE * oro[None]
    sup[:, 3] = S['u10']; sup[:, 4] = S['v10']
    sup[:, 5] = S['tp'] * 1000.0                           # m/dia -> mm/dia
    niv = np.zeros((12, len(LEVELS), len(NIV), 181, 360))
    niv[:, :, 0] = N['t'] - 273.15
    niv[:, :, 1] = N['u']; niv[:, :, 2] = N['v']
    niv[:, :, 3] = N['q'] * 1000.0
    niv[:, :, 4] = N['z'] / G
    supC = to_cells(sup); nivC = to_cells(niv); oroC = to_cells(oro); spC = to_cells(S['sp'])
    for li, p in enumerate(LEVELS):                        # abaixo do chão = sem dado
        under = spC < p * 100.0                            # (12, 90, 180)
        for k in range(len(NIV)):
            nivC[:, li, k][under] = np.nan
    finish(supC, nivC, oroC)


def finish(supC, nivC, oroC):
    write_bytes('era5_sup', np.concatenate([supC.reshape(12 * len(SUP), H, W), oroC[None]], axis=0))
    write_bytes('era5_niveis', nivC.reshape(12 * len(LEVELS) * len(NIV), H, W))
    resumo(supC, nivC, oroC)


WB2_CLIM = 'gs://weatherbench2/datasets/era5-hourly-climatology/1990-2019_6h_240x121_equiangular_with_poles_conservative.zarr'
WB2_STATIC = 'gs://gcp-public-data-arco-era5/ar/1959-2022-6h-240x121_equiangular_with_poles_conservative.zarr'


def to_cells_interp(a, lat, lon):
    """Grade de pontos (lat, lon em graus, lon 0..360) -> centros das células de 2 graus, linear nos dois eixos."""
    a = np.asarray(a, dtype=np.float64)
    lat = np.asarray(lat, dtype=np.float64); lon = np.asarray(lon, dtype=np.float64) % 360.0
    if lat[0] > lat[-1]:
        lat = lat[::-1]; a = a[..., ::-1, :]
    o = np.argsort(lon); lon = lon[o]; a = a[..., o]
    tlat = 89.0 - 2.0 * np.arange(H); tlon = (-179.0 + 2.0 * np.arange(W)) % 360.0
    # longitude (periódica)
    lonx = np.concatenate([lon, [lon[0] + 360.0]]); ax = np.concatenate([a, a[..., :1]], axis=-1)
    j = np.clip(np.searchsorted(lonx, tlon) - 1, 0, len(lon) - 1)
    f = (tlon - lonx[j]) / (lonx[j + 1] - lonx[j])
    b = ax[..., j] * (1 - f) + ax[..., j + 1] * f
    # latitude
    i = np.clip(np.searchsorted(lat, tlat) - 1, 0, len(lat) - 2)
    g = ((tlat - lat[i]) / (lat[i + 1] - lat[i]))[:, None]
    return b[..., i, :] * (1 - g) + b[..., i + 1, :] * g


def wb2_cells():
    """Climatologia ERA5 1990-2019 de 6 em 6 horas por dia do ano (WeatherBench 2, Rasp et al. 2024),
    em grade de 1,5 grau com polos (média conservativa do ERA5 de 0,25), tirada a média por mês."""
    import datetime
    import xarray as xr
    print('abrindo', WB2_CLIM, flush=True)
    ds = xr.open_zarr(WB2_CLIM, storage_options={'token': 'anon'}, consolidated=True)
    st = xr.open_zarr(WB2_STATIC, storage_options={'token': 'anon'}, consolidated=True)
    lat = ds['latitude'].values; lon = ds['longitude'].values
    doy = ds['dayofyear'].values
    mon = np.array([(datetime.date(2001, 1, 1) + datetime.timedelta(days=int(min(d, 365)) - 1)).month - 1 for d in doy])

    def monthly(var, **sel):
        da = ds[var].sel(**sel) if sel else ds[var]
        out = []
        for m in range(12):
            x = da.isel(dayofyear=np.where(mon == m)[0]).mean(dim=['hour', 'dayofyear']).load()
            out.append(x.transpose(*([d for d in x.dims if d not in ('latitude', 'longitude')] + ['latitude', 'longitude'])).values)
            print('  %s mês %d' % (var, m + 1), flush=True)
        return np.array(out)

    oro = st['geopotential_at_surface'].load().transpose('latitude', 'longitude').values / G
    S = {}
    for k, v in (('msl', 'mean_sea_level_pressure'), ('t2m', '2m_temperature'), ('u10', '10m_u_component_of_wind'),
                 ('v10', '10m_v_component_of_wind'), ('tp', 'total_precipitation_6hr')):
        S[k] = monthly(v)
    N = {}
    for k, v in (('t', 'temperature'), ('u', 'u_component_of_wind'), ('v', 'v_component_of_wind'),
                 ('q', 'specific_humidity'), ('z', 'geopotential'), ('ag', 'above_ground')):
        N[k] = monthly(v, level=LEVELS)                    # (12, 3, lat, lon)
    sup = np.zeros((12, len(SUP)) + oro.shape)
    sup[:, 0] = S['msl'] / 100.0
    sup[:, 1] = S['t2m'] - 273.15
    sup[:, 2] = S['t2m'] - 273.15 + LAPSE * oro[None]
    sup[:, 3] = S['u10']; sup[:, 4] = S['v10']
    sup[:, 5] = S['tp'] * 1000.0 * 4.0                     # m em 6 h -> mm/dia
    niv = np.zeros((12, len(LEVELS), len(NIV)) + oro.shape)
    niv[:, :, 0] = N['t'] - 273.15
    niv[:, :, 1] = N['u']; niv[:, :, 2] = N['v']
    niv[:, :, 3] = N['q'] * 1000.0
    niv[:, :, 4] = N['z'] / G
    supC = to_cells_interp(sup, lat, lon); nivC = to_cells_interp(niv, lat, lon); oroC = to_cells_interp(oro, lat, lon)
    agC = to_cells_interp(N['ag'], lat, lon)               # fração do tempo com o nível acima do chão
    for li in range(len(LEVELS)):
        under = agC[:, li] < 0.8
        for k in range(len(NIV)):
            nivC[:, li, k][under] = np.nan
    return supC, nivC, oroC


def cell(lat, lon):
    r = min(H - 1, max(0, int(np.floor((90.0 - lat) / 2.0))))
    c = int(np.floor((lon + 180.0) / 2.0)) % W
    return r, c


def resumo(sup, niv, oro):
    M = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']
    L = []
    L.append('ERA5, climatologia mensal (WeatherBench 2: 1990-2019; ou CDS) em células de 2 graus (Tools/fetch_era5.py).')
    L.append('')
    L.append('Pressão ao nível do mar (hPa): jan / jul, e o máximo ou mínimo da região')
    regs = [('Alta da Sibéria', 40, 60, 80, 120, 0, max), ('Alta do Canadá/Yukon (inverno)', 50, 70, -140, -90, 0, max),
            ('Alta dos Açores/Bermudas', 25, 40, -70, -20, 6, max), ('Alta do Pacífico Norte (Havaí)', 25, 45, -170, -130, 6, max),
            ('Baixa da Islândia', 55, 70, -45, -10, 0, min), ('Baixa das Aleutas', 45, 60, 165, 215, 0, min),
            ('Baixa térmica da Ásia (verão)', 20, 40, 50, 90, 6, min),
            ('Alta do Pacífico Sul', -40, -20, -120, -80, 6, max), ('Alta do Atlântico Sul (Santa Helena)', -40, -20, -30, 10, 6, max)]
    lats = 89.0 - 2.0 * np.arange(H); lons = -179.0 + 2.0 * np.arange(W)
    for name, la0, la1, lo0, lo1, m, f in regs:
        lo = (lons + 360) % 360; a0, a1 = lo0 % 360, lo1 % 360
        ms = (lats[:, None] >= la0) & (lats[:, None] <= la1) & ((lo[None] >= a0) & (lo[None] <= a1) if a0 < a1 else (lo[None] >= a0) | (lo[None] <= a1))
        fld = sup[m, 0]
        v = np.where(ms, fld, np.nan)
        i = np.nanargmax(v) if f is max else np.nanargmin(v)
        r, c = divmod(i, W)
        L.append('  %-40s %s %.1f hPa em %.0f, %.0f' % (name, M[m], v[r, c], lats[r], lons[c]))
    L.append('')
    L.append('Cidades: pressão ao nível do mar (hPa), ar a 2 m (°C, na altitude real), jan / jul; vento a 10 m (u, v) em jan')
    cities = [('Winnipeg', 49.9, -97.1), ('Edmonton', 53.5, -113.5), ('Chicago', 41.9, -87.6), ('Nova Orleans', 30.0, -90.1),
              ('Nova York', 40.7, -74.0), ('Bermudas', 32.3, -64.8), ('Londres', 51.5, -0.1), ('Moscou', 55.8, 37.6),
              ('Yakutsk', 62.0, 129.7), ('Irkutsk', 52.3, 104.3), ('Pequim', 39.9, 116.4), ('Xangai', 31.2, 121.5),
              ('Tóquio', 35.7, 139.7), ('Délhi', 28.6, 77.2), ('Mumbai', 19.1, 72.9), ('Cairo', 30.0, 31.2),
              ('Lagos', 6.5, 3.4), ('Manaus', -3.1, -60.0), ('São Paulo', -23.5, -46.6), ('Buenos Aires', -34.6, -58.4),
              ('Sydney', -33.9, 151.2), ('Fairbanks', 64.8, -147.7)]
    for n, la, lo in cities:
        r, c = cell(la, lo)
        L.append('  %-14s slp %6.1f / %6.1f   T2m %6.1f / %6.1f   vento jan (%+.1f, %+.1f)   alt. célula %4.0f m' %
                 (n, sup[0, 0, r, c], sup[6, 0, r, c], sup[0, 1, r, c], sup[6, 1, r, c], sup[0, 3, r, c], sup[0, 4, r, c], oro[r, c]))
    L.append('')
    L.append('Vento para leste por latitude (média zonal, m/s): 200 hPa e 850 hPa em DJF / JJA; 10 m no ano')
    djf = [11, 0, 1]; jja = [5, 6, 7]
    for la in range(80, -81, -10):
        r = cell(la, 0)[0]
        u200d = np.nanmean(niv[djf, 2, 1, r]); u200j = np.nanmean(niv[jja, 2, 1, r])
        u850d = np.nanmean(niv[djf, 0, 1, r]); u850j = np.nanmean(niv[jja, 0, 1, r])
        u10 = np.nanmean(sup[:, 3, r])
        L.append('  %+4d  u200 %+6.1f / %+6.1f   u850 %+6.1f / %+6.1f   u10 %+5.1f' % (la, u200d, u200j, u850d, u850j, u10))
    L.append('')
    L.append('Jato: máximo de u a 200 hPa (m/s) e onde')
    for nm, ms in (('DJF', djf), ('JJA', jja)):
        u = np.nanmean(niv[ms, 2, 1], axis=0)
        for hem, sel in (('N', lats > 0), ('S', lats < 0)):
            v = np.where(sel[:, None], u, np.nan); i = np.nanargmax(v); r, c = divmod(i, W)
            L.append('  %s %s: %.0f m/s em %.0f, %.0f' % (nm, hem, v[r, c], lats[r], lons[c]))
    L.append('')
    L.append('Monções: chuva (mm/dia) e vento a 850 hPa (u, v) em jan / jul')
    for n, la, lo in [('Índia (Bengala)', 22, 88), ('Mar Arábico', 15, 65), ('Sul da China', 25, 113), ('Sahel', 13, 0),
                      ('Norte da Austrália', -14, 132), ('Amazônia sul', -10, -55), ('México (monção)', 25, -107)]:
        r, c = cell(la, lo)
        L.append('  %-20s chuva %4.1f / %4.1f   u850,v850 jan (%+.1f, %+.1f) jul (%+.1f, %+.1f)' %
                 (n, sup[0, 5, r, c], sup[6, 5, r, c], niv[0, 0, 1, r, c], niv[0, 0, 2, r, c], niv[6, 0, 1, r, c], niv[6, 0, 2, r, c]))
    txt = '\n'.join(L) + '\n'
    with open(os.path.join(ROOT, 'Tools', 'data', 'era5_resumo.txt'), 'w', encoding='utf-8') as f:
        f.write(txt)
    print(txt)


if __name__ == '__main__':
    sys.exit(main())
