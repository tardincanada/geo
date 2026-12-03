"""Correntes e temperatura do ECCO V4r4 (NASA/JPL, reconstrução do oceano 1992-2017) para a
validação do modelo (Planeta.Validacao).

Baixa da PO.DAAC (OPeNDAP, só as variáveis que usa) as médias mensais na grade de 0,5 grau:
  ECCO_L4_OCEAN_VEL_05DEG_MONTHLY_V4R4      EVEL, NVEL (m/s, 50 níveis)
  ECCO_L4_TEMP_SALINITY_05DEG_MONTHLY_V4R4  THETA (°C)
reduz cada mês na hora (o arquivo bruto é apagado) e tira a climatologia de 12 meses.

Grava:
  Assets/Planeta/Resources/obs_ecco.bytes  formato "NOAA" (fetch_noaa.py), grade de 1 grau,
      linha 0 = 89,5N, coluna 0 = 179,5W, NaN = terra:
        camadas  0-11  u, corrente para o leste, média dos 400 m de cima (m/s), por mês
        camadas 12-23  v, corrente para o norte, idem
        camadas 24-35  temperatura média dos 400 m de cima (°C)
        camada  36     bacia do Atlântico (1 = Atlântico, com Caribe, Golfo do México e Mediterrâneo; 34S a 66N)
  Assets/Planeta/Resources/obs_ecco_transportes.txt  (chave TAB valor TAB descrição), média 1992-2017:
        sec.<nome>.400 / sec.<nome>.total  transporte através de seções (Sv), 0-400 m e coluna inteira
        amoc.lat   latitudes (graus) das listas abaixo, de 34S a 65N
        amoc.max   máximo da função de corrente da AMOC em cada latitude (Sv, coluna inteira)
        amoc.400   transporte do Atlântico para o norte nos 400 m de cima (Sv)
        calor.lat, calor.global, calor.atl  transporte de calor do oceano para o norte (PW), v*theta mensal

Uso:  EARTHDATA_TOKEN=... python Tools/fetch_ecco.py [--cache PASTA] [--anos 1992-2017] [--jobs 4]
O token é o "Generate Token" de urs.earthdata.nasa.gov. Precisa de: numpy, netCDF4.
Hosts: opendap.earthdata.nasa.gov e urs.earthdata.nasa.gov.
"""
import argparse
import os
import sys
import time
import urllib.parse
import urllib.request
import threading
from concurrent.futures import ThreadPoolExecutor

import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'Assets', 'Planeta', 'Resources')
OPENDAP = 'https://opendap.earthdata.nasa.gov/providers/POCLOUD/collections/{coll}/granules/{gran}.dap.nc4?dap4.ce={ce}'
COLL = {
    'vel': ('ECCO Ocean Velocity - Monthly Mean 0.5 Degree (Version 4 Release 4)',
            'OCEAN_VELOCITY_mon_mean_{y}-{m:02d}_ECCO_V4r4_latlon_0p50deg', '/EVEL;/NVEL;/Z_bnds;/latitude;/longitude'),
    'ts': ('ECCO Ocean Temperature and Salinity - Monthly Mean 0.5 Degree (Version 4 Release 4)',
           'OCEAN_TEMPERATURE_SALINITY_mon_mean_{y}-{m:02d}_ECCO_V4r4_latlon_0p50deg', '/THETA'),
}
R = 6.371e6
RHO, CP = 1029.0, 3994.0
TOP = 400.0
NC_LOCK = threading.Lock()   # a biblioteca HDF5 não aceita duas threads lendo ao mesmo tempo
AMOC_LATS = np.arange(-34, 66)
HEAT_LATS = np.arange(-70, 81)
# seções: (nome, 'n' = para o norte através de uma latitude | 'e' = para o leste através de uma longitude,
#          posição, de, até, descrição)
SECTIONS = [
    ('Florida', 'n', 27.0, -81.0, -78.0, 'Corrente da Flórida a 27N (81W-78W)'),
    ('Golfo_70W', 'e', -70.0, 33.0, 42.0, 'Corrente do Golfo depois de Hatteras, para o leste a 70W (33N-42N)'),
    ('Golfo_60W', 'e', -60.0, 35.0, 43.0, 'Corrente do Golfo a 60W (35N-43N)'),
    ('Deriva_NA', 'e', -35.0, 44.0, 54.0, 'Deriva do Atlântico Norte, para o leste a 35W (44N-54N)'),
    ('Deriva_NA_55N', 'n', 55.0, -35.0, -5.0, 'Deriva do Atlântico Norte rumo aos mares nórdicos, para o norte a 55N (35W-5W)'),
    ('Kuroshio', 'n', 27.0, 120.0, 135.0, 'Kuroshio a 27N (120E-135E)'),
    ('Kuroshio_ext', 'e', 145.0, 30.0, 40.0, 'Extensão do Kuroshio, para o leste a 145E (30N-40N)'),
    ('Indonesia', 'n', -9.0, 114.0, 135.0, 'Passagem da Indonésia a 9S (114E-135E; negativo = para o Índico)'),
    ('Drake', 'e', -65.0, -66.0, -54.0, 'Passagem de Drake, para o leste a 65W'),
    ('Agulhas', 'n', -32.0, 28.0, 34.0, 'Corrente das Agulhas a 32S (28E-34E; negativo = para o sul)'),
    ('Bering', 'n', 66.0, -172.0, -164.0, 'Estreito de Bering a 66N'),
]


