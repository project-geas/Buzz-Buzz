#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Compare the port with a recording of the retail game.

The reference is a recording of the retail cartridge - a longplay, a tool-assisted run, anything
that plays the retail game.  Two things can be compared with it:

* a screen at a time.  Every picture the port wrote is looked up in the recording by its picture
  and then compared with it pixel by pixel, so that "as close to retail as the recording can show"
  is a number and not an opinion;
* a whole sequence.  Every frame of the port's attract sequence is compared with the frame of the
  recording that shows the same thing, which says both whether the two pictures are the same and
  whether they happen at the same moment.

    python3 tools/reference/compare.py --reference ~/.cache/earthbound-ref/tas.mp4 \
        --port /tmp/eb-parity/title --out /tmp/eb-parity/diff-title

    python3 tools/reference/compare.py --reference https://archive.org/download/.../longplay.mkv \
        --start 0 --duration 120 --fps 60.0593 --sequence /tmp/eb-parity/attract.frames \
        --out /tmp/eb-parity/diff-sequence

The recording is compressed, so its colours are the retail's colours only to within a few steps; the
comparison therefore counts the pixels that differ by more than --tolerance and reports where they
are, which is what tells a layout difference (a whole window in the wrong place) from the
recording's own noise.
"""

import argparse
import hashlib
import os
import subprocess
import sys

import numpy as np
from PIL import Image

WIDTH = 256
HEIGHT = 224
FRAME_BYTES = WIDTH * HEIGHT * 3
PORT_FRAME_BYTES = WIDTH * HEIGHT * 4
# The picture a frame is reduced to before it is looked up in the recording: enough to tell the
# screens apart, small enough to hold a stretch of the recording in memory.
INDEX_WIDTH = 64
INDEX_HEIGHT = 56


def ffmpeg(*args):
    result = subprocess.run(("ffmpeg", "-v", "error") + args, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode != 0:
        raise RuntimeError("ffmpeg failed: " + result.stderr.decode("utf-8", "replace"))
    return result.stdout


def scale_to_gray(png_path):
    """The frame's picture reduced the way the index was reduced, so the two can be compared."""
    raw = ffmpeg("-i", png_path, "-vf", f"scale={INDEX_WIDTH}:{INDEX_HEIGHT}:flags=area",
                 "-f", "rawvideo", "-pix_fmt", "gray", "-")
    return np.frombuffer(raw, dtype=np.uint8).reshape(INDEX_HEIGHT, INDEX_WIDTH)


def cache_path(args, kind):
    """The name the index or the frames of this stretch of this recording are kept under."""
    digest = hashlib.sha1(f"{args.reference}|{args.start}|{args.duration}|{args.fps}|{kind}".encode()).hexdigest()[:16]
    return os.path.join(args.cache, f"reference-{digest}.{kind}")


