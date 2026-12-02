"""
Protótipo em numpy do núcleo dinâmico da atmosfera (mesmo esquema do compute shader
Assets/Planeta/Resources/AtmosphereDynamics.compute), para achar erros de sinal sem a placa.

Malha de cubo esférico equiangular (igual a CubeGrid.cs), grade B, sigma com 8 camadas,
Runge-Kutta de 3 estágios, forçamento de Held-Suarez.

Uso: python atmos_prototype.py [N=24] [dias=200] [omega_sinal=1]
"""
import sys, time
import numpy as np

N = int(sys.argv[1]) if len(sys.argv) > 1 else 24
DAYS = float(sys.argv[2]) if len(sys.argv) > 2 else 200
OSIGN = float(sys.argv[3]) if len(sys.argv) > 3 else 1.0

R = 6.371e6; OMEGA = 7.292e-5 * OSIGN; GRAV = 9.81; RD = 287.04; CP = 1004.6; P0 = 1e5; KAP = RD / CP
SI = np.array([0, 0.05, 0.14, 0.26, 0.42, 0.60, 0.77, 0.90, 1.0]); K = 8
SM = 0.5 * (SI[1:] + SI[:-1]); DS = SI[1:] - SI[:-1]
DT = 240.0 * 48 / N
VISC = 1e5 * (48 / N) ** 2 ; DIFFT = 5e4 * (48 / N) ** 2; DIFFPS = 5e4 * (48 / N) ** 2; TREF = 260.0

# ---------- malha ----------
FC = np.array([[1, 0, 0], [0, 1, 0], [-1, 0, 0], [0, -1, 0], [0, 0, 1], [0, 0, -1]], float)
FU = np.array([[0, 1, 0], [-1, 0, 0], [0, -1, 0], [1, 0, 0], [0, 1, 0], [0, 1, 0]], float)
FV = np.array([[0, 0, 1], [0, 0, 1], [0, 0, 1], [0, 0, 1], [-1, 0, 0], [1, 0, 0]], float)

def fp(f, a, b):
    p = FC[f] + np.tan(a) * FU[f] + np.tan(b) * FV[f]
    return p / np.linalg.norm(p)

verts = []; vmap = {}; vat = np.zeros((6, N + 1, N + 1), int)
for f in range(6):
    for j in range(N + 1):
        for i in range(N + 1):
            p = fp(f, -np.pi / 4 + i * np.pi / 2 / N, -np.pi / 4 + j * np.pi / 2 / N)
            key = tuple(np.round(p * 1e7).astype(np.int64))
            if key not in vmap:
                vmap[key] = len(verts); verts.append(p)
            vat[f, i, j] = vmap[key]
VP = np.array(verts); NV = len(VP); NC = 6 * N * N
CP_ = np.zeros((NC, 3)); CV = np.zeros((NC, 4), int)
for f in range(6):
    for j in range(N):
        for i in range(N):
            c = (f * N + j) * N + i
            CP_[c] = fp(f, -np.pi / 4 + (i + .5) * np.pi / 2 / N, -np.pi / 4 + (j + .5) * np.pi / 2 / N)
            CV[c] = [vat[f, i, j], vat[f, i + 1, j], vat[f, i + 1, j + 1], vat[f, i, j + 1]]

def tri(a, b, c):
    triple = np.einsum('ij,ij->i', a, np.cross(b, c))
    den = 1 + np.einsum('ij,ij->i', a, b) + np.einsum('ij,ij->i', b, c) + np.einsum('ij,ij->i', c, a)
    return np.abs(2 * np.arctan2(triple, den))
AREA = tri(VP[CV[:, 0]], VP[CV[:, 1]], VP[CV[:, 2]]) + tri(VP[CV[:, 0]], VP[CV[:, 2]], VP[CV[:, 3]])

def arc(a, b):
    return np.arctan2(np.linalg.norm(np.cross(a, b), axis=-1), np.einsum('...i,...i->...', a, b))

NB = np.zeros((NC, 4), int); owner = {}
for c in range(NC):
    for e in range(4):
        va, vb = CV[c, e], CV[c, (e + 1) % 4]
        key = (min(va, vb), max(va, vb))
        if key in owner:
            o = owner[key]; NB[c, e] = o // 4; NB[o // 4, o % 4] = c
        else:
            owner[key] = 4 * c + e
EL = np.zeros((NC, 4)); ED = np.zeros((NC, 4)); EN = np.zeros((NC, 4, 3)); ET = np.zeros((NC, 4, 3))
for e in range(4):
    a = VP[CV[:, e]]; b = VP[CV[:, (e + 1) % 4]]
    EL[:, e] = arc(a, b); ED[:, e] = arc(CP_, CP_[NB[:, e]])
    m = a + b; m /= np.linalg.norm(m, axis=1)[:, None]
    n = np.cross(a, b); n -= np.einsum('ij,ij->i', n, m)[:, None] * m; n /= np.linalg.norm(n, axis=1)[:, None]
    sgn = np.sign(np.einsum('ij,ij->i', n, m - CP_)); n *= sgn[:, None]
    EN[:, e] = n
    t = np.cross(m, n); ET[:, e] = t / np.linalg.norm(t, axis=1)[:, None]

