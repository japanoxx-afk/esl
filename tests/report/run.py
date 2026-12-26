"""ESL 런처 에러리포트 시험 (GitHub Actions windows, .github/workflows/esl-p2p.yml).

가짜 게임([ESL]Syw2plus.exe)을 진짜 GameSession 으로 켜서, 바로 끝난 까닭을 맞게 알아내는지 보고
그 내용이 담긴 리포트를 가짜 사이트(이 파일의 HTTP 서버)로 보낸다. 실제 rtsarena 에는 아무것도 보내지 않는다.
"""
import base64
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / "tests" / "arena_upload"))
from run import replay  # noqa: E402

GOT = []


class Site(BaseHTTPRequestHandler):
    def do_POST(self):
        data = self.rfile.read(int(self.headers["Content-Length"]))
        if self.path == "/api/reports":
            GOT.append((self.headers.get("X-Arena-Token"), json.loads(data)))
            code, body = 201, {"ok": True, "id": "ABC123", "share": "/r/ABC123/key"}
        else:
            code, body = 429, {"ok": False, "message": "잠시 뒤에"}
        body = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *a):
        pass


def main():
    work = Path(tempfile.mkdtemp())
    game = work / "game folder"
    game.mkdir()
    (work / "net.eslreplay").write_bytes(replay([("이순신", True), ("가토", True)]))
    for name in ("esl_menu.dll", "ArenaSecret.cs"):
        (work / name).write_text('namespace Esl { static class ArenaSecret { internal const string Token="test-token"; } }')

    csc = str(Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework/v4.0.30319/csc.exe")
    base = [csc, "/nologo", "/codepage:65001", "/platform:x86", "/target:exe"]
    subprocess.run([*base, f"/out:{game / '[ESL]Syw2plus.exe'}", str(HERE / "FakeGame.cs")], check=True)
    refs = ("System.Windows.Forms", "System.Drawing", "System.Web.Extensions", "System.Net.Http",
            "System.IO.Compression", "System.Management", "Microsoft.VisualBasic")
    exe = work / "ReportTest.exe"
    subprocess.run([*base, "/main:Esl.ReportTest", *(f"/reference:{r}.dll" for r in refs),
                    f"/resource:{work / 'esl_menu.dll'},Esl.MenuHook", f"/resource:{ROOT / 'PATCHNOTES.md'},Esl.PatchNotes",
                    f"/out:{exe}", str(HERE / "ReportTest.cs"), str(work / "ArenaSecret.cs"),
                    *map(str, sorted((ROOT / "src").glob("*.cs")))], check=True)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Site)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{server.server_address[1]}/api/reports"
    out = subprocess.run([str(exe), str(game), url, str(work / "net.eslreplay")],
                         capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=180)
    sys.stdout.reconfigure(encoding="utf-8")
    print(out.stdout, out.stderr)

    wanted = ["held before: False", "exit0: code=0 self=True held=False core=",
              "core: code=238 self=False held=False core=Preflight mismatch: test",
              f"crash: code={0xC0000005} self=False", "held after: True", "single: code=0 self=True held=True",
              "SENT ABC123 http://127.0.0.1", "REFUSED 서버가 에러리포트를 받지 않았습니다. (HTTP 429) 잠시 뒤에"]
    bad = [w for w in wanted if w not in out.stdout]
    if len(GOT) != 1:
        bad.append(f"reports={len(GOT)}")
    else:
        token, r = GOT[0]
        text = {s["name"]: s["text"] for s in r["sections"]}
        file = r["attachments"][0]
        raw = base64.b64decode(file["data"])
        checks = {"token": token == "test-token", "app": r["app"] == "ESL-Launcher", "game": r["game"] == "esl",
                  "kind": r["kind"] == "error", "match": r["match"]["key"].startswith("esl|"),
                  "file": raw[:8] == b"ESLRPL01" and hashlib.sha256(raw).hexdigest() == file["sha256"] and len(raw) == file["size"],
                  "trace": "종료 코드: 0" in text["마지막 게임 실행"],
                  "sections": not [n for n, t in text.items() if t.startswith("모으지 못함")]}
        bad += [k for k, v in checks.items() if not v]
    print("RESULT:", "OK" if not bad else f"FAIL {bad}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
