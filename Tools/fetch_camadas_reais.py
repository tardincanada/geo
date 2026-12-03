"""
Baixa e prepara as camadas de dados reais da Terra (rodar no PC, na raiz do projeto):

    python Tools/fetch_camadas_reais.py

1) Zonas climáticas de Köppen-Geiger, 1991-2020, de
   Beck, H.E. et al. (2023) High-resolution (1 km) Köppen-Geiger maps for 1901-2099 based on
   constrained CMIP6 projections. Scientific Data 10, 724. doi:10.1038/s41597-023-02549-6
   Dados: figshare 21789074 (CC BY 4.0, segundo o artigo; a legend.txt pede a citação acima,
   que o jogo mostra no painel). Usa o mapa de 0,1 grau (3600 x 1800, ~11 km).
   Saída: Assets/Planeta/Resources/koppen_beck.bytes
          (gzip de b"KG01" + largura + altura (int32) + 1 byte de classe por pixel, norte primeiro)

2) A Terra vista do espaço, um mosaico sem nuvens por mês (2004):
   NASA Blue Marble Next Generation com relevo sombreado (Reto Stöckli, NASA Earth Observatory).
   Imagens da NASA são de domínio público; pede-se o crédito "NASA Earth Observatory".
   Saída: Assets/StreamingAssets/terra_real/mes_01.jpg ... mes_12.jpg (5400 x 2700)

Também grava Tools/data/aparencia_por_koppen.csv: a cor média da foto em cada zona de Köppen e
mês. É a base para, no futuro, pintar um planeta simulado a partir do seu clima (zona -> cor).

Precisa de: numpy, pillow (e tifffile se o pillow não abrir o GeoTIFF). Cache em Tools/camadas_cache.
"""
import gzip, io, json, os, re, struct, sys, time, urllib.request, zipfile

import numpy as np
from PIL import Image

Image.MAX_IMAGE_PIXELS = None
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
CACHE = os.path.join(ROOT, 'Tools', 'camadas_cache')
RES = os.path.join(ROOT, 'Assets', 'Planeta', 'Resources')
SA = os.path.join(ROOT, 'Assets', 'StreamingAssets', 'terra_real')
UA = {'User-Agent': 'planeta-sim-data-fetch/1.0'}

FIGSHARE_ARTICLE = 21789074
KG_WIDTH = 4320                    # 1/12 de grau (~9 km)
IMG_W, IMG_H = 5400, 2700


def get(url, binary=True, tries=4):
    for t in range(tries):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120) as r:
                data = r.read()
            return data if binary else data.decode('utf-8', 'replace')
        except Exception as e:
            print(f'  falhou ({e}); tentativa {t + 1}/{tries}')
            time.sleep(3 * (t + 1))
    raise RuntimeError('não consegui baixar ' + url)


def cached(name, url):
    os.makedirs(CACHE, exist_ok=True)
    p = os.path.join(CACHE, name)
    if not os.path.exists(p):
        print('baixando', url)
        data = get(url)
        open(p + '.part', 'wb').write(data)
        os.replace(p + '.part', p)
    return p


# ---------- 1) Köppen ----------

def read_tif(data):
    try:
        return np.array(Image.open(io.BytesIO(data)))
    except Exception as e:
        print('  pillow não abriu o GeoTIFF (' + str(e) + '); tentando tifffile')
        import tifffile
        return tifffile.imread(io.BytesIO(data))


