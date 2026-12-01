"""Observações para a validação do modelo (Planeta.Validacao), gravadas em
Assets/Planeta/Resources/obs_<nome>.bytes, no mesmo formato "NOAA" de fetch_noaa.py
(grade de 1 grau, linha 0 = 89.5N, coluna 0 = 179.5W, NaN = sem dado).

  obs_t2m_terra : 12 meses, temperatura do ar sobre a terra REDUZIDA AO NÍVEL DO MAR
                  (T da estação + 6,5 K/km x altitude da estação), média 1991-2020 das
                  estações do GHCN-M v4 (NOAA/NCEI, versão ajustada "qcf"). Camada 13 =
                  número de estações em cada célula de 1 grau. Comparar com ClimateModel.T,
                  que também é a temperatura ao nível do mar.
  obs_gelo      : 12 meses, concentração de gelo marinho (0..1), média dos dias 1 e 15 de
                  cada mês de 2011-2020 do OISST v2.1 (NOAA/NCEI). NaN = terra.

A temperatura do mar (noaa_sst) e a salinidade (noaa_woa_salt) já vêm de fetch_noaa.py.

Uso:  python Tools/fetch_validacao.py [--cache PASTA] [--only ghcn,gelo] [--anos 2011-2020]
Precisa de: numpy, netCDF4.
"""
import argparse
import io
import os
import sys
import tarfile
import urllib.request

import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'Assets', 'Planeta', 'Resources')
W, H = 360, 180
LAPSE = 0.0065   # K/m, o mesmo de ClimateModel

GHCN = 'https://www.ncei.noaa.gov/pub/data/ghcn/v4/ghcnm.tavg.latest.qcf.tar.gz'
OISST = ('https://www.ncei.noaa.gov/data/sea-surface-temperature-optimum-interpolation/'
         'v2.1/access/avhrr/{y}{m:02d}/oisst-avhrr-v02r01.{y}{m:02d}{d:02d}.nc')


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


def write_bytes(name, layers):
    a = np.asarray(layers, dtype='<f4')
    n, h, w = a.shape
    path = os.path.join(OUT, 'obs_%s.bytes' % name)
    with open(path, 'wb') as f:
        f.write(b'NOAA')
        f.write(np.array([w, h, n], '<i4').tobytes())
        f.write(a.tobytes())
    print('gravado %s  %dx%dx%d  %.1f MB' % (path, w, h, n, os.path.getsize(path) / 1e6))


def do_ghcn(cache, anos):
    path = fetch(GHCN, cache)
    dat = inv = None
    with tarfile.open(path) as t:
        for m in t.getmembers():
            if m.name.endswith('.dat'):
                dat = t.extractfile(m).read().decode('ascii', 'replace')
            elif m.name.endswith('.inv'):
                inv = t.extractfile(m).read().decode('ascii', 'replace')
    assert dat and inv
    st = {}
    for line in inv.splitlines():
        if len(line) < 37:
            continue
        try:
            st[line[0:11]] = (float(line[12:20]), float(line[21:30]), float(line[31:37]))
        except ValueError:
            pass
    y0, y1 = 1991, 2020
    acc = {}   # id -> (soma[12], n[12])
    for line in dat.splitlines():
        if len(line) < 115 or line[15:19] != 'TAVG':
            continue
        y = int(line[11:15])
        if y < y0 or y > y1:
            continue
        sid = line[0:11]
        s, n = acc.setdefault(sid, (np.zeros(12), np.zeros(12, int)))
        for k in range(12):
            o = 19 + 8 * k
            v = int(line[o:o + 5])
            qc = line[o + 6]
            if v == -9999 or qc != ' ':
                continue
            s[k] += v / 100.0
            n[k] += 1
    tsum = np.zeros((12, H, W)); tcnt = np.zeros((12, H, W)); nst = np.zeros((H, W))
    used = 0
    for sid, (s, n) in acc.items():
        if sid not in st or (n < 20).any():      # pelo menos 20 dos 30 anos em todos os meses
            continue
        lat, lon, elev = st[sid]
        if elev < -400 or elev > 9000:            # -999.9 = altitude desconhecida
            continue
        r = min(H - 1, max(0, int(np.floor(90.0 - lat))))
        c = min(W - 1, max(0, int(np.floor(lon + 180.0))))
        tsum[:, r, c] += s / n + LAPSE * elev
        tcnt[:, r, c] += 1
        nst[r, c] += 1
        used += 1
    t = np.where(tcnt > 0, tsum / np.maximum(tcnt, 1), np.nan)
    print('GHCN-M: %d estações com 1991-2020 completo; %d células de 1 grau com dado' % (used, int((nst > 0).sum())))
    # checagem: Reykjavik (64.1N, 21.9W) janeiro ~ -0.5 C ao nível do mar
    r, c = int(np.floor(90 - 64.1)), int(np.floor(-21.9 + 180))
    print('checagem Reykjavik jan/jul: %.1f / %.1f C' % (t[0, r, c], t[6, r, c]))
    write_bytes('t2m_terra', np.concatenate([t, nst[None]], axis=0))


def do_gelo(cache, anos):
    import netCDF4
    a0, a1 = anos
    out = np.full((12, H, W), np.nan)
    for m in range(12):
        acc = np.zeros((H, W)); cnt = np.zeros((H, W))
        for y in range(a0, a1 + 1):
            for d in (1, 15):
                p = fetch(OISST.format(y=y, m=m + 1, d=d), os.path.join(cache, 'oisst'))
                with netCDF4.Dataset(p) as ds:
                    sst = ds['sst'][0, 0]
                    ice = ds['ice'][0, 0]
                ocean = ~np.ma.getmaskarray(sst)
                conc = np.where(np.ma.getmaskarray(ice), 0.0, np.ma.filled(ice, 0.0))
                conc = np.where(ocean, conc, np.nan)            # 720 x 1440, sul -> norte, lon 0..360
                conc = conc[::-1]                                # norte -> sul
                conc = np.roll(conc, 720, axis=1)                # coluna 0 = 179.875W
                b = conc.reshape(H, 4, W, 4)
                ok = np.isfinite(b)
                s = np.where(ok, b, 0).sum(axis=(1, 3)); c = ok.sum(axis=(1, 3))
                f = np.where(c >= 8, s / np.maximum(c, 1), np.nan)
                acc += np.nan_to_num(f); cnt += np.isfinite(f)
        out[m] = np.where(cnt > 0, acc / np.maximum(cnt, 1), np.nan)
        lat = 89.5 - np.arange(H)
        area = np.cos(np.radians(lat))[:, None] * (111.2e3 ** 2) * np.ones((1, W))
        ext_n = np.nansum(np.where((out[m] >= 0.15) & (lat[:, None] > 0), area, 0)) / 1e12
        ext_s = np.nansum(np.where((out[m] >= 0.15) & (lat[:, None] < 0), area, 0)) / 1e12
        print('gelo mês %2d: extensão N %.1f, S %.1f milhões de km2' % (m + 1, ext_n, ext_s))
    write_bytes('gelo', out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', default=os.path.join(ROOT, 'Tools', 'noaa_cache'))
    ap.add_argument('--only', default='ghcn,gelo')
    ap.add_argument('--anos', default='2011-2020', help='anos do gelo (OISST diário)')
    a = ap.parse_args()
    anos = tuple(int(x) for x in a.anos.split('-'))
    os.makedirs(OUT, exist_ok=True)
    for step in a.only.split(','):
        {'ghcn': do_ghcn, 'gelo': do_gelo}[step](a.cache, anos)


if __name__ == '__main__':
    sys.exit(main())
