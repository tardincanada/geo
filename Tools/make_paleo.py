"""Relevo das eras geológicas para o jogo (Resources/paleo_*.bytes).

Uso:  python Tools/make_paleo.py --paleo PASTA_PALEODEM_6MIN --ice6g PASTA_ICE6G [--out Assets/Planeta/Resources]

Saída: o mesmo formato do noaa_etopo.bytes ("NOAA", int32 W, H, N=2, depois 2 camadas int16 de W*H:
superfície e rocha, metros em relação ao nível do mar da época), grade de 1/4 de grau (1440 x 720),
linha 0 = 89,875 N, coluna 0 = 179,875 O.

Fontes:
- PALEOMAP PaleoDEMs, 6 minutos (Scotese e Wright 2018, doi:10.5281/zenodo.5460860, CC BY 4.0):
  paleo_250 (Map49, 250 Ma), paleo_090 (Map21, 90 Ma), paleo_050 (Map13, 50 Ma). Superfície = rocha (sem gelo).
- Era glacial (paleo_lgm): ETOPO 2022 de hoje (Resources/noaa_etopo.bytes) + diferença ICE-6G_C 21 ka - 0 ka
  (Peltier, Argus e Drummond 2015; Argus et al. 2014): a topografia muda pela queda do mar, pelo afundamento
  da crosta e pelos mantos de gelo; a rocha muda pela topografia menos a diferença de espessura do gelo.

Precisa de: numpy, netCDF4.
"""
import argparse
import glob
import os
import struct

import numpy as np
from netCDF4 import Dataset

W, H = 1440, 720

ERAS = [('paleo_250', '*_250Ma.nc'), ('paleo_090', '*_90Ma.nc'), ('paleo_050', '*_50Ma.nc')]


def grid_var(ds):
    """A variável 2D (lat, lon) do arquivo e seus eixos."""
    lat = lon = None
    for k in ds.variables:
        kl = k.lower()
        if kl in ('lat', 'latitude', 'y') and ds.variables[k].ndim == 1:
            lat = np.asarray(ds.variables[k][:], dtype='f8')
        if kl in ('lon', 'longitude', 'x') and ds.variables[k].ndim == 1:
            lon = np.asarray(ds.variables[k][:], dtype='f8')
    best = None
    for k, v in ds.variables.items():
        if v.ndim == 2 and (best is None or v.size > ds.variables[best].size):
            best = k
    z = np.ma.filled(ds.variables[best][:].astype('f8'), np.nan)
    return best, lat, lon, z


def bin_to_quarter(lat, lon, z):
    """Média por área dos pontos que caem em cada célula de 1/4 de grau (a grade fonte é mais fina)."""
    if z.shape == (lon.size, lat.size):
        z = z.T
    LON, LAT = np.meshgrid(lon, lat)
    lonw = ((LON + 180.0) % 360.0) - 180.0
    r = np.clip(((90.0 - LAT) / 180.0 * H).astype(int), 0, H - 1)
    c = np.clip(((lonw + 180.0) / 360.0 * W).astype(int), 0, W - 1)
    # pontos exatamente em +180 repetem -180: tira a duplicata
    keep = np.isfinite(z) & ~((LON >= 180.0 - 1e-9) & (lon.min() <= -180.0 + 1e-9))
    idx = (r * W + c)[keep]
    s = np.bincount(idx, weights=z[keep], minlength=W * H)
    n = np.bincount(idx, minlength=W * H)
    out = np.full(W * H, np.nan)
    ok = n > 0
    out[ok] = s[ok] / n[ok]
    out = out.reshape(H, W)
    # células vazias (não deveria haver): vizinho da mesma linha
    if np.isnan(out).any():
        for rr in range(H):
            row = out[rr]
            bad = np.isnan(row)
            if bad.all():
                continue
            if bad.any():
                good = np.where(~bad)[0]
                row[bad] = np.interp(np.where(bad)[0], good, row[good], period=W)
    return out


