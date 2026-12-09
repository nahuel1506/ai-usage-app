"""Single-tool stdio adapter. Only the parent worker owns Docker and the selected Box."""
import json
from pathlib import Path
import sys
import time

TOOL = dict(name="run", description="Run a /bin/sh script in the isolated offline project at /lab. Files persist.",
            inputSchema={"type":"object","properties":{"command":{"type":"string"}},
                         "required":["command"],"additionalProperties":False})


def call(bridge, params, timeout):
    if not isinstance(params,dict) or params.get("name") != "run":
        raise ValueError()
    args = params.get("arguments")
    if not isinstance(args,dict) or set(args) != {"command"}:
        raise ValueError()
    command = args["command"]
    if not isinstance(command,str) or not command.strip() or "\0" in command or len(command)>200000:
        raise ValueError()
    # One outstanding request. The fixed paths are private to this ephemeral invocation.
    request = bridge/"request"
    reply = bridge/"reply"
    with (bridge/"sending").open("xb") as f:
        f.write(command.encode("utf-8"))
    (bridge/"sending").rename(request)
    until = time.monotonic() + timeout
    while time.monotonic() < until:
        if reply.is_file():
            value = json.loads(reply.read_bytes())
            reply.unlink()
            return value
        time.sleep(.03)
    raise TimeoutError()


def main(bridge):
    for raw in sys.stdin.buffer:
        if len(raw)>1500000:
            return
        msg = json.loads(raw)
        if "id" not in msg:
            continue
        method, params = msg.get("method"), msg.get("params",{})
        response = dict(jsonrpc="2.0",id=msg["id"])
        try:
            if method == "initialize":
                result = dict(protocolVersion=params.get("protocolVersion","2025-06-18"),
                              capabilities={"tools":{}}, serverInfo=dict(name="quotalab",version="1"))
            elif method == "ping":
                result = {}
            elif method == "tools/list":
                result = {"tools":[TOOL]}
            elif method == "tools/call":
                result = call(bridge,params,160)
            else:
                result = None
            if result is None:
                response["error"] = dict(code=-32601,message="Unknown method")
            else:
                response["result"] = result
        except (ValueError, TypeError, OSError):
            response["error"] = dict(code=-32602,message="Invalid request or unavailable project")
        print(json.dumps(response,ensure_ascii=True),flush=True)


if __name__ == "__main__":
    main(Path(sys.argv[1]))
