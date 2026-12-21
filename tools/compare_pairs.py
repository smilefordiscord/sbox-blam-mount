# Files mcc.py and sbox_compare.py captures into a comparison folder: python -I compare_pairs.py <map folder> [variant]
# Reads <map folder>/views.json, mcc_raw/mcc_<view>.png and sbox_raw/sbox_<view>.png; writes NN_<view>_mcc.png, NN_<view>_sbox[_variant].png,
# NN_<view>_pair[_variant].png (MCC left, s&box right, labelled), NN_<view>.json and sheet[_variant].jpg, and prints mean colour ratios.
import json, os, shutil, sys
from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageStat

folder = sys.argv[1]
variant = f"_{sys.argv[2]}" if len(sys.argv) > 2 else ""
views = json.load(open(os.path.join(folder, "views.json")))
try:
    font = ImageFont.truetype("arialbd.ttf", 22)
except OSError:
    font = ImageFont.load_default()

rows = []
for name, cam in views.items():
    mcc = os.path.join(folder, "mcc_raw", f"mcc_{name}.png")
    sbox = os.path.join(folder, "sbox_raw", f"sbox_{name}.png")
    if not (os.path.exists(mcc) and os.path.exists(sbox)):
        print(f"{name}: missing {'mcc' if not os.path.exists(mcc) else 'sbox'}")
        continue
    shutil.copy(mcc, os.path.join(folder, f"{name}_mcc.png"))
    shutil.copy(sbox, os.path.join(folder, f"{name}_sbox{variant}.png"))
    with open(os.path.join(folder, f"{name}.json"), "w") as f:
        json.dump({"pos": cam[0], "yaw": cam[1], "pitch": cam[2], "hfov": cam[3] if len(cam) > 3 else 90}, f)
    a = Image.open(mcc).convert("RGB")
    b = Image.open(sbox).convert("RGB").resize(a.size)
    pair = Image.new("RGB", (a.width * 2, a.height))
    pair.paste(a, (0, 0))
    pair.paste(b, (a.width, 0))
    d = ImageDraw.Draw(pair)
    for x, label in ((0, f"MCC  {name}"), (a.width, f"s&box  {name}{variant}")):
        d.rectangle((x + 8, 8, x + 16 + d.textlength(label, font=font), 40), fill=(0, 0, 0))
        d.text((x + 12, 12), label, fill=(255, 230, 0), font=font)
    pair.save(os.path.join(folder, f"{name}_pair{variant}.png"))
    rows.append(pair.resize((pair.width // 2, pair.height // 2)))
    ma, mb = ImageStat.Stat(a).mean, ImageStat.Stat(b).mean
    diff = ImageStat.Stat(ImageChops.difference(a, b).convert("L")).mean[0]
    print(f"{name:20s} sbox/mcc rgb {[round(y / max(x, 1e-3), 3) for x, y in zip(ma, mb)]}  mean abs diff {diff:.1f}")

if rows:
    sheet = Image.new("RGB", (rows[0].width, rows[0].height * len(rows)))
    for i, r in enumerate(rows):
        sheet.paste(r, (0, i * r.height))
    sheet.save(os.path.join(folder, f"sheet{variant}.jpg"), quality=85)