def reference_frames(args):
    """The stretch of the recording at the Super NES's own resolution, read once and kept."""
    path = cache_path(args, "frames")
    if os.path.exists(path + ".npy"):
        return np.load(path + ".npy", mmap_mode="r")
    os.makedirs(args.cache, exist_ok=True)
    command = ["-ss", f"{args.start:.6f}", "-i", args.reference]
    if args.duration > 0:
        command += ["-t", f"{args.duration:.6f}"]
    command += ["-vf", "scale=256:224:flags=area", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]
    print(f"reading {args.reference} from {args.start:.1f}s for {args.duration:.1f}s ...", file=sys.stderr)
    raw = ffmpeg(*command)
    frames = np.frombuffer(raw, dtype=np.uint8)
    frames = frames[:len(frames) // FRAME_BYTES * FRAME_BYTES].reshape(-1, HEIGHT, WIDTH, 3)
    np.save(path, frames)
    return frames


def read_port_frame(path):
    """A screen the port drew: either its raw 256x224 RGBA or a PNG."""
    if path.endswith(".rgba"):
        raw = np.fromfile(path, dtype=np.uint8)
        if raw.size < PORT_FRAME_BYTES:
            raise RuntimeError(f"{path} is not a 256x224 RGBA picture")
        frame = raw[:PORT_FRAME_BYTES].reshape(HEIGHT, WIDTH, 4)
        return frame[:, :, :3].astype(np.int16)
    image = Image.open(path).convert("RGB")
    if image.size != (WIDTH, HEIGHT):
        image = image.resize((WIDTH, HEIGHT), Image.LANCZOS)
    return np.asarray(image).astype(np.int16)


def grey_of(frame):
    """A frame reduced to the size a screen is looked up at."""
    return (frame[:, :, 0].astype(np.int32) * 77 + frame[:, :, 1].astype(np.int32) * 151
            + frame[:, :, 2].astype(np.int32) * 28) >> 8


def reduce_frame(frame):
    """A frame reduced to the index size, the same way ffmpeg reduces the recording's."""
    image = Image.fromarray(frame.astype(np.uint8)).resize((INDEX_WIDTH, INDEX_HEIGHT), Image.BOX)
    return np.asarray(image.convert("L"))


def candidates(index, query, count):
    """The frames of the recording whose picture is nearest the query's."""
    flat = index.reshape(len(index), -1)
    query_flat = query.reshape(-1).astype(np.int16)
    scores = np.empty(len(flat), dtype=np.int32)
    step = 4096
    for start in range(0, len(flat), step):
        block = flat[start:start + step].astype(np.int16)
        scores[start:start + len(block)] = np.abs(block - query_flat).sum(axis=1)
    order = np.argsort(scores)[:count]
    return [int(n) for n in order]


def side_by_side(port_frame, reference, differing, out_path):
    strip = np.zeros((HEIGHT * 2, WIDTH * 2 + 8, 3), dtype=np.uint8)
    strip[:HEIGHT, :WIDTH] = np.clip(port_frame, 0, 255).astype(np.uint8)
    strip[:HEIGHT, WIDTH + 8:] = np.clip(reference, 0, 255).astype(np.uint8)
    mark = strip.copy()
    mark[HEIGHT:, :WIDTH][differing] = (255, 0, 255)
    Image.fromarray(mark).save(out_path)

def build_index(frames):
    """Every frame of the recording reduced to the size a screen is looked up at."""
    return np.stack([reduce_frame(frame) for frame in frames])


def compare_screens(args, index, frames):
    """Every screen the port wrote, looked up in the recording and compared with it."""
    os.makedirs(args.out, exist_ok=True)
    screens = [os.path.join(args.port, name) for name in sorted(os.listdir(args.port))
               if name.endswith(".rgba") or name.endswith(".png")]
    if not screens:
        print(f"no screens in {args.port}", file=sys.stderr)
        return 1
    rows = []
    for path in screens:
        port_frame = read_port_frame(path)
        query = reduce_frame(port_frame)
        best = None
        for number in candidates(index, query, args.candidates):
            reference = frames[number].astype(np.int16)
            differing = np.abs(port_frame - reference).max(axis=2) > args.tolerance
            count = int(differing.sum())
            if best is None or count < best[0]:
                best = (count, number, reference, differing)
        count, number, reference, differing = best
        rows.append((os.path.basename(path), number, count, 100.0 * count / (WIDTH * HEIGHT)))
        side_by_side(port_frame, reference, differing,
                     os.path.join(args.out, os.path.basename(path) + ".diff.png"))
    report = os.path.join(args.out, "report.md")
    with open(report, "w") as handle:
        handle.write("# The port's screens against the recording of the retail game\n\n")
        handle.write(f"Reference: {args.reference} ({len(frames)} frames from {args.start:.1f}s).\n\n")
        handle.write("| screen | recording frame | pixels over tolerance | share |\n")
        handle.write("| --- | --- | --- | --- |\n")
        for name, number, count, share in rows:
            handle.write(f"| {name} | {number} ({args.start + number / args.fps:.2f}s) | {count} | {share:.2f}% |\n")
    for name, number, count, share in rows:
        print(f"{name:38s} frame {number:6d}  {count:6d} px  {share:6.2f}%")
    print(f"report: {report}")
    return 0

def compare_sequence(args, index, frames):
    """Every frame of the port's sequence, matched with the frame of the recording that shows it."""
    os.makedirs(args.out, exist_ok=True)
    raw = np.fromfile(args.sequence, dtype=np.uint8)
    count = len(raw) // PORT_FRAME_BYTES
    port = raw[:count * PORT_FRAME_BYTES].reshape(count, HEIGHT, WIDTH, 4)[:, :, :, :3]
    if count == 0:
        print(f"no frames in {args.sequence}", file=sys.stderr)
        return 1
    print(f"{count} frames from the port, {len(frames)} frames of the recording", flush=True)

    # The offset between the two: the recording may begin before the game does, and its frames may
    # not run at exactly the game's rate, so the offset is searched for and then refined frame by
    # frame.
    flat = index.reshape(len(index), -1).astype(np.int32)
    port_index = np.stack([reduce_frame(frame) for frame in port]).reshape(count, -1).astype(np.int32)
    step = max(1, count // 60)
    offsets = []
    for offset in range(args.offset_min, args.offset_max + 1):
        total = 0
        usable = 0
        for i in range(0, count, step):
            j = i + offset
            if 0 <= j < len(frames):
                total += int(np.abs(flat[j] - port_index[i]).sum())
                usable += 1
        if usable:
            offsets.append((total / usable, offset))
    offsets.sort()
    base = offsets[0][1]
    print(f"the recording is {base} frames away from the port", flush=True)

    rows = []
    for i in range(count):
        query = port_index[i]
        best = None
        for offset in range(base - args.refine, base + args.refine + 1):
            j = i + offset
            if 0 <= j < len(frames):
                score = int(np.abs(flat[j] - query).sum())
                if best is None or score < best[0]:
                    best = (score, j, offset)
        if best is None:
            continue
        reference = frames[best[1]].astype(np.int16)
        differing = np.abs(port[i].astype(np.int16) - reference).max(axis=2) > args.tolerance
        rows.append((i, best[2], int(differing.sum()), differing))

    counts = np.array([row[2] for row in rows])
    shifts = np.array([row[1] for row in rows])
    report = os.path.join(args.out, "report.md")
    with open(report, "w") as handle:
        handle.write("# The port's sequence against the recording of the retail game\n\n")
        handle.write(f"Port: {args.sequence} ({count} frames)\n\n")
        handle.write(f"Reference: {args.reference} ({len(frames)} frames from {args.start:.1f}s)\n\n")
        handle.write(f"- frames compared: {len(rows)}\n")
        handle.write(identical_line(args.tolerance, counts, len(rows)))
        handle.write(f"- pixels differing: median {int(np.median(counts))}, worst {int(counts.max())} of {WIDTH * HEIGHT}\n")
        handle.write(f"- the recording's frame away from the port: {base} at the start, {int(shifts[-1])} at the end\n\n")
        handle.write("| port frame | recording frame | pixels over tolerance |\n")
        handle.write("| --- | --- | --- |\n")
        for i, offset, count_, differing in sorted(rows, key=lambda row: -row[2])[:40]:
            handle.write(f"| {i} | {i + offset} | {count_} |\n")
    worst = sorted(rows, key=lambda row: -row[2])[:20]
    for i, offset, count_, differing in worst:
        side_by_side(port[i], frames[i + offset].astype(np.int16), differing,
                     os.path.join(args.out, f"frame-{i:05d}.diff.png"))
    for i, offset, count_, differing in worst:
        print(f"port frame {i:6d}  recording frame {i + offset:6d}  {count_:6d} px differ")
    print(f"report: {report}")
    return 0


def identical_line(tolerance, counts, total):
    """How many frames of the sequence are the same picture as the recording's."""
    same = int((counts == 0).sum())
    return f"- frames identical within {tolerance}: {same} ({100.0 * same / max(1, total):.1f}%)\n"

def main():
    parser = argparse.ArgumentParser(description="compare the port with a recording of the retail game")
    parser.add_argument("--reference", required=True, help="the recording of the retail game")
    parser.add_argument("--out", required=True, help="where the differences are written")
    parser.add_argument("--port", help="a directory of the port's captured screens")
    parser.add_argument("--sequence", help="the port's frames, one 256x224 RGBA picture after another")
    parser.add_argument("--start", type=float, default=0.0, help="where in the recording to look")
    parser.add_argument("--duration", type=float, default=0.0, help="how much of the recording to look at")
    parser.add_argument("--fps", type=float, default=60.0, help="the recording's frames a second")
    parser.add_argument("--cache", default=os.path.expanduser("~/.cache/earthbound-ref"),
                        help="where the recording is kept once it has been read")
    parser.add_argument("--tolerance", type=int, default=16,
                        help="how far a colour may differ and still count as the same")
    parser.add_argument("--candidates", type=int, default=8,
                        help="how many frames of the recording to check")
    parser.add_argument("--offset-min", type=int, default=-120, help="the earliest the recording may begin")
    parser.add_argument("--offset-max", type=int, default=600, help="the latest the recording may begin")
    parser.add_argument("--refine", type=int, default=8, help="how far either side of the offset to look")
    args = parser.parse_args()

    if not args.port and not args.sequence:
        parser.error("either --port or --sequence is needed")
    frames = reference_frames(args)
    index = build_index(frames)
    if args.sequence:
        return compare_sequence(args, index, frames)
    return compare_screens(args, index, frames)


if __name__ == "__main__":
    sys.exit(main())
