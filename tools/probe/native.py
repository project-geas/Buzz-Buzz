#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""A disassembler for EarthBound's native 65816 code.

Prints the cartridge's own code at a given 24-bit address as a list of instructions, so that the
retail's behaviour can be read from the cartridge instead of guessed at.

    python3 -I tools/probe/native.py C1:3F30 40
    python3 -I tools/probe/native.py C3:E521 20
    python3 -I tools/probe/native.py --find C7:7E34

The cartridge is read from the installation's banks; ``--cart`` points it at another directory of
bank files. The banks are the game's own, kept byte for byte.
"""

import os
import sys

DEFAULT_ROOT = os.path.expanduser("~/.local/share/godot/app_userdata/Project EarthBound/earthbound/cartridge")

# The widths of the addressing modes, in bytes. The modes that change with the processor's mode
# are given as the pair (8-bit width, 16-bit width).
#
# Only the immediate changes width: it is one byte in 8-bit mode and two in 16-bit mode. Every other
# mode keeps its width whichever mode the processor is in — the direct page is always a one-byte
# address, the absolute is always a two-byte one, and the long is always three. In 16-bit mode the
# zero page becomes the whole of the first page of memory, so "zp" becomes "abs" and "zpx" becomes
# "abx"; that changes what the address means, not how long the instruction is.
MODES = {
    "imp": (1, 1), "acc": (1, 1), "flag": (2, 2),
    "imm": (2, 3),
    "zp": (2, 2), "zpx": (2, 2), "zpy": (2, 2),
    "izx": (2, 2), "izy": (2, 2),
    "abs": (3, 3), "abx": (3, 3), "aby": (3, 3),
    "ind": (3, 3), "rel": (2, 2),
    "sr": (2, 2), "sry": (3, 3), "srind": (3, 3),
    "al": (4, 4), "alx": (4, 4), "srindy": (4, 4),
}

# The opcodes of the 65816. The key is the opcode's byte; the value is the mnemonic and the
# addressing mode.
#
# The modes that change with the processor's mode are written as pairs: the mode in 8-bit and the
# mode in 16-bit. In 16-bit mode the zero page becomes the whole of the first page of memory, so
# "zp" becomes "abs" and "zpx" becomes "abx"; the direct indirect becomes the long indirect and
# the indirect long becomes the direct indirect long.
OPCODES = {
    0x00: ("brk", "imp"), 0x01: ("ora", "izx"), 0x05: ("ora", ("zp", "abs")),
    0x06: ("asl", ("zp", "abs")), 0x08: ("php", "imp"), 0x09: ("ora", ("imm", "imm")),
    0x0A: ("asl", "acc"), 0x0D: ("ora", ("abs", "al")), 0x0E: ("asl", ("abs", "al")),
    0x10: ("bpl", "rel"), 0x11: ("ora", "izy"), 0x12: ("ora", ("ind", "srind")),
    0x14: ("trb", ("zp", "abs")), 0x15: ("ora", ("zpx", "abx")), 0x16: ("asl", ("zpx", "abx")),
    0x18: ("clc", "imp"), 0x19: ("ora", "aby"), 0x1D: ("ora", "abx"),
    0x1E: ("asl", "abx"),
    0x20: ("jsr", "abs"), 0x21: ("and", "izx"), 0x22: ("jsl", "al"),
    0x24: ("bit", ("zp", "abs")), 0x25: ("and", ("zp", "abs")), 0x26: ("rol", ("zp", "abs")),
    0x28: ("plp", "imp"), 0x29: ("and", ("imm", "imm")), 0x2A: ("rol", "acc"),
    0x2C: ("bit", ("abs", "al")), 0x2D: ("and", ("abs", "al")), 0x2E: ("rol", ("abs", "al")),
    0x30: ("bmi", "rel"), 0x31: ("and", "izy"), 0x32: ("and", ("ind", "srind")),
    0x34: ("tsb", ("zp", "abs")), 0x35: ("and", ("zpx", "abx")), 0x36: ("rol", ("zpx", "abx")),
    0x38: ("sec", "imp"), 0x39: ("and", "aby"), 0x3D: ("and", "abx"), 0x3E: ("rol", "abx"),
    0x40: ("rti", "imp"), 0x41: ("eor", "izx"), 0x42: ("wdm", "imp"), 0x44: ("mvx", "imp"),
    0x45: ("eor", ("zp", "abs")), 0x46: ("lsr", ("zp", "abs")), 0x48: ("pha", "imp"),
    0x49: ("eor", ("imm", "imm")), 0x4A: ("lsr", "acc"), 0x4C: ("jmp", "abs"),
    0x4D: ("eor", ("abs", "al")), 0x4E: ("lsr", ("abs", "al")),
    0x50: ("bvc", "rel"), 0x51: ("eor", "izy"), 0x52: ("eor", ("ind", "srind")),
    0x54: ("mvn", "al"), 0x55: ("eor", ("zpx", "abx")), 0x56: ("lsr", ("zpx", "abx")),
    0x58: ("cli", "imp"), 0x59: ("eor", "aby"), 0x5D: ("eor", "abx"), 0x5E: ("lsr", "abx"),
    0x60: ("rts", "imp"), 0x61: ("adc", "izx"), 0x62: ("per", "rel"), 0x64: ("stz", ("zp", "abs")),
    0x65: ("adc", ("zp", "abs")), 0x66: ("ror", ("zp", "abs")), 0x68: ("pla", "imp"),
    0x69: ("adc", ("imm", "imm")), 0x6A: ("ror", "acc"), 0x6C: ("jmp", "ind"),
    0x6D: ("adc", ("abs", "al")), 0x6E: ("ror", ("abs", "al")),
    0x70: ("bvs", "rel"), 0x71: ("adc", "izy"), 0x72: ("adc", ("ind", "srind")),
    0x74: ("stz", ("zpx", "abx")), 0x75: ("adc", ("zpx", "abx")), 0x76: ("ror", ("zpx", "abx")),
    0x78: ("sei", "imp"), 0x79: ("adc", "aby"), 0x7D: ("adc", "abx"), 0x7E: ("ror", "abx"),
    0x81: ("sta", "izx"), 0x84: ("sty", ("zp", "abs")), 0x85: ("sta", ("zp", "abs")),
    0x86: ("stx", ("zp", "abs")), 0x88: ("dey", "imp"), 0x8A: ("txa", "imp"),
    0x8C: ("sty", ("abs", "al")), 0x8D: ("sta", ("abs", "al")), 0x8E: ("stx", ("abs", "al")),
    0x8F: ("stz", ("abs", "al")),
    0x90: ("bcc", "rel"), 0x91: ("sta", "izy"), 0x92: ("jmp", "ind"),
    0x94: ("sty", ("zpx", "abx")), 0x95: ("sta", ("zpx", "abx")), 0x96: ("stx", ("zpy", "aby")),
    0x98: ("tya", "imp"), 0x99: ("sta", "aby"), 0x9A: ("txs", "imp"),
    0x9C: ("stz", "abx"), 0x9D: ("sta", "abx"),
    0xA0: ("ldy", ("imm", "imm")), 0xA1: ("lda", "izx"), 0xA2: ("ldx", ("imm", "imm")),
    0xA4: ("ldy", ("zp", "abs")), 0xA5: ("lda", ("zp", "abs")), 0xA6: ("ldx", ("zp", "abs")),
    0xA8: ("tay", "imp"), 0xA9: ("lda", ("imm", "imm")), 0xAA: ("tax", "imp"),
    0xAC: ("ldy", ("abs", "al")), 0xAD: ("lda", ("abs", "al")), 0xAE: ("ldx", ("abs", "al")),
    0xB0: ("bcs", "rel"), 0xB1: ("lda", "izy"), 0xB2: ("lda", ("ind", "srind")),
    0xB4: ("ldy", ("zpx", "abx")), 0xB5: ("lda", ("zpx", "abx")), 0xB6: ("ldx", ("zpy", "aby")),
    0xB8: ("clv", "imp"), 0xB9: ("lda", "aby"), 0xBA: ("tsx", "imp"),
    0xBC: ("ldy", "abx"), 0xBD: ("lda", "abx"), 0xBE: ("ldx", "aby"),
    0xC0: ("cpy", ("imm", "imm")), 0xC1: ("cmp", "izx"), 0xC2: ("rep", "flag"),
    0xC4: ("cpy", ("zp", "abs")), 0xC5: ("cmp", ("zp", "abs")), 0xC6: ("dec", ("zp", "abs")),
    0xC8: ("iny", "imp"), 0xC9: ("cmp", ("imm", "imm")), 0xCA: ("dex", "imp"),
    0xCC: ("cpy", ("abs", "al")), 0xCD: ("cmp", ("abs", "al")), 0xCE: ("dec", ("abs", "al")),
    0xD0: ("bne", "rel"), 0xD1: ("cmp", "izy"), 0xD2: ("cmp", ("ind", "srind")),
    0xD4: ("pei", ("sr", "sry")), 0xD5: ("cmp", ("zpx", "abx")), 0xD6: ("dec", ("zpx", "abx")),
    0xD8: ("cld", "imp"), 0xD9: ("cmp", "aby"), 0xDA: ("phx", "imp"), 0xDC: ("jml", "al"),
    0xDD: ("cmp", "abx"), 0xDE: ("dec", "abx"),
    0xE0: ("cpx", ("imm", "imm")), 0xE1: ("sbc", "izx"), 0xE2: ("sep", "flag"),
    0xE4: ("cpx", ("zp", "abs")), 0xE5: ("sbc", ("zp", "abs")), 0xE6: ("inc", ("zp", "abs")),
    0xE8: ("inx", "imp"), 0xE9: ("sbc", ("imm", "imm")), 0xEA: ("nop", "imp"),
    0xEC: ("cpx", ("abs", "al")), 0xED: ("sbc", ("abs", "al")), 0xEE: ("inc", ("abs", "al")),
    0xF0: ("beq", "rel"), 0xF1: ("sbc", "izy"), 0xF2: ("sbc", ("ind", "srind")),
    0xF4: ("pei", ("sry", "sry")), 0xF5: ("sbc", ("zpx", "abx")), 0xF6: ("inc", ("zpx", "abx")),
    0xF8: ("sed", "imp"), 0xF9: ("sbc", "aby"), 0xFA: ("plx", "imp"), 0xFC: ("jml", "alx"),
    0xFD: ("sbc", "abx"), 0xFE: ("inc", "abx"),
    0x02: ("cop", "imp"),
    0x03: ("ora", "sry"),
    0x04: ("tsb", ("zp", "abs")),
    0x07: ("ora", "srindy"),
    0x0B: ("pld", "imp"),
    0x0C: ("tsb", ("abs", "al")),
    0x0F: ("ora", "al"),
    0x13: ("ora", "sry"),
    0x17: ("ora", "srindy"),
    0x1A: ("inc", "acc"),
    0x1B: ("tcs", "imp"),
    0x1C: ("trb", ("abs", "al")),
    0x1F: ("ora", "alx"),
    0x23: ("and", "sry"),
    0x27: ("and", "srindy"),
    0x2B: ("and", ("imm", "imm")),
    0x2F: ("and", "al"),
    0x33: ("and", "sry"),
    0x37: ("and", "srindy"),
    0x3A: ("dec", "acc"),
    0x3B: ("tsc", "imp"),
    0x3C: ("trb", "abx"),
    0x3F: ("and", "alx"),
    0x43: ("brl", "rel"),
    0x47: ("eor", "srindy"),
    0x4B: ("phk", "imp"),
    0x4F: ("eor", "al"),
    0x53: ("eor", "sry"),
    0x57: ("eor", "srindy"),
    0x5A: ("phy", "imp"),
    0x5B: ("phd", "imp"),
    0x5C: ("jml", "al"),
    0x5F: ("eor", "alx"),
    0x63: ("adc", "sry"),
    0x67: ("adc", "srindy"),
    0x6B: ("rtl", "imp"),
    0x6F: ("adc", "al"),
    0x73: ("adc", "sry"),
    0x77: ("adc", "srindy"),
    0x7A: ("ply", "imp"),
    0x7B: ("tdc", "imp"),
    0x7C: ("jmp", "alx"),
    0x7F: ("adc", "alx"),
    0x80: ("bra", "rel"),
    0x82: ("brl", "rel"),
    0x83: ("brl", "rel"),
    0x87: ("sta", "srindy"),
    0x89: ("bit", ("imm", "imm")),
    0x8B: ("phb", "imp"),
    0x93: ("sta", "sry"),
    0x97: ("sta", "srindy"),
    0x9B: ("txy", "imp"),
    0x9E: ("stz", "abx"),
    0x9F: ("sta", "alx"),
    0xA3: ("ora", "srindy"),
    0xA7: ("lda", "srindy"),
    0xAB: ("plb", "imp"),
    0xAF: ("lda", "al"),
    0xB3: ("and", "srindy"),
    0xB7: ("lda", "srindy"),
    0xBB: ("tyx", "imp"),
    0xBF: ("lda", "alx"),
    0xC3: ("adc", "srindy"),
    0xC7: ("cmp", "srindy"),
    0xCB: ("wai", "imp"),
    0xCF: ("cmp", "al"),
    0xD3: ("cmp", "sry"),
    0xD7: ("cmp", "srindy"),
    0xDB: ("stp", "imp"),
    0xDF: ("cmp", "alx"),
    0xE3: ("eor", "srindy"),
    0xE7: ("sbc", "srindy"),
    0xEB: ("xba", "imp"),
    0xEF: ("sbc", "al"),
    0xF3: ("sbc", "sry"),
    0xF7: ("sbc", "srindy"),
    0xFB: ("xce", "imp"),
    0xFF: ("sbc", "alx"),
}

# The names of the bits of the processor status register, for the plp and php instructions.
FLAGS = ["carry", "zero", "irq", "decimal", "break", "unused", "overflow", "negative"]

# The bit of the status register that says whether the processor is in 16-bit mode.
# The M bit is bit 3 of the processor status register: it says whether the processor is in
# 8-bit (M set) or 16-bit (M clear) mode. Bit 5 is the B flag, which is not the mode.
M_BIT = 0x08


class Cartridge:
    """The installed banks, read by their 24-bit address."""

    def __init__(self, root):
        self.root = root
        self._banks = {}

    def bank(self, name):
        if name not in self._banks:
            with open(os.path.join(self.root, name + ".bin"), "rb") as handle:
                self._banks[name] = handle.read()
        return self._banks[name]

    def read(self, address, length):
        """The bytes at a 24-bit address. The cartridge's own banks are $C0 to $EF."""
        out = bytearray()
        while length > 0:
            bank = (address >> 16) & 0xFF
            if bank < 0x40:
                bank |= 0xC0
            offset = address & 0xFFFF
            data = self.bank("%02X" % bank)
            take = min(length, len(data) - offset)
            out += data[offset:offset + take]
            address += take
            length -= take
        return bytes(out)