def koppen():
    meta = json.loads(get(f'https://api.figshare.com/v2/articles/{FIGSHARE_ARTICLE}', binary=False))
    print('licença figshare:', meta.get('license', {}).get('name'))
    files = {f['name']: f for f in meta['files']}
    print('arquivos:', ', '.join(f"{n} ({f['size'] / 1e6:.0f} MB)" for n, f in files.items()))
    name = next(n for n in files if n.endswith('.zip') and 'tif' in n.lower())
    zp = cached(name, files[name]['download_url'])
    z = zipfile.ZipFile(zp)
    names = z.namelist()
    cands = [n for n in names if '1991_2020' in n and n.endswith('.tif') and 'confidence' not in n.lower()]
    print('mapas 1991-2020:', cands)

    def res_of(n):
        m = re.search(r'0p(\d+)', n)
        return float('0.' + m.group(1)) if m else 1.0
    # o mais fino que não passe muito de 1/12 grau de largura (evita ler o de 1 km, 648 MB)
    ok = [n for n in cands if res_of(n) >= 0.08]
    pick = min(ok, key=res_of) if ok else min(cands, key=lambda n: -res_of(n))
    print('usando', pick)
    a = read_tif(z.read(pick)).astype(np.uint8)
    if a.ndim == 3: a = a[..., 0]
    h, w = a.shape
    print('tamanho', w, 'x', h, 'classes', np.unique(a)[:40])
    assert w == 2 * h, 'esperava grade global lat-lon 2:1'
    if w > KG_WIDTH * 1.2:
        f = w / KG_WIDTH
        rows = (np.arange(KG_WIDTH // 2) * f + f / 2).astype(int)
        cols = (np.arange(KG_WIDTH) * f + f / 2).astype(int)
        a = a[rows][:, cols]
        h, w = a.shape
        print('reduzido para', w, 'x', h)
    a[a > 30] = 0
    out = b'KG01' + struct.pack('<ii', w, h) + a.tobytes()
    os.makedirs(RES, exist_ok=True)
    open(os.path.join(RES, 'koppen_beck.bytes'), 'wb').write(gzip.compress(out, 9))
    for n in names:
        if n.lower().endswith('legend.txt'):
            print('--- legenda do arquivo (conferir com KoppenGeiger.cs) ---')
            print(z.read(n).decode('utf-8', 'replace'))
            break
    return a


# ---------- 2) Blue Marble ----------

def bmng_urls():
    """Acha as 12 imagens 'world.topo.2004MM.3x5400x2700.jpg' nas páginas do Visible Earth."""
    found = {}
    pat = re.compile(r'https?://[^"\'\s<>]*world\.topo\.2004(\d\d)\.3x5400x2700\.jpg')
    rec = re.compile(r'href="(/images/\d+/[a-z]+-blue-marble-next-generation-w-topography)"')
    pages = set()
    # o Visible Earth passou a redirecionar para science.nasa.gov; a página nova lista os 12 links
    # (assets.science.nasa.gov/content/dam/...; os de /dynamicimage/ são versões redimensionadas)
    try:
        html = get('https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-topography/',
                   binary=False, tries=2)
        for m in pat.finditer(html):
            if '/dynamicimage/' not in m.group(0): found.setdefault(int(m.group(1)), m.group(0))
    except Exception:
        pass
    for page in range(1, 9):
        if len(found) == 12: break
        try:
            html = get(f'https://visibleearth.nasa.gov/collection/1484/blue?page={page}', binary=False, tries=2)
        except Exception:
            continue
        for m in pat.finditer(html): found.setdefault(int(m.group(1)), m.group(0))
        pages.update(rec.findall(html))
    for p in sorted(pages):
        if len(found) == 12: break
        try:
            html = get('https://visibleearth.nasa.gov' + p, binary=False, tries=2)
        except Exception:
            continue
        for m in pat.finditer(html): found.setdefault(int(m.group(1)), m.group(0))
    return found


def blue_marble():
    os.makedirs(SA, exist_ok=True)
    have = all(os.path.exists(os.path.join(CACHE, f'bmng_{m:02d}.jpg')) for m in range(1, 13))
    urls = {} if have else bmng_urls()
    imgs = []
    for m in range(1, 13):
        p = os.path.join(CACHE, f'bmng_{m:02d}.jpg')
        if not os.path.exists(p):
            if m not in urls: raise RuntimeError(f'não achei a imagem do mês {m}; achados: {sorted(urls)}')
            cached(f'bmng_{m:02d}.jpg', urls[m])
        im = Image.open(p).convert('RGB')
        if im.size != (IMG_W, IMG_H): im = im.resize((IMG_W, IMG_H), Image.LANCZOS)
        im.save(os.path.join(SA, f'mes_{m:02d}.jpg'), quality=90, optimize=True, progressive=False)
        imgs.append(np.asarray(im))
        print('mês', m, 'ok')
    with open(os.path.join(SA, 'LEIAME.txt'), 'w', encoding='utf-8') as f:
        f.write('NASA Blue Marble Next Generation w/ Topography (2004), 5400x2700, um mês por arquivo.\n'
                'Crédito: Reto Stöckli, NASA Earth Observatory. Domínio público (NASA).\n'
                'Gerado por Tools/fetch_camadas_reais.py.\n')
    return imgs


def appearance_table(kg, imgs):
    """Cor média da foto por zona de Köppen e mês (base para a aparência de planetas simulados)."""
    h, w = kg.shape
    rows = (np.arange(h) * IMG_H / h).astype(int)
    cols = (np.arange(w) * IMG_W / w).astype(int)
    lines = ['classe,mes,r,g,b,pixels']
    for mi, im in enumerate(imgs):
        sub = im[rows][:, cols].reshape(-1, 3).astype(np.float64)
        k = kg.reshape(-1)
        for c in range(1, 31):
            sel = k == c
            n = int(sel.sum())
            if n == 0: continue
            r, g, b = sub[sel].mean(0)
            lines.append(f'{c},{mi + 1},{r:.0f},{g:.0f},{b:.0f},{n}')
    os.makedirs(os.path.join(ROOT, 'Tools', 'data'), exist_ok=True)
    open(os.path.join(ROOT, 'Tools', 'data', 'aparencia_por_koppen.csv'), 'w').write('\n'.join(lines) + '\n')


def preview(kg, imgs):
    """Prévias de conferência: Köppen sobre a foto de janeiro e julho."""
    from PIL import ImageDraw
    pal = np.zeros((256, 3), np.uint8)
    leg = [(0, 0, 255), (0, 120, 255), (70, 170, 250), (255, 0, 0), (255, 150, 150), (245, 165, 0), (255, 220, 100),
           (255, 255, 0), (200, 200, 0), (150, 150, 0), (150, 255, 150), (100, 200, 100), (50, 150, 50),
           (200, 255, 80), (100, 255, 80), (50, 200, 0), (255, 0, 255), (200, 0, 200), (150, 50, 150), (150, 100, 150),
           (170, 175, 255), (90, 120, 220), (75, 80, 180), (50, 0, 135), (0, 255, 255), (55, 200, 255), (0, 125, 125),
           (0, 70, 95), (178, 178, 178), (102, 102, 102)]
    pal[1:31] = leg
    k = Image.fromarray(pal[kg]).resize((1350, 675), Image.NEAREST)
    jan = Image.fromarray(imgs[0]).resize((1350, 675))
    jul = Image.fromarray(imgs[6]).resize((1350, 675))
    mask = Image.fromarray(((kg > 0) * 150).astype(np.uint8)).resize((1350, 675))
    over = Image.composite(k, jan, mask)
    out = Image.new('RGB', (1350, 675 * 3))
    out.paste(over, (0, 0)); out.paste(jan, (0, 675)); out.paste(jul, (0, 1350))
    ImageDraw.Draw(out).text((10, 10), 'Koppen sobre janeiro / janeiro / julho', fill=(255, 255, 255))
    os.makedirs(os.path.join(ROOT, 'Capturas'), exist_ok=True)
    out.save(os.path.join(ROOT, 'Capturas', 'camadas_reais_previa.jpg'), quality=85)


if __name__ == '__main__':
    what = sys.argv[1:] or ['koppen', 'imagens']
    kg = koppen() if 'koppen' in what else None
    imgs = blue_marble() if 'imagens' in what else None
    if kg is not None and imgs is not None:
        appearance_table(kg, imgs)
        preview(kg, imgs)
    print('pronto')
