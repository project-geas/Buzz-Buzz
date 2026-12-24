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

# Encoded instruction lengths. The two immediate modes are resolved by the processor flags while
# disassembling; every other mode has a fixed encoded length. In particular, direct-page indirect
# addressing is two bytes, absolute indirect is three, and long addressing is four.
MODES = {
    "imp": 1, "acc": 1, "sig": 2,
    "imm": 2, "imm_m": None, "imm_x": None,
    "dp": 2, "dpx": 2, "dpy": 2,
    "izx": 2, "izy": 2, "ind": 2, "indx": 3, "absind": 3, "indl": 3,
    "il": 2, "ily": 2,
    "abs": 3, "abx": 3, "aby": 3,
    "al": 4, "alx": 4,
    "sr": 2, "sry": 2, "srind": 2, "srindy": 2,
    "rel": 2, "rell": 3, "block": 3,
}

# The 65816 opcode matrix. M-dependent immediates are marked imm_m and X-dependent immediates
# imm_x; REP and SEP use the fixed-width imm mode. Direct-page modes stay one-byte operands in
# either processor mode, while absolute and long modes keep their encoded widths.
OPCODES = {
    0x00: ("brk", "sig"), 0x01: ("ora", "izx"), 0x02: ("cop", "sig"), 0x03: ("ora", "sr"),
    0x04: ("tsb", "dp"), 0x05: ("ora", "dp"), 0x06: ("asl", "dp"), 0x07: ("ora", "il"),
    0x08: ("php", "imp"), 0x09: ("ora", "imm_m"), 0x0A: ("asl", "acc"), 0x0B: ("phd", "imp"),
    0x0C: ("tsb", "abs"), 0x0D: ("ora", "abs"), 0x0E: ("asl", "abs"), 0x0F: ("ora", "al"),
    0x10: ("bpl", "rel"), 0x11: ("ora", "izy"), 0x12: ("ora", "ind"), 0x13: ("ora", "srindy"),
    0x14: ("trb", "dp"), 0x15: ("ora", "dpx"), 0x16: ("asl", "dpx"), 0x17: ("ora", "ily"),
    0x18: ("clc", "imp"), 0x19: ("ora", "aby"), 0x1A: ("inc", "acc"), 0x1B: ("tcs", "imp"),
    0x1C: ("trb", "abs"), 0x1D: ("ora", "abx"), 0x1E: ("asl", "abx"), 0x1F: ("ora", "alx"),
    0x20: ("jsr", "abs"), 0x21: ("and", "izx"), 0x22: ("jsl", "al"), 0x23: ("and", "sr"),
    0x24: ("bit", "dp"), 0x25: ("and", "dp"), 0x26: ("rol", "dp"), 0x27: ("and", "il"),
    0x28: ("plp", "imp"), 0x29: ("and", "imm_m"), 0x2A: ("rol", "acc"), 0x2B: ("pld", "imp"),
    0x2C: ("bit", "abs"), 0x2D: ("and", "abs"), 0x2E: ("rol", "abs"), 0x2F: ("and", "al"),
    0x30: ("bmi", "rel"), 0x31: ("and", "izy"), 0x32: ("and", "ind"), 0x33: ("and", "srindy"),
    0x34: ("bit", "dpx"), 0x35: ("and", "dpx"), 0x36: ("rol", "dpx"), 0x37: ("and", "ily"),
    0x38: ("sec", "imp"), 0x39: ("and", "aby"), 0x3A: ("dec", "acc"), 0x3B: ("tsc", "imp"),
    0x3C: ("bit", "abx"), 0x3D: ("and", "abx"), 0x3E: ("rol", "abx"), 0x3F: ("and", "alx"),
    0x40: ("rti", "imp"), 0x41: ("eor", "izx"), 0x42: ("wdm", "sig"), 0x43: ("eor", "sr"),
    0x44: ("mvp", "block"), 0x45: ("eor", "dp"), 0x46: ("lsr", "dp"), 0x47: ("eor", "il"),
    0x48: ("pha", "imp"), 0x49: ("eor", "imm_m"), 0x4A: ("lsr", "acc"), 0x4B: ("phk", "imp"),
    0x4C: ("jmp", "abs"), 0x4D: ("eor", "abs"), 0x4E: ("lsr", "abs"), 0x4F: ("eor", "al"),
    0x50: ("bvc", "rel"), 0x51: ("eor", "izy"), 0x52: ("eor", "ind"), 0x53: ("eor", "srindy"),
    0x54: ("mvn", "block"), 0x55: ("eor", "dpx"), 0x56: ("lsr", "dpx"), 0x57: ("eor", "ily"),
    0x58: ("cli", "imp"), 0x59: ("eor", "aby"), 0x5A: ("phy", "imp"), 0x5B: ("tcd", "imp"),
    0x5C: ("jml", "al"), 0x5D: ("eor", "abx"), 0x5E: ("lsr", "abx"), 0x5F: ("eor", "alx"),
    0x60: ("rts", "imp"), 0x61: ("adc", "izx"), 0x62: ("per", "rell"), 0x63: ("adc", "sr"),
    0x64: ("stz", "dp"), 0x65: ("adc", "dp"), 0x66: ("ror", "dp"), 0x67: ("adc", "il"),
    0x68: ("pla", "imp"), 0x69: ("adc", "imm_m"), 0x6A: ("ror", "acc"), 0x6B: ("rtl", "imp"),
    0x6C: ("jmp", "absind"), 0x6D: ("adc", "abs"), 0x6E: ("ror", "abs"), 0x6F: ("adc", "al"),
    0x70: ("bvs", "rel"), 0x71: ("adc", "izy"), 0x72: ("adc", "ind"), 0x73: ("adc", "srindy"),
    0x74: ("stz", "dpx"), 0x75: ("adc", "dpx"), 0x76: ("ror", "dpx"), 0x77: ("adc", "ily"),
    0x78: ("sei", "imp"), 0x79: ("adc", "aby"), 0x7A: ("ply", "imp"), 0x7B: ("tdc", "imp"),
    0x7C: ("jmp", "indx"), 0x7D: ("adc", "abx"), 0x7E: ("ror", "abx"), 0x7F: ("adc", "alx"),
    0x80: ("bra", "rel"), 0x81: ("sta", "izx"), 0x82: ("brl", "rell"), 0x83: ("sta", "sr"),
    0x84: ("sty", "dp"), 0x85: ("sta", "dp"), 0x86: ("stx", "dp"), 0x87: ("sta", "il"),
    0x88: ("dey", "imp"), 0x89: ("bit", "imm_m"), 0x8A: ("txa", "imp"), 0x8B: ("phb", "imp"),
    0x8C: ("sty", "abs"), 0x8D: ("sta", "abs"), 0x8E: ("stx", "abs"), 0x8F: ("sta", "al"),
    0x90: ("bcc", "rel"), 0x91: ("sta", "izy"), 0x92: ("sta", "ind"), 0x93: ("sta", "srindy"),
    0x94: ("sty", "dpx"), 0x95: ("sta", "dpx"), 0x96: ("stx", "dpy"), 0x97: ("sta", "ily"),
    0x98: ("tya", "imp"), 0x99: ("sta", "aby"), 0x9A: ("txs", "imp"), 0x9B: ("txy", "imp"),
    0x9C: ("stz", "abs"), 0x9D: ("sta", "abx"), 0x9E: ("stz", "abx"), 0x9F: ("sta", "alx"),
    0xA0: ("ldy", "imm_x"), 0xA1: ("lda", "izx"), 0xA2: ("ldx", "imm_x"), 0xA3: ("lda", "sr"),
    0xA4: ("ldy", "dp"), 0xA5: ("lda", "dp"), 0xA6: ("ldx", "dp"), 0xA7: ("lda", "il"),
    0xA8: ("tay", "imp"), 0xA9: ("lda", "imm_m"), 0xAA: ("tax", "imp"), 0xAB: ("plb", "imp"),
    0xAC: ("ldy", "abs"), 0xAD: ("lda", "abs"), 0xAE: ("ldx", "abs"), 0xAF: ("lda", "al"),
    0xB0: ("bcs", "rel"), 0xB1: ("lda", "izy"), 0xB2: ("lda", "ind"), 0xB3: ("lda", "srindy"),
    0xB4: ("ldy", "dpx"), 0xB5: ("lda", "dpx"), 0xB6: ("ldx", "dpy"), 0xB7: ("lda", "ily"),
    0xB8: ("clv", "imp"), 0xB9: ("lda", "aby"), 0xBA: ("tsx", "imp"), 0xBB: ("tyx", "imp"),
    0xBC: ("ldy", "abx"), 0xBD: ("lda", "abx"), 0xBE: ("ldx", "aby"), 0xBF: ("lda", "alx"),
    0xC0: ("cpy", "imm_x"), 0xC1: ("cmp", "izx"), 0xC2: ("rep", "imm"), 0xC3: ("cmp", "sr"),
    0xC4: ("cpy", "dp"), 0xC5: ("cmp", "dp"), 0xC6: ("dec", "dp"), 0xC7: ("cmp", "il"),
    0xC8: ("iny", "imp"), 0xC9: ("cmp", "imm_m"), 0xCA: ("dex", "imp"), 0xCB: ("wai", "imp"),
    0xCC: ("cpy", "abs"), 0xCD: ("cmp", "abs"), 0xCE: ("dec", "abs"), 0xCF: ("cmp", "al"),
    0xD0: ("bne", "rel"), 0xD1: ("cmp", "izy"), 0xD2: ("cmp", "ind"), 0xD3: ("cmp", "srindy"),
    0xD4: ("pei", "ind"), 0xD5: ("cmp", "dpx"), 0xD6: ("dec", "dpx"), 0xD7: ("cmp", "ily"),
    0xD8: ("cld", "imp"), 0xD9: ("cmp", "aby"), 0xDA: ("phx", "imp"), 0xDB: ("stp", "imp"),
    0xDC: ("jml", "indl"), 0xDD: ("cmp", "abx"), 0xDE: ("dec", "abx"), 0xDF: ("cmp", "alx"),
    0xE0: ("cpx", "imm_x"), 0xE1: ("sbc", "izx"), 0xE2: ("sep", "imm"), 0xE3: ("sbc", "sr"),
    0xE4: ("cpx", "dp"), 0xE5: ("sbc", "dp"), 0xE6: ("inc", "dp"), 0xE7: ("sbc", "il"),
    0xE8: ("inx", "imp"), 0xE9: ("sbc", "imm_m"), 0xEA: ("nop", "imp"), 0xEB: ("xba", "imp"),
    0xEC: ("cpx", "abs"), 0xED: ("sbc", "abs"), 0xEE: ("inc", "abs"), 0xEF: ("sbc", "al"),
    0xF0: ("beq", "rel"), 0xF1: ("sbc", "izy"), 0xF2: ("sbc", "ind"), 0xF3: ("sbc", "srindy"),
    0xF4: ("pea", "abs"), 0xF5: ("sbc", "dpx"), 0xF6: ("inc", "dpx"), 0xF7: ("sbc", "ily"),
    0xF8: ("sed", "imp"), 0xF9: ("sbc", "aby"), 0xFA: ("plx", "imp"), 0xFB: ("xce", "imp"),
    0xFC: ("jsr", "indx"), 0xFD: ("sbc", "abx"), 0xFE: ("inc", "abx"), 0xFF: ("sbc", "alx"),
}