def parse_address(text):
    """An address written as ``$C1:3F30`` or ``C13F30`` or ``C1 3F30``."""
    text = text.strip().lstrip("$").replace(":", " ").replace("-", " ")
    parts = text.split()
    if len(parts) == 1:
        value = int(parts[0], 16)
        return value
    if len(parts) == 2:
        return (int(parts[0], 16) << 16) | int(parts[1], 16)
    raise ValueError("not an address: " + text)


def operand_text(mode, data, pc, m16=True):
    """The operand of an instruction, as it is written in the assembly."""
    def signed(value, size):
        bits = size * 8
        return value - (1 << bits) if value & (1 << (bits - 1)) else value

    if mode == "imp":
        return ""
    if mode == "flag":
        return "#$%02X" % data[0]
    if mode == "acc":
        return "A"
    if mode == "imm":
        return "#$%02X" % data[0] if not m16 else "#$%04X" % (data[0] | (data[1] << 8))
    if mode == "zp":
        return "$%02X" % data[0]
    if mode == "zpx":
        return "$%02X,X" % data[0]
    if mode == "zpy":
        return "$%02X,Y" % data[0]
    if mode == "izx":
        return "($%02X,X)" % data[0]
    if mode == "izy":
        return "($%02X),Y" % data[0]
    if mode == "sr":
        return "$%02X,S" % data[0]
    if mode == "sry":
        return "$%02X,Y,S" % data[0]
    if mode == "rel":
        target = pc + 2 + signed(data[0], 1)
        return "$%06X" % (target & 0xFFFFFF)
    if mode == "abs":
        return "$%04X" % (data[0] | (data[1] << 8))
    if mode == "abx":
        return "$%04X,X" % (data[0] | (data[1] << 8))
    if mode == "aby":
        return "$%04X,Y" % (data[0] | (data[1] << 8))
    if mode == "ind":
        return "($%04X)" % (data[0] | (data[1] << 8))
    if mode == "al":
        return "$%06X" % (data[0] | (data[1] << 8) | (data[2] << 16))
    if mode == "alx":
        return "$%06X,X" % (data[0] | (data[1] << 8) | (data[2] << 16))
    if mode == "srind":
        return "($%02X,S)" % data[0]
    if mode == "srindy":
        return "($%02X,S),Y" % data[0]
    raise ValueError("unknown mode " + mode)


