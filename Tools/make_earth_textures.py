import sys, gzip, shutil, numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
etopo, lsmask, outdir = sys.argv[1], sys.argv[2], sys.argv[3]
a = np.frombuffer(gzip.decompress(open(lsmask, 'rb').read()), np.uint8).reshape(8640, 17280)
land = ((a == 1) * 255).astype(np.uint8)[::-1]          # norte em cima
m = Image.fromarray(land).resize((5400, 2700), Image.BOX)
m.save(outdir + '/earth_mask.bytes', format='PNG', optimize=True)
shutil.copyfile(etopo, outdir + '/earth_color.bytes')
# prévia de alinhamento
c = Image.open(etopo).convert('RGB').crop((2300, 300, 3000, 700))
mk = m.crop((2300, 300, 3000, 700))
blend = Image.composite(c, Image.new('RGB', c.size, (255, 0, 0)), mk.point(lambda v: 255 if v > 127 else 80))
blend.save(outdir + '/../align_check.png')
