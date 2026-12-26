#!/usr/bin/env python3
"""Relocatable launcher for the Hub (works with isolated embeddable Python)."""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "sdk"))

from deckhub.__main__ import main  # noqa: E402

if __name__ == "__main__":
    raise SystemExit(main())
