# One MCC vs s&box comparison for a multiplayer map: python -I compare_map.py <game> <ident> <map> <folder name> [views] [--settle=SEC] [--pitch=DEG] [--variant=file.bin]
# e.g. compare_map.py reach haloreach 30_settlement 30_settlement-powerhouse 5
# Plays the map in the running halo_sandbox editor, picks spread-out multiplayer spawn points as views (eye height, their facing),
# shoots them with mcchost (MCC's renderer) and in s&box Play, and files the pairs under scratch/<ident>/compare/<folder name>/.
import json, os, subprocess, sys, time

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from sbox_compare import Editor  # noqa: E402

game, ident, map_name, folder_name = sys.argv[1:5]
count = int(sys.argv[5]) if len(sys.argv) > 5 and not sys.argv[5].startswith("--") else 5
settle = next((a.split("=", 1)[1] for a in sys.argv if a.startswith("--settle=")), "20")
# Halo pitch, up positive (-3 looks just below the horizon; 25 frames the sky).
pitch = float(next((a.split("=", 1)[1] for a in sys.argv if a.startswith("--pitch=")), "-3"))
# MCC's game variant: a plain gameplay one, as mcc.py's default editing variants draw Forge's spawn and objective markers.
variant = next((a.split("=", 1)[1] for a in sys.argv if a.startswith("--variant=")), {"reach": "slayer_054.bin"}.get(game))
folder = os.path.join(ROOT, "scratch", ident, "compare", folder_name)
os.makedirs(folder, exist_ok=True)
script = os.path.join(ROOT, "scratch", "compare_map.cs")


def run_cs(ed, code):
    with open(script, "w") as f:
        f.write(code)
    return ed.tool("run_csharp", {"path": script})["content"][0]["text"].strip()


ed = Editor()
try:
    run_cs(ed, f'HaloSandboxMaps.Map = "mount://{ident}/maps/{map_name}.scene";\nreturn HaloSandboxMaps.Map;')
    try:
        ed.tool("play_stop", {})
    except SystemExit:
        pass  # not playing
    ed.tool("play_start", {})
    # Wait for the map's spawn points to exist (the map scene loads after Play starts).
    spawns = []
    for _ in range(60):
        time.sleep(5)
        text = run_cs(ed, """var scene = Game.ActiveScene;
var s = scene.GetAllObjects( true ).Where( g => g.Tags.Has( "halo3_mp_player_spawn_location" ) ).Select( g => $"{g.WorldPosition.x / 103.2258f} {g.WorldPosition.y / 103.2258f} {g.WorldPosition.z / 103.2258f} {g.WorldRotation.Yaw()}" );
return string.Join( ";", s );""").strip('"')
        spawns = [tuple(float(v) for v in p.split()) for p in text.split(";") if p.strip()]
        if spawns:
            break
    if not spawns:
        raise SystemExit(f"{map_name}: no multiplayer spawn points")
finally:
    ed.close()

# Farthest-point picks so the views cover the map.
picked = [spawns[0]]
while len(picked) < min(count, len(spawns)):
    picked.append(max(spawns, key=lambda s: min((s[0] - p[0]) ** 2 + (s[1] - p[1]) ** 2 + (s[2] - p[2]) ** 2 for p in picked)))
views = {f"{i + 1:02d}_spawn{i + 1}": [[round(x, 3), round(y, 3), round(z + 0.62, 3)], round(yaw, 1), pitch, 90] for i, (x, y, z, yaw) in enumerate(picked)}
with open(os.path.join(folder, "views.json"), "w") as f:
    json.dump(views, f, indent=1)

subprocess.run([sys.executable, "-I", os.path.join(ROOT, "tools", "mcc", "mcchost", "mcc.py"), "capture", game, map_name, os.path.join(folder, "views.json"), os.path.join(folder, "mcc_raw")] + ([f"--variant={variant}"] if variant else []), check=True)
subprocess.run([sys.executable, "-I", os.path.join(ROOT, "tools", "sbox_compare.py"), os.path.join(folder, "views.json"), os.path.join(folder, "sbox_raw"), f"--settle={settle}", "--play"], check=True)
subprocess.run([sys.executable, "-I", os.path.join(ROOT, "tools", "compare_pairs.py"), folder], check=True)
