#!/usr/bin/env python3
"""Offline dictionary compiler for Pinyin Viet IME.

Downloads (with local caching in tools/raw_data/) and merges:
  1. Rime-Ice 8105.dict.yaml (8,105 standard Hanzi + frequencies)
  2. Rime-Ice base.dict.yaml (modern Chinese phrases + frequencies)
  3. CVDICT.u8 (Traditional/Simplified, numbered Pinyin, Vietnamese meanings)
  4. hanviet.csv (Han-Viet readings per character & Pinyin)

Outputs a pre-indexed read-only SQLite database at data/pinyin_dict.db.
Uses Python 3 standard library only.
"""

from __future__ import annotations

import argparse
import ast
import csv
import os
import re
import sqlite3
import sys
import time
import unicodedata
import urllib.request
from collections import Counter, defaultdict
from pathlib import Path

SOURCES = {
    "8105.dict.yaml": "https://raw.githubusercontent.com/iDvel/rime-ice/main/cn_dicts/8105.dict.yaml",
    "base.dict.yaml": "https://raw.githubusercontent.com/iDvel/rime-ice/main/cn_dicts/base.dict.yaml",
    "CVDICT.u8": "https://raw.githubusercontent.com/ph0ngp/CVDICT/main/CVDICT.u8",
    "hanviet.csv": "https://raw.githubusercontent.com/ph0ngp/hanviet-pinyin-wordlist/main/hanviet.csv",
}

TONE_MARKS: dict[str, tuple[str, str, str, str]] = {
    "a": ("ā", "á", "ǎ", "à"),
    "e": ("ē", "é", "ě", "è"),
    "i": ("ī", "í", "ǐ", "ì"),
    "o": ("ō", "ó", "ǒ", "ò"),
    "u": ("ū", "ú", "ǔ", "ù"),
    "ü": ("ǖ", "ǘ", "ǚ", "ǜ"),
}

TONED_TO_PLAIN_MAP: dict[str, tuple[str, int]] = {}
for _base_v, _marks in TONE_MARKS.items():
    for _idx, _marked in enumerate(_marks, start=1):
        TONED_TO_PLAIN_MAP[_marked] = ("v" if _base_v == "ü" else _base_v, _idx)

CVDICT_LINE_RE = re.compile(r"^(\S+)\s+(\S+)\s+\[([^\]]+)\]\s+/(.+)/\s*$")
PLAIN_SYLLABLE_RE = re.compile(r"^[a-z]+$")
PAREN_CLASSIFIER_RE = re.compile(r"\(\s*(?:CL|LT|Lượng từ)\s*:[^)]*\)", re.IGNORECASE)
INLINE_CLASSIFIER_RE = re.compile(r"(?:^|[;,]\s*)(?:CL|LT|Lượng từ)\s*:.*$", re.IGNORECASE)
PAREN_PRON_RE = re.compile(
    r"\(\s*(?:(?:cũng|khẩu ngữ|thường|văn viết|phương ngữ|luôn|nhưng|ở đài loan|tại đài loan|tiếng đài loan)\s+)?"
    r"(?:cách\s+(?:phát\s+âm|đọc)|phát\s+âm|đọc)[^()]*?\[[^\]]*\][^)]*\)",
    re.IGNORECASE,
)
PRON_GLOSS_RE = re.compile(
    r"^(?:\([^)]*\)\s*)*(?:"
    r"(?:(?:cũng|khẩu ngữ|thường|văn viết|phương ngữ|hoặc|tiếng đài loan|ở đài loan|tại đài loan)\s+)?(?:đọc\s+là|phát\s+âm\s+là)\b"
    r"|(?:(?:cũng|khẩu ngữ|thường|văn viết|phương ngữ|hoặc)\s+)?(?:đọc|phát\s+âm)\s*:?\s*\["
    r"|(?:cách\s+(?:phát\s+âm|đọc)|phát\s+âm)\s+(?:(?:ở|tại)\s+)?(?:đài\s+loan|bắc\s+kinh|khác)\s*(?:là|:)?\s*\["
    r")",
    re.IGNORECASE,
)
TRAILING_PRON_RE = re.compile(r"(?:^|[;,\s])(?:đọc\s+là|phát\s+âm\s+là)$", re.IGNORECASE)
PAREN_PINYIN_RE = re.compile(r"\[[^\]]*\]")
WHITESPACE_RE = re.compile(r"\s+")

