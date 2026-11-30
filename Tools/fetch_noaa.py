"""Baixa dados da NOAA e grava em Assets/Planeta/Resources/noaa_<nome>.bytes.

Uso:  python Tools/fetch_noaa.py [--cache PASTA] [--only ncep,woa,oisst,oni,etopo]
Precisa de: numpy, netCDF4 (e tifffile + imagecodecs para o ETOPO).

Formato de cada .bytes:
  'NOAA' (4 bytes ASCII), int32 LE W, H, N, depois N*W*H valores LE
  (float32; int16 no ETOPO). Camada k ocupa os valores [k*W*H, (k+1)*W*H).
  Grade de 1 grau: centros de célula, linha 0 = 89.5N, coluna 0 = 179.5W
  (igual a earth_1deg.bytes). ETOPO: 1/4 grau, linha 0 = 89.875N, coluna 0 = 179.875W.
  Valor ausente = NaN.
"""
import argparse
import csv
import os
import sys
import urllib.request

import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'Assets', 'Planeta', 'Resources')
W, H = 360, 180
LAT1 = 89.5 - np.arange(H)            # centros, norte -> sul
LON1 = -179.5 + np.arange(W)          # centros, oeste -> leste

PSL = 'https://downloads.psl.noaa.gov/Datasets'
NCEP = PSL + '/ncep.reanalysis.derived/surface_gauss/{v}.sfc.mon.ltm.1991-2020.nc'
OISST = PSL + '/noaa.oisst.v2.highres/sst.mon.ltm.1991-2020.nc'
WOA = ('https://www.ncei.noaa.gov/data/oceans/woa/WOA23/DATA/{V}/netcdf/decav91C0/1.00/'
       'woa23_decav91C0_{c}{p:02d}_01.nc')
ONI = 'https://www.cpc.ncep.noaa.gov/data/indices/oni.ascii.txt'
ETOPO = ('https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/'
         '60s_{k}_elev_gtif/ETOPO_2022_v1_60s_N90W180_{k}.tif')

WOA_DEPTHS = [0, 50, 100, 200, 500, 1000, 2000, 3000]
LV = 2.5e6      # calor latente de vaporização, J/kg
RHO_W = 1000.0  # densidade da água, kg/m3


def fetch(url, cache):
    os.makedirs(cache, exist_ok=True)
    path = os.path.join(cache, url.rsplit('/', 1)[1])
    if not os.path.exists(path) or os.path.getsize(path) == 0:
        print('baixando', url)
        tmp = path + '.part'
        with urllib.request.urlopen(url, timeout=600) as r, open(tmp, 'wb') as f:
            while True:
                b = r.read(1 << 20)
                if not b:
                    break
                f.write(b)
        os.replace(tmp, path)
    return path


def write_bytes(name, layers, dtype='<f4'):
    a = np.asarray(layers)
    if a.ndim == 2:
        a = a[None]
    n, h, w = a.shape
    path = os.path.join(OUT, 'noaa_%s.bytes' % name)
    with open(path, 'wb') as f:
        f.write(b'NOAA')
        f.write(np.array([w, h, n], '<i4').tobytes())
        f.write(a.astype(dtype).tobytes())
    print('gravado %s  %dx%dx%d  %.1f MB' % (path, w, h, n, os.path.getsize(path) / 1e6))


def read_nc(path, var):
    import netCDF4
    with netCDF4.Dataset(path) as d:
        d.set_auto_maskandscale(True)
        v = d[var][:]
        lat = np.asarray(d['lat'][:], float)
        lon = np.asarray(d['lon'][:], float)
    v = np.ma.filled(v.astype('f8'), np.nan)
    return v, lat, lon


def bilinear_to_1deg(field, lat, lon):
    """Interpola campo (..., lat, lon) com longitude periódica para a grade de 1 grau."""
    if lat[0] < lat[-1]:
        field, lat = field[..., ::-1, :], lat[::-1]
    # longitude: estende periodicamente
    lon = np.mod(lon, 360.0)
    order = np.argsort(lon)
    lon, field = lon[order], field[..., order]
    lone = np.concatenate([lon[-1:] - 360, lon, lon[:1] + 360])
    fe = np.concatenate([field[..., -1:], field, field[..., :1]], axis=-1)
    tl = np.mod(LON1, 360.0)
    i = np.clip(np.searchsorted(lone, tl) - 1, 0, len(lone) - 2)
    wx = (tl - lone[i]) / (lone[i + 1] - lone[i])
    fx = fe[..., i] * (1 - wx) + fe[..., i + 1] * wx
    # latitude (decrescente): fora do intervalo, repete a borda
    la = -lat  # crescente
    tla = np.clip(-LAT1, la[0], la[-1])
    j = np.clip(np.searchsorted(la, tla) - 1, 0, len(la) - 2)
    wy = ((tla - la[j]) / (la[j + 1] - la[j]))[:, None]
    return fx[..., j, :] * (1 - wy) + fx[..., j + 1, :] * wy


