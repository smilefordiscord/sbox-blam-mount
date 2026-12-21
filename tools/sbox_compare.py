# Captures s&box views matching an mcchost views.json: python -I sbox_compare.py <views.json> <outdir> [--settle=SEC] [--play]
# --play drives the running game's main camera (players parked); without it a hidden camera in the open editor scene.
# Each view is {"name": [[x, y, z], yaw, pitch, hfov]} in Halo world units and degrees (pitch + = up), the same file mcc.py capture takes.
import json, os, shutil, subprocess, sys, time

CLI = r"C:\Program Files (x86)\Steam\steamapps\common\sbox\bin\managed\sbox-cli.exe"
PROJ = r"C:\Users\smile4\Documents\s&box projects\halo_sandbox"
SCALE = 64 / 0.62
SCRIPT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "scratch", "sbox_compare_cam.cs")


class Editor:
    def __init__(self):
        self.p = subprocess.Popen([CLI, "--connect", PROJ], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, encoding="utf-8")
        self.n = 0
        self.rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "sbox_compare", "version": "1"}})
        self.p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
        self.p.stdin.flush()

    def rpc(self, method, params):
        self.n += 1
        self.p.stdin.write(json.dumps({"jsonrpc": "2.0", "id": self.n, "method": method, "params": params}) + "\n")
        self.p.stdin.flush()
        while True:
            line = self.p.stdout.readline()
            if not line:
                raise SystemExit("editor connection closed")
            m = json.loads(line)
            if m.get("id") == self.n:
                if "error" in m:
                    raise SystemExit(f"{method}: {m['error']}")
                return m["result"]

    def tool(self, name, args):
        r = self.rpc("tools/call", {"name": "call_tool", "arguments": {"name": name, "arguments": args}})
        if r.get("isError"):
            raise SystemExit(f"{name}: {r['content'][0].get('text')}")
        return r

    def close(self):
        self.p.stdin.close()
        self.p.wait(10)


def play_camera_script(pos, yaw, pitch, hfov):
    x, y, z = (c * SCALE for c in pos)
    return f"""
var scene = Game.ActiveScene;
// Nothing may drive the camera: park the players (their view models and HUD go with them).
foreach ( var p in scene.GetAllComponents<PlayerController>().ToList() )
	p.GameObject.Enabled = false;
var cam = scene.Camera;
cam.FieldOfView = {hfov}f;
cam.FovAxis = CameraComponent.Axis.Horizontal;
cam.WorldPosition = new Vector3( {x}f, {y}f, {z}f );
cam.WorldRotation = new Angles( {-pitch}f, {yaw}f, 0 ).ToRotation();
return cam.Id.ToString();
"""


def camera_script(pos, yaw, pitch, hfov):
    x, y, z = (c * SCALE for c in pos)
    return f"""
var scene = Editor.SceneEditorSession.Active.Scene;
using var push = scene.Push();
var go = scene.Directory.FindByName( "compare camera" ).FirstOrDefault();
if ( go is null )
{{
	go = new GameObject( true, "compare camera" );
	go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
	var c = go.AddComponent<CameraComponent>();
	c.IsMainCamera = false;
	c.ZNear = 1;
	c.ZFar = 2000000;
}}
var cam = go.GetComponent<CameraComponent>();
cam.FieldOfView = {hfov}f;
go.WorldPosition = new Vector3( {x}f, {y}f, {z}f );
go.WorldRotation = new Angles( {-pitch}f, {yaw}f, 0 ).ToRotation();
return cam.Id.ToString();
"""


def main():
    views_path, out = sys.argv[1], sys.argv[2]
    settle = next((float(a.split("=", 1)[1]) for a in sys.argv[3:] if a.startswith("--settle=")), 20.0)
    play = "--play" in sys.argv[3:]
    views = json.load(open(views_path))
    os.makedirs(out, exist_ok=True)
    ed = Editor()
    try:
        for name, (pos, yaw, pitch, *rest) in views.items():
            hfov = rest[0] if rest else 90
            with open(SCRIPT, "w") as f:
                f.write((play_camera_script if play else camera_script)(pos, yaw, pitch, hfov))
            r = ed.tool("run_csharp", {"path": os.path.abspath(SCRIPT)})
            cam = r["content"][0]["text"].strip().strip('"')
            if not play:
                # The mount's fog, underwater and exposure follow the editor camera: put it at the view too.
                x, y, z = (c * SCALE for c in pos)
                ed.tool("set_editor_camera", {"position": f"{x},{y},{z}", "angles": f"{-pitch},{yaw},0"})
            # Prime the camera once so exposure starts adapting at the new view, then shoot after it settles.
            ed.tool("camera_screenshot", {"camera": cam, "width": 320, "height": 180, "includeUi": False})
            time.sleep(settle)
            r = ed.tool("camera_screenshot", {"camera": cam, "width": 1280, "height": 720, "includeUi": False})
            saved = None
            for c in r["content"]:
                if c.get("type") == "text" and c["text"].strip().lower().endswith(".png"):
                    saved = c["text"].strip()
                elif c.get("type") == "image":
                    import base64
                    saved = os.path.join(out, f"sbox_{name}.png")
                    open(saved, "wb").write(base64.b64decode(c["data"]))
            if saved and not saved.startswith(out):
                shutil.copy(saved, os.path.join(out, f"sbox_{name}.png"))
            print(name, os.path.join(out, f"sbox_{name}.png"))
        if not play:
            ed.tool("run_csharp", {"path": write_cleanup()})
    finally:
        ed.close()


def write_cleanup():
    path = SCRIPT.replace(".cs", "_cleanup.cs")
    with open(path, "w") as f:
        f.write('foreach ( var g in Editor.SceneEditorSession.Active.Scene.Directory.FindByName( "compare camera" ).ToList() ) g.Destroy();\nreturn "ok";\n')
    return os.path.abspath(path)


if __name__ == "__main__":
    main()
