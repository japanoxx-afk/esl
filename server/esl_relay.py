# Canonical copy of the ESL relay. The NAS bundle (game-servers/esl-live/app/esl_relay.py) copies this file.
"""ESL 경기 중계 (Relay) — 천년의신화 NAS 서버(japanoxx-afk/rts-arena-launcher deploy/mmyth-live 1.9)의 중계를 그대로 옮겼다.

DirectPlay 는 참가자마다 TCP 2300~·UDP 2350~ 을 열고 **서로에게** 접속한다 → 공유기 뒤에서는 포트를 열지 않으면 방에
들어갈 수 없다. 게임 쪽 보조 코드(ESL 런처 훅 DLL 에 넣은 mmp2p)가 DirectPlay 의 소켓 호출을 받아 모든 연결을 이 서버로
돌린다. 게임은 밖으로 나가는 연결만 쓰므로 공유기 설정이 필요 없다. 규약은 mmyth 와 같다 (보조 코드를 그대로 쓰기 위해):

  - 조종 연결 (TCP):  게임 "CTL 1" → 서버 "OK <가상 IP> <토큰> <키> <서버가 본 IP>".  가상 IP = 10.207.x.y
    "ENUM <방장 공인 IP> <hex>" → 그 공인 IP 의 게임들에게 "ENUM <보낸 사람 가상 IP> <hex>", 보낸 쪽에 "ENUMR <IP> <수> [가상 IP]"
    "PING" → "PONG"
  - 연결 (TCP):  "OUT <토큰> <상대 가상 IP> <상대 포트> <내 포트>" + 자료 → 상대 조종 연결에 "IN <번호> <보낸 가상 IP> <포트> <받는 포트>"
    → 상대가 새 연결로 "ACC <토큰> <번호>" → 둘을 잇는다.
  - UDP:  "MMR" + 종류.  01 등록 [키 4][포트 2] → 02.  03 보내기 [키 4][상대 가상 IP 4][상대 포트 2][내 포트 2][자료]
    → 상대에게 04 [보낸 가상 IP 4][포트 2][받는 포트 2][자료].

로비와 이어지는 곳은 self.lobby (LobbyView) 하나: 로비 접속 주소들과 '아직 시작 안 한 방의 방장 주소들' 만 묻는다.
"""
import asyncio
import logging
import os
import socket
import struct
import time

LOG = logging.getLogger("hqnet")
VIP_NET = (10, 207)                              # 가상 IP 10.207.x.y (보조 DLL 과 같은 값)
KEEPALIVE = (60, 20, 4)


def keepalive(writer):
    sock = writer.get_extra_info("socket")
    if sock is None:
        return
    try:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_KEEPALIVE, 1)
        for name, value in zip(("TCP_KEEPIDLE", "TCP_KEEPINTVL", "TCP_KEEPCNT"), KEEPALIVE):
            if hasattr(socket, name):
                sock.setsockopt(socket.IPPROTO_TCP, getattr(socket, name), value)
    except OSError:
        pass


class LobbyView:
    """HQnet 로비(hqnet_lobby.HQnetLobby)에서 중계가 필요한 것만 읽는다."""

    def __init__(self, lobby):
        self.lobby = lobby

    def session_ips(self) -> set:
        return {s.addr[0] for s in list(self.lobby.sessions) if getattr(s, "addr", None)}

    def open_host_ips(self) -> set:
        """아직 시작 안 한(방 목록에서 '설정중'·'만원') 방의 방장 주소."""
        out = set()
        for g in list(self.lobby.games.values()):
            try:
                if not g.is_playing():
                    out.add(g.host_ip)
            except Exception:
                out.add(getattr(g, "host_ip", None))
        return out

    def online(self) -> int:
        return sum(1 for s in list(self.lobby.sessions) if getattr(s, "username", "") not in ("", "guest"))

    def rooms(self) -> int:
        return len(self.lobby.games)


class RelayClient:
    def __init__(self, vip, public_ip, writer):
        self.vip, self.public_ip, self.writer = vip, public_ip, writer
        self.token = os.urandom(16).hex()
        self.key = os.urandom(4)
        self.udp = {}                            # 게임의 UDP 포트 → 서버가 본 주소
        self.early = {}                          # 아직 등록 안 된 UDP 포트로 온 것 → [(시각, 자료)] (등록되면 넘긴다)
        self.streams = 0

    def tell(self, line: str):
        try:
            self.writer.write(line.encode("ascii") + b"\n")
        except (ConnectionError, OSError, RuntimeError):
            pass


