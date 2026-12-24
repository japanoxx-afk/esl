"""Does anything the launcher changes reach the game's network sync?  python tests/test_sync.py "[ESL]Syw2plus.exe"

The game checks sync itself: every turn message carries the low 4 bits of the random state at the
start of the tick ([0x8924C8], put in at 0x43ACAC); 0x43B410 compares the other players' values with
its own and 0x4390A0 then shows "the computers are out of sync". So a network game goes out of sync
exactly when the random state (0x8924C4, advanced inline in many functions) is used differently.

Checked on the executable (direct calls only - calls through pointers are not followed):
 1. the random state is advanced only by the simulation step (0x41CB40), by the map generator / editor
    and by two table-driven routines; nothing reachable from drawing, scrolling, the minimap, the
    frame output, saving or the hero selection advances it;
 2. no code address the wide screen (native/esl_wide.c) patches lies in a function the simulation step
    reaches (it only calls the surface lock/unlock);
 3. the simulation does read the view rectangle (map -> screen coordinates, 0x4A4730/0x4A47F0/0x4A45B0)
    - listed, with the callers: positions for drawing, and one line trace that only uses differences;
 4. 0x43B410, which native/esl_replay.c calls once a frame (syncWatch), is the function described
    above: run in Unicorn on a made-up table it answers 1 for equal and 0 for different values.
"""
import bisect, collections, glob, os, re, struct, sys

import pefile
from capstone import CS_ARCH_X86, CS_MODE_32, Cs
from capstone.x86 import X86_OP_IMM, X86_OP_MEM

RNG = 0x8924C4
SIM_STEP = 0x41CB40
VIEW = (0xB3AC80, 0xB3AC90)
# the frame loop and the hero clip player run a frame loop of their own: not part of one simulation step
OUTSIDE = {0x4D45F0, 0x423150, 0x4245D0}
PER_FRAME = {"hud": 0x41C020, "frame output": 0x41C370, "terrain": 0x41BF80, "terrain copy": 0x41BF20,
             "minimap": 0x4324E0, "scroll": 0x41D020, "pointer": 0x41F5F0, "panel": 0x48EC30,
             "tick gate": 0x41C970, "network poll": 0x452330, "frame start": 0x4163F0,
             "save": 0x440C20, "select group": 0x417080, "select": 0x40F7D0, "camera to unit": 0x49BA80}
# called only when word [0xB93988] == 1 (map editor): from the input handler (0x41E242) and the HUD (0x41C342)
EDITOR_ONLY = {0x4A57A0, 0x4A6370}


def load(path):
    pe = pefile.PE(path, fast_load=True)
    text = pe.sections[0]
    base = pe.OPTIONAL_HEADER.ImageBase + text.VirtualAddress
    md = Cs(CS_ARCH_X86, CS_MODE_32)
    md.detail = True
    md.skipdata = True
    ins = []
    for i in md.disasm(text.get_data()[:text.Misc_VirtualSize], base):
        if i.mnemonic == ".byte":
            continue
        mem, call, writes, imms = [], None, False, []
        for n, o in enumerate(i.operands):
            if o.type == X86_OP_MEM and o.mem.base == 0 and o.mem.index == 0:
                mem.append(o.mem.disp & 0xFFFFFFFF)
                writes = writes or (n == 0 and i.mnemonic == "mov")
            if o.type == X86_OP_IMM:
                if i.mnemonic == "call":
                    call = o.imm & 0xFFFFFFFF
                elif not i.mnemonic.startswith("j"):
                    imms.append(o.imm & 0xFFFFFFFF)
        ins.append((i.address, mem, call, writes, i.mnemonic, imms))
    return pe, ins


def graph(pe, ins):
    """Function starts: call targets, and addresses stored as pointers (tables in the data sections,
    immediates in the code) that follow the end of another function."""
    index = {a: k for k, (a, _, _, _, _, _) in enumerate(ins)}
    lo, hi = ins[0][0], ins[-1][0]
    def follows_an_end(a):
        k = index.get(a)
        return bool(k) and ins[k - 1][4] in ("ret", "int3", "nop", "jmp")
    starts = {c for _, _, c, _, _, _ in ins if c}
    for section in pe.sections[1:3]:
        data = section.get_data()
        for o in range(0, len(data) - 3, 4):
            v = struct.unpack_from("<I", data, o)[0]
            if lo <= v <= hi and follows_an_end(v):
                starts.add(v)
    starts |= {v for _, _, _, _, _, imms in ins for v in imms if lo <= v <= hi and follows_an_end(v)}
    starts = sorted(starts)
    def fn(a):
        k = bisect.bisect_right(starts, a) - 1
        return starts[k] if k >= 0 else a
    calls = collections.defaultdict(set)
    for a, _, c, _, _, _ in ins:
        if c:
            calls[fn(a)].add(c)
    return fn, calls