NEUTRAL_TONE_PARTICLES = frozenset({"吗", "吧", "呢", "呀", "啦", "嘛", "么", "的", "地", "了", "着", "们"})
PARTICLE_GLOSS_CUES = ("(trợ từ", "trợ từ", "thán từ ở cuối câu", "hậu tố")

SKIP_GLOSS_PREFIXES = (
    "cl:",
    "lt:",
    "lượng từ:",
    "xem thêm ",
    "xem ",
    "biến thể của ",
    "biến thể cũ của ",
    "cũ của ",
    "cũng đọc là",
    "khẩu ngữ đọc là",
    "tiếng đài loan đọc là",
    "phát âm là",
    "phát âm [",
    "thường đọc là",
    "đọc là ",
)

STUB_GLOSS_PREFIXES = (
    "dùng trong ",
    "xem ",
    "xem thêm ",
    "biến thể ",
    "cũ của ",
    "viết tắt của ",
)

MAX_CHAR_LEN = 8
MAX_MEANING_LEN = 45
CVDICT_ONLY_DEFAULT_FREQ = 10
DEFAULT_MIN_RIME_FREQ = 2000


def is_cjk_char(ch: str) -> bool:
    code = ord(ch)
    return (
        0x4E00 <= code <= 0x9FFF
        or 0x3400 <= code <= 0x4DBF
        or 0xF900 <= code <= 0xFAFF
        or 0x20000 <= code <= 0x2A6DF
        or 0x2A700 <= code <= 0x2B73F
        or 0x2B740 <= code <= 0x2B81F
        or 0x2B820 <= code <= 0x2CEAF
        or 0x2CEB0 <= code <= 0x2EBEF
        or 0x30000 <= code <= 0x3134F
    )


def is_all_cjk(text: str) -> bool:
    return bool(text) and all(is_cjk_char(c) for c in text)


def parse_syllable(raw: str) -> tuple[str, int] | None:
    """Parse a numbered or tone-marked syllable into (plain_v, tone 0..5)."""
    s = unicodedata.normalize("NFC", raw.strip()).lower()
    if not s:
        return None

    tone = 0
    if s[-1] in "012345":
        tone = int(s[-1])
        s = s[:-1]

    s = s.replace("u:", "v").replace("ü", "v")

    out_chars: list[str] = []
    for ch in s:
        if ch in TONED_TO_PLAIN_MAP:
            base, detected_tone = TONED_TO_PLAIN_MAP[ch]
            out_chars.append(base)
            if tone == 0:
                tone = detected_tone
        else:
            out_chars.append(ch)

    plain = "".join(out_chars)
    if not plain or plain == "xx" or not PLAIN_SYLLABLE_RE.match(plain):
        return None
    return plain, tone


def to_toned_syllable(plain: str, tone: int) -> str:
    """Convert a normalized plain syllable (using v for ü) + tone 0..5 to tone-marked Pinyin."""
    base = plain.replace("v", "ü")
    if tone not in (1, 2, 3, 4):
        return base

    tone_idx = tone - 1
    if "a" in base:
        pos = base.index("a")
    elif "e" in base:
        pos = base.index("e")
    elif "ou" in base:
        pos = base.index("o")
    else:
        pos = -1
        for i, ch in enumerate(base):
            if ch in TONE_MARKS:
                pos = i

    if pos < 0:
        return base

    vowel = base[pos]
    return base[:pos] + TONE_MARKS[vowel][tone_idx] + base[pos + 1 :]


def truncate_on_word_boundary(text: str, max_len: int) -> str:
    if len(text) <= max_len:
        return text
    limit = max_len - 1  # reserve 1 char for '…'
    cut = text[:limit]
    space_idx = cut.rfind(" ")
    if space_idx >= max_len // 2:
        cut = cut[:space_idx]
    cut = cut.rstrip(" ,;:-/")
    return cut + "…"


