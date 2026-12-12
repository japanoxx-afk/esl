"""경기 중계만 띄운다 (로비 없이) — native/test/run.py 의 DirectPlay 시험용.

    python server/relay_only.py --port 16120 --log out/server.log
NAS 에서는 로비 서버(esl_nas_server.py)가 같은 Relay 를 함께 띄운다.
"""
import argparse
import asyncio
import logging
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from esl_relay import Relay  # noqa: E402


async def serve(host, port):
    relay = Relay()
    server = await asyncio.start_server(relay.connection, host, port, limit=8192)
    await asyncio.get_running_loop().create_datagram_endpoint(lambda: relay, local_addr=(host, port))
    logging.getLogger("hqnet").info("relay only: TCP+UDP %s", port)
    async with server:
        await server.serve_forever()


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--host", default="0.0.0.0")
    p.add_argument("--port", type=int, default=6120)
    p.add_argument("--log")
    a = p.parse_args()
    handlers = [logging.StreamHandler()]
    if a.log:
        Path(a.log).parent.mkdir(parents=True, exist_ok=True)
        handlers.append(logging.FileHandler(a.log, encoding="utf-8"))
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s", handlers=handlers)
    try:
        asyncio.run(serve(a.host, a.port))
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