# The processor status register's mode bits. Bit 5 is M (accumulator/memory), and bit 4 is X
# (index registers). A set bit means 8-bit mode; REP clears bits and SEP sets them.
M_BIT = 0x20
X_BIT = 0x10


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
        return int(parts[0], 16)
    if len(parts) == 2:
        return (int(parts[0], 16) << 16) | int(parts[1], 16)
    raise ValueError("not an address: " + text)


def operand_text(mode, data, pc, m16=True, x16=True):
    """The operand of an instruction, as it is written in the assembly."""
    def signed(value, size):
        bits = size * 8
        return value - (1 << bits) if value & (1 << (bits - 1)) else value

    def word():
        return data[0] | (data[1] << 8)

    def long():
        return data[0] | (data[1] << 8) | (data[2] << 16)

    if mode in ("imp", "acc"):
        return "" if mode == "imp" else "A"
    if mode == "sig":
        return "#$%02X" % data[0]
    if mode in ("imm", "imm_m", "imm_x"):
        # REP and SEP always have a one-byte immediate; only the data/index immediates follow M/X.
        wide = mode == "imm_m" and m16 or mode == "imm_x" and x16
        return ("#$%04X" % word()) if wide else ("#$%02X" % data[0])
    if mode == "dp":
        return "$%02X" % data[0]
    if mode == "dpx":
        return "$%02X,X" % data[0]
    if mode == "dpy":
        return "$%02X,Y" % data[0]
    if mode == "izx":
        return "($%02X,X)" % data[0]
    if mode == "izy":
        return "($%02X),Y" % data[0]
    if mode == "ind":
        return "($%02X)" % data[0]
    if mode == "indx":
        return "($%04X,X)" % word()
    if mode == "absind":
        return "($%04X)" % word()
    if mode == "indl":
        return "[$%04X]" % word()
    if mode == "il":
        return "[$%02X]" % data[0]
    if mode == "ily":
        return "[$%02X],Y" % data[0]
    if mode == "sr":
        return "$%02X,S" % data[0]
    if mode == "sry":
        return "$%02X,Y,S" % data[0]
    if mode == "srind":
        return "($%02X,S)" % data[0]
    if mode == "srindy":
        return "($%02X,S),Y" % data[0]
    if mode == "rel":
        return "$%06X" % ((pc + 2 + signed(data[0], 1)) & 0xFFFFFF)
    if mode == "rell":
        return "$%06X" % ((pc + 3 + signed(word(), 2)) & 0xFFFFFF)
    if mode == "block":
        # The encoded bytes are destination bank, source bank; assembly prints source, destination.
        return "$%02X,$%02X" % (data[1], data[0])
    if mode == "abs":
        return "$%04X" % word()
    if mode == "abx":
        return "$%04X,X" % word()
    if mode == "aby":
        return "$%04X,Y" % word()
    if mode == "al":
        return "$%06X" % long()
    if mode == "alx":
        return "$%06X,X" % long()
    raise ValueError("unknown mode " + mode)