def is_pronunciation_note(gloss: str) -> bool:
    low = gloss.strip().lower()
    return low.startswith(SKIP_GLOSS_PREFIXES) or bool(PRON_GLOSS_RE.match(low))


def clean_cvdict_meaning(raw_glosses: str) -> tuple[str, int]:
    """Clean CVDICT slash-delimited glosses into (concise_meaning <= 45 chars, clean_gloss_count)."""
    parts = raw_glosses.split("/")
    cleaned: list[str] = []
    seen: set[str] = set()

    for raw in parts:
        g = raw.strip()
        if not g:
            continue
        # Check cross-ref / pronunciation notes BEFORE stripping [...] brackets
        if is_pronunciation_note(g):
            continue
        g = PAREN_PRON_RE.sub("", g)
        g = PAREN_CLASSIFIER_RE.sub("", g)
        g = INLINE_CLASSIFIER_RE.sub("", g)
        g = PAREN_PINYIN_RE.sub("", g)
        g = WHITESPACE_RE.sub(" ", g).strip(" ;,.-/")
        if not g:
            continue
        lower = g.lower()
        if lower.startswith(SKIP_GLOSS_PREFIXES) or TRAILING_PRON_RE.search(lower):
            continue
        if lower in seen:
            continue
        seen.add(lower)
        cleaned.append(g)

    if not cleaned:
        # Fallback if all glosses were cross-references (still skip broken pronunciation stubs)
        for raw in parts:
            raw_s = raw.strip()
            if PRON_GLOSS_RE.match(raw_s):
                continue
            g = PAREN_PRON_RE.sub("", raw_s)
            g = PAREN_CLASSIFIER_RE.sub("", g)
            g = INLINE_CLASSIFIER_RE.sub("", g)
            g = PAREN_PINYIN_RE.sub("", g)
            g = WHITESPACE_RE.sub(" ", g).strip(" ;,.-/")
            if g and not TRAILING_PRON_RE.search(g):
                cleaned.append(g)
                break

    if not cleaned:
        return "", 0

    first = cleaned[0]
    if len(first) > MAX_MEANING_LEN:
        return truncate_on_word_boundary(first, MAX_MEANING_LEN), len(cleaned)

    if len(cleaned) >= 2:
        combined = f"{first}; {cleaned[1]}"
        if len(combined) <= MAX_MEANING_LEN:
            return combined, len(cleaned)

    return first, len(cleaned)


def is_surname_gloss(meaning: str) -> bool:
    low = meaning.lower()
    return low.startswith("họ ") or low.startswith("tên họ")


def is_stub_gloss(meaning: str) -> bool:
    low = meaning.lower()
    return low.startswith(STUB_GLOSS_PREFIXES)


def download_sources(raw_dir: Path, refresh: bool) -> dict[str, Path]:
    raw_dir.mkdir(parents=True, exist_ok=True)
    paths: dict[str, Path] = {}
    for filename, url in SOURCES.items():
        dest = raw_dir / filename
        paths[filename] = dest
        if dest.exists() and dest.stat().st_size > 0 and not refresh:
            print(f"[cache] {filename} ({dest.stat().st_size:,} bytes)")
            continue
        print(f"[download] {url} -> {dest}")
        tmp = dest.with_suffix(dest.suffix + ".tmp")
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "PinyinVietIme-DictBuilder/1.0"})
            with urllib.request.urlopen(req, timeout=60) as resp, open(tmp, "wb") as out:
                while True:
                    chunk = resp.read(65536)
                    if not chunk:
                        break
                    out.write(chunk)
            os.replace(tmp, dest)
        except Exception:
            if tmp.exists():
                tmp.unlink(missing_ok=True)
            raise
        print(f"[ok] {filename} ({dest.stat().st_size:,} bytes)")
    return paths


