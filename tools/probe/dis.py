"""A disassembler for EarthBound's text/event control-code scripts.

Prints the script at a given 24-bit address as a list of opcodes with their operands, so that the
cartridge's own scripts can be read without guessing at their meaning.

    python3 -I tools/probe/dis.py EF79EF 30
"""

import sys
import os

ROOT = os.path.expanduser("~/.local/share/godot/app_userdata/Project EarthBound/earthbound/cartridge")


def _bank(name):
    with open(os.path.join(ROOT, name + ".bin"), "rb") as handle:
        return handle.read()


def read(address, length):
    bank = (address >> 16) & 0xFF
    if bank < 0x40:
        bank |= 0xC0
    data = _bank("%02X" % bank)
    offset = address & 0xFFFF
    return data[offset:offset + length]


# The operand shape of each opcode: how many bytes it takes and how they are read.
OPS = {
    0x00: ("line", "none"), 0x01: ("para", "none"), 0x02: ("end", "none"),
    0x03: ("waitclear", "none"), 0x04: ("setflag", "word"), 0x05: ("clrflag", "word"),
    0x06: ("jmpset", "word+addr"), 0x07: ("loadflag", "word"), 0x08: ("call", "addr"),
    0x09: ("switch", "byte+table"), 0x0A: ("jmp", "addr"), 0x0B: ("teq", "byte"),
    0x0C: ("tne", "byte"), 0x0D: ("copyreg", "byte"), 0x0E: ("setsec", "byte"),
    0x0F: ("incsec", "none"), 0x10: ("pause", "byte"), 0x11: ("choicemenu", "none"),
    0x12: ("clearline", "none"), 0x13: ("wait", "none"), 0x14: ("waitkeep", "none"),
    0x18: ("window", "byte"), 0x19: ("menu", "byte"), 0x1A: ("window2", "byte"),
    0x1B: ("regop", "byte"), 0x1C: ("print", "byte"), 0x1D: ("itemop", "byte"),
    0x1E: ("special", "byte"), 0x1F: ("world", "byte"),
}


def disasm(address, count=40):
    pc = address
    out = []
    for _ in range(count):
        byte = read(pc, 1)[0]
        if byte >= 0x50:
            text = ""
            at = pc
            while True:
                c = read(at, 1)[0]
                if c < 0x50:
                    break
                text += chr(c - 0x30)
                at += 1
            out.append("%06X: text %r" % (pc, text))
            pc = at
            continue
        if byte in (0x15, 0x16, 0x17):
            out.append("%06X: compressed table%d[%02X]" % (pc, byte - 0x15, read(pc + 1, 1)[0]))
            pc += 2
            continue
        name, shape = OPS.get(byte, ("op%02X" % byte, "none"))
        operand = ""
        size = 1
        if shape == "byte":
            operand = "%02X" % read(pc + 1, 1)[0]
            size = 2
        elif shape == "word":
            operand = "%04X" % (read(pc + 1, 1)[0] | (read(pc + 2, 1)[0] << 8))
            size = 3
        elif shape == "addr":
            a = read(pc + 1, 1)[0] | (read(pc + 2, 1)[0] << 8) | (read(pc + 3, 1)[0] << 16)
            operand = "%06X" % a
            size = 4
        elif shape == "dword":
            operand = " ".join("%02X" % c for c in read(pc + 1, 4))
            size = 5
        elif shape == "word+addr":
            w = read(pc + 1, 1)[0] | (read(pc + 2, 1)[0] << 8)
            a = read(pc + 3, 1)[0] | (read(pc + 4, 1)[0] << 8) | (read(pc + 5, 1)[0] << 16)
            operand = "flag=%04X target=%06X" % (w, a)
            size = 6
        elif shape == "byte+table":
            operand = "%d entries" % read(pc + 1, 1)[0]
            size = 2 + read(pc + 1, 1)[0] * 4
        out.append("%06X: %s %s" % (pc, name, operand))
        pc += size
    return out


if __name__ == "__main__":
    start = int(sys.argv[1], 16)
    how_many = int(sys.argv[2]) if len(sys.argv) > 2 else 40
    print("\n".join(disasm(start, how_many)))