def opener():
    tok = os.environ.get('EARTHDATA_TOKEN', '').strip()
    if not tok:
        sys.exit('defina EARTHDATA_TOKEN (urs.earthdata.nasa.gov > Generate Token)')
    return tok


def download(kind, y, m, path, tok):
    coll, gran, ce = COLL[kind]
    url = OPENDAP.format(coll=urllib.parse.quote(coll), gran=gran.format(y=y, m=m), ce=urllib.parse.quote(ce, safe='/;'))
    for attempt in range(6):
        try:
            req = urllib.request.Request(url, headers={'Authorization': 'Bearer ' + tok})
            tmp = path + '.part'
            with urllib.request.urlopen(req, timeout=600) as r, open(tmp, 'wb') as f:
                while True:
                    b = r.read(1 << 20)
                    if not b:
                        break
                    f.write(b)
            with open(tmp, 'rb') as f:
                if f.read(4) not in (b'\x89HDF', b'CDF\x01', b'CDF\x02'):
                    raise IOError('resposta não é netCDF')
            os.replace(tmp, path)
            return
        except Exception as e:  # rede instável: tenta de novo com espera
            print('  %s %d-%02d: %s (tentativa %d)' % (kind, y, m, e, attempt + 1), flush=True)
            time.sleep(5 * 2 ** attempt)
    raise RuntimeError('falhou %s %d-%02d' % (kind, y, m))


class Geo:
    """Geometria da grade de 0,5 grau e a bacia do Atlântico."""

    def __init__(self, ds):
        import netCDF4  # noqa
        self.lat = np.asarray(ds['latitude'][:], dtype=float)
        self.lon = np.asarray(ds['longitude'][:], dtype=float)
        zb = -np.asarray(ds['Z_bnds'][:], dtype=float)          # (50, 2) topo, base (m, positivos)
        self.dz = zb[:, 1] - zb[:, 0]
        self.ztop, self.zbot = zb[:, 0], zb[:, 1]
        self.dz400 = np.clip(np.minimum(self.zbot, TOP) - self.ztop, 0, None)
        dlat = np.deg2rad(abs(self.lat[1] - self.lat[0]))
        dlon = np.deg2rad(abs(self.lon[1] - self.lon[0]))
        self.dx = R * np.cos(np.deg2rad(self.lat)) * dlon        # largura de uma célula (m), por latitude
        self.dy = R * dlat