def block_mean(field, lat, lon, k, min_frac=0.5):
    """Média em blocos k x k (grade regular de alta resolução) ignorando NaN."""
    if lat[0] < lat[-1]:
        field = field[..., ::-1, :]
    lon = np.mod(lon + 180.0, 360.0) - 180.0
    field = field[..., np.argsort(lon)]
    *lead, h, w = field.shape
    b = field.reshape(*lead, h // k, k, w // k, k)
    ok = np.isfinite(b)
    s = np.where(ok, b, 0).sum(axis=(-3, -1))
    c = ok.sum(axis=(-3, -1))
    out = s / np.maximum(c, 1)
    out[c < min_frac * k * k] = np.nan
    return out


def do_ncep(cache):
    # NCEP/NCAR R1: uflx/vflx = fluxo de momento, positivo para CIMA (atmosfera ganha
    # momento). A tensão sobre o oceano é o negativo: tau = -flx.
    u, lat, lon = read_nc(fetch(NCEP.format(v='uflx'), cache), 'uflx')
    v, _, _ = read_nc(fetch(NCEP.format(v='vflx'), cache), 'vflx')
    p, _, _ = read_nc(fetch(NCEP.format(v='prate'), cache), 'prate')
    lh, _, _ = read_nc(fetch(NCEP.format(v='lhtfl'), cache), 'lhtfl')
    taux = bilinear_to_1deg(-u, lat, lon)
    tauy = bilinear_to_1deg(-v, lat, lon)
    prec = bilinear_to_1deg(p, lat, lon) / RHO_W           # kg/m2/s -> m/s
    evap = bilinear_to_1deg(lh, lat, lon) / LV / RHO_W     # W/m2 (positivo p/ cima) -> m/s
    trade = np.nanmean(taux[:, (LAT1 > 5) & (LAT1 < 20), :][..., (LON1 > -150) & (LON1 < -120)])
    west = np.nanmean(taux[:, (LAT1 < -45) & (LAT1 > -55), :])
    print('checagem: tau_x alísios Pacífico N = %.3f N/m2 (deve ser < 0); '
          'ventos de oeste 50S = %.3f (deve ser > 0)' % (trade, west))
    assert trade < 0 < west
    write_bytes('taux', taux)
    write_bytes('tauy', tauy)
    write_bytes('precip', prec)
    write_bytes('evap', evap)


def do_woa(cache):
    # Os arquivos mensais do WOA23 vão só até 1500 m. Para 2000 e 3000 m usa-se o
    # arquivo da estação que contém o mês (13=jan-mar, 14=abr-jun, 15=jul-set, 16=out-dez).
    import netCDF4
    nz = len(WOA_DEPTHS)
    for key, V, c in (('temp', 'temperature', 't'), ('salt', 'salinity', 's')):
        out = np.full((12, nz, H, W), np.nan, 'f4')
        done = np.zeros((12, nz), bool)
        for m in range(12):
            for period in (m + 1, 13 + m // 3):
                with netCDF4.Dataset(fetch(WOA.format(V=V, c=c, p=period), cache)) as d:
                    depth = np.asarray(d['depth'][:])
                    lat = np.asarray(d['lat'][:]); lon = np.asarray(d['lon'][:])
                    assert abs(lat[0] + 89.5) < 1e-6 and abs(lon[0] + 179.5) < 1e-6
                    for k, z in enumerate(WOA_DEPTHS):
                        hit = np.where(np.abs(depth - z) < 0.5)[0]
                        if done[m, k] or len(hit) == 0:
                            continue
                        f = np.ma.filled(d[c + '_an'][0, hit[0]], np.nan).astype('f4')
                        out[m, k] = f[::-1]   # sul->norte para norte->sul
                        done[m, k] = True
        assert done.all()
        write_bytes('woa_' + key, out.reshape(12 * nz, H, W))


def do_oisst(cache):
    sst, lat, lon = read_nc(fetch(OISST, cache), 'sst')
    sst[sst < -10] = np.nan
    write_bytes('sst', block_mean(sst, lat, lon, 4))


def do_oni(cache):
    path = fetch(ONI, cache)
    center = {'DJF': 1, 'JFM': 2, 'FMA': 3, 'MAM': 4, 'AMJ': 5, 'MJJ': 6,
              'JJA': 7, 'JAS': 8, 'ASO': 9, 'SON': 10, 'OND': 11, 'NDJ': 12}
    dst = os.path.join(ROOT, 'Tools', 'data', 'oni.csv')
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    rows = 0
    with open(path) as f, open(dst, 'w', newline='') as g:
        wr = csv.writer(g)
        wr.writerow(['year', 'month', 'season', 'nino34_total_c', 'oni_anom_c'])
        for line in f:
            p = line.split()
            if len(p) != 4 or p[0] not in center:
                continue
            wr.writerow([p[1], center[p[0]], p[0], p[2], p[3]])
            rows += 1
    print('gravado %s  %d meses' % (dst, rows))


def do_etopo(cache):
    import tifffile
    layers = []
    for k in ('surface', 'bed'):
        z = tifffile.imread(fetch(ETOPO.format(k=k), cache)).astype('f4')  # 10800 x 21600, norte->sul
        assert z.shape == (10800, 21600), z.shape
        q = z.reshape(720, 15, 1440, 15).mean(axis=(1, 3))
        layers.append(np.clip(np.round(q), -32768, 32767))
    write_bytes('etopo', np.stack(layers), dtype='<i2')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', default=os.path.join(ROOT, 'Tools', 'noaa_cache'))
    ap.add_argument('--only', default='ncep,woa,oisst,oni,etopo')
    a = ap.parse_args()
    os.makedirs(OUT, exist_ok=True)
    for step in a.only.split(','):
        {'ncep': do_ncep, 'woa': do_woa, 'oisst': do_oisst,
         'oni': do_oni, 'etopo': do_etopo}[step](a.cache)


if __name__ == '__main__':
    sys.exit(main())
