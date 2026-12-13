#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""A disassembler for EarthBound's native 65816 code.

Prints the cartridge's own code at a given 24-bit address as a list of instructions, so that the
retail's behaviour can be read from the cartridge instead of guessed at.

    python3 -I tools/probe/native.py C1:3F30 40
    python3 -I tools/probe/native.py --8bit C3:E521 20
    python3 -I tools/probe/native.py --find C7:7E34

The cartridge is read from the installation's banks; ``--cart`` points it at another directory of
bank files. The banks are the game's own, kept byte for byte.
"""

import os
import sys

DEFAULT_ROOT = os.path.expanduser("~/.local/share/godot/app_userdata/Project EarthBound/earthbound/cartridge")

# The width of each addressing mode, in bytes, the opcode and the operand together.
#
# Only the immediate mode changes width: an immediate is one byte in 8-bit mode and two in 16-bit
# mode. Every other mode keeps its width whichever mode the processor is in — the direct page is
# always a one-byte address and the absolute is always a two-byte one.
MODES = {
    "imp": 1, "acc": 1, "flag": 2,
    "imm": None,          # 2 in 8-bit mode, 3 in 16-bit mode
    "pull": None,         # 2 in 8-bit mode, 3 in 16-bit mode (the pulls take two bytes in 16-bit mode)
    "pei": None,          # 2 in 8-bit mode, 3 in 16-bit mode (the direct page becomes absolute)
    "dp": 2, "dpx": 2, "dpy": 2,
    "abs": 3, "absx": 3, "absy": 3,
    "ind": 2, "indx": 2, "indy": 2, "indl": 2, "indly": 2,
    "indabs": 3, "indabsx": 3,
    "long": 4, "longx": 4,
    "sr": 2, "sry": 2, "srly": 2,
    "rel": 2, "rell": 3, "per": 3,
}

# The opcodes of the 65816. The key is the opcode's byte; the value is the mnemonic and the
# addressing mode.
#
# The processor's mode changes only the immediate operand's width, so every opcode has one mode and
# one width. The long opcodes ($0F, $2F, $4F, $6F, $8F, $AF, $CF, $EF and their indexed forms) and
# the stack-relative ones are separate opcodes, not wider forms of the absolute ones.
OPCODES = {
    0x00: ("brk", "imp"), 0x01: ("ora", "indx"), 0x02: ("cop", "imp"), 0x03: ("ora", "sry"),
    0x04: ("tsb", "dp"), 0x05: ("ora", "dp"), 0x06: ("asl", "dp"), 0x07: ("ora", "indl"),
    0x08: ("php", "imp"), 0x09: ("ora", "imm"), 0x0A: ("asl", "acc"), 0x0B: ("phd", "imp"),
    0x0C: ("tsb", "abs"), 0x0D: ("ora", "abs"), 0x0E: ("asl", "abs"), 0x0F: ("ora", "long"),
    0x10: ("bpl", "rel"), 0x11: ("ora", "indy"), 0x12: ("ora", "ind"), 0x13: ("and", "sry"),
    0x14: ("trb", "dp"), 0x15: ("ora", "dpx"), 0x16: ("asl", "dpx"), 0x17: ("ora", "indly"),
    0x18: ("clc", "imp"), 0x19: ("ora", "absy"), 0x1A: ("inc", "acc"), 0x1B: ("tcs", "imp"),
    0x1C: ("trb", "abs"), 0x1D: ("ora", "absx"), 0x1E: ("asl", "absx"), 0x1F: ("ora", "longx"),
    0x20: ("jsr", "abs"), 0x21: ("and", "indx"), 0x22: ("jsl", "long"), 0x23: ("adc", "sry"),
    0x24: ("bit", "dp"), 0x25: ("and", "dp"), 0x26: ("rol", "dp"), 0x27: ("and", "indl"),
    0x28: ("plp", "pull"), 0x29: ("and", "imm"), 0x2A: ("rol", "acc"), 0x2B: ("pld", "pull"),
    0x2C: ("bit", "abs"), 0x2D: ("and", "abs"), 0x2E: ("rol", "abs"), 0x2F: ("and", "long"),
    0x30: ("bmi", "rel"), 0x31: ("and", "indy"), 0x32: ("and", "ind"), 0x33: ("cmp", "sry"),
    0x34: ("tsb", "dpx"), 0x35: ("and", "dpx"), 0x36: ("rol", "dpx"), 0x37: ("and", "indly"),
    0x38: ("sec", "imp"), 0x39: ("and", "absy"), 0x3A: ("dec", "acc"), 0x3B: ("tsc", "imp"),
    0x3C: ("trb", "absx"), 0x3D: ("and", "absx"), 0x3E: ("rol", "absx"), 0x3F: ("and", "longx"),
    0x40: ("rti", "imp"), 0x41: ("eor", "indx"), 0x42: ("wdm", "imp"), 0x43: ("brl", "rell"),
    0x44: ("mvp", "long"), 0x45: ("eor", "dp"), 0x46: ("lsr", "dp"), 0x47: ("eor", "indl"),
    0x48: ("pha", "imp"), 0x49: ("eor", "imm"), 0x4A: ("lsr", "acc"), 0x4B: ("phk", "imp"),
    0x4C: ("jmp", "abs"), 0x4D: ("eor", "abs"), 0x4E: ("lsr", "abs"), 0x4F: ("eor", "long"),
    0x50: ("bvc", "rel"), 0x51: ("eor", "indy"), 0x52: ("eor", "ind"), 0x53: ("eor", "sry"),
    0x54: ("mvn", "long"), 0x55: ("eor", "dpx"), 0x56: ("lsr", "dpx"), 0x57: ("eor", "indly"),
    0x58: ("cli", "imp"), 0x59: ("eor", "absy"), 0x5A: ("phy", "imp"), 0x5B: ("tcd", "imp"),
    0x5C: ("jml", "long"), 0x5D: ("eor", "absx"), 0x5E: ("lsr", "absx"), 0x5F: ("eor", "longx"),
    0x60: ("rts", "imp"), 0x61: ("adc", "indx"), 0x62: ("per", "per"), 0x63: ("adc", "sry"),
    0x64: ("stz", "dp"), 0x65: ("adc", "dp"), 0x66: ("ror", "dp"), 0x67: ("adc", "indl"),
    0x68: ("pla", "imp"), 0x69: ("adc", "imm"), 0x6A: ("ror", "acc"), 0x6B: ("rtl", "imp"),
    0x6C: ("jmp", "indabs"), 0x6D: ("adc", "abs"), 0x6E: ("ror", "abs"), 0x6F: ("adc", "long"),
    0x70: ("bvs", "rel"), 0x71: ("adc", "indy"), 0x72: ("adc", "ind"), 0x73: ("adc", "sry"),
    0x74: ("stz", "dpx"), 0x75: ("adc", "dpx"), 0x76: ("ror", "dpx"), 0x77: ("adc", "indly"),
    0x78: ("sei", "imp"), 0x79: ("adc", "absy"), 0x7A: ("ply", "pull"), 0x7B: ("tdc", "imp"),
    0x7C: ("jmp", "indabsx"), 0x7D: ("adc", "absx"), 0x7E: ("ror", "absx"), 0x7F: ("adc", "longx"),
    0x80: ("bra", "rel"), 0x81: ("sta", "indx"), 0x82: ("brl", "rell"), 0x83: ("brl", "rell"),
    0x84: ("sty", "dp"), 0x85: ("sta", "dp"), 0x86: ("stx", "dp"), 0x87: ("sta", "indl"),
    0x88: ("dey", "imp"), 0x89: ("bit", "imm"), 0x8A: ("txa", "imp"), 0x8B: ("phb", "imp"),
    0x8C: ("sty", "abs"), 0x8D: ("sta", "abs"), 0x8E: ("stx", "abs"), 0x8F: ("sta", "long"),
    0x90: ("bcc", "rel"), 0x91: ("sta", "indy"), 0x92: ("stz", "ind"), 0x93: ("sta", "sry"),
    0x94: ("sty", "dpx"), 0x95: ("sta", "dpx"), 0x96: ("stx", "dpy"), 0x97: ("sta", "indly"),
    0x98: ("tya", "imp"), 0x99: ("sta", "absy"), 0x9A: ("txs", "imp"), 0x9B: ("txy", "imp"),
    0x9C: ("stz", "abs"), 0x9D: ("sta", "absx"), 0x9E: ("stz", "absx"), 0x9F: ("sta", "longx"),
    0xA0: ("ldy", "imm"), 0xA1: ("lda", "indx"), 0xA2: ("ldx", "imm"), 0xA3: ("ora", "srly"),
    0xA4: ("ldy", "dp"), 0xA5: ("lda", "dp"), 0xA6: ("ldx", "dp"), 0xA7: ("lda", "indl"),
    0xA8: ("tay", "imp"), 0xA9: ("lda", "imm"), 0xAA: ("tax", "imp"), 0xAB: ("plb", "pull"),
    0xAC: ("ldy", "abs"), 0xAD: ("lda", "abs"), 0xAE: ("ldx", "abs"), 0xAF: ("lda", "long"),
    0xB0: ("bcs", "rel"), 0xB1: ("lda", "indy"), 0xB2: ("lda", "ind"), 0xB3: ("and", "srly"),
    0xB4: ("ldy", "dpx"), 0xB5: ("lda", "dpx"), 0xB6: ("ldx", "dpy"), 0xB7: ("lda", "indly"),
    0xB8: ("clv", "imp"), 0xB9: ("lda", "absy"), 0xBA: ("tsx", "imp"), 0xBB: ("tyx", "imp"),
    0xBC: ("ldy", "absx"), 0xBD: ("lda", "absx"), 0xBE: ("ldx", "absy"), 0xBF: ("lda", "longx"),
    0xC0: ("cpy", "imm"), 0xC1: ("cmp", "indx"), 0xC2: ("rep", "flag"), 0xC3: ("adc", "srly"),
    0xC4: ("cpy", "dp"), 0xC5: ("cmp", "dp"), 0xC6: ("dec", "dp"), 0xC7: ("cmp", "indl"),
    0xC8: ("iny", "imp"), 0xC9: ("cmp", "imm"), 0xCA: ("dex", "imp"), 0xCB: ("wai", "imp"),
    0xCC: ("cpy", "abs"), 0xCD: ("cmp", "abs"), 0xCE: ("dec", "abs"), 0xCF: ("cmp", "long"),
    0xD0: ("bne", "rel"), 0xD1: ("cmp", "indy"), 0xD2: ("cmp", "ind"), 0xD3: ("cmp", "srly"),
    0xD4: ("pei", "pei"), 0xD5: ("cmp", "dpx"), 0xD6: ("dec", "dpx"), 0xD7: ("cmp", "indly"),
    0xD8: ("cld", "imp"), 0xD9: ("cmp", "absy"), 0xDA: ("phx", "imp"), 0xDB: ("stp", "imp"),
    0xDC: ("jml", "long"), 0xDD: ("cmp", "absx"), 0xDE: ("dec", "absx"), 0xDF: ("cmp", "longx"),
    0xE0: ("cpx", "imm"), 0xE1: ("sbc", "indx"), 0xE2: ("sep", "flag"), 0xE3: ("eor", "srly"),
    0xE4: ("cpx", "dp"), 0xE5: ("sbc", "dp"), 0xE6: ("inc", "dp"), 0xE7: ("sbc", "indl"),
    0xE8: ("inx", "imp"), 0xE9: ("sbc", "imm"), 0xEA: ("nop", "imp"), 0xEB: ("xba", "imp"),
    0xEC: ("cpx", "abs"), 0xED: ("sbc", "abs"), 0xEE: ("inc", "abs"), 0xEF: ("sbc", "long"),
    0xF0: ("beq", "rel"), 0xF1: ("sbc", "indy"), 0xF2: ("sbc", "ind"), 0xF3: ("sbc", "srly"),
    0xF4: ("pei", "pei"), 0xF5: ("sbc", "dpx"), 0xF6: ("inc", "dpx"), 0xF7: ("sbc", "indly"),
    0xF8: ("sed", "imp"), 0xF9: ("sbc", "absy"), 0xFA: ("plx", "pull"), 0xFB: ("xce", "imp"),
    0xFC: ("jsr", "indabsx"), 0xFD: ("sbc", "absx"), 0xFE: ("inc", "absx"), 0xFF: ("sbc", "longx"),
}

# The bit of the processor status register that says whether the processor is in 16-bit mode. The
# bit is set for 8-bit and clear for 16-bit, so ``rep`` clears it and ``sep`` sets it.
M_BIT = 0x10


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
    if mode == "acc":
        return "A"
    if mode == "flag":
        return "#$%02X" % data[0]
    if mode == "imm":
        return "#$%02X" % data[0] if not m16 else "#$%04X" % (data[0] | (data[1] << 8))
    if mode == "dp":
        return "$%02X" % data[0]
    if mode == "dpx":
        return "$%02X,X" % data[0]
    if mode == "dpy":
        return "$%02X,Y" % data[0]
    if mode == "abs":
        return "$%04X" % (data[0] | (data[1] << 8))
    if mode == "absx":
        return "$%04X,X" % (data[0] | (data[1] << 8))
    if mode == "absy":
        return "$%04X,Y" % (data[0] | (data[1] << 8))
    if mode == "ind":
        return "($%02X)" % data[0]
    if mode == "indx":
        return "($%02X,X)" % data[0]
    if mode == "indy":
        return "($%02X),Y" % data[0]
    if mode == "indl":
        return "[$%02X]" % data[0]
    if mode == "indly":
        return "[$%02X],Y" % data[0]
    if mode == "indabs":
        return "($%04X)" % (data[0] | (data[1] << 8))
    if mode == "indabsx":
        return "($%04X,X)" % (data[0] | (data[1] << 8))
    if mode == "long":
        return "$%06X" % (data[0] | (data[1] << 8) | (data[2] << 16))
    if mode == "longx":
        return "$%06X,X" % (data[0] | (data[1] << 8) | (data[2] << 16))
    if mode == "sr":
        return "$%02X,S" % data[0]
    if mode == "sry":
        return "($%02X,S),Y" % data[0]
    if mode == "srly":
        return "($%02X,S),Y" % data[0]
    if mode == "rel":
        target = pc + 2 + signed(data[0], 1)
        return "$%06X" % (target & 0xFFFFFF)
    if mode == "rell":
        target = pc + 3 + signed(data[0] | (data[1] << 8), 2)
        return "$%06X" % (target & 0xFFFFFF)
    if mode == "per":
        target = pc + 3 + signed(data[0] | (data[1] << 8), 2)
        return "$%06X" % (target & 0xFFFFFF)
    if mode == "pull":
        return ""
    if mode == "pei":
        # ``pei`` pushes an address: in 8-bit mode it is the direct page, in 16-bit mode the
        # absolute.
        return "$%02X" % data[0] if not m16 else "$%04X" % (data[0] | (data[1] << 8))
    raise ValueError("unknown mode " + mode)


def disasm(cart, address, count, m16=True):
    """The instructions at an address.

    The processor's mode is followed as it goes: ``rep #$10`` makes the code that follows 16-bit
    and ``sep #$10`` makes it 8-bit, and the immediate is one byte shorter in 8-bit mode. The mode
    the cartridge is in at the start has to be given, because the code says nothing about it.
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
        size = MODES[mode]
        if size is None:
            size = 3 if m16 else 2
        data = cart.read(pc + 1, size - 1)
        text = operand_text(mode, data, pc, m16)
        if mnemonic in ("mvn", "mvp"):
            # The block move's operand is the destination bank and the source bank, the other way
            # round from what it is written as.
            text = "$%02X,$%02X" % (data[2], data[1])
        after = m16
        if mnemonic == "rep":
            # ``rep`` clears the bits in its mask. The M bit is set for 8-bit mode, so clearing it
            # makes the processor 16-bit.
            if data[0] & M_BIT:
                after = True
        elif mnemonic == "sep":
            # ``sep`` sets the bits in its mask, so setting the M bit makes it 8-bit.
            if data[0] & M_BIT:
                after = False
        out.append((pc, ("%s %s" % (mnemonic, text)).strip(), m16))
        pc += size
        m16 = after
    return out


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
            if op in (0x22, 0x5C, 0xDC) and at + 3 < len(data):
                value = data[at + 1] | (data[at + 2] << 8) | (data[at + 3] << 16)
                if value == target:
                    out.append((bank, at, "jsl/jml"))
            elif op in (0x20, 0x4C, 0xFC) and at + 2 < len(data):
                value = data[at + 1] | (data[at + 2] << 8)
                if value == (target & 0xFFFF) and bank == ((target >> 16) & 0xFF):
                    out.append((bank, at, "jsr/jmp"))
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
    if args[0] == "--find":
        target = parse_address(args[1])
        for bank, at, kind in find_references(cart, target):
            print("%02X:%04X %s" % (bank, at, kind))
        return 0
    address = parse_address(args[0])
    count = int(args[1], 10) if len(args) > 1 else 40
    for at, text, wide in disasm(cart, address, count, m16):
        print("%06X: %s" % (at, text))
    return 0


if __name__ == "__main__":
    sys.exit(main())