VC = -np.ones((NV, 4), int); VN = -np.ones((NV, 4), int); nc = np.zeros(NV, int); nn = np.zeros(NV, int)
for c in range(NC):
    for e in range(4):
        v = CV[c, e]
        if nc[v] < 4: VC[v, nc[v]] = c; nc[v] += 1
        w = CV[c, (e + 1) % 4]
        for (x, y) in ((v, w), (w, v)):
            if y not in VN[x, :nn[x]] and nn[x] < 4: VN[x, nn[x]] = y; nn[x] += 1

def basis(p):
    h = np.hypot(p[..., 0], p[..., 1])
    hs_ = np.where(h < 1e-9, 1.0, h)
    ex = np.stack([np.where(h < 1e-9, 0.0, -p[..., 1] / hs_), np.where(h < 1e-9, 1.0, p[..., 0] / hs_), np.zeros_like(h)], -1)
    nx = np.cross(p, ex)
    return ex, nx

GW = np.zeros((NV, 4, 3))
ex, nx = basis(VP)
for v in range(NV):
    p = VP[v]; dx = []; dy = []
    m = nc[v]
    for k in range(m):
        c = VC[v, k]; d = CP_[c] @ p; q = CP_[c] / d - p
        dx.append(q @ ex[v]); dy.append(q @ nx[v])
    dx = np.array(dx); dy = np.array(dy)
    A = np.stack([np.ones(m), dx, dy], 1)
    inv = np.linalg.inv(A.T @ A)
    for k in range(m):
        row = inv @ np.array([1, dx[k], dy[k]])
        GW[v, k] = row[1] * ex[v] + row[2] * nx[v]
GW /= R
VNd = np.where(VN >= 0, arc(VP[:, None, :], VP[np.maximum(VN, 0)]), 1.0)
LAPW = np.where(VN >= 0, 4.0 / nn[:, None] / (VNd * R) ** 2, 0.0)
DW = EL / (ED * AREA[:, None] * R * R)
LM = EL * R; AM = AREA * R * R
COR = 2 * OMEGA * VP[:, 2]
VCm = np.maximum(VC, 0); VCw = (VC >= 0).astype(float); VCn = VCw.sum(1)
VNm = np.maximum(VN, 0)
PHIS = np.zeros(NC)  # sem relevo no protótipo
print(f"malha N={N}: {NC} células, {NV} vértices, dt {DT:.0f} s")

# ---------- dinâmica ----------
def tend(ps, PT, V):
    th = PT / ps[None, :]                       # K x NC
    va = V[:, CV]                               # K x NC x 4 x 3
    vb = V[:, np.roll(CV, -1, axis=1)]
    ve = 0.5 * (va + vb)
    vn = np.einsum('kcej,cej->kce', ve, EN)
    psn = ps[NB]                                # NC x 4
    F = 0.5 * (ps[:, None] + psn)[None] * vn * LM[None]
    thn = th[:, NB]
    D = F.sum(2) / AM
    DTh = (F * 0.5 * (th[:, :, None] + thn)).sum(2) / AM
    zeta = (np.einsum('kcej,cej->kce', ve, ET) * LM[None]).sum(2) / AM
    ke = (va ** 2).sum((2, 3)) * 0.125
    lapth = (DW[None] * (thn - th[:, :, None])).sum(2)
    dps = -(DS[:, None] * D).sum(0)
    W = np.zeros((K + 1, NC))
    for k in range(K):
        W[k + 1] = W[k] - DS[k] * (dps + D[k])
    W[K] = 0
    dPT = np.zeros_like(PT)
    for k in range(K):
        thTop = 0.5 * (th[k - 1] + th[k]) if k > 0 else 0
        thBot = 0.5 * (th[k] + th[k + 1]) if k < K - 1 else 0
        dPT[k] = -DTh[k] - (W[k + 1] * thBot - W[k] * thTop) / DS[k] + ps * DIFFT * lapth[k]
    red = np.exp(PHIS / (RD * TREF))
    lapred = (DW * (psn * red[NB] - (ps * red)[:, None])).sum(1)
    dps_out = dps + DIFFPS * lapred / red
    T = th * (SM[:, None] * ps[None] / P0) ** KAP
    phi = np.zeros((K, NC))
    phi[K - 1] = PHIS + RD * T[K - 1] * np.log(1 / SM[K - 1])
    for k in range(K - 2, -1, -1):
        phi[k] = phi[k + 1] + RD * 0.5 * (T[k] + T[k + 1]) * np.log(SM[k + 1] / SM[k])
    sd = W / ps[None]
    # vértices
    gln = np.einsum('vjx,vj->vx', GW, np.log(ps)[VCm] * VCw)
    sdv = (sd[:, VCm] * VCw[None]).sum(2) / VCn[None]           # (K+1) x NV
    gphi = np.einsum('vjx,kvj->kvx', GW, phi[:, VCm] * VCw[None])
    gke = np.einsum('vjx,kvj->kvx', GW, ke[:, VCm] * VCw[None])
    Tv = (T[:, VCm] * VCw[None]).sum(2) / VCn[None]
    zv = (zeta[:, VCm] * VCw[None]).sum(2) / VCn[None]
    acc = -gphi - RD * Tv[..., None] * gln[None] - gke - (zv + COR[None])[..., None] * np.cross(VP[None], V)
    vert = np.zeros_like(V)
    vert[1:] += sdv[1:K, :, None] * (V[1:] - V[:-1])
    vert[:-1] += sdv[1:K, :, None] * (V[1:] - V[:-1])
    acc -= vert / (2 * DS[:, None, None])
    lap = (LAPW[None, :, :, None] * (V[:, VNm] - V[:, :, None])).sum(2)
    acc += VISC * lap
    acc -= np.einsum('kvx,vx->kv', acc, VP)[..., None] * VP[None]
    return dps_out, dPT, acc