def reach(calls, root, stop):
    seen, todo = set(), [root]
    while todo:
        f = todo.pop()
        if f in seen or f in stop:
            continue
        seen.add(f)
        todo += calls.get(f, ())
    return seen


def emulate_check(pe):
    from unicorn import UC_ARCH_X86, UC_MODE_32, Uc
    from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_ECX, UC_X86_REG_ESP
    image = pe.get_memory_mapped_image()
    def run(mine, theirs):
        mu = Uc(UC_ARCH_X86, UC_MODE_32)
        mu.mem_map(0x400000, 0xD00000)
        mu.mem_write(0x400000, image[:0xE4000])
        mu.mem_map(0x10000, 0x10000)
        obj, me, other = 0x632C08, 2, 5
        mu.mem_write(0xB63FC4, struct.pack("<I", me))
        for slot, (frame, check) in ((me, mine), (other, theirs)):
            mu.mem_write(obj + 0x704 + slot * 15 * 4, struct.pack("<I", frame))
            mu.mem_write(obj + 0x524 + slot * 15 * 4, struct.pack("<I", check))
        mu.mem_write(0x18000, struct.pack("<II", 0x10000, other))
        mu.reg_write(UC_X86_REG_ESP, 0x18000)
        mu.reg_write(UC_X86_REG_ECX, obj)
        mu.mem_write(0x10000, b"\xF4")
        mu.emu_start(0x43B410, 0x10000, count=2000)
        return mu.reg_read(UC_X86_REG_EAX)
    assert run((120, 7), (120, 7)) == 1, "equal values must pass"
    assert run((120, 7), (120, 9)) == 0, "different values of the same frame must fail"
    assert run((120, 7), (121, 9)) == 1, "another frame is not compared"


def main(path):
    pe, ins = load(path)
    fn, calls = graph(pe, ins)
    image = pe.get_memory_mapped_image()
    assert image[0x3B410:0x3B41C] == bytes.fromhex("538b5c2408558b2dc43fb600"), "0x43B410 is not the sync check"
    assert image[0x3AC9F:0x3ACAA] == bytes.fromhex("8b15c8248900" "8bcb" "83e20f"), "0x43AC9F does not send the random state"

    users = {fn(a) for a, mem, _, writes, _, _ in ins if writes and mem and mem[0] == RNG}
    sim = reach(calls, SIM_STEP, OUTSIDE)
    assert len(users) > 40 and SIM_STEP in users, "random state not found"
    print("random state: advanced by %d functions, %d of them in the simulation step" % (len(users), len(users & sim)))
    for name, root in PER_FRAME.items():
        hit = reach(calls, root, OUTSIDE | {SIM_STEP} | EDITOR_ONLY) & users
        assert not hit, "%s (%X) reaches the random state through %s" % (name, root, ", ".join("%X" % h for h in sorted(hit)))
    print("per-frame code (%s): none of it advances the random state" % ", ".join(PER_FRAME))

    here = os.path.dirname(os.path.abspath(__file__))
    wide = open(os.path.join(here, "..", "native", "esl_wide.c"), encoding="utf-8").read()
    sites = sorted({int(x, 16) for x in re.findall(r"0x00(4[0-9A-Fa-f]{5})u\b", wide)})
    lock = {0x464EC0, 0x465080}   # called, not patched
    inside = [a for a in sites if fn(a) in sim and a not in lock]
    assert len(sites) > 100 and not inside, "wide screen patches code of the simulation step: %s" % ["%X" % a for a in inside]
    assert not [a for a in sites if fn(a) in users], "wide screen patches a function that advances the random state"
    print("wide screen: %d code addresses, none in a function of the simulation step" % len(sites))

    view = sorted({fn(a) for a, mem, _, _, _, _ in ins if any(VIEW[0] <= m < VIEW[1] for m in mem)} & sim)
    print("simulation step reads the view rectangle in:", ", ".join("%X" % f for f in view))
    assert set(view) <= {0x4A45B0, 0x4A4730, 0x4A47F0, 0x4A5590}, "a new reader of the view rectangle: look at it"
    for f in view:
        assert not reach(calls, f, OUTSIDE) & users

    try:
        emulate_check(pe)
        print("0x43B410: 1 for equal, 0 for different values of the same frame")
    except ImportError:
        print("0x43B410: not run (no unicorn)")
    print("OK")


if __name__ == "__main__":
    main(sys.argv[1])