def parse_cvdict(
    path: Path,
) -> tuple[
    dict[tuple[str, str], tuple[str, str, int]],
    dict[str, Counter[str]],
]:
    """Parse CVDICT.u8.

    Returns:
      - cvdict_entries[(simp, pinyin_plain)] = (pinyin_tone, meaning_vi, quality_rank)
      - trad_to_simp[trad_char] = Counter of simplified counterparts
    """
    cvdict_entries: dict[tuple[str, str], tuple[str, str, int]] = {}
    trad_to_simp: dict[str, Counter[str]] = defaultdict(Counter)

    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for line in f:
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            m = CVDICT_LINE_RE.match(line)
            if not m:
                continue
            trad, simp, py_raw, meaning_raw = m.groups()
            if not (1 <= len(simp) <= MAX_CHAR_LEN) or not is_all_cjk(simp):
                continue

            if len(trad) == len(simp) and is_all_cjk(trad):
                for tc, sc in zip(trad, simp):
                    if tc != sc:
                        trad_to_simp[tc][sc] += 1

            raw_tokens = py_raw.split()
            if len(raw_tokens) != len(simp):
                continue

            is_capitalized = any(tok and tok[0].isupper() for tok in raw_tokens)
            plain_list: list[str] = []
            tone_list: list[str] = []
            tones: list[int] = []
            valid = True
            has_real_tone = False
            for tok in raw_tokens:
                parsed = parse_syllable(tok)
                if parsed is None:
                    valid = False
                    break
                pl, tn = parsed
                tones.append(tn)
                if tn in (1, 2, 3, 4):
                    has_real_tone = True
                plain_list.append(pl)
                tone_list.append(to_toned_syllable(pl, tn))

            if not valid:
                continue

            py_plain = " ".join(plain_list)
            py_tone = " ".join(tone_list)
            meaning, gloss_count = clean_cvdict_meaning(meaning_raw)

            # Quality score to pick primary reading when CVDICT has multiple lines for same (simp, py_plain):
            # Prefer common non-surname, non-stub, non-capitalized entries with richer glosses.
            rank = min(gloss_count, 10)
            if meaning:
                rank += 10
            if not is_surname_gloss(meaning):
                rank += 20
            if not is_stub_gloss(meaning):
                rank += 15
            if not is_capitalized:
                rank += 10

            if simp in NEUTRAL_TONE_PARTICLES:
                if len(tones) == 1 and tones[0] == 5:
                    rank += 25
                meaning_low = meaning.lower()
                if any(cue in meaning_low for cue in PARTICLE_GLOSS_CUES):
                    rank += 15
            elif has_real_tone:
                rank += 5

            key = (simp, py_plain)
            existing = cvdict_entries.get(key)
            if existing is None or rank > existing[2]:
                cvdict_entries[key] = (py_tone, meaning, rank)

    return cvdict_entries, trad_to_simp