class Relay(asyncio.DatagramProtocol):
    """경기 중계: DirectPlay 의 TCP 연결·UDP 를 접속자 사이에 이어 준다 (머리말 참고)."""
    MAGIC = b"MMR"
    PENDING_SECONDS = 15.0
    MAX_CLIENTS = 2000

    def __init__(self):
        self.clients = {}                        # 가상 IP(글자) → RelayClient
        self.by_token, self.by_key = {}, {}
        self.pending = {}                        # 번호 → (받는 사람, Future)
        self.next_stream = 0
        self.next_vip = 0
        self.transport = None
        self.lobby = None                        # 로비 (방장 주소 ↔ 중계 접속 대조용)
        self.stats = {"streams": 0, "bytes": 0, "datagrams": 0, "enums": 0, "enum_misses": 0, "enum_orphans": 0,
                      "streams_unanswered": 0, "datagrams_early": 0, "datagrams_dropped": 0}

    # --- 가상 IP ---
    def _allocate(self) -> str:
        for _ in range(65000):
            self.next_vip = self.next_vip % 65000 + 1
            vip = f"{VIP_NET[0]}.{VIP_NET[1]}.{self.next_vip >> 8}.{self.next_vip & 255}"
            if vip not in self.clients:
                return vip
        raise RuntimeError("가상 IP 가 모자란다")

    # --- TCP ---
    async def connection(self, reader, writer):
        peer = writer.get_extra_info("peername") or ("?", 0)
        try:
            keepalive(writer)
            line = (await asyncio.wait_for(reader.readline(), 10)).decode("ascii", "replace").split()
            if not line:
                return
            if line[0] == "CTL":
                await self._control(reader, writer, peer[0])
            elif line[0] == "OUT" and len(line) >= 5:
                await self._outgoing(reader, writer, line)
            elif line[0] == "ACC" and len(line) >= 3:
                self._accepted(reader, writer, line)
                writer = None                    # 이어 준 쪽이 닫는다
        except (asyncio.TimeoutError, ConnectionError, OSError, ValueError, asyncio.LimitOverrunError):
            pass
        finally:
            if writer is not None:
                writer.close()

    async def _control(self, reader, writer, public_ip):
        if len(self.clients) >= self.MAX_CLIENTS:
            return
        client = RelayClient(self._allocate(), public_ip, writer)
        self.clients[client.vip] = self.by_token[client.token] = self.by_key[client.key] = client
        client.tell(f"OK {client.vip} {client.token} {client.key.hex()} {public_ip}")
        LOG.info("relay: %s = %s", client.vip, public_ip)
        try:
            while True:
                raw = await asyncio.wait_for(reader.readline(), 90)
                if not raw:
                    break
                words = raw.decode("ascii", "replace").split()
                if not words:
                    continue
                if words[0] == "PING":
                    client.tell("PONG")
                elif words[0] == "ENUM" and len(words) == 3 and len(words[2]) <= 2048:
                    self.stats["enums"] += 1
                    targets = self.enum_targets(client, words[1])
                    for other in targets:
                        other.tell(f"ENUM {client.vip} {words[2]}")
                    if not targets:
                        self.stats["enum_misses"] += 1
                    # 0 = 그 주소에 중계를 쓰는 게임이 없다 → 게임이 직접 보낸다. 있으면 그 게임의 가상 IP 도 알려 준다 (1.9):
                    # DirectPlay 는 방장의 공인 주소:게임 포트로도 바로 접속한다 → 게임 쪽이 그 연결을 가상 IP(중계)로 돌린다.
                    client.tell(f"ENUMR {words[1]} {len(targets)}" + (f" {targets[0].vip}" if targets else ""))
        finally:
            for table, key in ((self.clients, client.vip), (self.by_token, client.token), (self.by_key, client.key)):
                table.pop(key, None)
            LOG.info("relay: %s 나감 (연결 %d개)", client.vip, client.streams)

    def has(self, public_ip) -> bool:
        """그 공인 주소에서 중계에 붙어 있는 게임이 있는가."""
        return any(c.public_ip == public_ip for c in self.clients.values())

    def orphans(self, exclude=None) -> list:
        """중계에는 붙어 있는데 그 주소가 로비 접속 주소 어느 것과도 다른 게임들.
        통신사 공유 주소(CGNAT)·이중 회선에서는 로비(6114)와 중계(6116) 연결이 서로 다른 공인 주소로 나갈 수 있다."""
        if self.lobby is None:
            return []
        known = self.lobby.session_ips()
        return [c for c in self.clients.values() if c is not exclude and c.udp and c.public_ip not in known]

    def enum_targets(self, client, public_ip) -> list:
        """방 찾기 요청을 받을 게임들: 그 공인 주소에서 중계에 붙은 게임. 하나도 없는데 로비에는 그 주소의 방장이 있으면,
        로비 주소와 짝이 안 맞는 중계 접속(orphans)에게 보낸다 — 방을 연 게임만 답하므로 엉뚱한 사람이 받아도 해가 없다."""
        targets = [c for c in self.clients.values() if c is not client and c.public_ip == public_ip and c.udp]
        if targets or self.lobby is None:
            return targets
        if public_ip in self.lobby.open_host_ips():
            targets = self.orphans(exclude=client)
            if targets:
                self.stats["enum_orphans"] += 1
                LOG.info("relay: ENUM %s → 주소가 다른 중계 접속 %d개 (%s)", public_ip, len(targets),
                         ", ".join(c.public_ip for c in targets))
        return targets

    async def _outgoing(self, reader, writer, line):
        source, target = self.by_token.get(line[1]), self.clients.get(line[2])
        if source is None or target is None:
            return
        self.next_stream += 1
        number = self.next_stream
        ready = asyncio.get_running_loop().create_future()
        self.pending[number] = (target, ready)
        target.tell(f"IN {number} {source.vip} {int(line[4])} {int(line[3])}")
        LOG.info("relay: 연결 %d %s → %s:%s", number, source.vip, target.vip, line[3])
        try:
            far_reader, far_writer = await asyncio.wait_for(ready, self.PENDING_SECONDS)
        except asyncio.TimeoutError:
            self.stats["streams_unanswered"] += 1
            LOG.info("relay: 연결 %d — %s 가 받지 않음 (%.0f초)", number, target.vip, self.PENDING_SECONDS)
            raise
        finally:
            self.pending.pop(number, None)
        source.streams += 1
        self.stats["streams"] += 1
        try:
            await asyncio.gather(self._pipe(reader, far_writer), self._pipe(far_reader, writer))
        finally:
            far_writer.close()

    def _accepted(self, reader, writer, line):
        client = self.by_token.get(line[1])
        waiting = self.pending.get(int(line[2]))
        if client is None or waiting is None or waiting[0] is not client or waiting[1].done():
            writer.close()
            return
        waiting[1].set_result((reader, writer))

    async def _pipe(self, reader, writer):
        try:
            while True:
                data = await reader.read(65536)
                if not data:
                    break
                self.stats["bytes"] += len(data)
                writer.write(data)
                await writer.drain()
        except (ConnectionError, OSError):
            pass
        finally:
            try:
                writer.close()
            except (ConnectionError, OSError, RuntimeError):
                pass

    # --- UDP ---
    def connection_made(self, transport):
        self.transport = transport

    def datagram_received(self, data, addr):
        if len(data) < 10 or data[:3] != self.MAGIC:
            return
        kind, client = data[3], self.by_key.get(data[4:8])
        if client is None:
            return
        if kind == 1:
            port, = struct.unpack_from(">H", data, 8)
            client.udp[port] = addr
            self.transport.sendto(self.MAGIC + b"\x02", addr)
            self._flush_early(client, port)
        elif kind == 3 and len(data) >= 16:
            target = self.clients.get(".".join(str(b) for b in data[8:12]))
            to_port, from_port = struct.unpack_from(">HH", data, 12)
            if from_port not in client.udp:
                client.udp[from_port] = addr
                self._flush_early(client, from_port)
            client.udp[from_port] = addr
            if target is None:
                self.stats["datagrams_dropped"] += 1
                return
            packet = (self.MAGIC + b"\x04" + socket.inet_aton(client.vip)
                      + struct.pack(">HH", from_port, to_port) + data[16:])
            where = target.udp.get(to_port)
            if where is not None:
                self.stats["datagrams"] += 1
                self.transport.sendto(packet, where)
            else:
                # 받는 쪽 게임이 그 UDP 포트를 아직 등록하지 않았다: DirectPlay 는 참가 요청(TCP)을 보낸 **뒤에** UDP 를 묶는다
                # → 방장의 답이 등록보다 먼저 오면 버려져 참가자가 'Host를 기다리고 있습니다' 에서 멈췄다 (2026-12-05).
                # 잠깐 맡아 두었다가 등록되는 즉시 넘긴다.
                now = time.monotonic()
                queue = [x for x in target.early.get(to_port, []) if now - x[0] < self.EARLY_SECONDS]
                if len(queue) < self.EARLY_MAX:
                    queue.append((now, packet))
                    self.stats["datagrams_early"] += 1
                else:
                    self.stats["datagrams_dropped"] += 1
                target.early[to_port] = queue

    EARLY_SECONDS, EARLY_MAX = 5.0, 64

    def _flush_early(self, client, port):
        queue = client.early.pop(port, None)
        where = client.udp.get(port)
        if not queue or where is None:
            return
        now = time.monotonic()
        for at, packet in queue:
            if now - at < self.EARLY_SECONDS:
                self.stats["datagrams"] += 1
                self.transport.sendto(packet, where)

    def summary(self) -> dict:
        return {"clients": len(self.clients), "addresses": len({c.public_ip for c in self.clients.values()}), **self.stats}
