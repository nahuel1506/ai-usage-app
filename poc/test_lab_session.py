"""Integration at the CLI boundary using a local synthetic provider. No live credentials or model."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import tomllib
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from benchmarks import lab_session


class OfflineBox:
    def __init__(self):
        self.commands = []

    def run(self, command, timeout):
        self.commands.append(command.strip())
        return 0, "inside"


class Session(unittest.TestCase):
    def test_ephemeral_cli_uses_only_the_bound_copy(self):
        calls = []
        def local(args, cwd, env, data, timeout, **options):
            self.assertIn("--ephemeral", args)
            self.assertIn("--ignore-user-config", args)
            self.assertIn("--strict-config", args)
            self.assertIn("read-only", args)
            self.assertIn("web_search=disabled", args)
            self.assertNotIn("--trust",args)
            self.assertIn("app.py", data)
            self.assertNotIn("DO_NOT_SHARE",data)
            cfg=tomllib.loads(next(a for a in args if a.startswith("mcp_servers.quotalab=")))["mcp_servers"]["quotalab"]
            self.assertEqual(cfg["enabled_tools"],["run"])
            self.assertTrue(cfg["required"])
            steps=[]
            with subprocess.Popen([cfg["command"],*cfg["args"]],cwd=cwd,stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE,text=True,encoding="utf8") as proc:
                def query(name, params):
                    print(json.dumps(dict(jsonrpc="2.0",id=1,method=name,params=params)),file=proc.stdin,flush=True)
                    return json.loads(proc.stdout.readline())
                try:
                    query("initialize",{"protocolVersion":"2025-06-18"})
                    tools=query("tools/list",{})["result"]["tools"]
                    self.assertEqual([t["name"] for t in tools],["run"])
                    for payload in [dict(command="bad",container="fake"),dict(command=""),dict(command="\x00")]:
                        self.assertIn("error",query("tools/call",dict(name="run",arguments=payload)))
                    for cmd in ["cat app.py","echo fixed > app.py"]:
                        args={"command":cmd}
                        step=query("tools/call",dict(name="run",arguments=args))
                        self.assertIn("inside",str(step))
                        steps.append(dict(type="item.completed",item=dict(type="mcp_tool_call",server="quotalab",
                            tool="run",arguments=args,status="completed",error=None)))
                finally:
                    proc.stdin.close()
            calls.append(True)
            return [json.dumps(e) for e in [dict(type="thread.started"),dict(type="turn.started"),*steps,
                dict(type="item.completed",item={"type":"agent_message","text":json.dumps({"report":"Done"})}),
                dict(type="turn.completed",usage=dict(input_tokens=100,cached_input_tokens=72,output_tokens=22))]]

        with tempfile.TemporaryDirectory() as tmp, patch("benchmarks.lab_session._call",side_effect=local):
            box=OfflineBox()
            result=lab_session.run_session(box,"fix",40,dict(provider="Codex",model="test"),sys.executable,
                lambda _:None,profile=Path(tmp),protected=[],context='{"root":["app.py"]}',max_steps=2)
        self.assertEqual(box.commands,["cat app.py","echo fixed > app.py"])
        self.assertEqual(len(calls),1)
        self.assertEqual(result["billing"], [dict(input=100, cacheRead=72, cacheWrite=0, output=22)])
        self.assertEqual((result["tokens"],result["operations"],result["report"]),(122,2,"Done"))

    def test_process_honors_the_session_operation_limit(self):
        import os
        from threading import Event
        from benchmarks.lab_box import capture_process
        stop = Event()
        stop.set()
        for timeout in (3, None):
            with self.subTest(timeout=timeout), self.assertRaises(TimeoutError):
                capture_process([sys.executable, "-I", "-c", "import time; time.sleep(15)"],
                                b"", timeout=timeout, limit=100, env=os.environ.copy(), stop=stop)

    def test_excess_operation_stops_the_provider_and_preserves_confirmed_usage(self):
        from benchmarks.lab_session_tool import call
        def requester(args,cwd,env,data,timeout,*,stop):
            self.assertIsNone(timeout)
            bridge=cwd.parent/"bridge"
            call(bridge,{"name":"run","arguments":{"command":"first"}},2)
            (bridge/"request").write_bytes(b"excess")
            self.assertTrue(stop.wait(1))
            return [json.dumps(dict(type="turn.completed",usage=dict(input_tokens=10,output_tokens=5)))]
        seen=[]
        box=OfflineBox()
        with tempfile.TemporaryDirectory() as tmp, patch("benchmarks.lab_session._call",side_effect=requester):
            with self.assertRaisesRegex(TimeoutError,"presupuesto"):
                lab_session.run_session(box,"fix",0,dict(provider="Codex",model="test"),sys.executable,
                    lambda _:None,profile=Path(tmp),protected=[],max_steps=1,usage=seen.append)
        self.assertEqual(box.commands,["first"])
        self.assertEqual(seen[-1]["measuredTokens"],15)

    def test_review_can_answer_from_metadata_without_a_forced_operation(self):
        events=[dict(type="item.completed",item={"type":"agent_message","text":'{"report":"Node.js detected"}'}),
                dict(type="turn.completed",usage=dict(input_tokens=21,output_tokens=4))]
        self.assertEqual(lab_session.parse_session(events,[],True),("Node.js detected",25))
        with self.assertRaises(RuntimeError):
            lab_session.parse_session(events,[],False)

    def test_reject_other_tools_mismatched_traces_and_missing_reports(self):
        for tool in [dict(type="command_execution"),dict(type="file_change"),
                     dict(type="mcp_tool_call",server="other",tool="run"),
                     dict(type="mcp_tool_call",server="quotalab",tool="run",status="failed"),
                     dict(type="mcp_tool_call",server="quotalab",tool="run",status="completed",arguments=dict(command="fake"))]:
            with self.subTest(tool=tool),self.assertRaises(RuntimeError):
                lab_session.parse_session([dict(type="item.completed",item=tool),
                    dict(type="item.completed",item={"type":"agent_message","text":json.dumps({"report":"Done"})}),
                    dict(type="turn.completed",usage=dict(input_tokens=20,output_tokens=2))],[],False)
        with self.assertRaises(RuntimeError):
            lab_session.parse_session([dict(type="item.completed",item={"type":"agent_message","text":'{"report":""}'}),
                    dict(type="turn.completed",usage=dict(input_tokens=20,output_tokens=2))],[],True)

if __name__ == "__main__":
    unittest.main()
