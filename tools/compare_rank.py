# Ranks comparison folders by how close s&box is to MCC: python -I compare_rank.py <compare dir> [folder suffix, default -rank] [out.md]
# Per view (NN_<view>_mcc.png vs NN_<view>_sbox.png): tone = 100 x (1 - mean abs RGB difference at 32x18 / 128) (colour and brightness, blind to small misalignment),
# structure = 100 x luminance SSIM at 640x360 (edges and detail), brightness = s&box / MCC mean luminance; a map's score is the mean of tone and structure over its views.
import glob, os, sys
import numpy as np
from PIL import Image

root = sys.argv[1]
suffix = sys.argv[2] if len(sys.argv) > 2 else "-rank"
out = sys.argv[3] if len(sys.argv) > 3 else os.path.join(root, f"ranking{suffix}.md")
LUMA = np.array([0.299, 0.587, 0.114])


def blur(x, sigma=1.5):
    r = int(3 * sigma)
    k = np.exp(-0.5 * (np.arange(-r, r + 1) / sigma) ** 2)
    k /= k.sum()
    x = np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode="edge"), k, "valid"), 0, x)
    return np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode="edge"), k, "valid"), 1, x)


def ssim(a, b):
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    ma, mb = blur(a), blur(b)
    va, vb, cov = blur(a * a) - ma * ma, blur(b * b) - mb * mb, blur(a * b) - ma * mb
    return float((((2 * ma * mb + c1) * (2 * cov + c2)) / ((ma * ma + mb * mb + c1) * (va + vb + c2))).mean())


def view_scores(mcc, sbox):
    a = Image.open(mcc).convert("RGB")
    b = Image.open(sbox).convert("RGB").resize(a.size)
    small = lambda im: np.asarray(im.resize((32, 18), Image.Resampling.BOX), float)
    half = lambda im: np.asarray(im.resize((640, 360), Image.Resampling.BOX), float) @ LUMA
    tone = max(0.0, 100 * (1 - np.abs(small(a) - small(b)).mean() / 128))
    la, lb = half(a), half(b)
    return tone, 100 * ssim(la, lb), lb.mean() / max(la.mean(), 1e-3)


rows = []
for folder in sorted(glob.glob(os.path.join(root, f"*{suffix}"))):
    views = []
    for mcc in sorted(glob.glob(os.path.join(folder, "*_mcc.png"))):
        sbox = mcc[:-8] + "_sbox.png"
        if os.path.exists(sbox):
            views.append((os.path.basename(mcc)[:-8], *view_scores(mcc, sbox)))
    if not views:
        continue
    tone, structure, bright = (float(np.mean([v[i] for v in views])) for i in (1, 2, 3))
    worst = min(views, key=lambda v: v[1] + v[2])
    rows.append((os.path.basename(folder)[: -len(suffix)] if suffix else os.path.basename(folder), (tone + structure) / 2, tone, structure, bright, len(views), worst))

rows.sort(key=lambda r: -r[1])
lines = ["| # | map | score | tone | structure | brightness s&box/MCC | views | weakest view (tone / structure) |", "|---|---|---|---|---|---|---|---|"]
for i, (name, score, tone, structure, bright, n, worst) in enumerate(rows, 1):
    lines.append(f"| {i} | {name} | {score:.1f} | {tone:.1f} | {structure:.1f} | {bright:.2f} | {n} | {worst[0]} ({worst[1]:.0f} / {worst[2]:.0f}) |")
text = "\n".join(lines)
open(out, "w", encoding="utf-8").write(text + "\n")
print(text)
