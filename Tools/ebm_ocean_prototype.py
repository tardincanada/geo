import sys, numpy as np
bed = np.load(sys.argv[1]); ice = np.load(sys.argv[2])
obl = 23.44
oz = np.load(sys.argv[7]); KU = float(sys.argv[8])
U2 = oz['u'][0::2, 0::2]*KU; V2 = oz['v'][0::2, 0::2]*KU
# downsample 1deg -> 2deg
bed = bed.reshape(90, 2, 180, 2).mean((1, 3)); ice = ice.reshape(90, 2, 180, 2).mean((1, 3))
H, W = bed.shape
lat = np.radians(89 - 2*np.arange(H))[:, None] * np.ones((1, W))
ocean = bed < 0
sheet = ice > 100
S0 = 1361.; A = float(sys.argv[5]); B = 2.09; D = float(sys.argv[6])
C = np.where(ocean, 4.0e6*60, 1.0e7)   # J m-2 K-1
dphi = np.radians(2.); dlam = np.radians(2.)
cosc = np.cos(lat[:, 0]); cosf = np.cos(np.radians(90 - 2*np.arange(H+1)))  # faces
cosf = np.clip(cosf, 0, None)
YEAR = 365.2422*86400; DAY = 86400.
e = 0.0167; varpi = np.radians(282.9); t_peri = 3.0
def sun(day):
    M = 2*np.pi*(day - t_peri)/365.2422
    nu = M + 2*e*np.sin(M) + 1.25*e*e*np.sin(2*M)
    lam = nu + varpi
    dec = np.arcsin(np.sin(np.radians(obl))*np.sin(lam))
    r = (1 - e*e)/(1 + e*np.cos(nu))
    return dec, r
def insol(day):
    dec, r = sun(day)
    x = np.clip(-np.tan(lat)*np.tan(dec), -1, 1); h0 = np.arccos(x)
    return S0/np.pi/r**2*(h0*np.sin(lat)*np.sin(dec) + np.cos(lat)*np.cos(dec)*np.sin(h0))
def albedo(T, lat):
    p2 = 0.5*(3*np.sin(lat)**2 - 1)
    base = np.where(ocean, 0.29, 0.30) + 0.07*p2
    snow = np.clip((0 - T)/10, 0, 1)          # 0 at 0C, 1 at -10C
    froz = np.where(ocean, np.clip((-1.8 - T)/4, 0, 1), snow)
    a = base + froz*(0.62 - base)
    return np.where(sheet, np.maximum(a, 0.62), a)
T = 28 - 45*np.sin(lat)**2
nsub = 24; dt = DAY/nsub
lapse = 0.0065*(np.clip(bed, 0, None) + ice)
acc = np.zeros((H, W)); n = 0; mon = []
years = int(sys.argv[4]) if len(sys.argv) > 4 else 12
for d in range(int(365*years)):
    for s in range(nsub):
        day = d % 365 + s/nsub
        Q = insol(day)
        Ts = T - lapse  # surface temp for albedo
        Cc = np.where(ocean & (T < -1.8), 1.0e7, C)
        net = Q*(1 - albedo(Ts, lat)) - (A + B*T)
        # meridional diffusion (fluxes through faces)
        gradN = np.zeros((H+1, W)); gradN[1:-1] = (T[:-1] - T[1:])/dphi
        flux = D*cosf[:, None]*gradN
        merid = -(flux[1:] - flux[:-1])/dphi/cosc[:, None]
        zon_k = np.minimum(D*dt/(Cc*(cosc[:, None]*dlam)**2), 0.12)
        zon = (np.roll(T, 1, 1) + np.roll(T, -1, 1) - 2*T)*zon_k
        Te = np.roll(T, -1, 1); Tw = np.roll(T, 1, 1)
        Tn = np.vstack([T[:1], T[:-1]]); Ts_ = np.vstack([T[1:], T[-1:]])
        oe = np.roll(ocean, -1, 1); ow = np.roll(ocean, 1, 1)
        on = np.vstack([ocean[:1], ocean[:-1]]); os_ = np.vstack([ocean[1:], ocean[-1:]])
        Te = np.where(oe, Te, T); Tw = np.where(ow, Tw, T); Tn = np.where(on, Tn, T); Ts_ = np.where(os_, Ts_, T)
        dx = 6.371e6*np.cos(lat)*dlam; dyy = 6.371e6*dphi
        adv = -(np.where(U2 > 0, U2*(T - Tw), U2*(Te - T))/dx + np.where(V2 > 0, V2*(T - Ts_), V2*(Tn - T))/dyy)
        adv = np.where(ocean & (T > -1.8), adv, 0)
        T = T + dt*(net + merid)/Cc + zon + dt*adv
    if d >= 365*(years-1):
        acc += T - lapse; n += 1
        if d % 365 in (15, 196): mon.append(T - lapse)
am = acc/n
w = np.cos(lat)
print('global mean %.1f C' % ((am*w).sum()/w.sum()))
for i in range(0, H, 10): print('lat %+3d  annual %6.1f  jan %6.1f  jul %6.1f' % (89-2*i, am[i].mean(), mon[0][i].mean(), mon[1][i].mean()))
np.save('am.npy', am)

def at(la, lo): return am[int((89-la)/2), int((lo+179)/2)]
print('Europa W (50N,0E) %.1f  Labrador (54N,60W) %.1f  Noruega (64N,10E) %.1f  Sibéria (64N,100E) %.1f' % (at(50,0), at(54,-60), at(64,10), at(64,100)))