def _decode(cart, pc, m16, x16, follow_calls=True):
    """Decode one instruction and the control-flow successors of its processor state.

    The returned tuple is ``(next_pc, text, after_m, after_x, targets, fallthrough)``. Targets are
    absolute 24-bit addresses; their M/X state is the state after this instruction. ``fallthrough``
    is false for returns and unconditional transfers, but not for an indirect JSR, whose return
    still continues at ``next_pc``.
    """
    raw = cart.read(pc, 1)[0]
    entry = OPCODES.get(raw)
    if entry is None:
        return pc + 1, ".byte $%02X" % raw, m16, x16, [], True
    mnemonic, mode = entry
    if mode == "imm_m":
        size = 3 if m16 else 2
    elif mode == "imm_x":
        size = 3 if x16 else 2
    else:
        size = MODES[mode]
    data = cart.read(pc + 1, size - 1)
    text = operand_text(mode, data, pc, m16, x16)
    after_m, after_x = m16, x16
    if mnemonic in ("rep", "sep"):
        # A set M/X bit means 8-bit mode. REP clears named bits (selecting 16-bit mode),
        # while SEP sets them (selecting 8-bit mode); unnamed bits keep their old values.
        if mnemonic == "rep":
            if data[0] & M_BIT:
                after_m = True
            if data[0] & X_BIT:
                after_x = True
        else:
            if data[0] & M_BIT:
                after_m = False
            if data[0] & X_BIT:
                after_x = False

    targets = []
    fallthrough = True
    if mode == "rel":
        target = (pc + 2 + (data[0] - 0x100 if data[0] & 0x80 else data[0])) & 0xFFFFFF
        if mnemonic == "bra":
            targets.append(target)
            fallthrough = False
        elif mnemonic in ("bpl", "bmi", "bvc", "bvs", "bcc", "bcs", "bne", "beq"):
            targets.append(target)
    elif mode == "rell":
        target = (pc + 3 + (int.from_bytes(data, "little", signed=True))) & 0xFFFFFF
        # PER pushes the effective relative address; it does not transfer control to it.
        if mnemonic == "brl":
            targets.append(target)
            fallthrough = False
    elif mode == "abs" and mnemonic in ("jmp", "jsr"):
        target = (pc & 0xFF0000) | (data[0] | (data[1] << 8))
        if mnemonic == "jmp" or follow_calls:
            targets.append(target)
        if mnemonic == "jmp":
            fallthrough = False
    elif mode == "al" and mnemonic in ("jml", "jsl"):
        target = data[0] | (data[1] << 8) | (data[2] << 16)
        if mnemonic == "jml" or follow_calls:
            targets.append(target)
        if mnemonic == "jml":
            fallthrough = False
    elif mnemonic in ("jmp", "jml", "rts", "rtl", "rti"):
        # An indirect transfer has no statically known destination. An indirect JSR is different:
        # its caller continues after the call, so its fallthrough remains true.
        fallthrough = False
    return pc + size, mnemonic if not text else "%s %s" % (mnemonic, text), after_m, after_x, targets, fallthrough


