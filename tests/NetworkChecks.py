"""Windows integration checks against an actual loopback HTTP server, with no external accounts."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import json
import os
import socket
import struct
import subprocess
import tempfile
import threading
import time


class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def send(self, status, body=None, media="application/json", headers=None):
        if body is None:
            data = b""
        elif media == "application/json":
            data = json.dumps(body).encode()
        else:
            data = body.encode()
        self.send_response(status)
        self.send_header("Content-Type", media)
        self.send_header("Content-Length", str(len(data)))
        for key, val in (headers or {}).items():
            self.send_header(key, val)
        self.end_headers()
        try:
            self.wfile.write(data)
        except (ConnectionResetError, BrokenPipeError, ConnectionAbortedError):
            pass  # Expected when the client cancels a slow chat.

    def do_GET(self):
        if self.path == "/v1/models":
            assert self.headers["Authorization"] == "Bearer fixture-vision"
            self.send(200, {"data":[{"id":"fixture","context_length":8192},
                                   {"id":"fixture-alt","architecture":{"input_modalities":["text","image"]},
                                    "context_length":4096,"top_provider":{"context_length":2048,"max_completion_tokens":512}},
                                   {"id":"fixture-alt"}]})
        elif self.path == "/v1/actions?service=github" and self.headers.get("Authorization") == "Bearer read-only":
            self.send(200, {"success": True, "data": []})
        else:
            self.send(401)

    def do_DELETE(self):
        assert self.path == "/mcp" and self.headers["Mcp-Session-Id"] == "session-fixture"
        self.server.events.append("delete")
        self.send(204)

    def deadline_stream(self, case):
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()

        def write(packet):
            self.wfile.write(packet.encode())
            self.wfile.flush()

        def delta(**fields):
            write("data: " + json.dumps({"choices":[{"delta":fields}]}) + "\n\n")

        try:
            if case == "deadline-idle":
                time.sleep(1.5)
                return
            if case == "deadline-heartbeat":
                for _ in range(15):
                    write(": ping\n\ndata:\n\ndata: {\"choices\":[]}\n\n")
                    delta(role="assistant", tool_calls=[{"index":0,"function":{"arguments":""}}])
                    time.sleep(0.12)
                return
            if case in ("deadline-disconnect", "deadline-cancel"):
                delta(content="started")
                if case == "deadline-cancel":
                    time.sleep(1.5)
                return
            if case == "deadline-partial-tool":
                delta(tool_calls=[{"index":0,"id":"uncompleted","function":{"name":"echo","arguments":"{"}}])
                return
            if case == "deadline-tool":
                delta(tool_calls=[{"index":0,"id":"test-call","function":{"name":"echo","arguments":""}}])
            for _ in range(40 if case == "deadline-total" else 8):
                if case == "deadline-tool":
                    delta(tool_calls=[{"index":0,"function":{"arguments":" "}}])
                elif case == "deadline-thinking":
                    delta(reasoning_content="thinking")
                else:
                    delta(content=".")
                time.sleep(0.12)
            if case == "deadline-tool":
                delta(tool_calls=[{"index":0,"function":{"arguments":"{}"}}])
            else:
                delta(content="done")
            write("data: [DONE]\n\n")
        except (ConnectionResetError, BrokenPipeError, ConnectionAbortedError):
            pass

    def do_POST(self):
        message = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if self.path.startswith("/v1/actions/"):
            assert self.headers["Authorization"] == "Bearer read-only"
            expected = {
                "github.search_repositories": {"query": "roadmap", "perPage": 5},
                "notion.search": {"query": "roadmap", "pageSize": 5},
                "feishu.search_documents": {"query": "roadmap", "pageSize": 5},
                "gmail.search_threads": {"query": "roadmap", "maxResults": 5},
                "hackernews.get_item": {"id": 8863},
            }
            action = self.path.split("/")[-1]
            assert message == {"input": expected[action]}
            self.send(200, {"success": True, "data": {"checked": action}})
            return
        if self.path == "/v1/chat/completions":
            content = message["messages"][-1]["content"]
            if content in ("transport-reset", "transport-plain", "transport-auth"):
                assert self.headers.get("Idempotency-Key") == "db2ef170-712d-4d0c-b1b3-ddc492f57cb2"
                self.server.events.append(content)
                if content == "transport-reset" and self.server.events.count(content) == 1:
                    self.close_connection = True
                    self.connection.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("HH", 1, 0))
                    self.connection.close()
                elif content == "transport-auth":
                    self.send(401)
                else:
                    self.send(200, {"choices":[{"message":{"role":"assistant","content":"network recovered"},"finish_reason":"stop"}]})
                return
            if isinstance(content, str) and content.startswith("deadline-"):
                self.server.events.append(content)
                self.deadline_stream(content)
                return
            if content == "budget-tool-receipt":
                assert self.headers["Authorization"] == "Bearer fixture-vision"
                batch = message["messages"]
                small = message["model"] == "fixture-alt"
                assert [item["role"] for item in batch] == (
                    ["system","user","assistant","tool"] if small else ["system","user","assistant","user","assistant","tool"])
                assert batch[-3]["content"] == "budget-current"
                assert batch[-2]["tool_calls"][0]["id"] == batch[-1]["tool_call_id"] == "budget-call"
                self.send(200, {"choices":[{"message":{"content":"model budget verified"}}]})
                return
            if content == "budget-amendment":
                assert self.headers["Authorization"] == "Bearer fixture-vision"
                assert "piCurrentTaskStart" not in message
                batch = message["messages"]
                assert [item["role"] for item in batch] == ["system", "user", "assistant", "tool", "user"]
                assert batch[1]["content"] == "budget-original"
                assert batch[-3]["tool_calls"][0]["id"] == batch[-2]["tool_call_id"] == "amended-call"
                self.send(200, {"choices": [{"message": {"content": "amended budget verified"}}]})
                return
            if content == "oversized-protected-amendment":
                self.send(200, {"choices": [{"message": {"content": "the original must never be dropped"}}]})
                return
            if isinstance(content, list):
                assert self.headers["Authorization"] == "Bearer fixture-vision"
                assert message["model"] == "fixture-alt"
                assert content[0]["type"] == "text" and content[1]["type"] == "image_url"
                expected = "png" if content[0]["text"] != "vision-turn" else "jpeg"
                assert content[1]["image_url"]["url"].startswith("data:image/" + expected + ";base64,")
                self.server.events.append("vision-" + expected)
                self.send(200, {"model":"fixture","choices":[{"message":{"content":"红色"}}]})
                return
            assert self.headers["Authorization"] == "Bearer fixture-private"
            assert message["model"] == "fixture"
            if content == "guarded-history":
                assert message["messages"][-2] == {"role":"assistant","content":"保留的历史正文。\n"}
                self.send(200, {"choices":[{"message":{"content":"历史已核对"},"finish_reason":"stop"}]})
                return
            if content in ("unframed-tool-json", "unframed-tool-stream", "quoted-tool"):
                marker = "<｜｜DSML｜｜ calls>"
                if content == "quoted-tool":
                    literal = "示例 " + "`" + marker + "`\n```xml\n" + marker + "\n</｜｜DSML｜｜ calls>\n```"
                    self.send(200, {"choices":[{"message":{"content":literal},"finish_reason":"stop"}]})
                elif not message.get("stream"):
                    self.send(200, {"choices":[{"message":{"content":"可保留正文。\n"+marker},"finish_reason":"stop"}]})
                else:
                    deltas = [{"content": "可保留正文。\n<｜", "tool_calls":[{"index":0,"id":"discard-this",
                               "function":{"name":"search_workspace","arguments":"{}"}}]}, {"content":"｜DS"}, {"content":"ML｜｜" + " " * 90 + "calls>"},
                              {"content":"不应显示的参数"}]
                    parts = [f"data: {json.dumps({'choices':[{'delta':delta}]})}\n\n" for delta in deltas]
                    self.send(200, "".join(parts)+"data: [DONE]\n\n", "text/event-stream")
                return
            if content == "pi-dense-stream":
                event = b': '+(b' ' * 4096)+b'\n\n'
                parts = (b'data: {"choices":[{"delta":{"content":"Ready"}}]}\n\n',
                         event * 1024,
                         b'data: {"choices":[{"delta":{"content":" done"},"finish_reason":"stop"}]}\n\n')
                self.send(200, b''.join(parts).decode(), 'text/event-stream')
                return
            if content in ("pi-length-empty", "pi-length-partial"):
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                delta = {"reasoning_content": "only reasoning"} if content.endswith("empty") else {"content": "半截正文"}
                chunk = {"choices": [{"delta": delta, "finish_reason": "length"}]}
                self.wfile.write(("data: " + json.dumps(chunk) + "\n\n").encode())
                return
            if content == "Pi expanded catalog":
                assert len(message["tools"]) == 40
                self.send(200, {"model":"fixture","choices":[{"message":{"content":"answer"}}]})
                return
            if message.get("tools"):
                assert message["tools"][0]["function"]["name"] == "search_workspace"
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                for fn in [{"name":"search_workspace","arguments":'{"qu'}, {"arguments":'ery":"会议"}'}]:
                    call = {"index":0,"function":fn}
                    if "name" in fn: call["id"]="call-a"
                    delta={"tool_calls":[call],"reasoning_content":"x"}
                    chunk={"choices":[{"delta":delta,"finish_reason":None if "name" in fn else "tool_calls"}]}
                    self.wfile.write(("data: "+json.dumps(chunk)+"\n\n").encode())
                return
            if message["messages"][-1]["content"] == "workflow-result":
                assert message["temperature"] == 0.3 and message["top_p"] == 1 and message["max_tokens"] == 250
                assert message["response_format"]["json_schema"]["schema"]["properties"]["result"]["type"] == "string"
                self.send(200, {"model": "fixture", "choices": [{"message": {"content": "{}"}}], "usage": {"total_tokens": 5}})
                return
            if message["stream"]:
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                for part in ["第一段", " 🍵"]:
                    data = json.dumps({"choices":[{"delta":{"content":part}}]},ensure_ascii=False)
                    self.wfile.write(("data: "+data+"\r\n\r\n").encode())
                    self.wfile.flush()
                    time.sleep(0.2)
                self.wfile.write(b"data: [DONE]\n\n")
                return
            prompt = message["messages"][-1]["content"]
            self.server.events.append(prompt)
            if prompt == "slow":
                time.sleep(2)
            if prompt == "401":
                self.send(401, {"error": "fixture-private"})
            elif prompt == "redirect":
                self.send(307, headers={"Location": "/trap"})
            elif prompt == "oversize":
                self.send_response(200)
                self.send_header("Content-Length", str(5 * 1024 * 1024))
                self.end_headers()
            else:
                self.send(200, {"model": "fixture", "choices": [{"message": {"content": "answer"}}]})
            return
        if self.path != "/mcp":
            self.server.events.append("unexpected-path")
            self.send(404)
            return
        method, request_id = message["method"], message.get("id")
        self.server.events.append(method)
        assert "text/event-stream" in self.headers["Accept"]

        def reply(result):
            return {"jsonrpc": "2.0", "id": request_id, "result": result}

        if method == "initialize":
            result = {"serverInfo": {"name": "fixture", "version": "1"},
                      "protocolVersion": "2025-06-18", "capabilities": {"tools": {}}}
            self.send(200, reply(result), headers={"Mcp-Session-Id": "session-fixture"})
            return
        assert self.headers["Mcp-Session-Id"] == "session-fixture"
        assert self.headers["MCP-Protocol-Version"] == "2025-06-18"
        if method == "notifications/initialized":
            self.send(202)
        elif method == "tools/list":
            cursor = message["params"].get("cursor")
            entry = {"name": "echo" if cursor else "first", "description": "Tool",
                     "inputSchema": {"type": "object"}}
            if cursor:
                assert cursor == "second"
                self.send(200, reply({"tools": [entry]}))
            else:
                event = json.dumps(reply({"tools": [entry], "nextCursor": "second"}))
                self.send(200, 'data: {"jsonrpc":"2.0","method":"notifications/progress"}\n\n'
                          + "event: message\r\ndata: " + event + "\r\n\r\n", "text/event-stream")
        elif method == "tools/call":
            assert message["params"] == {"name": "echo", "arguments": {"value": "hello"}}
            self.send(200, reply({"content": [{"type": "text", "text": "hello"}], "isError": False}))
        else:
            self.send(404)


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    with tempfile.TemporaryDirectory(prefix="qiyao-network-") as tmp:
        exe = Path(tmp) / "NetworkChecks.exe"
        subprocess.run([str(compiler), "/nologo", "/langversion:5", "/codepage:65001",
                        "/r:System.Net.Http.dll", "/r:System.Security.dll", "/r:System.Web.Extensions.dll",
                        "/reference:System.Drawing.dll", "/out:" + str(exe), str(root / "host/NetworkServices.cs"), str(root / "host/PiTransport.cs"), str(root / "host/ModelProviders.cs"), str(root / "host/ChatImages.cs"), str(root / "host/LiveSearch.cs"), str(root / "host/WebImage.cs"), str(root / "host/WebImages.cs"), str(root / "host/OpenverseImages.cs"),
                        str(root / "host/DesktopAccount.cs"), str(root / "host/CloudWorkbench.cs"), str(root / "host/OfficialModels.cs"), str(root / "host/OfficialModelTransport.cs"), str(root / "host/UsageLedger.cs"),
                        str(root / "host/McpOAuth.cs"), str(root / "host/McpLoopback.cs"), str(root / "host/McpAgentStore.cs"),
                        str(root / "host/FeishuReports.cs"), str(root / "tests/FeishuReportsChecks.cs"),
                        str(root / "tests/McpOAuthChecks.cs"), str(root / "tests/NetworkChecks.cs")], check=True)
        with ThreadingHTTPServer(("127.0.0.1", 0), Fixture) as server:
            server.events = []
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                subprocess.run([str(exe), tmp, "http://127.0.0.1:" + str(server.server_port)],
                               check=True, timeout=60)
                assert "unexpected-path" not in server.events
                assert server.events.count("tools/call") == 1
                assert server.events.count("initialize") == server.events.count("delete") == 3
                assert "slow" in server.events
                assert [server.events.count(case) for case in ("transport-reset", "transport-plain", "transport-auth")] == [2, 1, 1]
                assert server.events.count("vision-png") == 1 and server.events.count("vision-jpeg") == 3
                for case in ("text","thinking","tool","idle","heartbeat","cancel","total","disconnect","partial-tool"):
                    assert server.events.count("deadline-"+case) == 1, case
            finally:
                server.shutdown()
    print("Loopback HTTP, provider migration, image transport, JSON/SSE MCP, cancellation and enterprise fixtures passed.")
