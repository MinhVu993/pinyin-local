#!/usr/bin/env python3
"""Compile MakeMeAHanzi graphics.txt into compact binary data/handwriting_strokes.bin."""

from __future__ import annotations

import json
import math
import os
import struct
import urllib.request
from pathlib import Path

GRAPHICS_URL = "https://raw.githubusercontent.com/skishore/makemeahanzi/master/graphics.txt"
POINTS_PER_STROKE = 8
MAGIC = b"PYHW"
VERSION = 1


def resample_stroke(points: list[tuple[float, float]], target_n: int) -> list[tuple[float, float]]:
    if not points:
        return [(0.0, 0.0)] * target_n
    if len(points) == 1:
        return [points[0]] * target_n

    dists = [0.0]
    total = 0.0
    for i in range(1, len(points)):
        dx = points[i][0] - points[i - 1][0]
        dy = points[i][1] - points[i - 1][1]
        total += math.hypot(dx, dy)
        dists.append(total)

    if total < 1e-6:
        return [points[0]] * target_n

    out: list[tuple[float, float]] = []
    seg = 0
    for k in range(target_n):
        target_d = (k / (target_n - 1)) * total
        while seg < len(dists) - 2 and dists[seg + 1] < target_d:
            seg += 1
        d0, d1 = dists[seg], dists[seg + 1]
        span = d1 - d0
        t = 0.0 if span < 1e-9 else (target_d - d0) / span
        x = points[seg][0] + t * (points[seg + 1][0] - points[seg][0])
        y = points[seg][1] + t * (points[seg + 1][1] - points[seg][1])
        out.append((x, y))
    return out


def normalize_strokes(medians: list[list[list[float]]]) -> list[list[tuple[int, int]]]:
    # MakeMeAHanzi coordinates have Y pointing UP (approx -124..900).
    # Flip Y to screen coordinates (Y pointing DOWN) to match WPF InkCanvas.
    flipped: list[list[tuple[float, float]]] = []
    min_x = float("inf")
    min_y = float("inf")
    max_x = float("-inf")
    max_y = float("-inf")

    for stroke in medians:
        if not stroke:
            continue
        pts: list[tuple[float, float]] = []
        for pt in stroke:
            x = float(pt[0])
            y = 900.0 - float(pt[1])
            pts.append((x, y))
            if x < min_x: min_x = x
            if y < min_y: min_y = y
            if x > max_x: max_x = x
            if y > max_y: max_y = y
        if pts:
            flipped.append(pts)

    if not flipped:
        return []

    width = max_x - min_x
    height = max_y - min_y
    scale = max(width, height, 1.0)
    offset_x = (scale - width) * 0.5
    offset_y = (scale - height) * 0.5

    normalized: list[list[tuple[int, int]]] = []
    for pts in flipped:
        resampled = resample_stroke(pts, POINTS_PER_STROKE)
        q_pts: list[tuple[int, int]] = []
        for x, y in resampled:
            nx = int(round(((x - min_x + offset_x) / scale) * 255.0))
            ny = int(round(((y - min_y + offset_y) / scale) * 255.0))
            nx = max(0, min(255, nx))
            ny = max(0, min(255, ny))
            q_pts.append((nx, ny))
        normalized.append(q_pts)

    return normalized


def main() -> None:
    repo_root = Path(__file__).resolve().parent.parent
    raw_dir = repo_root / "tools" / "raw_data"
    raw_dir.mkdir(parents=True, exist_ok=True)
    raw_path = raw_dir / "makemeahanzi_graphics.txt"

    if not raw_path.exists():
        print(f"Downloading {GRAPHICS_URL} ...")
        tmp = raw_path.with_suffix(".tmp")
        try:
            urllib.request.urlretrieve(GRAPHICS_URL, tmp)
            os.replace(tmp, raw_path)
        except Exception:
            if tmp.exists():
                tmp.unlink()
            raise

    records: list[tuple[bytes, list[list[tuple[int, int]]]]] = []
    with raw_path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            obj = json.loads(line)
            ch = obj.get("character", "")
            medians = obj.get("medians", [])
            if not ch or not medians or len(medians) > 64:
                continue
            strokes = normalize_strokes(medians)
            if not strokes:
                continue
            records.append((ch.encode("utf-8"), strokes))

    out_path = repo_root / "data" / "handwriting_strokes.bin"
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_out = out_path.with_suffix(".bin.tmp")
    try:
        with tmp_out.open("wb") as out:
            out.write(MAGIC)
            out.write(struct.pack("<BBI", VERSION, POINTS_PER_STROKE, len(records)))
            for ch_bytes, strokes in records:
                out.write(struct.pack("<BB", len(ch_bytes), len(strokes)))
                out.write(ch_bytes)
                buf = bytearray(len(strokes) * POINTS_PER_STROKE * 2)
                idx = 0
                for stroke in strokes:
                    for x, y in stroke:
                        buf[idx] = x
                        buf[idx + 1] = y
                        idx += 2
                out.write(buf)
        os.replace(tmp_out, out_path)
    except Exception:
        if tmp_out.exists():
            tmp_out.unlink()
        raise

    size_mb = out_path.stat().st_size / (1024 * 1024)
    print(f"Compiled {len(records)} characters -> {out_path} ({size_mb:.2f} MB)")


if __name__ == "__main__":
    main()