def disasm(cart, address, count, m16=True, x16=True):
    """The instructions at an address, following the processor's M and X modes.

    The return value is ``(address, text, m16)`` for compatibility with the probe's callers. The
    initial modes are arguments because the cartridge's code does not encode them in its bytes.
    This is deliberately linear: use :func:`disasm_flow` when branch targets must be decoded with
    the processor state at the branch rather than with the fall-through path's state.
    """
    out = []
    pc = address
    for _ in range(count):
        next_pc, text, after_m, after_x, _, _ = _decode(cart, pc, m16, x16)
        out.append((pc, text, m16))
        pc, m16, x16 = next_pc, after_m, after_x
    return out


def disasm_flow(cart, address, count, m16=True, x16=True, follow_calls=True):
    """Decode a bounded control-flow graph, preserving M/X at every direct target.

    Conditional branches and calls contribute both their target and their fall-through path;
    unconditional branches and returns do not contribute a fall-through path. The result uses the
    same ``(address, text, entry_m16)`` tuples as :func:`disasm`, in discovery order. A PC reached
    with different processor modes is decoded separately, since its immediate widths can differ.
    Set ``follow_calls`` to false to inspect only the entry routine's local control flow.
    """
    out = []
    pending = [(address, m16, x16)]
    seen = set()
    while pending and len(out) < count:
        pc, entry_m, entry_x = pending.pop()
        key = (pc, entry_m, entry_x)
        if key in seen:
            continue
        seen.add(key)
        next_pc, text, after_m, after_x, targets, fallthrough = _decode(
            cart, pc, entry_m, entry_x, follow_calls)
        out.append((pc, text, entry_m))
        # Follow the fall-through path first, then direct targets. This keeps a routine's linear
        # body together while still decoding each target with its own incoming processor state.
        pending.extend((target, after_m, after_x) for target in targets)
        if fallthrough:
            pending.append((next_pc, after_m, after_x))
    return out


