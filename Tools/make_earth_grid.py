import sys, numpy as np
from PIL import Image
src, out = sys.argv[1], sys.argv[2]
d = np.load(src, allow_pickle=False)
c = d['litho1_mesh_coords']; dep = d['litho1_all_data'][:, 0, :]
lat = np.radians(c[:, 0]); lon = np.radians(c[:, 2])
xyz = np.stack([np.cos(lat)*np.cos(lon), np.cos(lat)*np.sin(lon), np.sin(lat)], 1)
water = dep[15] - dep[16]; ice = dep[17] - dep[18]
print('water>0 frac', (water > 1).mean(), 'ice>0 frac', (ice > 1).mean())
W, H = 360, 180
la = np.radians(89.5 - np.arange(H)); lo = np.radians(-179.5 + np.arange(W))
LO, LA = np.meshgrid(lo, la)
q = np.stack([np.cos(LA)*np.cos(LO), np.cos(LA)*np.sin(LO), np.sin(LA)], -1).reshape(-1, 3)
X = xyz.astype(np.float32).T; idx = np.zeros((len(q),3),int); dist = np.zeros((len(q),3))
for i in range(0, len(q), 600):
    dots = q[i:i+600].astype(np.float32) @ X
    ii = np.argpartition(-dots, 3, axis=1)[:, :3]
    idx[i:i+600] = ii; dist[i:i+600] = np.arccos(np.clip(np.take_along_axis(dots, ii, 1), -1, 1))
w = 1/(dist+1e-6); w /= w.sum(1, keepdims=True)
def interp(v): return (v[idx]*w).sum(1).reshape(H, W)
bed = interp(-dep[15])          # rock / seafloor surface elevation (m)
wat = interp(water); ic = interp(ice)
land = wat < 1
print('ocean frac (area-weighted)', ((~land)*np.cos(LA)).sum()/np.cos(LA).sum())
print('bed range', bed.min(), bed.max())
np.save(out + '.bed.npy', bed); np.save(out + '.ice.npy', ic)
# binary for Unity: header 'PLNT', W, H, then int16 bed, int16 ice (row 0 = north)
with open(out, 'wb') as f:
    f.write(b'PLNT'); f.write(np.array([W, H], '<i4').tobytes())
    f.write(np.clip(np.round(bed), -11000, 9000).astype('<i2').tobytes())
    f.write(np.clip(np.round(ic), 0, 5000).astype('<i2').tobytes())
img = np.zeros((H, W, 3), np.uint8)
img[~land] = np.stack([0*bed, 60+bed*0, np.clip(200+bed/40, 60, 220)], -1)[~land]
img[land] = np.stack([np.clip(80+bed/25, 0, 255), np.clip(140+bed/40, 0, 255), 60+0*bed], -1)[land]
img[ic > 50] = 240
Image.fromarray(img).resize((720, 360)).save(out + '.png')
