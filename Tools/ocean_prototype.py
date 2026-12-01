# Protótipo: oceano de gravidade reduzida (1,5 camada) em grade B de 1°, vento prescrito.
import sys, numpy as np
bed = np.load(sys.argv[1]); ice = np.load(sys.argv[2]); years = float(sys.argv[3])
H, W = bed.shape
R = 6.371e6; d = np.radians(1.0); Om = 7.292e-5
latc = 89.5 - np.arange(H)                 # centros
latv = 89.0 - np.arange(H)                 # pontos de velocidade (canto SE da célula)
ocean = (bed < 0) & (ice < 100) & (np.abs(latc)[:, None] < 80)
oc = ocean.astype(float)
# vel point (r,c) wet se as 4 células (r,c),(r,c+1),(r+1,c),(r+1,c+1) são oceano
def sh(a, dr, dc):  # a[r+dr, c+dc] com wrap em c e borda seca em r
    b = np.roll(a, -dc, axis=1)
    if dr == 0: return b
    out = np.zeros_like(b); out[:-dr] = b[dr:] if dr > 0 else None
    return out
wet = (oc * sh(oc, 0, 1) * sh(oc, 1, 0) * sh(oc, 1, 1)) > 0
wv = wet.astype(float)
gp = 0.02; H0 = 400.; TAUH = 5 * 365 * 86400.; rho = 1025.; rdrag = 1 / (2 * 365 * 86400.)
cosv = np.cos(np.radians(latv))[:, None]; cosc = np.cos(np.radians(latc))[:, None]
cosn = np.cos(np.radians(latc + 0.5))[:, None]; coss = np.cos(np.radians(latc - 0.5))[:, None]
f = 2 * Om * np.sin(np.radians(latv))[:, None] * np.ones((1, W))
A = 4e4 * cosv**2
dxv = R * cosv * d; dy = R * d
dt = 3600.
RES = sys.argv[4]
def loadnoaa(name):
    b = open(RES + '/noaa_' + name + '.bytes', 'rb').read()
    assert b[:4] == b'NOAA'
    w, hh, n = np.frombuffer(b[4:16], '<i4')
    return np.frombuffer(b[16:], '<f4').reshape(n, hh, w).astype(np.float64)
TXc = np.nan_to_num(loadnoaa('taux')); TYc = np.nan_to_num(loadnoaa('tauy'))
def corners(a):  # média das 4 células em volta do ponto de velocidade
    return 0.25 * (a + np.roll(a, -1, 2) + np.concatenate([a[:, 1:], a[:, -1:]], 1) + np.roll(np.concatenate([a[:, 1:], a[:, -1:]], 1), -1, 2))
TXv = corners(TXc); TYv = corners(TYc)
def wind(day):
    m = (day - 15.2) / 30.44; m0 = int(np.floor(m)) % 12; t = m - np.floor(m); m1 = (m0 + 1) % 12
    return (1 - t) * TXv[m0] + t * TXv[m1], (1 - t) * TYv[m0] + t * TYv[m1]
def wind_analytic(day):
    s = np.sin(2 * np.pi * (day - 105) / 365.)      # máximo em meados de julho
    phi = latv - 5 * s                               # cinturões migram com o sol
    a = np.abs(phi)
    tx = (-0.07 * np.exp(-((a - 12) / 12)**2) + np.where(phi > 0, 0.10, 0.17) * np.exp(-((a - 47) / 11)**2)
          - 0.03 * np.exp(-((a - 72) / 8)**2))
    ty = -0.02 * np.sign(phi) * np.exp(-((a - 15) / 10)**2)
    return tx[:, None] * np.ones((1, W)), ty[:, None] * np.ones((1, W))
h = np.zeros((H, W)); u = np.zeros((H, W)); v = np.zeros((H, W))
def lap(q):
    qe = np.roll(q, -1, 1); qw = np.roll(q, 1, 1)
    qn = np.vstack([q[:1], q[:-1]]); qs = np.vstack([q[1:], q[-1:]])
    return (qe + qw - 2 * q) / dxv**2 + (qn + qs - 2 * q) / dy**2
steps = int(years * 365 * 24)
for n in range(steps):
    day = (n * dt / 86400.) % 365
    # continuidade (centro da célula): velocidades dos 4 cantos
    uNE = sh(u, -1, 0) if False else np.vstack([np.zeros((1, W)), u[:-1]])          # canto (r-1,c)
    vNE = np.vstack([np.zeros((1, W)), v[:-1]])
    uNW = np.roll(uNE, 1, 1); vNW = np.roll(vNE, 1, 1)
    uSE = u; vSE = v; uSW = np.roll(u, 1, 1); vSW = np.roll(v, 1, 1)
    fe = 0.5 * (uNE + uSE) * dy; fw = 0.5 * (uNW + uSW) * dy
    fn = 0.5 * (vNE + vNW) * R * cosn * d; fs = 0.5 * (vSE + vSW) * R * coss * d
    area = R * R * cosc * d * d
    h = (h - dt * H0 * (fe - fw + fn - fs) / area - dt * h / TAUH) * oc
    # gradientes de pressão no ponto de velocidade
    h00 = h; h01 = np.roll(h, -1, 1); h10 = sh(h, 1, 0); h11 = sh(h, 1, 1)
    dhdx = 0.5 * ((h01 + h11) - (h00 + h10)) / dxv
    dhdy = 0.5 * ((h00 + h01) - (h10 + h11)) / dy
    tx, ty = wind(day)
    Fu = -gp * dhdx + tx / (rho * H0) - rdrag * u + A * lap(u)
    Fv = -gp * dhdy + ty / (rho * H0) - rdrag * v + A * lap(v)
    # Coriolis Crank-Nicolson (estável junto com o esquema avançado-atrasado)
    a = 0.5 * f * dt; den = 1 + a * a
    ru = u + a * v + dt * Fu; rv = v - a * u + dt * Fv
    u = (ru + a * rv) / den * wv
    v = (rv - a * ru) / den * wv
    if not np.isfinite(h).all(): print('blow', n); break
    if n % (24 * 180) == 0:
        k = np.unravel_index(np.abs(u).argmax(), u.shape); print("dia", n // 24, "h %.1f %.1f" % (h.min(), h.max()), "umax %.3g" % np.abs(u).max(), "em lat", latv[k[0]], "lon", -179 + k[1])
np.savez(sys.argv[5], h=h, u=u, v=v, wet=wet, ocean=ocean)
# transporte da corrente do Golfo aprox: max |u| entre 30-45N, 80W-50W
r0, r1 = int(89 - 45), int(89 - 30); c0, c1 = 180 - 80, 180 - 50
print('Golfo vmax %.2f m/s' % np.hypot(u, v)[r0:r1, c0:c1].max())