def main():
    root = DEFAULT_ROOT
    args = sys.argv[1:]
    m16 = True
    x16 = True
    if "--cart" in args:
        at = args.index("--cart")
        root = args[at + 1]
        del args[at:at + 2]
    if "--8bit" in args:
        at = args.index("--8bit")
        m16 = False
        x16 = False
        del args[at:at + 1]
    if not args:
        print(__doc__)
        return 1
    cart = Cartridge(root)
    address = parse_address(args[0])
    count = int(args[1], 10) if len(args) > 1 else 40
    for at, text, wide in disasm(cart, address, count, m16, x16):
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
        # Decode only instruction boundaries. A byte sequence in an immediate or an address can
        # otherwise look exactly like a call to the requested target.
        for at, m16, x16 in _instruction_boundaries(data, bank):
            op = data[at]
            entry = OPCODES.get(op)
            if entry is None:
                continue
            mnemonic, mode = entry
            if mode == "imm_m":
                size = 3 if m16 else 2
            elif mode == "imm_x":
                size = 3 if x16 else 2
            else:
                size = MODES[mode]
            if at + size > len(data):
                continue
            if mode == "al" and mnemonic in ("jsl", "jml"):
                value = data[at + 1] | (data[at + 2] << 8) | (data[at + 3] << 16)
                if value == target:
                    out.append((bank, at, "jsl" if mnemonic == "jsl" else "jml"))
            elif mode == "abs" and mnemonic in ("jsr", "jmp"):
                value = data[at + 1] | (data[at + 2] << 8)
                if value == (target & 0xFFFF) and bank == ((target >> 16) & 0xFF):
                    out.append((bank, at, "jsr" if mnemonic == "jsr" else "jmp"))
    return out


def _instruction_boundaries(data, bank):
    """Decode one bank linearly, yielding ``(offset, m16, x16)`` at instruction boundaries.

    Native code in the cartridge is predominantly straight-line 65816 code with embedded data. This
    is deliberately a reference-search aid, not a full control-flow disassembler: callers use its
    results only to identify candidate references, and must still verify the instruction boundary.
    """
    pc = 0
    m16 = True
    x16 = True
    while pc < len(data):
        yield pc, m16, x16
        raw = data[pc]
        entry = OPCODES.get(raw)
        if entry is None:
            pc += 1
            continue
        mnemonic, mode = entry
        if mode == "imm_m":
            size = 3 if m16 else 2
        elif mode == "imm_x":
            size = 3 if x16 else 2
        else:
            size = MODES[mode]
        if pc + size > len(data):
            return
        if mnemonic in ("rep", "sep"):
            immediate = data[pc + 1]
            if mnemonic == "rep":
                if immediate & M_BIT:
                    m16 = True
                if immediate & X_BIT:
                    x16 = True
            else:
                if immediate & M_BIT:
                    m16 = False
                if immediate & X_BIT:
                    x16 = False
        pc += size