def proj(V):
    return V - np.einsum('kvx,vx->kv', V, VP)[..., None] * VP[None]

# Held-Suarez
s = CP_[:, 2]; c2 = 1 - s * s
ka, ks, kf = 1 / 40 / 86400, 1 / 4 / 86400, 1 / 86400
def hs(ps, PT, V):
    pr = SM[:, None] * ps[None] / P0; exn = pr ** KAP
    T = PT / ps[None] * exn
    teq = np.maximum(200, (315 - 60 * s * s - 10 * np.log(pr) * c2) * exn)
    kt = ka + (ks - ka) * np.maximum(0, (SM[:, None] - 0.7) / 0.3) * c2 * c2
    T += (teq - T) * (1 - np.exp(-kt * DT))
    PT = ps[None] * T / exn
    kv = kf * np.maximum(0, (SM - 0.7) / 0.3)
    V = V * np.exp(-kv * DT)[:, None, None]
    return PT, V

rng = np.random.default_rng(1)
ps = np.full(NC, P0)
pr = SM[:, None] * ps[None] / P0; exn = pr ** KAP
teq = np.maximum(200, (315 - 60 * s * s - 10 * np.log(pr) * c2) * exn)
teq[-1] += 0.1 * (rng.random(NC) - 0.5)
PT = ps[None] * teq / exn
V = np.zeros((K, NV, 3))
mass0 = (ps * AM).sum()

vlat = np.degrees(np.arcsin(VP[:, 2])); exv, nxv = basis(VP)
bands = np.arange(-90, 91, 10)
acc_u = np.zeros((K, len(bands) - 1)); acc_v = np.zeros(len(bands) - 1); nacc = 0
steps = int(DAYS * 86400 / DT); t0 = time.time()
for n in range(steps):
    d1 = tend(ps, PT, V)
    psA = ps + DT / 3 * d1[0]; PTA = PT + DT / 3 * d1[1]; VA = proj(V + DT / 3 * d1[2])
    d2 = tend(psA, PTA, VA)
    psB = ps + DT / 2 * d2[0]; PTB = PT + DT / 2 * d2[1]; VB = proj(V + DT / 2 * d2[2])
    d3 = tend(psB, PTB, VB)
    ps = ps + DT * d3[0]; PT = PT + DT * d3[1]; V = proj(V + DT * d3[2])
    PT, V = hs(ps, PT, V)
    day = (n + 1) * DT / 86400
    if not np.isfinite(V).all():
        print(f"EXPLODIU no dia {day:.1f}"); sys.exit(1)
    if (n + 1) % int(86400 / DT * 10) == 0:
        sp = np.linalg.norm(V, axis=2)
        print(f"dia {day:5.0f}: vento máx {sp.max():5.1f} m/s, ps {ps.min()/100:6.1f}..{ps.max()/100:6.1f} hPa, massa {((ps*AM).sum()/mass0-1)*100:+.4f}%, {time.time()-t0:.0f} s", flush=True)
    if day > DAYS / 2 and (n + 1) % int(86400 / DT) == 0:
        u = np.einsum('kvx,vx->kv', V, exv); vv = np.einsum('vx,vx->v', V[-1], nxv)
        for b in range(len(bands) - 1):
            m = (vlat >= bands[b]) & (vlat < bands[b + 1])
            acc_u[:, b] += u[:, m].mean(1); acc_v[b] += vv[m].mean()
        nacc += 1
acc_u /= max(nacc, 1); acc_v /= max(nacc, 1)
print("\nmédia zonal na segunda metade (u leste, m/s); colunas = camadas de cima (sigma 0,025) ao chão (0,95); v norte no chão")
print("  lat  " + " ".join(f"{x:6.3f}" for x in SM) + "   v_chão")
for b in range(len(bands) - 1):
    print(f"{(bands[b]+bands[b+1])/2:+5.0f}  " + " ".join(f"{acc_u[k,b]:6.1f}" for k in range(K)) + f"  {acc_v[b]:6.2f}")