def parse_hanviet(
    path: Path,
    trad_to_simp: dict[str, Counter[str]],
) -> tuple[
    dict[tuple[str, str], str],
    dict[tuple[str, str], str],
    dict[str, str],
    dict[tuple[str, str], str],
]:
    """Parse hanviet.csv and propagate Traditional readings to Simplified counterparts.

    Returns:
      - hv_by_char_tone[(char, pinyin_tone)] -> hanviet
      - hv_by_char_py[(char, pinyin_plain)] -> hanviet
      - hv_by_char[char] -> hanviet
      - tone_by_char_py[(char, pinyin_plain)] -> pinyin_tone
    """
    hv_by_char_tone: dict[tuple[str, str], str] = {}
    hv_by_char_py: dict[tuple[str, str], str] = {}
    hv_by_char: dict[str, str] = {}
    tone_by_char_py: dict[tuple[str, str], str] = {}

    raw_records: list[tuple[str, str, str | None, str | None]] = []

    with open(path, "r", encoding="utf-8-sig", errors="replace", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            ch = (row.get("char") or "").strip()
            if len(ch) != 1 or not is_cjk_char(ch):
                continue

            hv_raw = (row.get("hanviet") or "").strip()
            readings: list[str] = []
            if hv_raw:
                try:
                    parsed_list = ast.literal_eval(hv_raw)
                    if isinstance(parsed_list, list):
                        for item in parsed_list:
                            if isinstance(item, str):
                                cleaned = WHITESPACE_RE.sub(" ", item.strip().lower())
                                if cleaned:
                                    readings.append(cleaned)
                except (ValueError, SyntaxError):
                    pass

            py_raw = (row.get("pinyin") or "").strip()
            parsed_py = parse_syllable(py_raw) if (py_raw and py_raw != "*") else None
            py_plain = parsed_py[0] if parsed_py else None
            py_tone = to_toned_syllable(parsed_py[0], parsed_py[1]) if parsed_py else None

            if py_plain and py_tone and (ch, py_plain) not in tone_by_char_py:
                tone_by_char_py[(ch, py_plain)] = py_tone

            if not readings:
                continue

            best_hv = readings[0]
            raw_records.append((ch, best_hv, py_plain, py_tone))

            if py_tone and (ch, py_tone) not in hv_by_char_tone:
                hv_by_char_tone[(ch, py_tone)] = best_hv
            if py_plain and (ch, py_plain) not in hv_by_char_py:
                hv_by_char_py[(ch, py_plain)] = best_hv
            if ch not in hv_by_char:
                hv_by_char[ch] = best_hv

    # Propagate Traditional -> Simplified where Simplified lacks a direct reading
    for ch, best_hv, py_plain, py_tone in raw_records:
        simp_counts = trad_to_simp.get(ch)
        if not simp_counts:
            continue
        for sc, _count in simp_counts.most_common():
            if py_tone and (sc, py_tone) not in hv_by_char_tone:
                hv_by_char_tone[(sc, py_tone)] = best_hv
            if py_plain and (sc, py_plain) not in hv_by_char_py:
                hv_by_char_py[(sc, py_plain)] = best_hv
            if sc not in hv_by_char:
                hv_by_char[sc] = best_hv
            if py_plain and py_tone and (sc, py_plain) not in tone_by_char_py:
                tone_by_char_py[(sc, py_plain)] = py_tone

    return hv_by_char_tone, hv_by_char_py, hv_by_char, tone_by_char_py


def parse_rime_yaml(path: Path) -> list[tuple[str, str, int]]:
    """Parse a Rime-Ice .dict.yaml file into (simplified, pinyin_plain, freq) tuples."""
    results: list[tuple[str, str, int]] = []
    in_body = False

    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for raw_line in f:
            line = raw_line.rstrip("\r\n")
            if not in_body:
                if line.strip() == "...":
                    in_body = True
                continue
            if not line or line.startswith("#"):
                continue

            parts = line.split("\t")
            if len(parts) < 2:
                continue

            word = parts[0].strip()
            if not (1 <= len(word) <= MAX_CHAR_LEN) or not is_all_cjk(word):
                continue

            py_tokens = parts[1].strip().split()
            if len(py_tokens) != len(word):
                continue

            plain_list: list[str] = []
            valid = True
            for tok in py_tokens:
                parsed = parse_syllable(tok)
                if parsed is None:
                    valid = False
                    break
                plain_list.append(parsed[0])
            if not valid:
                continue

            freq = 1
            if len(parts) >= 3:
                freq_str = parts[2].strip()
                if freq_str.isdigit():
                    freq = max(1, int(freq_str))

            results.append((word, " ".join(plain_list), freq))

    return results


def build_database(raw_dir: Path, output_path: Path, refresh: bool, min_rime_freq: int) -> None:
    t0 = time.perf_counter()
    paths = download_sources(raw_dir, refresh=refresh)

    print("[parse] CVDICT.u8 ...")
    cvdict_entries, trad_to_simp = parse_cvdict(paths["CVDICT.u8"])
    print(f"        {len(cvdict_entries):,} CVDICT entries, {len(trad_to_simp):,} trad->simp mappings")

    print("[parse] hanviet.csv ...")
    hv_by_char_tone, hv_by_char_py, hv_by_char, hv_tone_by_char_py = parse_hanviet(
        paths["hanviet.csv"], trad_to_simp
    )
    print(
        f"        {len(hv_by_char_tone):,} (char, tone), {len(hv_by_char_py):,} (char, pinyin), "
        f"{len(hv_by_char):,} char Han-Viet entries"
    )

    print("[parse] 8105.dict.yaml & base.dict.yaml ...")
    rime_chars = parse_rime_yaml(paths["8105.dict.yaml"])
    rime_base = parse_rime_yaml(paths["base.dict.yaml"])
    print(f"        8105: {len(rime_chars):,} rows | base: {len(rime_base):,} rows")

    # Merge frequencies by (simplified, pinyin_plain)
    merged_freq: dict[tuple[str, str], int] = {}
    for word, py_plain, freq in rime_chars:
        key = (word, py_plain)
        if freq > merged_freq.get(key, 0):
            merged_freq[key] = freq

    for word, py_plain, freq in rime_base:
        key = (word, py_plain)
        if freq > merged_freq.get(key, 0):
            merged_freq[key] = freq

    for key in cvdict_entries:
        if key not in merged_freq:
            merged_freq[key] = CVDICT_ONLY_DEFAULT_FREQ

    def lookup_hanviet(ch: str, syl_plain: str, syl_tone: str) -> str:
        return (
            hv_by_char_tone.get((ch, syl_tone))
            or hv_by_char_py.get((ch, syl_plain))
            or hv_by_char.get(ch, "")
        )

    # Build char_readings table (100% of single characters)
    char_readings: dict[tuple[str, str], tuple[str, str, str, int]] = {}
    for (word, py_plain), freq in merged_freq.items():
        if len(word) != 1:
            continue
        cv = cvdict_entries.get((word, py_plain))
        if cv is not None:
            py_tone = cv[0]
            meaning = cv[1]
        else:
            py_tone = hv_tone_by_char_py.get((word, py_plain)) or py_plain.replace("v", "ü")
            meaning = ""
        hv = lookup_hanviet(word, py_plain, py_tone)
        char_readings[(word, py_plain)] = (py_tone, hv, meaning, max(1, freq))

    def synthesize_tone(word: str, syllables: list[str]) -> str:
        out: list[str] = []
        for ch, syl in zip(word, syllables):
            cr = char_readings.get((ch, syl))
            if cr is not None:
                out.append(cr[0])
            else:
                hv_t = hv_tone_by_char_py.get((ch, syl))
                out.append(hv_t if hv_t else syl.replace("v", "ü"))
        return " ".join(out)

    def synthesize_hanviet(word: str, plain_syllables: list[str], tone_syllables: list[str]) -> str:
        parts = [
            lookup_hanviet(ch, syl_plain, syl_tone)
            for ch, syl_plain, syl_tone in zip(word, plain_syllables, tone_syllables)
        ]
        if not any(parts):
            return ""
        return " ".join(p if p else "-" for p in parts)

    # Assemble final entries rows:
    # Keep 100% of single characters, 100% of entries with Vietnamese meanings,
    # and unglossed Rime-Ice multi-char phrases meeting min_rime_freq.
    entry_rows: list[tuple[str, str, str, str, int, int, str, str]] = []
    with_meaning = 0
    with_hanviet = 0
    pruned_count = 0

    for (word, py_plain), freq in merged_freq.items():
        char_len = len(word)
        cv = cvdict_entries.get((word, py_plain))
        meaning = cv[1] if cv is not None else ""

        if char_len > 1 and not meaning and freq < min_rime_freq:
            pruned_count += 1
            continue

        syllables = py_plain.split(" ")
        initials = " ".join(s[0] for s in syllables)
        py_tone = cv[0] if cv is not None else synthesize_tone(word, syllables)
        tone_syllables = py_tone.split(" ")
        hv = synthesize_hanviet(word, syllables, tone_syllables)

        if meaning:
            with_meaning += 1
        if hv:
            with_hanviet += 1

        entry_rows.append((word, py_plain, py_tone, initials, char_len, max(1, freq), hv, meaning))

    # Sort deterministically for compact B-trees
    entry_rows.sort(key=lambda r: (r[1], -r[5], r[0]))

    char_rows = [
        (ch, py_plain, py_tone, hv, meaning, freq)
        for (ch, py_plain), (py_tone, hv, meaning, freq) in sorted(
            char_readings.items(), key=lambda kv: (kv[0][1], -kv[1][3], kv[0][0])
        )
    ]

    output_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_db = output_path.with_suffix(".db.tmp")
    if tmp_db.exists():
        tmp_db.unlink()

    print(f"[write] Building SQLite database {output_path} (min_rime_freq={min_rime_freq}) ...")
    conn = sqlite3.connect(str(tmp_db))
    try:
        conn.execute("PRAGMA page_size = 4096;")
        conn.execute("PRAGMA journal_mode = OFF;")
        conn.execute("PRAGMA synchronous = OFF;")
        conn.executescript(
            """
            CREATE TABLE entries (
                id           INTEGER PRIMARY KEY,
                simplified   TEXT    NOT NULL,
                pinyin_plain TEXT    NOT NULL,
                pinyin_tone  TEXT    NOT NULL,
                initials     TEXT    NOT NULL,
                char_len     INTEGER NOT NULL,
                freq         INTEGER NOT NULL,
                hanviet      TEXT    NOT NULL DEFAULT '',
                meaning_vi   TEXT    NOT NULL DEFAULT ''
            );

            CREATE TABLE char_readings (
                char         TEXT    NOT NULL,
                pinyin_plain TEXT    NOT NULL,
                pinyin_tone  TEXT    NOT NULL,
                hanviet      TEXT    NOT NULL DEFAULT '',
                meaning_vi   TEXT    NOT NULL DEFAULT '',
                freq         INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (char, pinyin_plain)
            );
            """
        )

        with conn:
            conn.executemany(
                """
                INSERT INTO entries
                    (simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                """,
                entry_rows,
            )
            conn.executemany(
                """
                INSERT INTO char_readings
                    (char, pinyin_plain, pinyin_tone, hanviet, meaning_vi, freq)
                VALUES (?, ?, ?, ?, ?, ?)
                """,
                char_rows,
            )

        conn.executescript(
            """
            CREATE INDEX idx_entries_pinyin   ON entries (pinyin_plain, freq DESC);
            CREATE INDEX idx_entries_initials ON entries (initials, char_len, freq DESC);
            CREATE INDEX idx_entries_text     ON entries (simplified);
            CREATE INDEX idx_char_pinyin      ON char_readings (pinyin_plain, freq DESC);
            VACUUM;
            ANALYZE;
            """
        )
        conn.close()
        os.replace(tmp_db, output_path)
    except Exception:
        conn.close()
        tmp_db.unlink(missing_ok=True)
        raise

    elapsed = time.perf_counter() - t0
    size_mb = output_path.stat().st_size / (1024 * 1024)
    total = len(entry_rows)
    print(f"[done] {output_path} ({size_mb:.2f} MB) in {elapsed:.1f}s")
    print(f"       entries:       {total:,} (pruned {pruned_count:,} unglossed tail entries)")
    print(f"       char_readings: {len(char_rows):,}")
    print(f"       hanviet cov:   {with_hanviet:,} ({100.0 * with_hanviet / max(1, total):.1f}%)")
    print(f"       meaning cov:   {with_meaning:,} ({100.0 * with_meaning / max(1, total):.1f}%)")


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description="Compile offline Pinyin Viet IME SQLite dictionary.")
    parser.add_argument(
        "--raw-dir",
        type=Path,
        default=repo_root / "tools" / "raw_data",
        help="Directory to cache downloaded source files.",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=repo_root / "data" / "pinyin_dict.db",
        help="Output SQLite database path.",
    )
    parser.add_argument(
        "--refresh",
        action="store_true",
        help="Re-download source files even if cached.",
    )
    parser.add_argument(
        "--min-rime-freq",
        type=int,
        default=DEFAULT_MIN_RIME_FREQ,
        help="Minimum Rime-Ice frequency for unglossed multi-char phrases (default: %(default)s).",
    )
    args = parser.parse_args()
    build_database(args.raw_dir, args.output, args.refresh, args.min_rime_freq)
    return 0


if __name__ == "__main__":
    sys.exit(main())