def bilinear_from(lat, lon, f):
    """Interpola um campo (lat, lon) na grade de 1/4 de grau (lon periódica)."""
    if lat[0] > lat[-1]:
        lat = lat[::-1]
        f = f[::-1]
    lon = ((lon + 180.0) % 360.0) - 180.0
    o = np.argsort(lon)
    lon = lon[o]
    f = f[:, o]
    lon_ext = np.concatenate([lon[-1:] - 360.0, lon, lon[:1] + 360.0])
    f_ext = np.concatenate([f[:, -1:], f, f[:, :1]], axis=1)
    tl = 90.0 - (np.arange(H) + 0.5) * 180.0 / H
    tn = -180.0 + (np.arange(W) + 0.5) * 360.0 / W
    fi = np.interp(tl, lat, np.arange(lat.size))
    fj = np.interp(tn, lon_ext, np.arange(lon_ext.size))
    i0 = np.clip(np.floor(fi).astype(int), 0, lat.size - 2)
    j0 = np.clip(np.floor(fj).astype(int), 0, lon_ext.size - 2)
    ti = (fi - i0)[:, None]
    tj = (fj - j0)[None, :]
    a = f_ext[i0][:, j0]
    b = f_ext[i0][:, j0 + 1]
    c = f_ext[i0 + 1][:, j0]
    d = f_ext[i0 + 1][:, j0 + 1]
    return (a * (1 - tj) + b * tj) * (1 - ti) + (c * (1 - tj) + d * tj) * ti


def write(path, surface, rock):
    s = np.clip(np.round(surface), -32768, 32767).astype('<i2')
    r = np.clip(np.round(rock), -32768, 32767).astype('<i2')
    with open(path, 'wb') as f:
        f.write(b'NOAA' + struct.pack('<iii', W, H, 2))
        f.write(s.tobytes())
        f.write(r.tobytes())
    land = (s > 0) | (r > 0)
    print(f'{os.path.basename(path)}: terra {100 * land.mean():.1f}% dos pixels '
          f'(área {100 * (land * np.cos(np.radians(90 - (np.arange(H) + 0.5) * 0.25))[:, None]).sum() / (np.cos(np.radians(90 - (np.arange(H) + 0.5) * 0.25)).sum() * W):.1f}%), '
          f'superfície {s.min()}..{s.max()} m')


def read_etopo(path):
    b = open(path, 'rb').read()
    assert b[:4] == b'NOAA'
    w, h, n = struct.unpack('<iii', b[4:16])
    assert (w, h) == (W, H) and n >= 2
    a = np.frombuffer(b, dtype='<i2', count=n * w * h, offset=16).reshape(n, h, w).astype('f8')
    return a[0], a[1]


def ice6g(path):
    ds = Dataset(path)
    names = {k.lower(): k for k in ds.variables}
    print(os.path.basename(path), 'variáveis:', ', '.join(f'{k}{ds.variables[k].shape}' for k in ds.variables))
    lat = np.asarray(ds.variables[names.get('lat', 'lat')][:], dtype='f8')
    lon = np.asarray(ds.variables[names.get('lon', 'lon')][:], dtype='f8')
    topo = np.ma.filled(ds.variables[names['topo']][:].astype('f8'), np.nan)   # superfície (gelo incluído) em relação ao mar da época
    thick = np.ma.filled(ds.variables[names['stgit']][:].astype('f8'), 0.0)    # espessura do gelo (m)
    return lat, lon, np.squeeze(topo), np.squeeze(thick)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--paleo', required=True)
    ap.add_argument('--ice6g', required=True)
    ap.add_argument('--out', default=os.path.join('Assets', 'Planeta', 'Resources'))
    a = ap.parse_args()

    for name, pat in ERAS:
        files = glob.glob(os.path.join(a.paleo, pat))
        if not files:
            print('faltou', pat)
            continue
        ds = Dataset(files[0])
        var, lat, lon, z = grid_var(ds)
        print(os.path.basename(files[0]), 'variável', var, z.shape, f'{np.nanmin(z):.0f}..{np.nanmax(z):.0f} m',
              f'lat {lat.min()}..{lat.max()} ({lat.size}), lon {lon.min()}..{lon.max()} ({lon.size})')
        q = bin_to_quarter(lat, lon, z)
        write(os.path.join(a.out, name + '.bytes'), q, q)

    # era glacial: hoje + diferença do ICE-6G
    surf0, rock0 = read_etopo(os.path.join(a.out, 'noaa_etopo.bytes'))
    lat, lon, t21, h21 = ice6g(os.path.join(a.ice6g, 'I6_C.VM5a_1deg.21.nc'))
    _, _, t0, h0 = ice6g(os.path.join(a.ice6g, 'I6_C.VM5a_1deg.0.nc'))
    d_topo = bilinear_from(lat, lon, t21 - t0)
    d_ice = bilinear_from(lat, lon, h21 - h0)
    ice21 = bilinear_from(lat, lon, h21)
    surf = surf0 + d_topo
    rock = rock0 + d_topo - d_ice
    surf = np.maximum(surf, rock)
    print(f'era glacial: mudança da topografia {np.nanmin(d_topo):.0f}..{np.nanmax(d_topo):.0f} m, '
          f'gelo até {np.nanmax(ice21):.0f} m')
    write(os.path.join(a.out, 'paleo_lgm.bytes'), surf, rock)


if __name__ == '__main__':
    main()
