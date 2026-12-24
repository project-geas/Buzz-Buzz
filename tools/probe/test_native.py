#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Regression checks for the native 65816 disassembler."""

import os
import sys
import tempfile
import unittest

from native import Cartridge, disasm, disasm_flow, find_references


class DisassemblerTests(unittest.TestCase):
    def setUp(self):
        self.tempdir = tempfile.TemporaryDirectory()
        self.cart = Cartridge(self.tempdir.name)
        with open(os.path.join(self.tempdir.name, "C0.bin"), "wb") as handle:
            handle.write(bytes(65536))

    def tearDown(self):
        self.tempdir.cleanup()

    def write(self, address, data):
        bank = address >> 16
        offset = address & 0xFFFF
        with open(os.path.join(self.tempdir.name, f"{bank:02X}.bin"), "r+b") as handle:
            handle.seek(offset)
            handle.write(data)

    def test_long_address_mode_uses_its_own_width_in_16_bit_mode(self):
        # STA $004202 is four bytes, not the three bytes of STA $4202 in 8-bit mode.
        self.write(0xC00000, bytes.fromhex("C2 20 8F 02 42 00 EA"))
        instructions = disasm(self.cart, 0xC00000, 3)
        self.assertEqual([item[0] for item in instructions], [0xC00000, 0xC00002, 0xC00006])
        self.assertEqual(instructions[1][1], "sta $004202")
        self.assertEqual(instructions[2][1], "nop")

    def test_absolute_mode_keeps_its_width_in_16_bit_mode(self):
        self.write(0xC00000, bytes.fromhex("C2 20 AD 34 12 EA"))
        instructions = disasm(self.cart, 0xC00000, 3)
        self.assertEqual([item[0] for item in instructions], [0xC00000, 0xC00002, 0xC00005])
        self.assertEqual(instructions[1][1], "lda $1234")
        self.assertEqual(instructions[2][1], "nop")

    def test_rep_and_sep_track_both_processor_width_flags(self):
        # REP #$30 clears M and X: the following LDA and LDX immediates are two bytes each.
        # SEP #$10 sets X only: LDA remains wide while LDX becomes one byte.
        self.write(0xC00000, bytes.fromhex(
            "C2 30 A9 34 12 A2 78 56 E2 10 A9 34 12 A2 78 EA"))
        instructions = disasm(self.cart, 0xC00000, 7)
        self.assertEqual([item[0] for item in instructions],
                         [0xC00000, 0xC00002, 0xC00005, 0xC00008, 0xC0000A, 0xC0000D, 0xC0000F])
        # The byte stream is REP, LDA, LDX, SEP, LDA, LDX, NOP; each immediate is two bytes in
        # 16-bit mode and one in 8-bit mode.
        self.assertEqual(instructions[1][1], "lda #$1234")
        self.assertEqual(instructions[2][1], "ldx #$5678")
        self.assertEqual(instructions[4][1], "lda #$1234")
        self.assertEqual(instructions[5][1], "ldx #$78")

    def test_rep_selects_wide_immediates_and_sep_selects_narrow_ones(self):
        self.write(0xC00000, bytes.fromhex("C2 30 A9 34 12 A2 78 56 E2 10 A9 34 12 A2 78 EA"))
        instructions = disasm(self.cart, 0xC00000, 7, m16=False, x16=False)
        self.assertEqual([item[0] for item in instructions],
                         [0xC00000, 0xC00002, 0xC00005, 0xC00008, 0xC0000A, 0xC0000D, 0xC0000F])
        self.assertEqual([item[1] for item in instructions], [
            "rep #$30", "lda #$1234", "ldx #$5678", "sep #$10",
            "lda #$1234", "ldx #$78", "nop"])

    def test_direct_page_long_indirect_width_is_two_bytes(self):
        self.write(0xC00000, bytes.fromhex("C2 20 07 34 EA"))
        instructions = disasm(self.cart, 0xC00000, 3)
        self.assertEqual([item[0] for item in instructions], [0xC00000, 0xC00002, 0xC00004])
        self.assertEqual(instructions[1][1], "ora [$34]")
        self.assertEqual(instructions[2][1], "nop")

    def test_stack_relative_and_absolute_indirect_widths(self):
        self.write(0xC00000, bytes.fromhex(
            "A3 04 13 05 83 06 6C 34 12 7C 78 56 FC 9A BC EA"))
        instructions = disasm(self.cart, 0xC00000, 7)
        self.assertEqual([item[1] for item in instructions], [
            "lda $04,S", "ora ($05,S),Y", "sta $06,S", "jmp ($1234)",
            "jmp ($5678,X)", "jsr ($BC9A,X)", "nop"])
        self.assertEqual([item[0] for item in instructions], [
            0xC00000, 0xC00002, 0xC00004, 0xC00006, 0xC00009,
            0xC0000C, 0xC0000F])

    def test_immediate_width_still_follows_processor_mode(self):
        self.write(0xC00000, bytes.fromhex("C2 20 A9 34 12 EA E2 20 A9 34 EA"))
        instructions = disasm(self.cart, 0xC00000, 6)
        self.assertEqual([item[0] for item in instructions],
                         [0xC00000, 0xC00002, 0xC00005, 0xC00006, 0xC00008, 0xC0000A])
        # REP #$20 selects 16-bit mode; SEP #$20 selects 8-bit mode again.
        self.assertEqual(instructions[1][1], "lda #$1234")
        self.assertEqual(instructions[3][1], "sep #$20")
        self.assertEqual(instructions[4][1], "lda #$34")
        self.assertEqual(instructions[5][1], "nop")

    def test_signature_opcodes_consume_their_signature_byte(self):
        self.write(0xC00000, bytes.fromhex("00 7F 02 80 42 81 EA"))
        instructions = disasm(self.cart, 0xC00000, 4)
        self.assertEqual([item[0] for item in instructions],
                         [0xC00000, 0xC00002, 0xC00004, 0xC00006])
        self.assertEqual([item[1] for item in instructions], [
            "brk #$7F", "cop #$80", "wdm #$81", "nop"])

    def test_long_indirect_jump_has_a_three_byte_operand(self):
        self.write(0xC00000, bytes.fromhex("DC 34 12 EA"))
        instructions = disasm(self.cart, 0xC00000, 2)
        self.assertEqual([item[0] for item in instructions], [0xC00000, 0xC00003])
        self.assertEqual([item[1] for item in instructions], ["jml [$1234]", "nop"])
        flow = disasm_flow(self.cart, 0xC00000, 2)
        self.assertEqual([item[0] for item in flow], [0xC00000])

    def test_block_move_and_relative_long_operands(self):
        self.write(0xC00000, bytes.fromhex("44 01 02 54 03 04 62 02 00 EA"))
        instructions = disasm(self.cart, 0xC00000, 4)
        self.assertEqual([item[1] for item in instructions], [
            "mvp $02,$01", "mvn $04,$03", "per $C0000B", "nop"])
        flow = disasm_flow(self.cart, 0xC00000, 4)
        self.assertEqual([item[0] for item in flow], [
            0xC00000, 0xC00003, 0xC00006, 0xC00009])

    def test_flow_decodes_a_branch_target_with_the_branches_processor_mode(self):
        # The fall-through path sets M and X to 8-bit mode. The branch target instead inherits the
        # 16-bit mode from before the conditional branch, so its LDA immediate is two bytes.
        self.write(0xC00000, bytes.fromhex(
            "C2 30 F0 08 E2 30 A9 34 60 00 00 00 A9 78 56 60"))
        instructions = disasm_flow(self.cart, 0xC00000, 7)
        by_address = {item[0]: item[1] for item in instructions}
        self.assertEqual(set(by_address),
                         {0xC00000, 0xC00002, 0xC00004, 0xC00006, 0xC00008,
                          0xC0000C, 0xC0000F})
        self.assertEqual(by_address[0xC00002], "beq $C0000C")
        self.assertEqual(by_address[0xC00004], "sep #$30")
        self.assertEqual(by_address[0xC00006], "lda #$34")
        self.assertEqual(by_address[0xC0000C], "lda #$5678")

    def test_flow_stops_at_a_return_instead_of_decoding_the_next_routine(self):
        self.write(0xC00000, bytes.fromhex("C2 20 A9 34 12 60 A9 78 56"))
        instructions = disasm_flow(self.cart, 0xC00000, 4)
        self.assertEqual([item[0] for item in instructions], [0xC00000, 0xC00002, 0xC00005])
        self.assertEqual(instructions[-1][1], "rts")

    def test_flow_decodes_a_direct_call_target_and_its_return_path(self):
        self.write(0xC00000, bytes.fromhex(
            "20 09 00 E2 20 A9 34 EA 60 C2 20 A9 78 56 60"))
        instructions = disasm_flow(self.cart, 0xC00000, 7)
        self.assertEqual([(item[0], item[1]) for item in instructions], [
            (0xC00000, "jsr $0009"),
            (0xC00003, "sep #$20"),
            (0xC00005, "lda #$34"),
            (0xC00007, "nop"),
            (0xC00008, "rts"),
            (0xC00009, "rep #$20"),
            (0xC0000B, "lda #$5678"),
        ])

    def test_reference_search_ignores_call_bytes_inside_immediates(self):
        # LDA #$0009 contains the same bytes as JSR $0009, but is not a call.
        self.write(0xC00000, bytes.fromhex("A9 09 00 20 09 00 60"))
        self.assertEqual(find_references(self.cart, 0xC00009), [(0xC0, 3, "jsr")])

    def test_reference_search_tracks_processor_width_at_each_instruction(self):
        # The first JSL-shaped sequence is inside LDA's 16-bit immediate. After SEP #$20, the
        # second sequence is a real JSL and must be reported.
        self.write(0xC00000, bytes.fromhex("C2 20 A9 22 09 00 C1 60 E2 20 22 09 00 C1 60"))
        self.assertEqual(find_references(self.cart, 0xC10009), [(0xC0, 10, "jsl")])

    def test_reference_search_distinguishes_indirect_long_jump_from_direct_call(self):
        # JML [$1234] has an indirect operand; only the following direct JSL names the target.
        self.write(0xC00000, bytes.fromhex("DC 09 00 22 09 00 C1 60"))
        self.assertEqual(find_references(self.cart, 0xC10009), [(0xC0, 3, "jsl")])

    def test_reference_search_finds_direct_long_jump(self):
        self.write(0xC00000, bytes.fromhex("5C 09 00 C1 60"))
        self.assertEqual(find_references(self.cart, 0xC10009), [(0xC0, 0, "jml")])


if __name__ == "__main__":
    unittest.main()