def atlantic_mask(wet):
    """Inunda a partir do Atlântico tropical, sem passar de 34S e 66N (Drake, Agulhas e Ártico fechados)."""
    H, W = wet.shape
    lat = -89.75 + 0.5 * np.arange(H)
    lon = -179.75 + 0.5 * np.arange(W)
    ok = wet & (lat[:, None] >= -34.0) & (lat[:, None] <= 66.0)
    # Índico ao sul da África: corta em 20E
    ok &= ~((lat[:, None] < -30.0) & (lon[None, :] > 20.0))
    m = np.zeros_like(ok)
    j0, i0 = int((0.0 + 89.75) / 0.5), int((-30.0 + 179.75) / 0.5)
    assert ok[j0, i0]
    stack = [(j0, i0)]
    m[j0, i0] = True
    while stack:
        j, i = stack.pop()
        for dj, di in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            jj, ii = j + dj, (i + di) % W
            if 0 <= jj < H and ok[jj, ii] and not m[jj, ii]:
                m[jj, ii] = True
                stack.append((jj, ii))
    return m


def reduce_month(vel_path, ts_path, geo, atl):
    import netCDF4
    with NC_LOCK:
        with netCDF4.Dataset(vel_path) as d:
            u = np.ma.filled(d['EVEL'][0].astype(float), np.nan)
            v = np.ma.filled(d['NVEL'][0].astype(float), np.nan)
        with netCDF4.Dataset(ts_path) as d:
            th = np.ma.filled(d['THETA'][0].astype(float), np.nan)
    wet = np.isfinite(v)
    u0, v0, t0 = np.nan_to_num(u), np.nan_to_num(v), np.nan_to_num(th)
    w4 = geo.dz400[:, None, None] * wet
    dz = geo.dz[:, None, None] * wet
    out = {
        'u400': (u0 * w4).sum(0), 'v400': (v0 * w4).sum(0), 't400': (t0 * w4).sum(0), 'h400': w4.sum(0),
        'uall': (u0 * dz).sum(0), 'vall': (v0 * dz).sum(0),
        'vt': (v0 * t0 * dz).sum(0),                              # m²/s·°C, coluna inteira
        # Atlântico: v integrado em longitude por nível (m²/s) e v*theta na coluna inteira
        'vz_atl': (v0 * atl[None] * geo.dx[None, :, None]).sum(2),
        'vt_atl': (v0 * t0 * atl[None] * dz * geo.dx[None, :, None]).sum((0, 2)),
    }
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', default=os.path.join(ROOT, 'Tools', 'noaa_cache', 'ecco'))
    ap.add_argument('--anos', default='1992-2017')
    ap.add_argument('--jobs', type=int, default=4)
    a = ap.parse_args()
    y0, y1 = map(int, a.anos.split('-'))
    tok = opener()
    os.makedirs(a.cache, exist_ok=True)
    months = [(y, m) for y in range(y0, y1 + 1) for m in range(1, 13)]

    # geometria (um arquivo de velocidade)
    import netCDF4
    gpath = os.path.join(a.cache, 'geo_vel.nc4')
    if not os.path.exists(gpath):
        download('vel', y0, 1, gpath, tok)
    with netCDF4.Dataset(gpath) as d:
        geo = Geo(d)
        wet3 = np.isfinite(np.ma.filled(d['NVEL'][0].astype(float), np.nan))
    atl = atlantic_mask(wet3[0])

    # psi da AMOC precisa de v por nível no Atlântico; acumula só a integral zonal por nível
    def red_path(y, m):
        return os.path.join(a.cache, 'red_%d-%02d.npz' % (y, m))

    def work(ym):
        y, m = ym
        rp = red_path(y, m)
        if os.path.exists(rp):
            return
        vp = os.path.join(a.cache, 'vel_%d-%02d.nc4' % (y, m))
        tp = os.path.join(a.cache, 'ts_%d-%02d.nc4' % (y, m))
        if not os.path.exists(vp):
            download('vel', y, m, vp, tok)
        if not os.path.exists(tp):
            download('ts', y, m, tp, tok)
        out = reduce_month(vp, tp, geo, atl)
        np.savez_compressed(rp + '.tmp.npz', **{k: np.asarray(x, dtype=np.float32) for k, x in out.items()})
        os.replace(rp + '.tmp.npz', rp)
        os.remove(vp)
        os.remove(tp)
        print('ok %d-%02d' % (y, m), flush=True)

    t0 = time.time()
    with ThreadPoolExecutor(a.jobs) as ex:
        for _ in ex.map(work, [ym for ym in months if not os.path.exists(red_path(*ym))]):
            pass
    print('meses prontos em %.0f s' % (time.time() - t0))

    # climatologia
    keys = ['u400', 'v400', 't400', 'h400', 'uall', 'vall', 'vt', 'vz_atl', 'vt_atl']
    clim = {k: [None] * 12 for k in keys}
    cnt = [0] * 12
    for (y, m) in months:
        z = np.load(red_path(y, m))
        for k in keys:
            x = z[k].astype(np.float64)
            clim[k][m - 1] = x if clim[k][m - 1] is None else clim[k][m - 1] + x
        cnt[m - 1] += 1
    for k in keys:
        clim[k] = np.stack([clim[k][i] / cnt[i] for i in range(12)])
    ann = {k: clim[k].mean(0) for k in keys}

    # 1) mapas de 1 grau (mês a mês)
    wet0 = wet3[0]
    h = clim['h400']
    with np.errstate(invalid='ignore', divide='ignore'):
        um = np.where(h > 0, clim['u400'] / h, np.nan)
        vm = np.where(h > 0, clim['v400'] / h, np.nan)
        tm = np.where(h > 0, clim['t400'] / h, np.nan)

    def to1(x):  # (..., 360, 720) sul->norte -> (..., 180, 360) norte->sul, média das células de mar
        s = x.reshape(x.shape[:-2] + (180, 2, 360, 2))
        with np.errstate(invalid='ignore'):
            r = np.nanmean(np.nanmean(s, axis=-1), axis=-2)
        return r[..., ::-1, :]
    import warnings
    warnings.simplefilter('ignore', RuntimeWarning)
    atl1 = to1(np.where(wet0, atl.astype(float), np.nan))
    atl1 = np.where(np.isnan(atl1), np.nan, (atl1 >= 0.5).astype(float))
    layers = np.concatenate([to1(um), to1(vm), to1(tm), atl1[None]], 0).astype('<f4')
    path = os.path.join(OUT, 'obs_ecco.bytes')
    with open(path, 'wb') as f:
        f.write(b'NOAA')
        f.write(np.array([360, 180, layers.shape[0]], '<i4').tobytes())
        f.write(layers.tobytes())
    print('gravado %s  %.1f MB' % (path, os.path.getsize(path) / 1e6))

    # 2) transportes
    lines = []

    def idx_lat(x):
        return int(round((x + 89.75) / 0.5))

    def idx_lon(x):
        return int(round((x + 179.75) / 0.5)) % 720

    def section(kind, pos, a0, a1, fld):
        if kind == 'n':
            j = idx_lat(pos)
            i = np.arange(idx_lon(a0), idx_lon(a1) + 1)
            return (fld[1][j, i] * geo.dx[j]).sum() / 1e6
        i = idx_lon(pos)
        j = np.arange(idx_lat(a0), idx_lat(a1) + 1)
        return (fld[0][j, i] * geo.dy).sum() / 1e6
    for name, kind, pos, a0, a1, desc in SECTIONS:
        t400 = section(kind, pos, a0, a1, (ann['u400'], ann['v400']))
        tall = section(kind, pos, a0, a1, (ann['uall'], ann['vall']))
        lines.append('sec.%s.400\t%.2f\t%s, 0-400 m' % (name, t400, desc))
        lines.append('sec.%s.total\t%.2f\t%s, coluna inteira' % (name, tall, desc))
        print('%-14s 0-400 m %7.1f Sv   total %7.1f Sv' % (name, t400, tall))
    # AMOC: psi(z) = soma de cima até z de v dx dz no Atlântico
    vz = ann['vz_atl']                                            # (50, 360) sul->norte
    psi = np.cumsum(vz * geo.dz[:, None], axis=0) / 1e6          # Sv, base de cada nível
    amax, a400 = [], []
    k400 = int(np.argmin(abs(geo.zbot - TOP)))
    v400a = (ann['v400'] * atl * geo.dx[:, None]).sum(1) / 1e6
    for la in AMOC_LATS:
        j = idx_lat(la + 0.25)
        amax.append(max(psi[:, j].max(), 0.0))
        a400.append(v400a[j])
    lines.append('amoc.lat\t%s\tlatitudes (graus)' % ','.join('%d' % x for x in AMOC_LATS))
    lines.append('amoc.max\t%s\tmáximo da função de corrente do Atlântico (Sv)' % ','.join('%.2f' % x for x in amax))
    lines.append('amoc.400\t%s\ttransporte do Atlântico para o norte nos 400 m de cima (Sv)' % ','.join('%.2f' % x for x in a400))
    print('AMOC 26,5N: max %.1f Sv, 0-400 m %.1f Sv (base do nível %d = %.0f m)' % (amax[list(AMOC_LATS).index(26)], a400[list(AMOC_LATS).index(26)], k400, geo.zbot[k400]))
    # calor: rho cp v theta, integrado. A grade de 0,5 grau é interpolada e não fecha a massa (alguns Sv
    # atravessam cada latitude); tira-se essa vazão líquida levando a temperatura média da seção
    # (theta - theta médio), com theta médio de um mês só (janeiro de 2005; muda pouco).
    tpath = os.path.join(a.cache, 'geo_ts_2005-01.nc4')
    if not os.path.exists(tpath):
        download('ts', 2005, 1, tpath, tok)
    with netCDF4.Dataset(tpath) as d:
        th = np.ma.filled(d['THETA'][0].astype(float), np.nan)
    wv = np.isfinite(th)
    area = geo.dz[:, None, None] * geo.dx[None, :, None] * wv
    thz = np.nan_to_num(th)
    tbar_g = (thz * area).sum((0, 2)) / np.maximum(area.sum((0, 2)), 1)
    aa = area * atl[None]
    tbar_a = (thz * aa).sum((0, 2)) / np.maximum(aa.sum((0, 2)), 1)
    net_g = (ann['vall'] * geo.dx[:, None]).sum(1)                       # m³/s
    net_a = (ann['vz_atl'] * geo.dz[:, None]).sum(0)
    vtg = ((ann['vt'] * geo.dx[:, None]).sum(1) - net_g * tbar_g) * RHO * CP / 1e15
    vta = (ann['vt_atl'] - net_a * tbar_a) * RHO * CP / 1e15
    for la in (-40, -30, 0, 26, 45):
        j = idx_lat(la + 0.25)
        print('massa líquida a %d: global %.1f Sv, Atlântico %.1f Sv' % (la, net_g[j] / 1e6, net_a[j] / 1e6))
    hg, ha = [], []
    for la in HEAT_LATS:
        j = idx_lat(la + 0.25)
        hg.append(vtg[j])
        ha.append(vta[j] if -34 <= la <= 65 else float('nan'))
    lines.append('calor.lat\t%s\tlatitudes (graus)' % ','.join('%d' % x for x in HEAT_LATS))
    lines.append('calor.global\t%s\ttransporte de calor do oceano para o norte, todos os oceanos (PW)' % ','.join('%.3f' % x for x in hg))
    lines.append('calor.atl\t%s\ttransporte de calor do Atlântico para o norte (PW; NaN fora de 34S-65N)' % ','.join('%.3f' % x for x in ha))
    print('calor 25N: global %.2f PW, Atlântico %.2f PW' % (hg[list(HEAT_LATS).index(25)], ha[list(HEAT_LATS).index(25)]))
    head = ['# ECCO V4r4 (NASA/JPL PO.DAAC), média de %d-%d, gerado por Tools/fetch_ecco.py' % (y0, y1),
            '# transportes com a média mensal das velocidades (sem o transporte de redemoinhos de GM e sem a variação dentro do mês)',
            '# calor: com a vazão líquida de cada latitude (erro da interpolação, alguns Sv) levada à temperatura média da seção']
    tpath = os.path.join(OUT, 'obs_ecco_transportes.txt')
    with open(tpath, 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(head + lines) + '\n')
    print('gravado', tpath)


if __name__ == '__main__':
    main()
