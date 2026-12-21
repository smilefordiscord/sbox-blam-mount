# Minimal MCP client for a running s&box editor: list tool schemas or call a tool. Usage: sbox_mcp.py list [names...] | call <tool> <json>
import json, subprocess, sys
CLI = r"C:\Program Files (x86)\Steam\steamapps\common\sbox\bin\managed\sbox-cli.exe"
PROJ = r"C:\Users\smile4\Documents\s&box projects\halo_sandbox"
p = subprocess.Popen([CLI, "--connect", PROJ], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
def send(m):
    p.stdin.write(json.dumps(m) + "\n"); p.stdin.flush()
def recv(i):
    while True:
        line = p.stdout.readline()
        if not line: raise SystemExit("closed")
        m = json.loads(line)
        if m.get("id") == i: return m
send({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "lead", "version": "1"}}})
recv(1)
send({"jsonrpc": "2.0", "method": "notifications/initialized"})
if sys.argv[1] == "list":
    send({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
    tools = recv(2)["result"]["tools"]
    for t in tools:
        if len(sys.argv) == 2 or t["name"] in sys.argv[2:]:
            print(t["name"], json.dumps(t.get("inputSchema", {}).get("properties", {})) if len(sys.argv) > 2 else "")
else:
    send({"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": sys.argv[2], "arguments": json.loads(sys.argv[3]) if len(sys.argv) > 3 else {}}})
    print(json.dumps(recv(2).get("result"), indent=1))
p.stdin.close()