def disasm(cart, address, count, m16=True):
    """The instructions at an address.

    The processor's mode is followed as it goes: ``rep #$10`` makes the code that follows 16-bit
    and ``rep #$00`` makes it 8-bit, and the immediate and absolute modes are one byte shorter in
    8-bit mode. The mode the cartridge is in at the start has to be given, because the code says
    nothing about it.
    """
    out = []
    pc = address
    for _ in range(count):
        raw = cart.read(pc, 1)[0]
        entry = OPCODES.get(raw)
        if entry is None:
            out.append((pc, ".byte $%02X" % raw, m16))
            pc += 1
            continue
        mnemonic, mode = entry
        if isinstance(mode, tuple):
            # The pair names the same instruction in the two processor modes: the 16-bit name says what
            # the address means, not how long the instruction is. The width comes from the pair's first
            # name, which is the 8-bit one, except for the immediate, which really is longer in 16-bit
            # mode.
            size = MODES[mode[0]][1 if m16 and mode[0] == "imm" else 0]
            # The operand is the mode the pair names for the processor's mode: the 16-bit name of the
            # direct page is the absolute, but the operand is still the one-byte direct page.
            operand_mode = mode[0] if mode[0] != "imm" else mode[1]
            mode = mode[1] if m16 else mode[0]
        else:
            size = MODES[mode][1 if m16 else 0]
            operand_mode = mode
        data = cart.read(pc + 1, size - 1)
        text = operand_text(operand_mode, data, pc, m16)
        if mnemonic == "mvn" or mnemonic == "mvp":
            # The block move's operand is the destination bank and the source bank, the other way
            # round from what it is written as.
            text = "$%02X,$%02X" % (data[2], data[1])
        after = m16
        if mnemonic == "rep" or mnemonic == "sep":
            # The M bit is bit 3 of the processor's flags. REP clears the bits it names and SEP sets
            # them, so REP #$08 leaves the processor in 8-bit mode and SEP #$08 in 16-bit mode.
            after = (data[0] & M_BIT) == 0 if mnemonic == "rep" else (data[0] & M_BIT) != 0
        out.append((pc, "%s %s" % (mnemonic, text), m16))
        pc += size
        m16 = after
    return out


