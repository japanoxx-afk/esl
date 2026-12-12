"""ESL 런처 → 전적 사이트 리플레이 자동 업로드 시험 (GitHub Actions windows, .github/workflows/esl-p2p.yml).

src/ArenaUpload.cs 를 시험용 Main 과 함께 csc 로 빌드하고, 가짜 사이트(이 파일의 HTTP 서버)에 올린다.
  올라가야 하는 것: 네트워크 대전 + 사람 2명
  올라가면 안 되는 것: 혼자하기(net=0), 컴퓨터전(사람 1명), 끝 표시 없음(비정상 종료)
실제 rtsarena 에는 아무것도 보내지 않는다 (기존 전적을 더럽히지 않게).
"""
import json
import os
import struct
import subprocess
import sys
import tempfile
import threading
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
GOT = []


def replay(players, net=1, end=True):
    meta = {"FormatVersion": 1, "LauncherVersion": "0.5.8", "GameExeSha256": "ab" * 32, "Recorded": "2026-12-12T21:00:10",
            "Map": "네트워크 128x128" if net else "혼자하기 64x64", "DurationSeconds": 1200, "Ticks": 20000,
            "Players": [{"Slot": i, "Name": n, "Nation": "조선", "Human": h} for i, (n, h) in enumerate(players)]}
    head = json.dumps(meta, ensure_ascii=False).encode()
    info = f"engine=2\nhashv=6\nnet={net}\ntickMs=60\nend=menu\n".encode()
    body = b"".join(struct.pack("<II", t, len(d)) + d for t, d in ((1, b"save"), (2, b""), (3, b""), (4, info)))
    return b"ESLRPL01" + struct.pack("<I", len(head)) + head + body + (struct.pack("<I", 0xFFFFFFFF) if end else b"")


class Site(BaseHTTPRequestHandler):
    def do_POST(self):
        data = self.rfile.read(int(self.headers["Content-Length"]))
        GOT.append((self.path, self.headers.get("X-Arena-Token"), urllib.parse.unquote(self.headers.get("X-Filename", "")),
                    data[:8]))
        body = json.dumps({"ok": True, "status": "created", "message": "새 경기로 저장했습니다"}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *a):
        pass


def main():
    work = Path(tempfile.mkdtemp())
    folder = work / "Replays"
    folder.mkdir()
    (folder / "net.eslreplay").write_bytes(replay([("이순신", True), ("가토", True)]))
    (folder / "solo.eslreplay").write_bytes(replay([("이순신", True), ("가토", True)], net=0))
    (folder / "computer.eslreplay").write_bytes(replay([("이순신", True), ("컴퓨터", False)]))
    (folder / "crashed.eslreplay").write_bytes(replay([("이순신", True), ("가토", True)], end=False))
    (folder / "notes.txt").write_text("x")

    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework/v4.0.30319/csc.exe"
    exe = work / "UploadTest.exe"
    src = [ROOT / "src" / n for n in ("ArenaUpload.cs", "ReplayFile.cs", "AppInfo.cs", "Settings.cs", "GameDownload.cs")]
    subprocess.run([str(csc), "/nologo", "/target:exe", "/codepage:65001", "/reference:System.Web.Extensions.dll", "/reference:System.IO.Compression.dll", "/reference:System.Drawing.dll",
                    "/reference:System.Windows.Forms.dll", f"/out:{exe}", str(Path(__file__).with_name("UploadTest.cs")),
                    *map(str, src)], check=True)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Site)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    out = subprocess.run([str(exe), str(folder), f"http://127.0.0.1:{server.server_address[1]}"],
                         capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)
    print(out.stdout, out.stderr)
    lines = out.stdout.split("--")[0].split()
    want = {"computer.eslreplay": "skipped:computer", "crashed.eslreplay": "skipped:format",
            "net.eslreplay": "created", "solo.eslreplay": "skipped:single"}
    got = dict(zip(lines[0::2], lines[1::2]))
    ok = got == want and len(GOT) == 1 and GOT[0][:3] == ("/api/esl/replays", "test-token", "net.eslreplay") \
        and GOT[0][3] == b"ESLRPL01" and "again" not in out.stdout
    print("uploads:", GOT)
    print("RESULT:", "OK" if ok else f"FAIL {got}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
