<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Reference

A recording of the retail game — a longplay, a tool-assisted run, anything that plays the
cartridge — is the only way to see what the retail actually does on the screen.  `compare.py`
looks the port's pictures up in such a recording and compares them with it pixel by pixel, so
that "as close to retail as the recording can show" is a number and not an opinion.

```sh
# A screen at a time: every picture the port wrote is looked up in the recording and compared.
python3 tools/reference/compare.py --reference ~/.cache/earthbound-ref/longplay.mkv \
    --port /tmp/eb-parity/title --out /tmp/eb-parity/diff

# A whole sequence: every frame of the port's attract sequence is matched with the frame of the
# recording that shows the same thing, which says whether the two pictures are the same and
# whether they happen at the same moment.
python3 tools/reference/compare.py --reference ~/.cache/earthbound-ref/longplay.mkv \
    --start 0 --duration 80 --fps 60.0593 \
    --sequence /tmp/eb-parity/frames/attract.frames --out /tmp/eb-parity/diff-sequence
```

The recording may live on a web server; its frames are read over HTTP, so a recording that was
never downloaded whole can still be used:

```sh
python3 tools/reference/compare.py \
    --reference https://archive.org/download/snes-longplay-earth-bound-us/SNES_longplay_-_EarthBound_-_US.mkv \
    --start 0 --duration 80 --fps 60.0593 --port /tmp/eb-parity/title --out /tmp/eb-parity/diff
```

## What the comparison says

- The recording is compressed, so its colours are the retail's colours only to within a few
  steps.  The comparison counts the pixels that differ by more than `--tolerance` (16 by
  default) and writes, for every screen, the frame of the recording it matched and a picture of
  the two side by side with the differing pixels marked.
- The longplay recordings are at twice the Super NES's own 256x224 (512x448), so the frames
  are reduced to the size the game draws at before they are compared.
- A recording of the *Japanese* game is a good reference for the pictures both versions share
  (the logos, the opening picture, the towns) and a poor one for the text.

## Where the recordings come from

- `https://archive.org/details/snes-longplay-earth-bound-us` — the US game, a full playthrough,
  at twice the Super NES's own resolution.
- `https://archive.org/details/SnesEarthboundIn3042.12` — the Japanese game, a tool-assisted run
  at the Super NES's own resolution.

Both are read over HTTP and kept in `~/.cache/earthbound-ref` once they have been read; nothing
from a recording is ever committed.