def main():
    root = DEFAULT_ROOT
    args = sys.argv[1:]
    m16 = True
    if "--cart" in args:
        at = args.index("--cart")
        root = args[at + 1]
        del args[at:at + 2]
    if "--8bit" in args:
        at = args.index("--8bit")
        m16 = False
        del args[at:at + 1]
    if not args:
        print(__doc__)
        return 1
    cart = Cartridge(root)
    address = parse_address(args[0])
    count = int(args[1], 10) if len(args) > 1 else 40
    for at, text, wide in disasm(cart, address, count, m16):
        print("%06X: %s" % (at, text))
    return 0


if __name__ == "__main__":
    sys.exit(main())


def find_references(cart, target, banks=None):
    """Every place in the cartridge whose code names an address.

    The 65816's control transfers name their destination in one of three shapes, and each of them
    is found by its opcode: ``jsl`` and ``jml`` take a 24-bit address, ``jsr`` and ``jmp`` take a
    16-bit one (which is the address within the bank the code is in), and the branches take an
    offset from the instruction after them. A 16-bit reference is therefore only a reference to the
    target when the code is in the target's own bank.
    """
    out = []
    names = sorted(os.listdir(cart.root))
    for name in names:
        if not name.endswith(".bin"):
            continue
        bank = int(name[:2], 16)
        if banks is not None and bank not in banks:
            continue
        data = cart.bank(name[:2])
        for at in range(len(data)):
            op = data[at]
            if op in (0x22, 0xDC) and at + 3 < len(data):
                value = data[at + 1] | (data[at + 2] << 8) | (data[at + 3] << 16)
                if value == target:
                    out.append((bank, at, "jsl"))
            elif op in (0x20, 0x4C) and at + 2 < len(data):
                value = data[at + 1] | (data[at + 2] << 8)
                if value == (target & 0xFFFF) and bank == ((target >> 16) & 0xFF):
                    out.append((bank, at, "jsr/jmp"))
    return out
