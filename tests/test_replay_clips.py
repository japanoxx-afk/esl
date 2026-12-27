"""The calls playback skips: the three places where the game plays a hero clip, and the one that fills a command button.  python tests/test_replay_clips.py EXE

native/esl_replay.c (hookClip): during playback the clips of a hero being trained, dying and coming back
(gamejvi\\train*, die*, recover*) are not played. Each place picks the clip with 0x445930 (unit type, event)
and plays it with 0x4D45F0; only that second call is replaced, so what the game computes stays the same."""
import struct
import sys

import pefile

SITES = {0x409C5E: (0x409C1F, 4), 0x43FF56: (0x43FF31, 5), 0x47F774: (0x47F738, 6)}   # play: (pick, event)


def main(path):
    m = pefile.PE(path, fast_load=True).get_memory_mapped_image()
    def at(va, n):
        return m[va - 0x400000:va - 0x400000 + n]
    def call_target(va):
        assert at(va, 1) == b"\xE8", "%X is not a call" % va
        return (va + 5 + struct.unpack("<i", at(va + 1, 4))[0]) & 0xFFFFFFFF
    for play, (pick, event) in SITES.items():
        assert call_target(play) == 0x4D45F0, hex(play)
        assert at(play - 5, 5) == bytes.fromhex("b970e36100"), hex(play)        # mov ecx, 0x61E370 (the clip player)
        assert call_target(pick) == 0x445930, hex(pick)
        assert at(pick - 5, 5) == bytes.fromhex("b9d4248900"), hex(pick)
        before = at(pick - 16, 11)
        assert bytes([0x6A, event]) in before, "event %d at %X" % (event, pick)  # push <event>
    # nothing else plays a hero clip: the only other caller shows event 0x0B (not a unit)
    callers = [va for va in range(0x401000, 0x4E0000) if at(va, 1) == b"\xE8"
               and (va + 5 + struct.unpack("<i", at(va + 1, 4))[0]) & 0xFFFFFFFF == 0x4D45F0]
    assert sorted(callers) == sorted(list(SITES) + [0x4A8633]), [hex(c) for c in callers]
    assert at(0x4A8608, 2) == b"\x6A\x0B"
    # command buttons: 0x498E60 fills a slot with 0x4A3B00 at 0x498E9A; the two other callers clear all twelve
    slot = [va for va in range(0x401000, 0x4E0000) if at(va, 1) == b"\xE8"
            and (va + 5 + struct.unpack("<i", at(va + 1, 4))[0]) & 0xFFFFFFFF == 0x4A3B00]
    assert slot == [0x498E9A, 0x498F05, 0x49BA91], [hex(c) for c in slot]
    for clear in (0x498F05, 0x49BA91):
        assert at(clear - 14, 9) == bytes.fromhex("6a006a006a006a0056"), hex(clear)   # push 0 x4, push esi (slot)
    assert at(0x4A3B63, 8) == bytes.fromhex("6689944196 0c0000".replace(" ", ""))     # slots at +0xC96 of 0x892410
    assert 0x892F00 <= 0x892410 + 0xC96 < 0x899400                                    # inside hashSkip
    # background music (src/GameConfig.cs): settings block 0x669590, 0x75 dwords = config.hq; +8 switches the music
    assert at(0x416534, 5) == bytes.fromhex("b975000000") and at(0x416550, 3) == bytes.fromhex("894208")   # default on
    for site, play in ((0x41B7AF, 0x41B7B7), (0x42497B, 0x424984)):                   # battle start, load / playback
        assert struct.unpack("<I", at(site + 2, 4))[0] == 0x669598, hex(site)
        assert call_target(play) == 0x406500, hex(play)
    assert at(0x4D2300, 5) == bytes.fromhex("a198956600")                             # the check box of the settings screen
    print("OK")


if __name__ == "__main__":
    main(sys.argv[1])
