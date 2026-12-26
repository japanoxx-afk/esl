"""ESL 런처 화면 옵션 시험 (GitHub Actions windows, .github/workflows/esl-p2p.yml).

임시 폴더의 dxwnd.ini 로만 시험한다. 게임은 켜지 않는다. 런처 창 그림은 dist/launcher-window.png 에 남긴다.
"""
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent


def main():
    work = Path(tempfile.mkdtemp())
    (work / "ArenaSecret.cs").write_text('namespace Esl { static class ArenaSecret { internal const string Token=""; } }')
    csc = str(Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework/v4.0.30319/csc.exe")
    refs = ("System.Windows.Forms", "System.Drawing", "System.Web.Extensions", "System.Net.Http",
            "System.IO.Compression", "System.Management", "Microsoft.VisualBasic")
    exe = work / "WindowTest.exe"
    subprocess.run([csc, "/nologo", "/codepage:65001", "/platform:x86", "/target:exe", "/main:Esl.WindowTest",
                    *(f"/reference:{r}.dll" for r in refs), f"/resource:{ROOT / 'PATCHNOTES.md'},Esl.PatchNotes",
                    f"/out:{exe}", str(HERE / "WindowTest.cs"), str(work / "ArenaSecret.cs"),
                    *map(str, sorted((ROOT / "src").glob("*.cs")))], check=True)
    out = ROOT / "dist"
    out.mkdir(exist_ok=True)
    env = {**os.environ, "LOCALAPPDATA": str(work / "local")}
    return subprocess.run([str(exe), str(work / "game"), str(out / "launcher-window.png")], env=env, timeout=120).returncode


if __name__ == "__main__":
    sys.exit(main())
