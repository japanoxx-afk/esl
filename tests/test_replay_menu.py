"""Playback leaves the main menu and the load screen the way the game does.  python tests/test_replay_menu.py EXE

Without it the pictures of those two screens stayed loaded: opening the game menu (Esc) at the end of a
replay showed a message box "GAMEMENU000", a second replay "GAMEMENU0000001" (native/esl_replay.c,
menuLeaveInstall). Checks that the two functions we call are the ones the game calls at those moments."""
import struct
import sys

import pefile


def main(path):
    m = pefile.PE(path, fast_load=True).get_memory_mapped_image()
    def at(va, n):
        return m[va - 0x400000:va - 0x400000 + n]
    def call_target(va):
        assert at(va, 1) in (b"\xE8", b"\xE9"), "%X is not a call" % va
        return (va + 5 + struct.unpack("<i", at(va + 1, 4))[0]) & 0xFFFFFFFF
    # the bytes native/esl_replay.c expects
    assert at(0x4950D0, 6) == bytes.fromhex("b9a00f0501e8")
    assert at(0x4D6BE0, 6) == bytes.fromhex("b978620801e9")
    # main menu 0x494BC0: "if an entry was chosen, call 0x4950D0", which frees picture 0x9E1DE0 when loaded
    assert at(0x4950A9, 3) == bytes.fromhex("6685f6") and call_target(0x4950B4) == 0x4950D0
    assert at(0x4950DA, 5) == bytes.fromhex("a1d4299e00") and at(0x4950E3, 5) == bytes.fromhex("68e01d9e00")
    # game menu 0x493FF0: complains "GAMEMENU000" when that picture is still loaded
    assert at(0x49400A, 5) == bytes.fromhex("a1d4299e00") and at(0x494016, 5) == bytes.fromhex("68f43b4f00")
    assert m[0xF3BF4:0xF3BFF] == b"GAMEMENU000"
    # load screen: 0x4D6A40 returned a choice -> 0x4D6BE0 (frees the two pictures 0x4D60B0 loaded)
    assert call_target(0x493D8E) == 0x4D6A40 and call_target(0x493DA1) == 0x4D6BE0
    assert call_target(0x4D6BE5) == 0x4D69A0
    print("OK")


if __name__ == "__main__":
    main(sys.argv[1])
