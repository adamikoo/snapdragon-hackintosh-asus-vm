#!/usr/bin/env python3
"""Load and validate board profiles from config/boards/<id>.json.

A board profile describes only board-specific facts: the root compatible string,
I2C HID topology, Bluetooth transport, firmware directory and display panel.
SoC facts (CPU topology, DRAM range) stay in SOC_PROFILES in build_x1e_adt.py.

Upstream behavior is preserved: the default board is lenovo-yoga-slim-7x-83ed and
its JSON reproduces the original hardcoded values.
"""
from __future__ import annotations

import json
import os
import shlex
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
BOARDS_DIR = ROOT / "config" / "boards"
DEFAULT_BOARD = "lenovo-yoga-slim-7x-83ed"
VM_BOARD = "vm-aarch64-virt"

REQUIRED_KEYS = ("schema", "id", "kind", "root_compatible", "display")


def board_path(identifier: str | None) -> Path:
    """Resolve a board id or a path to a JSON file."""
    ident = identifier or os.environ.get("X1E_BOARD") or DEFAULT_BOARD
    p = Path(ident)
    if p.suffix == ".json" and p.is_file():
        return p
    candidate = BOARDS_DIR / f"{ident}.json"
    if not candidate.is_file():
        known = ", ".join(sorted(x.stem for x in BOARDS_DIR.glob("*.json")))
        raise SystemExit(f"ERROR: unknown board profile '{ident}'. Known boards: {known}")
    return candidate


def load_board(identifier: str | None = None) -> dict:
    path = board_path(identifier)
    try:
        board = json.loads(path.read_text())
    except (OSError, json.JSONDecodeError) as exc:
        raise SystemExit(f"ERROR: cannot read board profile {path}: {exc}")
    missing = [k for k in REQUIRED_KEYS if k not in board]
    if missing:
        raise SystemExit(f"ERROR: board profile {path} is missing: {', '.join(missing)}")
    if board["schema"] != 1:
        raise SystemExit(f"ERROR: unsupported board schema {board['schema']} in {path}")
    if board["kind"] not in ("native", "vm"):
        raise SystemExit(f"ERROR: board kind must be 'native' or 'vm' in {path}")
    board["_path"] = str(path)
    return board


def board_defines(board: dict) -> dict:
    """Compile-time defines passed to the kext build (X1E_KEXT_DEFINES style)."""
    return dict(board.get("kext_defines") or {})


def parse_hex(value) -> int:
    if isinstance(value, int):
        return value
    return int(str(value), 0)


def shell_defines(board: dict) -> str:
    """Return a shlex-safe -D string for every kext_defines entry."""
    flags = []
    for key, value in board_defines(board).items():
        text = str(value)
        if text.lstrip("-").isdigit() or text.startswith("0x"):
            flags.append(f"-D{key}={text}")
        else:
            flags.append(f'-D{key}="{text}"')
    return shlex.join(flags)


def _main() -> int:
    if len(sys.argv) >= 2 and sys.argv[1] == "--shell":
        board = load_board(sys.argv[2] if len(sys.argv) > 2 else None)
        out = {
            "X1E_BOARD_ID": board["id"],
            "X1E_BOARD_KIND": board["kind"],
            "X1E_FW_BOARD_REL": (board.get("firmware") or {}).get("board_subdir") or "",
            "X1E_GPU_ZAP_LINUX": (board.get("firmware") or {}).get("gpu_zap_linux") or "",
            "X1E_PANEL_VARIANT": (board.get("display") or {}).get("variant") or "",
            "X1E_KEXT_DEFINES_BOARD": shell_defines(board),
        }
        for key, value in out.items():
            print(f"{key}={shlex.quote(value)}")
        return 0
    if len(sys.argv) >= 2 and sys.argv[1] == "--json":
        board = load_board(sys.argv[2] if len(sys.argv) > 2 else None)
        print(json.dumps(board, indent=2))
        return 0
    print(__doc__)
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
