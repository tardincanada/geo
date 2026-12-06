"""CERES EBAF Ed4.2.1: climatologia mensal (2001-2020 no produto *_clim) -> Assets/Planeta/Resources/obs_ceres.bytes.

Uso: EARTHDATA_TOKEN=... python Tools/fetch_ceres.py [arquivo_nc_já_baixado]
Saída: int16 little-endian, valor*10, ordem [campo][mês][célula] na malha do cubo N=48 (a do clima/atmosfera);
campos: nuvens (%), SW refletido no topo, OLR, sol no topo, SW que chega ao chão, SW refletido e OLR de céu limpo
(clr_t: a região inteira sem nuvens, o mesmo que o modelo calcula tirando as nuvens) (W/m²). Só para o validador interno.
"""
import os, sys, math
import numpy as np

N = 48
FIELDS = ["cldarea_total_daynight_clim", "toa_sw_all_clim", "toa_lw_all_clim", "solar_clim", "sfc_sw_down_all_clim",
          "toa_sw_clr_t_clim", "toa_lw_clr_t_clim"]
URL = "https://opendap.earthdata.nasa.gov/collections/C3880496704-LARC_CLOUD/granules/CERES_EBAF_Edition4.2.1_200003-202607.nc"
FC = np.array([[1,0,0],[0,1,0],[-1,0,0],[0,-1,0],[0,0,1],[0,0,-1]], float)
FU = np.array([[0,1,0],[-1,0,0],[0,-1,0],[1,0,0],[0,1,0],[0,1,0]], float)
FV = np.array([[0,0,1],[0,0,1],[0,0,1],[0,0,1],[-1,0,0],[1,0,0]], float)


def cell_of(lat, lon):
    la, lo = np.radians(lat), np.radians(lon)
    p = np.stack([np.cos(la) * np.cos(lo), np.cos(la) * np.sin(lo), np.sin(la)], -1)
    f = np.argmax(p @ FC.T, -1)
    dc = np.einsum('...i,...i', p, FC[f]); du = np.einsum('...i,...i', p, FU[f]); dv = np.einsum('...i,...i', p, FV[f])
    i = np.clip(((np.arctan(du / dc) + math.pi / 4) / (math.pi / 2) * N).astype(int), 0, N - 1)
    j = np.clip(((np.arctan(dv / dc) + math.pi / 4) / (math.pi / 2) * N).astype(int), 0, N - 1)
    return (f * N + j) * N + i


def main():
    import netCDF4
    path = sys.argv[1] if len(sys.argv) > 1 else None
    if path is None:
        import urllib.request, urllib.parse
        path = os.path.join(os.path.dirname(__file__), "noaa_cache", "ceres_clim.nc")
        ce = urllib.parse.quote(";".join(FIELDS + ["lat", "lon", "ctime"]))
        req = urllib.request.Request(URL + ".dap.nc4?dap4.ce=" + ce, headers={"Authorization": "Bearer " + os.environ["EARTHDATA_TOKEN"]})
        with urllib.request.urlopen(req) as r, open(path, "wb") as f: f.write(r.read())
    d = netCDF4.Dataset(path)
    lat, lon = np.asarray(d["lat"][:], float), np.asarray(d["lon"][:], float)
    LO, LA = np.meshgrid(np.where(lon > 180, lon - 360, lon), lat)
    cell = cell_of(LA, LO).ravel()
    w = np.cos(np.radians(LA)).ravel()
    nc = 6 * N * N
    wsum = np.bincount(cell, w, nc)
    out = np.zeros((len(FIELDS), 12, nc), np.int16)
    for k, name in enumerate(FIELDS):
        a = np.asarray(d[name][:], float)
        for m in range(12):
            out[k, m] = np.round(np.bincount(cell, a[m].ravel() * w, nc) / wsum * 10)
        print(name, "média global", float((a.mean(0) * np.cos(np.radians(LA))).sum() / np.cos(np.radians(LA)).sum()))
    dst = os.path.join(os.path.dirname(__file__), "..", "Assets", "Planeta", "Resources", "obs_ceres.bytes")
    out.astype("<i2").tofile(dst)
    print("gravado", dst, out.nbytes, "bytes")


if __name__ == "__main__":
    main()
