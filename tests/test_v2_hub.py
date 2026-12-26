"""Host-side tests for deckhub2: catalog, rows/tiles, state patches, events, HTTP, proto2 bridge.

Run from the repository root:
    PYTHONPATH=src python -m unittest tests.test_v2_hub -v
"""
from __future__ import annotations

import copy
import hashlib
import http.client
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [os.path.join(ROOT, "src"), os.path.dirname(os.path.abspath(__file__))]

from deckhub2 import CatalogError, Hub, HubState, load_catalog, load_catalog_bytes
from deckhub2.catalog import default_catalog_path
from deckhub2.constants import (
    ApiError, EVENT_WAIT_MAX, MAX_CATALOG_BYTES, MAX_DISCRETE_PENDING,
    MAX_DISCRETE_SLOT_FIFO, MAX_PRIMITIVES_TOTAL, MAX_ROWS_TOTAL, MAX_TILES_TOTAL,
    RATE_CAP, SCHEMA_VERSION,
)
from deckhub2.model import normalize_rows, normalize_tiles
import v2_fixtures as fx


class CatalogTests(unittest.TestCase):
    def load_doc(self, doc):
        return load_catalog_bytes(fx.catalog_bytes(doc))

    def assertBad(self, raw, code, path=None):
        with self.assertRaises(CatalogError) as cm:
            load_catalog_bytes(raw)
        self.assertEqual(cm.exception.code, code, msg=f"path={cm.exception.path} message={cm.exception.message}")
        if path is not None:
            self.assertEqual(cm.exception.path, path)
        return cm.exception

    def test_valid_base_identity_hash_and_normalization(self):
        doc = fx.base_catalog()
        raw = fx.catalog_bytes(doc)
        snap = load_catalog_bytes(raw)
        expected_hash = hashlib.sha256(raw).hexdigest()
        self.assertEqual(snap.catalog_hash, expected_hash)
        self.assertRegex(snap.catalog_hash, r"^[0-9a-f]{64}$")
        self.assertEqual((snap.schema_version, snap.catalog_version), (2, "2026.12.26.2"))
        out = snap.document()
        self.assertEqual(out["catalogHash"], expected_hash)
        self.assertEqual(out["primitives"]["icon.lead"], {"kernel": "icon"})
        self.assertEqual(out["primitives"]["slider.main"], {"kernel": "slider", "length": {
            "default": "fill", "min": 96, "max": 480, "allowFixed": True}})
        self.assertEqual(out["templates"]["inline-slider"], doc["templates"]["inline-slider"])
        self.assertEqual(out["templates"]["flex-left"], doc["templates"]["flex-left"])
        # Returned document is a fresh copy; the snapshot stays immutable.
        out["primitives"]["icon.lead"]["kernel"] = "hacked"
        out["templates"]["flex-left"]["allowed"].append("x.y")
        self.assertEqual(snap.document()["primitives"]["icon.lead"], {"kernel": "icon"})
        self.assertNotIn("x.y", snap.document()["templates"]["flex-left"]["allowed"])
        with self.assertRaises(TypeError):
            snap.primitives["icon.lead"] = {}

        # Hash covers exact raw bytes including whitespace / indentation / CRLF / trailing bytes.
        variants = [
            fx.catalog_bytes(doc, indent=2),
            fx.catalog_bytes(doc, indent=2).replace(b"\n", b"\r\n"),
            raw + b" \n\t\r\n",
        ]
        hashes = {expected_hash}
        for v in variants:
            s2 = load_catalog_bytes(v)
            self.assertEqual(s2.catalog_hash, hashlib.sha256(v).hexdigest())
            hashes.add(s2.catalog_hash)
            d2 = s2.document()
            d2.pop("catalogHash")
            base = snap.document()
            base.pop("catalogHash")
            self.assertEqual(d2, base)
        self.assertEqual(len(hashes), 4)
        # Version is a display label but still part of raw-byte identity.
        doc2 = fx.base_catalog()
        doc2["catalogVersion"] = "2026.12.26.3"
        raw2 = fx.catalog_bytes(doc2)
        s3 = load_catalog_bytes(raw2)
        self.assertNotEqual(s3.catalog_hash, expected_hash)
        self.assertEqual(s3.catalog_version, "2026.12.26.3")

    def test_load_catalog_file_missing_unreadable_and_too_large(self):
        tmp = tempfile.mkdtemp(prefix="wcb2-cat-")
        try:
            with self.assertRaises(CatalogError) as cm:
                load_catalog(os.path.join(tmp, "nope.json"))
            self.assertEqual(cm.exception.code, "catalog_missing")
            with self.assertRaises(CatalogError) as cm:
                load_catalog(tmp)  # a directory is unreadable as a catalog file
            self.assertEqual(cm.exception.code, "catalog_unreadable")
            path, sha = fx.write_catalog(tmp)
            snap = load_catalog(path)
            self.assertEqual(snap.catalog_hash, sha)
            self.assertEqual(snap.catalog_version, "2026.12.26.2")
            # Oversize file and oversize bytes are rejected before parsing.
            big = fx.catalog_bytes() + b" " * MAX_CATALOG_BYTES
            self.assertGreater(len(big), MAX_CATALOG_BYTES)
            path_big, _ = fx.write_catalog(tmp, raw=big, name="big.json")
            with self.assertRaises(CatalogError) as cm:
                load_catalog(path_big)
            self.assertEqual(cm.exception.code, "catalog_too_large")
            with self.assertRaises(CatalogError) as cm:
                load_catalog_bytes(big)
            self.assertEqual(cm.exception.code, "catalog_too_large")
            # Exactly at the limit is not rejected for size (still must parse).
            raw = fx.catalog_bytes()
            padded = raw + b" " * (MAX_CATALOG_BYTES - len(raw))
            self.assertEqual(len(padded), MAX_CATALOG_BYTES)
            self.assertEqual(load_catalog_bytes(padded).catalog_version, "2026.12.26.2")
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    def test_default_catalog_path_resolves_program_files(self):
        with mock.patch.dict(os.environ, {"ProgramFiles": r"D:\PF"}, clear=False):
            self.assertEqual(default_catalog_path(),
                             os.path.join(r"D:\PF", "WinControlBar", "renderer", "catalog.json"))
        p = default_catalog_path()
        self.assertEqual(os.path.basename(p), "catalog.json")
        self.assertIn("WinControlBar", p)

    def test_bom_utf8_json_and_depth_errors(self):
        good = fx.catalog_bytes()
        self.assertBad(b"\xef\xbb\xbf" + good, "catalog_bom", "$")
        self.assertBad(b'{"schemaVersion":2,"catalogVersion":"\xff"}', "catalog_invalid_utf8", "$")
        self.assertBad(b"", "catalog_invalid_json")
        self.assertBad(b"   \n", "catalog_invalid_json")
        self.assertBad(good[:25], "catalog_invalid_json")
        self.assertBad(good + b" garbage", "catalog_invalid_json")
        self.assertBad(b'{"schemaVersion":NaN}', "catalog_invalid_json")
        self.assertBad(b'{"schemaVersion":Infinity}', "catalog_invalid_json")
        # Too deeply nested (root counts as depth 1; 20 nested arrays exceeds 16).
        deep = b'{"a":' + b"[" * 20 + b"]" * 20 + b"}"
        self.assertBad(deep, "catalog_depth_exceeded")
        # Duplicate keys at any level.
        self.assertBad(b'{"schemaVersion":2,"schemaVersion":2}', "catalog_duplicate_key")
        dup_nested = good.replace(b'"kernel":"icon"', b'"kernel":"icon","kernel":"icon"', 1)
        self.assertBad(dup_nested, "catalog_duplicate_key")
        # Raw control characters are not valid JSON strings.
        self.assertBad(good.replace(b"2026.12.26.2", b"2026.12.26.2\x00"), "catalog_invalid_json")

    def test_root_schema_and_version_validation(self):
        self.assertBad(b"[]", "catalog_invalid_type", "$")
        self.assertBad(b'"x"', "catalog_invalid_type", "$")
        self.assertBad(b"null", "catalog_invalid_type", "$")
        self.assertBad(b"{}", "catalog_missing_field", "$.schemaVersion")
        d = fx.base_catalog()
        d["styleProfile"] = {}
        self.assertBad(fx.catalog_bytes(d), "catalog_unknown_field", "$.styleProfile")
        d = fx.base_catalog()
        d["tiles"] = []
        self.assertBad(fx.catalog_bytes(d), "catalog_unknown_field", "$.tiles")
        for bad, code in [(3, "catalog_invalid_schema_version"), (1, "catalog_invalid_schema_version"),
                          (2.0, "catalog_invalid_type"), (True, "catalog_invalid_type"),
                          ("2", "catalog_invalid_type"), (None, "catalog_invalid_type"),
                          (10 ** 30, "catalog_invalid_schema_version")]:
            d = fx.base_catalog()
            d["schemaVersion"] = bad
            self.assertBad(fx.catalog_bytes(d), code, "$.schemaVersion")
        for bad in ["", "-abc", "_abc", "a b", "x" * 33, "版本", "abc\n"]:
            d = fx.base_catalog()
            d["catalogVersion"] = bad
            self.assertBad(fx.catalog_bytes(d), "catalog_invalid_version", "$.catalogVersion")
        for i, okver in enumerate(["a", "0", "A.b-c_0", "x" * 32, "2026.12.26.2"]):
            d = fx.base_catalog()
            d["catalogVersion"] = okver
            self.assertEqual(self.load_doc(d).catalog_version, okver)
        d = fx.base_catalog()
        d["catalogVersion"] = 5
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.catalogVersion")
        # \u escapes decode to an acceptable ASCII label.
        raw = fx.catalog_bytes().replace(b"2026.12.26.2", b"\\u0032026.12.26.2", 1)
        # (the escaped form only appears in catalogVersion; schemaVersion is 2, so first hit is the label)
        self.assertEqual(load_catalog_bytes(raw).catalog_version, "2026.12.26.2")

    def test_primitives_kernels_and_length_branches(self):
        # Explicit kernel default when slider length is omitted.
        d = fx.base_catalog()
        d["primitives"]["slider.main"].pop("length")
        snap = self.load_doc(d)
        self.assertEqual(dict(snap.primitives["slider.main"]["length"]),
                         {"default": "fill", "min": 96, "max": 480, "allowFixed": True})
        # Catalog may narrow to a fixed default / range or disable fixed lengths.
        for cfg in [
            {"default": 120, "min": 100, "max": 200, "allowFixed": True},
            {"default": "fill", "min": 96, "max": 480, "allowFixed": False},
            {"default": 96, "min": 96, "max": 96, "allowFixed": True},
            {"default": 480, "min": 96, "max": 480, "allowFixed": True},
        ]:
            d = fx.base_catalog()
            d["primitives"]["slider.main"]["length"] = cfg
            self.assertEqual(dict(self.load_doc(d).primitives["slider.main"]["length"]), cfg)
        # Unknown / missing kernel or descriptor fields.
        d = fx.base_catalog()
        d["primitives"]["icon.lead"]["kernel"] = "toggle"
        self.assertBad(fx.catalog_bytes(d), "catalog_unknown_kernel", "$.primitives['icon.lead'].kernel")
        d = fx.base_catalog()
        del d["primitives"]["icon.lead"]["kernel"]
        self.assertBad(fx.catalog_bytes(d), "catalog_missing_field", "$.primitives['icon.lead'].kernel")
        d = fx.base_catalog()
        d["primitives"]["icon.lead"]["kernel"] = 7
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.primitives['icon.lead'].kernel")
        d = fx.base_catalog()
        d["primitives"]["icon.lead"]["props"] = {"glyph": "x"}
        self.assertBad(fx.catalog_bytes(d), "catalog_unknown_field", "$.primitives['icon.lead'].props")
        d = fx.base_catalog()
        d["primitives"]["text.detail"] = "text.detail"
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.primitives['text.detail']")
        # Only the slider kernel supports a length block.
        for pid in ("icon.lead", "text.detail", "button.icon"):
            d = fx.base_catalog()
            d["primitives"][pid]["length"] = {"default": "fill", "min": 96, "max": 480, "allowFixed": True}
            self.assertBad(fx.catalog_bytes(d), "catalog_invalid_length", "$.primitives[%r].length" % pid)
        d = fx.base_catalog()
        d["primitives"]["slider.main"]["length"] = []
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.primitives['slider.main'].length")

        def bad_len(cfg, code, suffix=None):
            d = fx.base_catalog()
            d["primitives"]["slider.main"]["length"] = cfg
            path = "$.primitives['slider.main'].length" + (suffix or "")
            self.assertBad(fx.catalog_bytes(d), code, path)

        bad_len({"default": "fill", "min": 95, "max": 480, "allowFixed": True}, "catalog_invalid_length")
        bad_len({"default": "fill", "min": 96, "max": 481, "allowFixed": True}, "catalog_invalid_length")
        bad_len({"default": "fill", "min": 200, "max": 100, "allowFixed": True}, "catalog_invalid_length")
        bad_len({"default": "fill", "min": 96, "max": 480, "allowFixed": False, "extra": 1}, "catalog_unknown_field", ".extra")
        bad_len({"default": 120, "min": 96, "max": 480, "allowFixed": False}, "catalog_invalid_length", ".default")
        bad_len({"default": 500, "min": 96, "max": 480, "allowFixed": True}, "catalog_invalid_length", ".default")
        bad_len({"default": 50, "min": 96, "max": 480, "allowFixed": True}, "catalog_invalid_length", ".default")
        bad_len({"default": "auto", "min": 96, "max": 480, "allowFixed": True}, "catalog_invalid_length", ".default")
        bad_len({"default": True, "min": 96, "max": 480, "allowFixed": True}, "catalog_invalid_type", ".default")
        bad_len({"default": 120.0, "min": 96, "max": 480, "allowFixed": True}, "catalog_invalid_type", ".default")
        bad_len({"default": "fill", "min": "96", "max": 480, "allowFixed": True}, "catalog_invalid_type", ".min")
        bad_len({"default": "fill", "min": 96, "max": 480, "allowFixed": 1}, "catalog_invalid_type", ".allowFixed")
        bad_len({"default": "fill", "min": 96, "allowFixed": True}, "catalog_missing_field", ".max")
        bad_len({"default": "fill", "min": 96, "max": 480}, "catalog_missing_field", ".allowFixed")

    def test_primitive_ids_and_count_limits(self):
        for bad in ["Icon.lead", "icon", "icon.", ".icon", "icon.lead.extra", "icon..lead", "icon.LEAD", "_a.b", "1a.b", "a.b c"]:
            d = fx.base_catalog()
            d["primitives"][bad] = {"kernel": "icon"}
            self.assertBad(fx.catalog_bytes(d), "catalog_invalid_id", "$.primitives")
        # 128 primitives accepted, 129 rejected.
        d = fx.base_catalog()
        for i in range(124):
            d["primitives"][f"p{i}.k{i}"] = {"kernel": "icon"}
        self.assertEqual(len(self.load_doc(d).primitives), 128)
        d["primitives"]["p124.k124"] = {"kernel": "icon"}
        self.assertBad(fx.catalog_bytes(d), "catalog_limit_exceeded", "$.primitives")
        d = fx.base_catalog()
        d["primitives"] = []
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.primitives")

    def test_templates_count_ids_and_depth(self):
        for bad in ["Flex-left", "flex_left", "flex.left", "1flex", "f" * 33, ""]:
            d = fx.base_catalog()
            d["templates"][bad] = copy.deepcopy(d["templates"]["flex-left"])
            self.assertBad(fx.catalog_bytes(d), "catalog_invalid_id", "$.templates")
        d = fx.base_catalog()
        for i in range(62):
            d["templates"][f"extra-{i}"] = copy.deepcopy(fx.BASE_CATALOG["templates"]["flex-left"])
        self.assertEqual(len(self.load_doc(d).templates), 64)
        d["templates"]["extra-62"] = copy.deepcopy(fx.BASE_CATALOG["templates"]["flex-left"])
        self.assertBad(fx.catalog_bytes(d), "catalog_limit_exceeded", "$.templates")
        d = fx.base_catalog()
        d["templates"]["x"] = []
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.templates.x")
        d = fx.base_catalog()
        del d["templates"]["flex-left"]["kind"]
        self.assertBad(fx.catalog_bytes(d), "catalog_missing_field", "$.templates['flex-left'].kind")
        d = fx.base_catalog()
        d["templates"]["flex-left"]["kind"] = 5
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_type", "$.templates['flex-left'].kind")
        d = fx.base_catalog()
        d["templates"]["flex-left"]["kind"] = "grid"
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_kind", "$.templates['flex-left'].kind")
        d = fx.base_catalog()
        d["templates"]["flex-left"]["row"] = []
        self.assertBad(fx.catalog_bytes(d), "catalog_unknown_field", "$.templates['flex-left'].row")
        d = fx.base_catalog()
        d["templates"][123] = copy.deepcopy(fx.BASE_CATALOG["templates"]["flex-left"])
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_id", "$.templates")

    def test_fixed_template_strict_validation(self):
        d = fx.base_catalog()
        del d["templates"]["flex-left"]
        snap = self.load_doc(d)
        self.assertEqual(snap.templates["inline-slider"]["row"][1]["length"], "fill")

        def fixed_bad(mutator, code, path=None):
            d = fx.base_catalog()
            t = d["templates"]["inline-slider"]
            mutator(t)
            self.assertBad(fx.catalog_bytes(d), code, path)

        base_path = "$.templates['inline-slider'].row"
        fixed_bad(lambda t: t.clear() or t.update({"kind": "fixed", "row": []}), "catalog_invalid_limits", base_path)
        fixed_bad(lambda t: t.__setitem__("row", [{"slot": f"s{i}", "primitive": "icon.lead", "required": False} for i in range(5)]),
                  "catalog_limit_exceeded", base_path)
        fixed_bad(lambda t: t.__setitem__("row", "nope"), "catalog_invalid_type", base_path)
        fixed_bad(lambda t: t.__setitem__("style", {}), "catalog_unknown_field", "$.templates['inline-slider'].style")
        fixed_bad(lambda t: t.pop("row"), "catalog_missing_field", "$.templates['inline-slider'].row")
        fixed_bad(lambda t: t["row"].append("x"), "catalog_invalid_type", base_path + "[3]")
        fixed_bad(lambda t: t["row"][0].pop("required"), "catalog_missing_field", base_path + "[0].required")
        fixed_bad(lambda t: t["row"][0].__setitem__("required", "yes"), "catalog_invalid_type", base_path + "[0].required")
        fixed_bad(lambda t: t["row"][0].__setitem__("width", 100), "catalog_unknown_field", base_path + "[0].width")
        fixed_bad(lambda t: t["row"][0].__setitem__("slot", "Lead"), "catalog_invalid_id", base_path + "[0].slot")
        fixed_bad(lambda t: t["row"][0].__setitem__("slot", "a_b"), "catalog_invalid_id", base_path + "[0].slot")
        fixed_bad(lambda t: t["row"][1].__setitem__("slot", "lead"), "catalog_duplicate_entry", base_path + "[1].slot")
        fixed_bad(lambda t: t["row"][0].__setitem__("primitive", "ghost.preset"), "catalog_unknown_primitive", base_path + "[0].primitive")
        fixed_bad(lambda t: t["row"][0].__setitem__("primitive", 7), "catalog_invalid_type", base_path + "[0].primitive")
        # Slot length pins: only slider slots may pin; value must be fill or allowed int.
        fixed_bad(lambda t: t["row"][0].__setitem__("length", "fill"), "catalog_invalid_length", base_path + "[0].length")
        fixed_bad(lambda t: t["row"][1].__setitem__("length", "auto"), "catalog_invalid_length", base_path + "[1].length")
        fixed_bad(lambda t: t["row"][1].__setitem__("length", 50), "catalog_invalid_length", base_path + "[1].length")
        fixed_bad(lambda t: t["row"][1].__setitem__("length", 500), "catalog_invalid_length", base_path + "[1].length")
        fixed_bad(lambda t: t["row"][1].__setitem__("length", True), "catalog_invalid_length", base_path + "[1].length")
        fixed_bad(lambda t: t["row"][1].__setitem__("length", None), "catalog_invalid_length", base_path + "[1].length")
        # Pin allowed by preset: 120 and fill both accepted.
        for pin in (120, 96, 480, "fill"):
            d = fx.base_catalog()
            d["templates"]["inline-slider"]["row"][1]["length"] = pin
            self.assertEqual(self.load_doc(d).templates["inline-slider"]["row"][1]["length"], pin)
        # allowFixed=false forbids an int pin.
        d = fx.base_catalog()
        d["primitives"]["slider.main"]["length"]["allowFixed"] = False
        d["templates"]["inline-slider"]["row"][1]["length"] = 120
        self.assertBad(fx.catalog_bytes(d), "catalog_invalid_length", base_path + "[1].length")
        d["templates"]["inline-slider"]["row"][1]["length"] = "fill"
        self.load_doc(d)

    def test_flex_template_strict_validation(self):
        base_path = "$.templates['flex-left']"

        def flex_bad(mutator, code, path=None):
            d = fx.base_catalog()
            mutator(d["templates"]["flex-left"])
            self.assertBad(fx.catalog_bytes(d), code, path)

        flex_bad(lambda t: t.__setitem__("allowed", []), "catalog_invalid_limits", base_path + ".allowed")
        flex_bad(lambda t: t.__setitem__("allowed", "icon.lead"), "catalog_invalid_type", base_path + ".allowed")
        flex_bad(lambda t: t.__setitem__("allowed", ["icon.lead", 5]), "catalog_invalid_type", base_path + ".allowed[1]")
        flex_bad(lambda t: t.__setitem__("allowed", ["icon.lead", "ghost.preset"]), "catalog_unknown_primitive", base_path + ".allowed[1]")
        flex_bad(lambda t: t.__setitem__("allowed", ["icon.lead", "icon.lead"]), "catalog_duplicate_entry", base_path + ".allowed[1]")
        flex_bad(lambda t: t.__setitem__("allowed", [f"p{i}.k{i}" for i in range(129)]), "catalog_limit_exceeded", base_path + ".allowed")
        flex_bad(lambda t: t.pop("allowed"), "catalog_missing_field", base_path + ".allowed")
        flex_bad(lambda t: t.__setitem__("style", {}), "catalog_unknown_field", base_path + ".style")
        flex_bad(lambda t: t.__setitem__("limits", []), "catalog_invalid_type", base_path + ".limits")
        flex_bad(lambda t: t["limits"].pop("maxItems"), "catalog_missing_field", base_path + ".limits.maxItems")
        flex_bad(lambda t: t["limits"].__setitem__("gap", 4), "catalog_unknown_field", base_path + ".limits.gap")
        for k in ("minItems", "maxItems", "maxSlider", "maxButtons"):
            for badval in ("1", True, 1.0, None):
                flex_bad(lambda t, k=k, badval=badval: t["limits"].__setitem__(k, badval), "catalog_invalid_type", base_path + ".limits." + k)
        for over in [{"minItems": 0}, {"minItems": -1}, {"maxItems": 5}, {"maxItems": 0}, {"maxItems": 2, "minItems": 3},
                     {"maxSlider": 2}, {"maxSlider": -1}, {"maxButtons": 3}, {"maxButtons": -1}]:
            flex_bad(lambda t, over=over: t["limits"].update(over), "catalog_invalid_limits", base_path + ".limits")
        # maxSlider + maxButtons must fit within maxItems.
        flex_bad(lambda t: t["limits"].update({"maxItems": 1, "minItems": 1, "maxSlider": 1, "maxButtons": 1}),
                 "catalog_invalid_limits", base_path + ".limits")
        # Non-zero capability limits need a matching allowed preset.
        flex_bad(lambda t: t.__setitem__("allowed", ["icon.lead", "text.detail"]), "catalog_invalid_limits", base_path + ".limits")
        d = fx.base_catalog()
        d["templates"]["flex-left"]["allowed"] = ["icon.lead", "text.detail"]
        d["templates"]["flex-left"]["limits"]["maxSlider"] = 0
        d["templates"]["flex-left"]["limits"]["maxButtons"] = 0
        self.assertEqual(dict(self.load_doc(d).templates["flex-left"]["limits"]),
                         {"minItems": 1, "maxItems": 4, "maxSlider": 0, "maxButtons": 0})
        d = fx.base_catalog()
        d["templates"]["flex-left"]["allowed"] = ["button.icon"]
        d["templates"]["flex-left"]["limits"].update({"maxSlider": 0, "maxButtons": 2, "maxItems": 2, "minItems": 1})
        self.assertEqual(self.load_doc(d).templates["flex-left"]["limits"]["maxButtons"], 2)


class ModelTests(unittest.TestCase):
    def setUp(self):
        self.cat = load_catalog_bytes(fx.catalog_bytes())
        self.state = HubState("a" * 32, ttl=30.0, catalog=self.cat)

    def publish(self, pid, body, instance="procA", epoch=None):
        return self.state.publish(pid, instance, epoch, body)

    def rows_bad(self, rows, code, catalog=None):
        with self.assertRaises(ApiError) as cm:
            normalize_rows(catalog or self.cat, rows)
        self.assertEqual((cm.exception.status, cm.exception.code), (422, code), msg=cm.exception.message)
        return cm.exception

    def tiles_bad(self, tiles, code):
        with self.assertRaises(ApiError) as cm:
            normalize_tiles(tiles)
        self.assertEqual((cm.exception.status, cm.exception.code), (422, code), msg=cm.exception.message)
        return cm.exception

    def test_fixed_inline_slider_normalization(self):
        s = fx.slider(20, 100, 5, 57.56)
        del s["props"]["label"]
        del s["props"]["unit"]
        # Deliberately shuffle items: fixed output must follow template slot order lead/main/detail.
        body = fx.manifest([fx.fixed_row("fan", [fx.detail("57.56%"), s, fx.icon()])], title="Fan", order=3)
        status, res = self.publish("local.fan", body)
        self.assertEqual(status, 201)
        self.assertEqual(res["revision"], 1)
        self.assertEqual(res["layoutRevision"], 1)
        self.assertEqual(res["leaseEpoch"], 1)
        self.assertEqual(res["stateRev"], 0)
        self.assertEqual(res["leaseTtlSec"], 30.0)
        self.assertEqual(res["acceptedRows"], ["fan"])
        self.assertEqual(res["acceptedTiles"], [])
        self.assertNotIn("noop", res)
        snap = self.state.snapshot_locked()
        self.assertEqual(set(snap), {"proto", "schemaVersion", "catalogVersion", "catalogHash",
                                     "hubInstanceId", "seq", "connected", "rows", "tiles"})
        self.assertEqual((snap["proto"], snap["schemaVersion"], snap["connected"]), (2, 2, True))
        self.assertEqual(snap["catalogVersion"], self.cat.catalog_version)
        self.assertEqual(snap["catalogHash"], self.cat.catalog_hash)
        self.assertEqual(snap["hubInstanceId"], "a" * 32)
        self.assertEqual(snap["seq"], 1)
        self.assertEqual(len(snap["rows"]), 1)
        row = snap["rows"][0]
        self.assertEqual(set(row), {"provider", "title", "order", "online", "id", "template",
                                    "items", "layoutRev", "leaseEpoch"})
        self.assertEqual((row["provider"], row["title"], row["order"], row["online"]), ("local.fan", "Fan", 3, True))
        self.assertEqual((row["id"], row["template"], row["layoutRev"], row["leaseEpoch"]), ("fan", "inline-slider", 1, 1))
        items = row["items"]
        self.assertEqual([it["slot"] for it in items], ["lead", "main", "detail"])
        self.assertEqual(items[0], {"slot": "lead", "primitive": "icon.lead", "kernel": "icon",
                                    "props": {"glyph": fx.GLYPH_ICON}})
        self.assertEqual(set(items[1]), {"slot", "primitive", "kernel", "length", "props", "state"})
        self.assertEqual((items[1]["primitive"], items[1]["kernel"], items[1]["length"]), ("slider.main", "slider", "fill"))
        self.assertEqual(items[1]["props"], {"label": "fan", "min": 20, "max": 100, "step": 5, "value": 60, "unit": ""})
        self.assertEqual(items[1]["state"], {"value": 60, "enabled": True})
        self.assertEqual(items[2], {"slot": "detail", "primitive": "text.detail", "kernel": "text.detail",
                                    "props": {"text": "57.56%"}, "state": {"text": "57.56%"}})
        # Optional slots may be omitted; the only required slot is main.
        status2, res2 = self.publish("local.only", fx.manifest([fx.fixed_row("solo", [fx.slider(0, 10, 1, 7, label="Solo", unit="")])]))
        self.assertEqual(status2, 201)
        solo = [r for r in self.state.snapshot_locked()["rows"] if r["id"] == "solo"][0]
        self.assertEqual([it["slot"] for it in solo["items"]], ["main"])
        self.assertEqual(solo["items"][0]["props"]["label"], "Solo")
        self.assertEqual(solo["items"][0]["state"], {"value": 7, "enabled": True})
        # Required main missing.
        self.rows_bad([fx.fixed_row("bad", [fx.icon(), fx.detail("x")])], "missing_slot")

    def test_flex_left_normalization_and_bounds(self):
        items = [
            fx.button("go", label=""),
            fx.icon(slot="kind"),
            fx.slider(0, 10, 1, 3, label="Level", unit="", slot="level", length=180),
            fx.button("back", glyph=fx.GLYPH_RESET, label="Back"),
        ]
        status, res = self.publish("local.flex", fx.manifest([fx.flex_row("ctl", items)]))
        self.assertEqual(status, 201)
        row = self.state.snapshot_locked()["rows"][0]
        got = row["items"]
        self.assertEqual([it["slot"] for it in got], ["go", "kind", "level", "back"])  # provider order preserved
        self.assertEqual([it["kernel"] for it in got], ["button.icon", "icon", "slider", "button.icon"])
        self.assertEqual(got[0], {"slot": "go", "primitive": "button.icon", "kernel": "button.icon",
                                  "props": {"glyph": fx.GLYPH_BUTTON, "label": ""}, "state": {"enabled": True}})
        self.assertEqual(got[1]["props"], {"glyph": fx.GLYPH_ICON})
        self.assertEqual((got[2]["length"], got[2]["primitive"]), (180, "slider.main"))
        self.assertEqual(got[2]["state"], {"value": 3, "enabled": True})
        # Default length on flex comes from the preset when omitted.
        status2, _ = self.publish("local.flex2", fx.manifest([fx.flex_row("solo", [fx.slider()])]))
        self.assertEqual(status2, 201)
        solo = self.state.snapshot_locked()["rows"][1]["items"][0]
        self.assertEqual(solo["length"], "fill")

        ok_cat = self.cat
        # Item count bounds and global per-row primitive cap.
        self.rows_bad([fx.flex_row("x", [fx.icon(slot=f"s{i}") for i in range(5)])], "item_limit", ok_cat)
        self.rows_bad([fx.flex_row("x", [])], "item_limit", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.slider(slot="a"), fx.slider(slot="b")])], "slider_limit", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.button("a"), fx.button("b"), fx.button("c")])], "button_limit", ok_cat)
        # Two buttons + icon + slider is the legal maximum shape.
        normalize_rows(ok_cat, [fx.flex_row("max", [fx.icon(), fx.slider(slot="lvl"), fx.button("a"), fx.button("b")])])
        self.rows_bad([fx.flex_row("x", [fx.button("a"), fx.icon(slot="a")])], "duplicate_slot", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.icon(slot="Lead")])], "invalid_slot", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.icon(slot="a_b")])], "invalid_slot", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.icon(primitive="ghost.preset")])], "unknown_primitive", ok_cat)
        self.rows_bad([fx.flex_row("x", [fx.icon(primitive=5)])], "unknown_primitive", ok_cat)
        # Catalog can narrow the flex whitelist further.
        d = fx.base_catalog()
        d["templates"]["flex-left"]["allowed"] = ["slider.main", "button.icon", "text.detail"]
        narrowed = load_catalog_bytes(fx.catalog_bytes(d))
        self.rows_bad([fx.flex_row("x", [fx.icon()])], "primitive_not_allowed", narrowed)
        normalize_rows(narrowed, [fx.flex_row("x", [fx.slider(), fx.button("a")])])
        # Explicit lengths: default preset range 96..480 inclusive; only ints or "fill".
        for good in (96, 480, "fill"):
            normalize_rows(ok_cat, [fx.flex_row("x", [fx.slider(length=good)])])
        for bad in (95, 481, 50, "auto", "480", True, False, None, 120.5, [], {}):
            self.rows_bad([fx.flex_row("x", [fx.slider(length=bad)])], "invalid_length", ok_cat)
        for item in (fx.icon(slot="i"), fx.detail("x", slot="d"), fx.button("b")):
            item["length"] = "fill"
            self.rows_bad([fx.flex_row("x", [item])], "length_not_supported", ok_cat)
        # Narrowed slider preset may forbid fixed lengths.
        d = fx.base_catalog()
        d["primitives"]["slider.main"]["length"] = {"default": "fill", "min": 120, "max": 200, "allowFixed": False}
        no_fixed = load_catalog_bytes(fx.catalog_bytes(d))
        normalize_rows(no_fixed, [fx.flex_row("x", [fx.slider()])])
        self.rows_bad([fx.flex_row("x", [fx.slider(length=150)])], "invalid_length", no_fixed)
        # A preset fixed default applies when the item omits length.
        d = fx.base_catalog()
        d["primitives"]["slider.main"]["length"] = {"default": 120, "min": 100, "max": 200, "allowFixed": True}
        fixed_default = load_catalog_bytes(fx.catalog_bytes(d))
        row = normalize_rows(fixed_default, [fx.flex_row("x", [fx.slider()])])[0]
        self.assertEqual(row["items"][0]["length"], 120)

    def test_row_and_item_rejections(self):
        c = self.cat
        self.rows_bad(None, "invalid_rows", c)
        self.rows_bad({}, "invalid_rows", c)
        self.rows_bad(["x"], "invalid_row", c)
        self.rows_bad([fx.fixed_row(f"r{i}") for i in range(17)], "row_limit", c)
        self.rows_bad([fx.fixed_row("fan"), fx.fixed_row("fan")], "duplicate_row_id", c)
        for bad_id in ["Fan", "", "a b", "_x", "a" * 49, 5]:
            self.rows_bad([fx.fixed_row(bad_id)], "invalid_row_id", c)
        r = fx.fixed_row("fan"); r["style"] = {}
        self.rows_bad([r], "unknown_row_field", c)
        for key in ("id", "template", "items"):
            r = fx.fixed_row("fan"); del r[key]
            self.rows_bad([r], "missing_field", c)
        self.rows_bad([fx.fixed_row("fan", template="grid-row")], "unknown_template", c)
        self.rows_bad([fx.fixed_row("fan", template=5)], "unknown_template", c)
        self.rows_bad([{"id": "fan", "template": "inline-slider", "items": "x"}], "invalid_items", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(), fx.slider(), fx.button()])], "unknown_slot", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(), fx.slider(), fx.slider(slot="main", value=50)])], "duplicate_slot", c)
        self.rows_bad([fx.fixed_row("fan", [fx.detail("x", slot="lead"), fx.slider()])], "primitive_mismatch", c)
        self.rows_bad(["not-an-object"], "invalid_row", c)
        self.rows_bad([fx.fixed_row("fan", ["not-an-object"])], "invalid_item", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(), {"slot": "main", "primitive": "slider.main"}])], "missing_field", c)
        it = fx.slider(); it["style"] = "x"
        self.rows_bad([fx.fixed_row("fan", [it])], "unknown_item_field", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(glyph="ab"), fx.slider()])], "invalid_glyph", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(glyph=""), fx.slider()])], "invalid_glyph", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(glyph="\x01"), fx.slider()])], "invalid_glyph", c)
        self.rows_bad([fx.fixed_row("fan", [fx.icon(glyph="\u202e"), fx.slider()])], "invalid_glyph", c)
        self.rows_bad([fx.fixed_row("fan", [fx.slider(), detail_item_without_key()])], "missing_field", c)
        it = fx.icon(); it["props"] = []
        self.rows_bad([fx.fixed_row("fan", [it, fx.slider()])], "invalid_props", c)
        it = fx.icon(); it["props"]["brightness"] = 2
        self.rows_bad([fx.fixed_row("fan", [it, fx.slider()])], "unknown_props_field", c)
        self.rows_bad([fx.fixed_row("fan", [fx.button("x")])], "unknown_slot", c)  # fixed template only declares lead/main/detail
        # Template pin "fill" cannot be overridden.
        self.rows_bad([fx.fixed_row("fan", [fx.slider(length=200)])], "length_pinned", c)
        normalize_rows(c, [fx.fixed_row("fan", [fx.slider(length="fill")])])

    def test_props_rejections(self):
        c = self.cat

        def slider_bad(mutator, code):
            it = fx.slider()
            mutator(it["props"])
            self.rows_bad([fx.fixed_row("fan", [it])], code, c)

        def replace_prop(key, val):
            def m(props):
                if val is _DELETE:
                    props.pop(key)
                else:
                    props[key] = val
            return m

        self.rows_bad([fx.fixed_row("fan", [fx.slider(primitive="icon.lead")] )], "primitive_mismatch", c)
        slider_bad(replace_prop("enabled", True), "unknown_props_field")
        slider_bad(replace_prop("detail", "x"), "unknown_props_field")
        slider_bad(replace_prop("glyph", "x"), "unknown_props_field")
        slider_bad(replace_prop("visible", True), "unknown_props_field")
        slider_bad(replace_prop("type", "slider"), "unknown_props_field")
        for k in ("min", "max", "step", "value"):
            slider_bad(replace_prop(k, _DELETE), "missing_field")
        slider_bad(replace_prop("min", True), "invalid_number")
        slider_bad(replace_prop("value", "fast"), "invalid_number")
        slider_bad(replace_prop("value", None), "invalid_number")
        slider_bad(replace_prop("value", float("nan")), "invalid_number")
        slider_bad(replace_prop("value", float("inf")), "invalid_number")
        slider_bad(replace_prop("value", 10 ** 12), "number_out_of_range")
        self.rows_bad([fx.fixed_row("fan", [fx.slider(min=100, max=100)])], "invalid_range", c)
        self.rows_bad([fx.fixed_row("fan", [fx.slider(min=100, max=20)])], "invalid_range", c)
        for step in (0, -1, 1000, 81):
            self.rows_bad([fx.fixed_row("fan", [fx.slider(min=20, max=100, step=step)])], "invalid_step", c)
        # 80 is not a multiple of 7 (and 7 is within range).
        self.rows_bad([fx.fixed_row("fan", [fx.slider(min=20, max=100, step=7)])], "range_not_step_aligned", c)
        slider_bad(replace_prop("label", "x" * 33), "invalid_label")
        slider_bad(replace_prop("label", "\u202eFan"), "invalid_label")
        slider_bad(replace_prop("label", ""), "invalid_label")
        slider_bad(replace_prop("unit", "123456789"), "invalid_unit")
        slider_bad(replace_prop("unit", "a\x01b"), "invalid_unit")
        # Quantization: half-up on the step grid, clamped, with 3 decimal places preserved.
        for raw_value, expected in [(57.56, 60), (57.5, 60), (57.49, 55), (1000, 100), (-100, 20), (39.996, 40)]:
            row = normalize_rows(c, [fx.fixed_row("fan", [fx.slider(20, 100, 5, raw_value)])])[0]
            self.assertEqual(row["items"][0]["state"]["value"], expected, msg=str(raw_value))
            self.assertEqual(row["items"][0]["props"]["value"], expected)
        row = normalize_rows(c, [fx.fixed_row("fan", [fx.slider(33.333, 73.293, 0.333, 50.5)])])[0]
        self.assertEqual(row["items"][0]["props"]["min"], 33.333)
        self.assertEqual(row["items"][0]["props"]["max"], 73.293)
        self.assertEqual(row["items"][0]["props"]["step"], 0.333)
        # Text detail.
        normalize_rows(c, [fx.fixed_row("fan", [fx.slider(), fx.detail("")])])
        self.rows_bad([fx.fixed_row("fan", [fx.slider(), fx.detail("x" * 65)])], "invalid_text", c)
        self.rows_bad([fx.fixed_row("fan", [fx.slider(), fx.detail("a\x00b")])], "invalid_text", c)
        self.rows_bad([fx.fixed_row("fan", [fx.slider(), fx.detail("\u202eabc")])], "invalid_text", c)
        self.rows_bad([fx.fixed_row("fan", [fx.slider(), fx.detail(5)])], "invalid_text", c)
        # Button.
        normalize_rows(c, [fx.flex_row("ctl", [fx.button("go", label="")])])
        normalize_rows(c, [fx.flex_row("ctl", [fx.button("go", label="x" * 32)])])
        it = fx.button("go"); it["props"]["label"] = "x" * 33
        self.rows_bad([fx.flex_row("ctl", [it])], "invalid_label", c)
        it = fx.button("go"); it["props"]["label"] = "\u202e"
        self.rows_bad([fx.flex_row("ctl", [it])], "invalid_label", c)
        it = fx.button("go"); del it["props"]["label"]
        self.rows_bad([fx.flex_row("ctl", [it])], "missing_field", c)
        it = fx.button("go"); it["props"]["glyph"] = "xy"
        self.rows_bad([fx.flex_row("ctl", [it])], "invalid_glyph", c)
        it = fx.button("go"); it["props"]["enabled"] = True
        self.rows_bad([fx.flex_row("ctl", [it])], "unknown_props_field", c)

    def test_tiles_and_snapshot_sorting(self):
        tiles = [
            fx.tile("sync", "action", fx.GLYPH_SYNC, "Sync"),
            fx.tile("power", "toggle", fx.GLYPH_POWER, "Power", active=False),
            fx.tile("mode", "toggle-split", fx.GLYPH_SPLIT, "Mode", active=True),
        ]
        status, res = self.publish("local.tiles", fx.manifest([], tiles, title="Top", order=2))
        self.assertEqual(status, 201)
        self.assertEqual(res["acceptedRows"], [])
        self.assertEqual(res["acceptedTiles"], ["mode", "power", "sync"])
        snap = self.state.snapshot_locked()
        self.assertEqual(snap["rows"], [])
        got = snap["tiles"]
        self.assertEqual([t["id"] for t in got], ["mode", "power", "sync"])  # sorted by tile id
        self.assertEqual(set(got[0]), {"provider", "providerTitle", "title", "order", "online", "id",
                                       "kind", "glyph", "active", "layoutRev", "leaseEpoch"})
        self.assertEqual((got[0]["provider"], got[0]["providerTitle"], got[0]["title"], got[0]["order"], got[0]["online"]),
                         ("local.tiles", "Top", "Mode", 2, True))
        self.assertEqual((got[0]["kind"], got[0]["active"], got[0]["layoutRev"], got[0]["leaseEpoch"]), ("toggle-split", True, 1, 1))
        self.assertEqual((got[1]["kind"], got[1]["active"]), ("toggle", False))
        self.assertEqual(got[2]["kind"], "action")
        self.assertNotIn("active", got[2])  # action tiles never carry active
        self.assertEqual(got[2]["title"], "Sync")

        def tb(mutator, code):
            t = fx.tile("sync", "action", fx.GLYPH_SYNC, "Sync")
            mutator(t)
            self.tiles_bad([t], code)

        tb(lambda t: t.update({"style": "x"}), "unknown_tile_field")
        tb(lambda t: t.update({"enabled": False}), "unknown_tile_field")
        tb(lambda t: t.update({"active": False}), "invalid_active")
        tb(lambda t: t.update({"kind": "slider"}), "unsupported_tile_kind")
        tb(lambda t: t.pop("kind"), "missing_field")
        tb(lambda t: t.update({"id": "Sync"}), "invalid_tile_id")
        tb(lambda t: t.update({"id": "a b"}), "invalid_tile_id")
        tb(lambda t: t.update({"title": ""}), "invalid_title")
        tb(lambda t: t.update({"title": "x" * 33}), "invalid_title")
        tb(lambda t: t.update({"title": "\u202eabc"}), "invalid_title")
        tb(lambda t: t.update({"glyph": "ab"}), "invalid_glyph")
        tb(lambda t: t.update({"glyph": "\x01"}), "invalid_glyph")
        tb(lambda t: t.pop("glyph"), "missing_field")
        t = fx.tile("power", "toggle"); del t["active"]
        self.tiles_bad([t], "missing_field")
        for bad_active in ("yes", 1, None):
            t = fx.tile("power", "toggle"); t["active"] = bad_active
            self.tiles_bad([t], "invalid_bool")
        t = fx.tile("mode", "toggle-split"); del t["active"]
        self.tiles_bad([t], "missing_field")
        self.tiles_bad([fx.tile("dup", "action"), fx.tile("dup", "action")], "duplicate_tile_id")
        self.tiles_bad(["x"], "invalid_tile")
        self.tiles_bad({}, "invalid_tiles")
        self.tiles_bad([fx.tile(f"t{i}", "action") for i in range(5)], "tile_limit")
        normalize_tiles([fx.tile(f"t{i}", "action") for i in range(4)])
        # Row ids and tile ids live in separate namespaces.
        normalize_rows(self.cat, [fx.fixed_row("same")])
        normalize_tiles([fx.tile("same", "action")])

    def test_empty_rows_and_provider_manifest_field_rejections_are_atomic(self):
        status, res = self.publish("local.ok", fx.manifest([fx.fixed_row("fan")], title="OK", order=1))
        self.assertEqual(status, 201)
        before = copy.deepcopy(self.state.snapshot_locked())
        before_seq = self.state.snapshot_seq
        p_before = copy.deepcopy(self.state.providers["local.ok"])
        good_rows = [fx.fixed_row("fan")]
        cases = [
            ([], 422, "invalid_manifest"),
            ({"rows": good_rows, "styleProfile": {}}, 422, "unknown_field"),
            ({"rows": good_rows, "catalogHash": "0" * 64}, 422, "unknown_field"),
            ({"rows": good_rows, "layout": {}}, 422, "unknown_field"),
            ({"rows": good_rows, "title": ""}, 422, "invalid_title"),
            ({"rows": good_rows, "title": "x" * 33}, 422, "invalid_title"),
            ({"rows": good_rows, "title": "\u202eabc"}, 422, "invalid_title"),
            ({"rows": good_rows, "title": 5}, 422, "invalid_title"),
            ({"rows": good_rows, "order": True}, 422, "invalid_order"),
            ({"rows": good_rows, "order": 1001}, 422, "invalid_order"),
            ({"rows": good_rows, "order": 1.5}, 422, "invalid_order"),
            ({"rows": good_rows, "order": "1"}, 422, "invalid_order"),
            ({"title": "OK"}, 422, "missing_field"),
            ({"rows": {}}, 422, "invalid_rows"),
            ({"rows": good_rows, "tiles": {}}, 422, "invalid_tiles"),
            ({"rows": good_rows, "instance": "procB"}, 409, "superseded"),
            ({"rows": [fx.fixed_row("fan"), fx.fixed_row("bad", [fx.icon()])]}, 422, "missing_slot"),
            ({"rows": good_rows, "tiles": [fx.tile("t", "action", active=True)]}, 422, "invalid_active"),
        ]
        for body, status_code, code in cases:
            with self.assertRaises(ApiError, msg=str(body)[:80]) as cm:
                self.state.publish("local.ok", "procA", 1, body)
            self.assertEqual((cm.exception.status, cm.exception.code), (status_code, code))
            self.assertEqual(self.state.snapshot_locked(), before)
            self.assertEqual(self.state.snapshot_seq, before_seq)
            p = self.state.providers["local.ok"]
            self.assertEqual((p.layout_revision, p.state_rev, p.lease_epoch), (1, 0, 1))
            self.assertEqual(p.rows, p_before.rows)
            self.assertEqual(p.tiles, p_before.tiles)
        # Invalid new provider manifests never create a provider.
        with self.assertRaises(ApiError) as cm:
            self.state.publish("local.new", "procA", None, fx.manifest([fx.fixed_row("fan"), fx.fixed_row("bad", [fx.icon()])]))
        self.assertEqual(cm.exception.code, "missing_slot")
        self.assertNotIn("local.new", self.state.providers)
        self.assertEqual(self.state.snapshot_locked(), before)
        # Empty rows list by itself is a valid (tile-only) provider manifest.
        st, _ = self.publish("local.empty", fx.manifest([]))
        self.assertEqual(st, 201)


_DELETE = object()


def detail_item_without_key():
    return {"slot": "detail", "primitive": "text.detail", "props": {}}


class StatePatchTests(unittest.TestCase):
    def setUp(self):
        self.cat = load_catalog_bytes(fx.catalog_bytes())
        self.s = HubState("b" * 32, ttl=30.0, catalog=self.cat)
        self.body = fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="Demo", order=7)
        self.st, self.res = self.s.publish("local.demo", "procA", None, self.body)
        self.assertEqual(self.st, 201)
        self.assertEqual((self.res["leaseEpoch"], self.res["layoutRevision"], self.res["stateRev"]), (1, 1, 0))

    def patch(self, rev, rows=None, tiles=None, layout=1, instance="procA", epoch=1):
        body = {"layoutRev": layout, "stateRev": rev}
        if rows is not None:
            body["rows"] = rows
        if tiles is not None:
            body["tiles"] = tiles
        return self.s.apply_state("local.demo", instance, epoch, body)

    def raw_snapshot(self):
        return copy.deepcopy(self.s.snapshot_locked())

    def item(self, row_id, slot, snap=None):
        snap = snap or self.s.snapshot_locked()
        row = [r for r in snap["rows"] if r["id"] == row_id][0]
        return [it for it in row["items"] if it["slot"] == slot][0]

    def tile(self, tile_id, snap=None):
        snap = snap or self.s.snapshot_locked()
        return [t for t in snap["tiles"] if t["id"] == tile_id][0]

    def test_state_patch_fields_idempotence_and_fencing(self):
        self.assertEqual(self.s.snapshot_seq, 1)
        r1 = self.patch(1, rows={
            "fan": {"main": {"value": 57.56}},
            "ctl": {"boost": {"enabled": False}},
            "readout": {"status": {"text": "running"}},
        })
        self.assertEqual(r1, {"ok": True, "stateRev": 1, "layoutRev": 1, "changed": [
            "rows.fan.main.value", "rows.ctl.boost.enabled", "rows.readout.status.text"], "snapshotSeq": 2})
        snap = self.s.snapshot_locked()
        self.assertEqual(snap["seq"], 2)
        fan = self.item("fan", "main", snap)
        self.assertEqual(fan["state"], {"value": 60, "enabled": True})  # 57.56 quantizes half-up to the 5 grid -> 60
        self.assertEqual(fan["props"]["value"], 40)                    # initial manifest value is immutable
        self.assertEqual(self.item("fan", "detail", snap)["state"]["text"], "40%")  # detail is NOT auto-derived in v2
        self.assertEqual(self.item("ctl", "boost", snap)["state"]["enabled"], False)
        self.assertEqual(self.item("ctl", "reset", snap)["state"]["enabled"], True)
        self.assertEqual(self.item("readout", "status", snap)["state"]["text"], "running")
        self.assertEqual(self.item("readout", "status", snap)["props"]["text"], "idle")
        self.assertEqual(self.item("ctl", "level", snap)["length"], 140)

        tiles_body = {"power": {"active": True}, "mode": {"active": True}}
        rows_body = {"ctl": {"level": {"value": 3}}}
        r2 = self.patch(2, rows=rows_body, tiles=tiles_body)
        self.assertEqual(r2["stateRev"], 2)
        self.assertEqual(r2["changed"], ["rows.ctl.level.value", "tiles.power.active", "tiles.mode.active"])
        self.assertEqual(r2["snapshotSeq"], 3)
        snap = self.s.snapshot_locked()
        self.assertEqual(self.item("ctl", "level", snap)["state"]["value"], 3)
        self.assertEqual(self.tile("power", snap)["active"], True)
        self.assertEqual(self.tile("mode", snap)["active"], True)
        self.assertNotIn("active", self.tile("sync", snap))

        # Exact replay of the last accepted stateRev is idempotent and cached (no state/snapshot bump).
        replay = self.patch(2, rows=rows_body, tiles=tiles_body)
        self.assertEqual(replay, r2)
        self.assertEqual(self.s.snapshot_seq, 3)
        # Same stateRev with different content conflicts; older revs are stale.
        with self.assertRaises(ApiError) as cm:
            self.patch(2, rows={"ctl": {"level": {"value": 4}}})
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "revision_conflict"))
        self.assertEqual(cm.exception.extra, {"currentStateRev": 2, "currentLayoutRevision": 1})
        with self.assertRaises(ApiError) as cm:
            self.patch(1, rows={"ctl": {"level": {"value": 4}}})
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "stale_revision"))
        self.assertEqual(cm.exception.extra, {"currentStateRev": 2, "currentLayoutRevision": 1})
        with self.assertRaises(ApiError) as cm:
            self.patch(3, rows={"ctl": {"level": {"value": 4}}}, layout=99)
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "stale_layout"))
        self.assertEqual(cm.exception.extra, {"currentStateRev": 2, "currentLayoutRevision": 1})
        self.assertEqual(self.s.snapshot_seq, 3)
        self.assertEqual(self.item("ctl", "level")["state"]["value"], 3)

        # A new rev that changes nothing still advances stateRev/snapshotSeq, with changed == [].
        r_same = self.patch(3, rows={"ctl": {"level": {"value": 3}}}, tiles={"power": {"active": True}})
        self.assertEqual((r_same["stateRev"], r_same["changed"], r_same["snapshotSeq"]), (3, [], 4))
        self.assertEqual(self.patch(3, rows={"ctl": {"level": {"value": 3}}}, tiles={"power": {"active": True}}), r_same)
        with self.assertRaises(ApiError) as cm:
            self.patch(3, tiles={"power": {"active": False}})
        self.assertEqual(cm.exception.code, "revision_conflict")
        with self.assertRaises(ApiError) as cm:
            self.patch(2, tiles={"power": {"active": False}})
        self.assertEqual((cm.exception.code, cm.exception.extra["currentStateRev"]), ("stale_revision", 3))
        # Skipping rev numbers is allowed (strictly increasing, not necessarily contiguous).
        r_skip = self.patch(10, tiles={"mode": {"active": False}})
        self.assertEqual(r_skip["stateRev"], 10)
        self.assertEqual(r_skip["changed"], ["tiles.mode.active"])
        with self.assertRaises(ApiError) as cm:
            self.patch(9, tiles={"mode": {"active": True}})
        self.assertEqual(cm.exception.code, "stale_revision")

    def test_manifest_only_and_invalid_patch_fields_are_atomic(self):
        # Bring the provider to stateRev 3 with known values.
        self.patch(1, rows={"fan": {"main": {"value": 60}}, "ctl": {"boost": {"enabled": False}}},
                   )
        self.patch(2, rows={"readout": {"status": {"text": "running"}}}, tiles={"power": {"active": True}})
        self.patch(3, tiles={"mode": {"active": True}})
        before = self.raw_snapshot()
        before_seq = self.s.snapshot_seq
        p = self.s.providers["local.demo"]
        rev_counter = [20]

        def bad(rows=None, tiles=None, status=422, code="unknown_patch_field"):
            rev = rev_counter[0]
            rev_counter[0] += 1
            with self.assertRaises(ApiError, msg=f"{rows} {tiles}") as cm:
                self.patch(rev, rows=rows, tiles=tiles)
            self.assertEqual((cm.exception.status, cm.exception.code), (status, code), msg=cm.exception.message)
            self.assertEqual(self.s.snapshot_locked(), before)
            self.assertEqual(self.s.snapshot_seq, before_seq)
            self.assertEqual(p.state_rev, 3)

        # Slider: only value and enabled are patchable. Everything else is manifest-only or unknown.
        for field in ("glyph", "label", "min", "max", "step", "unit", "length", "template", "visible",
                      "detail", "type", "kind", "text", "active", "order", "primitive"):
            bad(rows={"fan": {"main": {field: 1}}})
        for val in ("fast", True, False, None, [], {}, [1], float("nan"), float("inf")):
            bad(rows={"fan": {"main": {"value": val}}}, code="invalid_number")
        for val in ("no", 1, 0, None, [], {}):
            bad(rows={"fan": {"main": {"enabled": val}}}, code="invalid_bool")
        # Text detail: only text.
        for field in ("value", "enabled", "glyph", "label", "visible", "length", "kind", "active"):
            bad(rows={"readout": {"status": {field: 1}}})
        for val in ("x" * 65, "bad\x00text", "\u202eabc", 5, True, None):
            bad(rows={"readout": {"status": {"text": val}}}, code="invalid_text")
        # Button: only enabled.
        for val in (1, 0, "false", None, []):
            bad(rows={"ctl": {"boost": {"enabled": val}}}, code="invalid_bool")
        for field in ("glyph", "label", "value", "active", "text", "visible", "length", "kind"):
            bad(rows={"ctl": {"boost": {field: 1}}})
        # Icon: no patchable fields at all.
        for field in ("glyph", "value", "enabled", "text", "label", "visible"):
            bad(rows={"fan": {"lead": {field: 1}}})
        # Tiles: active only on toggle / toggle-split; action never has active.
        for val in ("yes", 1, 0, None, [], {}):
            bad(tiles={"power": {"active": val}}, code="invalid_bool")
            bad(tiles={"mode": {"active": val}}, code="invalid_bool")
        for val in (True, False, None, 1):
            bad(tiles={"sync": {"active": val}})
        for field in ("enabled", "title", "glyph", "kind", "visible", "value"):
            bad(tiles={"power": {field: 1}})
            bad(tiles={"mode": {field: 1}})
        # Unknown targets.
        bad(rows={"ghost": {"main": {"value": 1}}}, status=404, code="row_not_found")
        bad(rows={"fan": {"boost": {"enabled": False}}}, status=404, code="slot_not_found")
        bad(rows={"fan": {"phantom": {"text": "x"}}}, status=404, code="slot_not_found")
        bad(tiles={"ghost": {"active": True}}, status=404, code="tile_not_found")
        bad(tiles={"fan": {"active": True}}, status=404, code="tile_not_found")
        # Malformed/empty patch containers.
        for patch in ({}, [], "x"):
            bad(rows={"fan": patch}, code="invalid_patch")
            bad(rows={"fan": {"main": patch}}, code="invalid_patch")
        for patch in ({}, [], "x"):
            bad(tiles={"power": patch}, code="invalid_patch")
        bad(rows={"fan": {}}, code="invalid_patch")
        # Whole-request atomicity: a valid first change followed by an invalid one changes nothing.
        bad(rows={"fan": {"main": {"value": 70}}, "readout": {"status": {"visible": False}}})
        bad(rows={"fan": {"main": {"value": 70, "enabled": False}, "detail": {"text": "x" * 99}}}, code="invalid_text")
        bad(rows={"fan": {"main": {"value": 70}}}, tiles={"sync": {"active": True}})
        bad(rows={"fan": {"main": {"value": 70}}}, tiles={"power": {"title": "Nope"}})
        bad(rows={"fan": {"main": {"value": 70}}, "ghost": {"main": {"value": 1}}}, status=404, code="row_not_found")
        bad(rows={"fan": {"main": {"value": 70}}}, tiles={"ghost": {"active": True}}, status=404, code="tile_not_found")
        # Body-level schema: closed camelCase keys only; snake_case legacy names are unknown fields.
        p.state_rev = 3
        bodies = [
            ({}, 422, "missing_field"), ({"layoutRev": 1}, 422, "missing_field"),
            ({"stateRev": 11}, 422, "missing_field"),
            ({"layout_revision": 1, "revision": 11, "updates": {"fan": {"main": {"value": 70}}}}, 422, "unknown_field"),
            ({"layoutRev": 1, "revision": 11, "rows": {"fan": {"main": {"value": 70}}}}, 422, "unknown_field"),
            ({"layoutRev": 1, "stateRev": 11, "updates": {"fan": {"main": {"value": 70}}}}, 422, "unknown_field"),
            ({"layoutRev": 1, "stateRev": 11, "tile_updates": {"power": {"active": False}}}, 422, "unknown_field"),
            ({"layoutRev": 1, "stateRev": 11, "rows": {"fan": {"main": {"value": 70}}}, "style": {}}, 422, "unknown_field"),
            ({"layoutRev": 0, "stateRev": 11, "tiles": {"power": {"active": False}}}, 422, "invalid_layout_rev"),
            ({"layoutRev": -1, "stateRev": 11, "tiles": {"power": {"active": False}}}, 422, "invalid_layout_rev"),
            ({"layoutRev": True, "stateRev": 11, "tiles": {"power": {"active": False}}}, 422, "invalid_layout_rev"),
            ({"layoutRev": "1", "stateRev": 11, "tiles": {"power": {"active": False}}}, 422, "invalid_layout_rev"),
            ({"layoutRev": 1.0, "stateRev": 11, "tiles": {"power": {"active": False}}}, 422, "invalid_layout_rev"),
            ({"layoutRev": 1, "stateRev": 0, "tiles": {"power": {"active": False}}}, 422, "invalid_state_rev"),
            ({"layoutRev": 1, "stateRev": -3, "tiles": {"power": {"active": False}}}, 422, "invalid_state_rev"),
            ({"layoutRev": 1, "stateRev": True, "tiles": {"power": {"active": False}}}, 422, "invalid_state_rev"),
            ({"layoutRev": 1, "stateRev": "11", "tiles": {"power": {"active": False}}}, 422, "invalid_state_rev"),
            ({"layoutRev": 1, "stateRev": 11.0, "tiles": {"power": {"active": False}}}, 422, "invalid_state_rev"),
            ({"layoutRev": 1, "stateRev": 11}, 422, "invalid_patch"),
            ({"layoutRev": 1, "stateRev": 11, "rows": {}, "tiles": {}}, 422, "invalid_patch"),
            ({"layoutRev": 1, "stateRev": 11, "rows": []}, 422, "invalid_patch"),
            ({"layoutRev": 1, "stateRev": 11, "tiles": "x"}, 422, "invalid_patch"),
            ({"layoutRev": 1, "stateRev": 11, "rows": None}, 422, "invalid_patch"),
        ]
        for body, status, code in bodies:
            with self.assertRaises(ApiError, msg=str(body)) as cm:
                self.s.apply_state("local.demo", "procA", 1, body)
            self.assertEqual((cm.exception.status, cm.exception.code), (status, code), msg=cm.exception.message)
            self.assertEqual(self.s.snapshot_locked(), before)
            self.assertEqual(self.s.snapshot_seq, before_seq)
            self.assertEqual(p.state_rev, 3)
        # Non-dict state bodies.
        for body in ([], "x", None, 5):
            with self.assertRaises(ApiError) as cm:
                self.s.apply_state("local.demo", "procA", 1, body)
            self.assertEqual((cm.exception.status, cm.exception.code), (422, "invalid_state"))

    def test_value_clamping_quantization_and_valid_tile_toggle(self):
        r = self.patch(1, rows={"fan": {"main": {"value": 999, "enabled": False}}},
                       tiles={"power": {"active": True}, "mode": {"active": True}})
        self.assertEqual(r["changed"], ["rows.fan.main.value", "rows.fan.main.enabled",
                                        "tiles.power.active", "tiles.mode.active"])
        self.assertEqual(self.item("fan", "main")["state"], {"value": 100, "enabled": False})
        r = self.patch(2, rows={"fan": {"main": {"value": -100, "enabled": True}}, "ctl": {"level": {"value": 8.9}}})
        self.assertEqual(self.item("fan", "main")["state"], {"value": 20, "enabled": True})
        self.assertEqual(self.item("ctl", "level")["state"]["value"], 9)  # 0..10 step1, half-up
        r = self.patch(3, rows={"fan": {"main": {"value": 57.5}}})
        self.assertEqual(self.item("fan", "main")["state"]["value"], 60)
        r = self.patch(4, tiles={"power": {"active": False}, "mode": {"active": False}})
        self.assertEqual(r["changed"], ["tiles.power.active", "tiles.mode.active"])
        self.assertEqual(self.tile("power")["active"], False)
        self.assertEqual(self.tile("mode")["active"], False)

    def test_republish_noop_layout_bump_clears_state_and_pending(self):
        cat = load_catalog_bytes(fx.catalog_bytes())
        s = HubState("c" * 32, ttl=30.0, catalog=cat)
        body = fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="Demo", order=7)
        st, r1 = s.publish("local.demo", "procA", None, body)
        self.assertEqual((st, r1["layoutRevision"], r1["leaseEpoch"], r1["stateRev"]), (201, 1, 1, 0))
        self.assertEqual(s.snapshot_seq, 1)
        # Identical manifest on the same epoch is a true no-op (no rev/seq bump).
        st2, r2 = s.publish("local.demo", "procA", 1, body)
        self.assertEqual((st2, r2.get("noop"), r2["layoutRevision"], r2["stateRev"]), (200, True, 1, 0))
        self.assertEqual(s.snapshot_seq, 1)
        # Patch state and queue events.
        s.apply_state("local.demo", "procA", 1, {"layoutRev": 1, "stateRev": 1, "rows": {"fan": {"main": {"value": 65}}},
                                                  "tiles": {"power": {"active": True}}})
        self.assertEqual(s.snapshot_seq, 2)
        def ev(**kw):
            d = {"proto": 2, "op": "event", "hubInstanceId": s.hub_instance_id, "provider": "local.demo",
                 "layoutRev": 1, "leaseEpoch": 1}
            d.update(kw)
            return d
        self.assertTrue(s.on_hook_event(ev(row="ctl", slot="boost", type="click")))
        self.assertTrue(s.on_hook_event(ev(row="fan", slot="main", type="change", value=70)))
        self.assertEqual(s.debug_snapshot()["providers"][0]["pendingEvents"], 2)
        # Re-publishing the original manifest conflicts with current state -> new layout resets state, clears pending.
        st3, r3 = s.publish("local.demo", "procA", 1, body)
        self.assertEqual((st3, r3["layoutRevision"], r3["stateRev"], r3.get("noop")), (200, 2, 0, None))
        self.assertEqual(s.snapshot_seq, 3)
        snap = s.snapshot_locked()
        fan = [r for r in snap["rows"] if r["id"] == "fan"][0]["items"][1]
        self.assertEqual(fan["state"], {"value": 40, "enabled": True})
        power = [t for t in snap["tiles"] if t["id"] == "power"][0]
        self.assertEqual(power["active"], False)
        dbg = s.debug_snapshot()["providers"][0]
        self.assertEqual((dbg["pendingEvents"], dbg["layoutRevision"], dbg["eventEpoch"]), (0, 2, 2))
        # Old layout events are rejected; the new layout accepts them again.
        self.assertFalse(s.on_hook_event(ev(row="fan", slot="main", type="change", value=55)))
        self.assertTrue(s.on_hook_event(ev(row="fan", slot="main", type="commit", value=70, layoutRev=2)))
        out = s.poll_events("local.demo", "procA", 1, 0)
        self.assertEqual([(e["type"], e["value"]) for e in out["events"]], [("commit", 70)])
        # Old layoutRev state patch is stale and does not touch the reset state.
        with self.assertRaises(ApiError) as cm:
            s.apply_state("local.demo", "procA", 1, {"layoutRev": 1, "stateRev": 2, "rows": {"fan": {"main": {"value": 50}}}})
        self.assertEqual((cm.exception.code, cm.exception.extra),
                         ("stale_layout", {"currentStateRev": 0, "currentLayoutRevision": 2}))
        self.assertEqual(s.snapshot_locked()["rows"][0]["items"][1]["state"]["value"], 40)
        r_ok = s.apply_state("local.demo", "procA", 1, {"layoutRev": 2, "stateRev": 1, "rows": {"fan": {"main": {"value": 50}}}})
        self.assertEqual((r_ok["stateRev"], r_ok["layoutRev"], r_ok["snapshotSeq"]), (1, 2, 4))
        # Even a metadata-only change (order) bumps layout and resets state/pending on same instance.
        self.assertTrue(s.on_hook_event(ev(row="ctl", slot="boost", type="click", layoutRev=2)))
        changed_meta = copy.deepcopy(body); changed_meta["order"] = 11
        st4, r4 = s.publish("local.demo", "procA", 1, changed_meta)
        self.assertEqual((st4, r4["layoutRevision"], r4["stateRev"], r4.get("noop")), (200, 3, 0, None))
        self.assertEqual(s.snapshot_locked()["rows"][0]["items"][1]["state"]["value"], 40)
        self.assertEqual(s.debug_snapshot()["providers"][0]["pendingEvents"], 0)
        # The snapshot is sorted by provider order: now order 11 vs any other providers (none here).
        self.assertEqual(s.snapshot_locked()["rows"][0]["order"], 11)


_NO_VALUE = object()


class EventsTests(unittest.TestCase):
    def setUp(self):
        self.cat = load_catalog_bytes(fx.catalog_bytes())
        self.s = HubState("d" * 32, ttl=30.0, catalog=self.cat)
        st, _ = self.s.publish("local.demo", "procA", None,
                               fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="Demo", order=7))
        self.assertEqual(st, 201)
        self.p = self.s.providers["local.demo"]

    def ev(self, *, row=_NO_VALUE, tile=_NO_VALUE, slot, type, value=_NO_VALUE, lr=1, ep=1,
           provider="local.demo", hid=_NO_VALUE, proto=2, op="event"):
        d = {"proto": proto, "op": op,
             "hubInstanceId": self.s.hub_instance_id if hid is _NO_VALUE else hid,
             "provider": provider}
        if row is not _NO_VALUE:
            d["row"] = row
        if tile is not _NO_VALUE:
            d["tile"] = tile
        d["slot"] = slot
        d["type"] = type
        if value is not _NO_VALUE:
            d["value"] = value
        d["layoutRev"] = lr
        d["leaseEpoch"] = ep
        return d

    def pending(self):
        return self.s.debug_snapshot()["providers"][0]

    def poll(self, wait=0.0):
        return self.s.poll_events("local.demo", "procA", 1, wait)

    def test_slider_latest_wins_per_slot_and_quantization(self):
        base = self.s.event_seq
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=45)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=50)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=70)))
        self.assertEqual(self.s.event_seq, base + 3)
        dbg = self.pending()
        self.assertEqual((dbg["pendingEvents"], dbg["pendingSlider"], dbg["pendingDiscrete"]), (1, 1, 0))
        out = self.poll()
        self.assertEqual(len(out["events"]), 1)
        e = out["events"][0]
        self.assertEqual(list(e), ["seq", "provider", "row", "slot", "type", "value", "ts"])
        self.assertEqual((e["seq"], e["provider"], e["row"], e["slot"], e["type"], e["value"]),
                         (base + 3, "local.demo", "fan", "main", "commit", 70))
        self.assertIsInstance(e["ts"], float)
        self.assertEqual((out["cursor"], out["eventEpoch"], out["dropped"]), (base + 3, 1, 0))
        self.assertEqual(self.poll()["events"], [])
        self.assertEqual(self.poll()["cursor"], base + 3)
        # Latest-wins does not count overwritten slider values as dropped (no overflow happened).
        self.assertEqual(self.p.total_dropped, 0)

        # Independent slots: overwriting one slider never disturbs another slot's pending event.
        base = self.s.event_seq
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=45)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="pump", slot="main", type="change", value=7)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot="level", type="commit", value=8.9)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=60)))
        self.assertEqual(self.pending()["pendingSlider"], 3)
        out = self.poll()
        self.assertEqual([(e["seq"], e["row"], e["slot"], e["type"], e["value"]) for e in out["events"]], [
            (base + 2, "pump", "main", "change", 7),
            (base + 3, "ctl", "level", "commit", 9),
            (base + 4, "fan", "main", "change", 60),
        ])
        self.assertEqual([e["seq"] for e in out["events"]], sorted(e["seq"] for e in out["events"]))
        for e in out["events"]:
            self.assertNotIn("tile", e)
            self.assertEqual(list(e), ["seq", "provider", "row", "slot", "type", "value", "ts"])
        # An unpolled commit can itself be superseded by a newer change: the slot is always latest-wins.
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=80)))
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=75)))
        out = self.poll()
        self.assertEqual([(e["type"], e["value"]) for e in out["events"]], [("change", 75)])
        # Quantization clamps to range and snaps to the step grid before leaving the Hub.
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=999)))
        self.assertEqual(self.poll()["events"][0]["value"], 100)
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=-50)))
        self.assertEqual(self.poll()["events"][0]["value"], 20)
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=57.5)))
        self.assertEqual(self.poll()["events"][0]["value"], 60)

    def test_long_poll_wakes_on_event(self):
        result = {}

        def waiter():
            result.update(self.poll(wait=1.5))

        th = threading.Thread(target=waiter)
        th.start()
        time.sleep(0.15)  # let the long poll register
        t0 = time.monotonic()
        self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot="boost", type="click")))
        th.join(3.0)
        self.assertFalse(th.is_alive())
        self.assertLess(time.monotonic() - t0, 1.2)  # woke promptly, did not wait out 1.5s
        self.assertEqual(len(result["events"]), 1)
        self.assertEqual((result["events"][0]["type"], result["events"][0]["slot"]), ("click", "boost"))
        self.assertNotIn("value", result["events"][0])
        # Waiting with nothing pending times out cleanly with an empty list.
        t0 = time.monotonic()
        empty = self.poll(wait=0.08)
        self.assertGreaterEqual(time.monotonic() - t0, 0.05)
        self.assertEqual(empty["events"], [])

    def test_single_poll_per_provider_and_wait_validation(self):
        holder = {}
        th = threading.Thread(target=lambda: holder.update(self.poll(wait=0.4)))
        th.start()
        time.sleep(0.1)
        with self.assertRaises(ApiError) as cm:
            self.poll(wait=0)
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "poll_in_progress"))
        th.join(2.0)
        self.assertEqual(holder["events"], [])
        # Slot is released after the poll finishes.
        self.assertEqual(self.poll(wait=0)["events"], [])
        for bad in (-0.1, EVENT_WAIT_MAX + 0.1, float("nan"), float("inf"), True, "1", None):
            with self.assertRaises(ApiError) as cm:
                self.s.poll_events("local.demo", "procA", 1, bad)
            self.assertEqual((cm.exception.status, cm.exception.code), (422, "invalid_wait"), msg=str(bad))
        for inst, ep, code in [("procZ", 1, "superseded"), ("procA", 2, "superseded"), ("procA", None, "superseded")]:
            with self.assertRaises(ApiError) as cm:
                self.s.poll_events("local.demo", inst, ep, 0)
            self.assertEqual((cm.exception.status, cm.exception.code), (409, code))
        with self.assertRaises(ApiError) as cm:
            self.s.poll_events("local.demo", "bad instance!", 1, 0)
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "invalid_instance"))
        with self.assertRaises(ApiError) as cm:
            self.s.poll_events("local.ghost", "procA", 1, 0)
        self.assertEqual((cm.exception.status, cm.exception.code), (404, "provider_not_found"))

    def test_discrete_fifo_per_slot_and_global_seq_order(self):
        base = self.s.event_seq
        for slot in ["boost", "reset", "boost", "reset", "boost"]:
            self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot=slot, type="click")))
        out = self.poll()
        got = out["events"]
        self.assertEqual([e["slot"] for e in got], ["boost", "reset", "boost", "reset", "boost"])
        self.assertEqual([e["seq"] for e in got], [base + 1, base + 2, base + 3, base + 4, base + 5])
        for e in got:
            self.assertEqual(list(e), ["seq", "provider", "row", "slot", "type", "ts"])
            self.assertEqual((e["provider"], e["row"], e["type"]), ("local.demo", "ctl", "click"))
            self.assertNotIn("value", e)
            self.assertNotIn("tile", e)
        self.assertEqual(out["cursor"], base + 5)

        # Tile domains: action click, toggle click, toggle-split click/more are separate FIFO slots.
        base = self.s.event_seq
        sequence = [("sync", "click", "click"), ("mode", "click", "click"), ("mode", "more", "more"),
                    ("sync", "click", "click"), ("mode", "more", "more"), ("power", "click", "click"),
                    ("mode", "click", "click")]
        for tid, slot, typ in sequence:
            self.assertTrue(self.s.on_hook_event(self.ev(tile=tid, slot=slot, type=typ)))
        out = self.poll()
        got = out["events"]
        self.assertEqual([(e["tile"], e["slot"], e["type"]) for e in got], sequence)
        self.assertEqual([e["seq"] for e in got], [base + i for i in range(1, len(sequence) + 1)])
        for e in got:
            self.assertEqual(list(e), ["seq", "provider", "tile", "slot", "type", "ts"])
            self.assertNotIn("value", e)
            self.assertNotIn("row", e)
        # Per-slot FIFO holds within each of click/more for the split tile.
        clicks = [e["seq"] for e in got if e["tile"] == "mode" and e["slot"] == "click"]
        mores = [e["seq"] for e in got if e["tile"] == "mode" and e["slot"] == "more"]
        self.assertEqual((clicks, mores), ([base + 2, base + 7], [base + 3, base + 5]))
        self.assertEqual(out["dropped"], 0)

    def test_discrete_slot_overflow_drops_only_that_slots_oldest(self):
        base = self.s.event_seq
        # A neighbouring slot with fewer events must survive another slot's overflow untouched.
        self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot="reset", type="click")))
        self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot="reset", type="click")))
        for _ in range(20):
            self.assertTrue(self.s.on_hook_event(self.ev(row="ctl", slot="boost", type="click")))
        dbg = self.pending()
        self.assertEqual((dbg["pendingDiscrete"], dbg["dropped"], dbg["rejectedEvents"]), (18, 4, 0))
        self.assertEqual(self.p.total_dropped, 4)
        self.assertEqual(self.s.event_seq, base + 22)
        out = self.poll()
        self.assertEqual(len(out["events"]), 18)
        self.assertEqual(out["dropped"], 4)
        boosts = [e for e in out["events"] if e["slot"] == "boost"]
        resets = [e for e in out["events"] if e["slot"] == "reset"]
        self.assertEqual(len(boosts), 16)
        self.assertEqual(len(resets), 2)
        # Oldest four accepted boost events were dropped; the newest sixteen remain in order.
        self.assertEqual([e["seq"] for e in boosts], list(range(base + 7, base + 23)))
        self.assertEqual([e["seq"] for e in resets], [base + 1, base + 2])
        self.assertEqual(self.poll()["events"], [])

    def test_event_frame_rejections_do_not_pollute_state(self):
        before = copy.deepcopy(self.s.snapshot_locked())
        base_seq = self.s.event_seq
        cases = []

        def add(frame):
            cases.append(frame)

        for frame in (None, [], "x", 5, {}):
            add(frame)
        d = self.ev(row="fan", slot="main", type="change", value=45)
        for key in ("proto", "op", "hubInstanceId", "provider", "slot", "type", "layoutRev", "leaseEpoch", "row"):
            m = dict(d); m.pop(key); add(m)
        for proto in (1, 0, True, "2", None):
            add(self.ev(row="fan", slot="main", type="change", value=45, proto=proto))
        add(self.ev(row="fan", slot="main", type="commit", value=45, op="hello"))
        add(self.ev(row="fan", slot="main", type="commit", value=45, hid="0" * 32))
        add(self.ev(row="fan", slot="main", type="commit", value=45, hid=123))
        add(self.ev(row="fan", slot="main", type="change", value=45, provider="local.ghost"))
        add(self.ev(row="fan", slot="main", type="change", value=45, provider=5))
        m = self.ev(row="fan", slot="main", type="change", value=45); m["tile"] = "power"; add(m)
        m = self.ev(slot="click", type="click"); add(m)  # neither row nor tile
        for key, val in (("style", "x"), ("item", "main"), ("host", "y")):
            m = self.ev(row="fan", slot="main", type="change", value=45); m[key] = val; add(m)
        m = self.ev(row="fan", slot="main", type="change", value=45); m["slot"] = 5; add(m)
        m = self.ev(row="fan", slot="main", type="change", value=45); m["type"] = None; add(m)
        m = self.ev(row="fan", slot="main", type="change", value=45); m["row"] = 5; add(m)
        m = self.ev(row="fan", slot="main", type="change", value=45); m["row"] = ""; add(m)
        for bad_int in (True, "1", None, 1.0):
            add(self.ev(row="fan", slot="main", type="change", value=45, lr=bad_int))
            add(self.ev(row="fan", slot="main", type="change", value=45, ep=bad_int))
        add(self.ev(row="fan", slot="main", type="change", value=45, lr=2))
        add(self.ev(row="fan", slot="main", type="change", value=45, lr=0))
        add(self.ev(row="fan", slot="main", type="change", value=45, ep=2))
        add(self.ev(row="fan", slot="main", type="change", value=45, ep=0))
        # No-value events must not carry value at all.
        for val in (0, None, False, True, 1, ""):
            add(self.ev(row="ctl", slot="boost", type="click", value=val))
            add(self.ev(tile="sync", slot="click", type="click", value=val))
            add(self.ev(tile="mode", slot="more", type="more", value=val))
        # Slider events require a finite in-range number.
        for typ in ("change", "commit"):
            add(self.ev(row="fan", slot="main", type=typ))
            for val in ("45", True, None, [], {}, float("nan"), float("inf"), float("-inf"), 10 ** 12, -10 ** 12):
                add(self.ev(row="fan", slot="main", type=typ, value=val))
        # Kernel/type mismatches.
        for typ in ("click", "more", "tap", "slider"):
            add(self.ev(row="fan", slot="main", type=typ))
        for typ in ("change", "commit", "more", "tap"):
            if typ in ("change", "commit"):
                add(self.ev(row="ctl", slot="boost", type=typ, value=45))
            else:
                add(self.ev(row="ctl", slot="boost", type=typ))
        for typ in ("click", "change", "commit", "more"):
            if typ in ("change", "commit"):
                add(self.ev(row="fan", slot="lead", type=typ, value=1))
                add(self.ev(row="readout", slot="status", type=typ, value=1))
            else:
                add(self.ev(row="fan", slot="lead", type=typ))
                add(self.ev(row="readout", slot="status", type=typ))
        add(self.ev(row="ghost", slot="main", type="change", value=45))
        add(self.ev(row="fan", slot="boost", type="click"))
        add(self.ev(row="power", slot="click", type="click"))
        add(self.ev(tile="ghost", slot="click", type="click"))
        add(self.ev(tile="sync", slot="more", type="more"))
        add(self.ev(tile="sync", slot="click", type="more"))
        add(self.ev(tile="power", slot="more", type="more"))
        add(self.ev(tile="power", slot="click", type="more"))
        add(self.ev(tile="mode", slot="click", type="more"))
        add(self.ev(tile="mode", slot="more", type="click"))
        add(self.ev(tile="mode", slot="other", type="click"))
        add(self.ev(tile="mode", slot="click", type="change", value=1))
        add(self.ev(tile="mode", slot="click", type="tap"))

        local_facing = 0
        for i, frame in enumerate(cases):
            self.assertFalse(self.s.on_hook_event(frame), msg=f"case {i}: {frame!r}")
            if isinstance(frame, dict) and frame.get("provider") == "local.demo":
                local_facing += 1
        self.assertEqual(self.s.total_rejected_events, len(cases))
        self.assertEqual(self.p.rejected_events, local_facing)
        self.assertEqual(self.s.event_seq, base_seq)
        self.assertEqual(self.pending()["pendingEvents"], 0)
        self.assertEqual(self.s.snapshot_locked(), before)
        self.assertEqual(self.p.event_epoch, 1)
        # The very next valid frame is still admitted with the next seq.
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="commit", value=70)))
        out = self.poll()
        self.assertEqual([(e["seq"], e["type"], e["value"]) for e in out["events"]], [(base_seq + 1, "commit", 70)])

    def test_toggle_active_is_authoritative_and_offline_cancels_pending(self):
        snap = self.s.snapshot_locked()
        self.assertEqual(self._tile(snap, "power")["active"], False)
        self.assertEqual(self._tile(snap, "mode")["active"], False)
        # Physical clicks on toggles are intent only: they never optimistically flip active.
        self.assertTrue(self.s.on_hook_event(self.ev(tile="power", slot="click", type="click")))
        self.assertTrue(self.s.on_hook_event(self.ev(tile="power", slot="click", type="click")))
        self.assertTrue(self.s.on_hook_event(self.ev(tile="mode", slot="click", type="click")))
        self.assertEqual(self._tile(self.s.snapshot_locked(), "power")["active"], False)
        # Only a state patch changes the authoritative active value.
        r = self.s.apply_state("local.demo", "procA", 1, {"layoutRev": 1, "stateRev": 1, "tiles": {"power": {"active": True}}})
        self.assertEqual(r["changed"], ["tiles.power.active"])
        self.assertEqual(self._tile(self.s.snapshot_locked(), "power")["active"], True)
        self.assertEqual(self._tile(self.s.snapshot_locked(), "mode")["active"], False)
        out = self.poll()
        self.assertEqual([(e.get("tile"), e["type"]) for e in out["events"]],
                         [("power", "click"), ("power", "click"), ("mode", "click")])
        self.assertFalse(self.s.on_hook_event(self.ev(tile="sync", slot="click", type="change", value=1)))
        # Pending events are cancelled when the lease expires and the provider goes offline.
        self.assertTrue(self.s.on_hook_event(self.ev(tile="power", slot="click", type="click")))
        self.assertTrue(self.s.on_hook_event(self.ev(tile="mode", slot="more", type="more")))
        self.assertTrue(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=55)))
        self.assertEqual(self.pending()["pendingEvents"], 3)
        base_event_seq = self.s.event_seq
        self.p.last_heartbeat = time.monotonic() - (self.s.ttl + 1.0)
        self.assertTrue(self.s.sweep())
        snap = self.s.snapshot_locked()
        self.assertEqual((snap["rows"][0]["online"], snap["tiles"][0]["online"]), (False, False))
        self.assertEqual(self.pending()["pendingEvents"], 0)
        self.assertEqual(self.s.event_seq, base_event_seq)
        self.assertEqual(self.s.poll_events("local.demo", "procA", 1, 0)["events"], [])
        self.assertTrue(self._tile(self.s.snapshot_locked(), "power")["active"])  # authoritative state survives offline
        self.assertFalse(self.s.sweep())
        # Offline providers reject events; the queue is not replayed after the same lease heartbeats back.
        before_rej = self.s.total_rejected_events
        self.assertFalse(self.s.on_hook_event(self.ev(tile="power", slot="click", type="click")))
        self.assertFalse(self.s.on_hook_event(self.ev(row="fan", slot="main", type="change", value=55)))
        self.assertEqual(self.s.total_rejected_events, before_rej + 2)
        hb = self.s.heartbeat("local.demo", "procA", 1)
        self.assertEqual((hb["ok"], hb["online"], hb["leaseEpoch"]), (True, True, 1))
        snap = self.s.snapshot_locked()
        self.assertEqual((snap["rows"][0]["online"], snap["tiles"][0]["online"]), (True, True))
        self.assertEqual(self.s.poll_events("local.demo", "procA", 1, 0)["events"], [])
        self.assertTrue(self.s.on_hook_event(self.ev(tile="mode", slot="more", type="more")))
        out = self.poll()
        self.assertEqual([(e.get("tile"), e["type"]) for e in out["events"]], [("mode", "more")])
        self.assertEqual(self.p.total_dropped, 0)

    @staticmethod
    def _tile(snap, tid):
        return [t for t in snap["tiles"] if t["id"] == tid][0]


class GlobalPendingQuotaTests(unittest.TestCase):
    def test_global_discrete_pending_256_eviction_policy(self):
        cat = load_catalog_bytes(fx.catalog_bytes())
        s = HubState("f" * 32, ttl=30.0, catalog=cat)
        rows = [fx.flex_row(f"r{i}", [fx.button("a"), fx.button("b")]) for i in range(1, 17)]
        st, res = s.publish("local.many", "procA", None, fx.manifest(rows))
        self.assertEqual(st, 201)
        p = s.providers["local.many"]
        self.assertEqual(len(p.discrete), 0)

        def send(row, slot):
            return s.on_hook_event({
                "proto": 2, "op": "event", "hubInstanceId": s.hub_instance_id, "provider": "local.many",
                "row": row, "slot": slot, "type": "click", "layoutRev": 1, "leaseEpoch": 1,
            })

        def pending_count():
            return sum(len(q) for q in p.discrete.values())

        # 14 slots full (16 each) = 224; r8.a full = 240; r8.b eight = 248; r9.a eight = 256.
        for i in range(1, 8):
            for _ in range(16):
                for slot in ("a", "b"):
                    self.assertTrue(send(f"r{i}", slot))
        for _ in range(16):
            self.assertTrue(send("r8", "a"))
        for _ in range(8):
            self.assertTrue(send("r8", "b"))
        for _ in range(8):
            self.assertTrue(send("r9", "a"))
        self.assertEqual((s.event_seq, pending_count(), p.total_dropped), (256, 256, 0))
        r8b_seq = [e["seq"] for e in p.discrete[("row", "r8", "b")]]
        r1b_seq = [e["seq"] for e in p.discrete[("row", "r1", "b")]]
        r9a_before = [e["seq"] for e in p.discrete[("row", "r9", "a")]]
        r1a_before = [e["seq"] for e in p.discrete[("row", "r1", "a")]]
        self.assertEqual(len(r1a_before), 16)
        # Sends alternate a,b per row, so r1.a got the odd sequence numbers.
        self.assertEqual(r1a_before, list(range(1, 33, 2)))
        self.assertEqual([e["seq"] for e in p.discrete[("row", "r1", "b")]], list(range(2, 33, 2)))
        self.assertEqual(r9a_before, list(range(249, 257)))

        # Global full + this slot not full + queue non-empty: drop THIS slot's own oldest, append new.
        self.assertTrue(send("r9", "a"))
        self.assertEqual((s.event_seq, pending_count(), p.total_dropped), (257, 256, 1))
        self.assertEqual([e["seq"] for e in p.discrete[("row", "r9", "a")]], list(range(250, 257)) + [257])
        # Global full + this slot empty: the incoming event itself is dropped; no cross-slot eviction.
        self.assertFalse(send("r10", "a"))
        self.assertEqual((s.event_seq, pending_count(), p.total_dropped), (257, 256, 2))
        self.assertEqual(len(p.discrete.get(("row", "r10", "a"), ())), 0)
        # Global full + this slot already at depth 16: drop its oldest and append; other slots untouched.
        self.assertTrue(send("r1", "a"))
        self.assertEqual((s.event_seq, pending_count(), p.total_dropped), (258, 256, 3))
        self.assertEqual([e["seq"] for e in p.discrete[("row", "r1", "a")]], list(range(3, 33, 2)) + [258])
        self.assertEqual([e["seq"] for e in p.discrete[("row", "r8", "b")]], r8b_seq)
        self.assertEqual([e["seq"] for e in p.discrete[("row", "r1", "b")]], r1b_seq)
        self.assertEqual(p.rejected_events, 0)
        self.assertEqual(s.total_rejected_events, 0)

        out = s.poll_events("local.many", "procA", 1, 0)
        events = out["events"]
        self.assertEqual(len(events), MAX_DISCRETE_PENDING)
        self.assertEqual([e["seq"] for e in events], sorted(e["seq"] for e in events))
        self.assertEqual(out["dropped"], 3)
        self.assertEqual(out["cursor"], 258)
        counts = {}
        for e in events:
            key = (e["row"], e["slot"])
            counts[key] = counts.get(key, 0) + 1
        for i in range(1, 8):
            self.assertEqual(counts[(f"r{i}", "a")], 16)
            self.assertEqual(counts[(f"r{i}", "b")], 16)
        self.assertEqual(counts[("r8", "a")], 16)
        self.assertEqual(counts[("r8", "b")], 8)
        self.assertEqual(counts[("r9", "a")], 8)
        self.assertNotIn(("r10", "a"), counts)
        self.assertEqual(pending_count(), 0)
        self.assertEqual(sum(counts.values()), MAX_DISCRETE_PENDING)
        self.assertEqual(p.total_dropped, 3)
        self.assertEqual(s.poll_events("local.many", "procA", 1, 0)["events"], [])


def _ev_for(state, pid, instance, epoch, layout_rev, **fields):
    d = {"proto": 2, "op": "event", "hubInstanceId": state.hub_instance_id, "provider": pid,
         "layoutRev": layout_rev, "leaseEpoch": epoch}
    d.update(fields)
    return d


class LeaseTests(unittest.TestCase):
    def setUp(self):
        self.cat = load_catalog_bytes(fx.catalog_bytes())
        self.s = HubState("e" * 32, ttl=30.0, catalog=self.cat)
        self.pid = "local.fan"
        self.body = fx.manifest([fx.fixed_row("fan", [
            fx.icon(), fx.slider(value=40), fx.detail("40%")])],
            [fx.tile("power", "toggle", active=False)], title="Fan", order=2)

    def test_fencing_noop_layout_bump_takeover_and_retire_idempotence(self):
        s = self.s
        st, r = s.publish(self.pid, "procA", None, self.body)
        self.assertEqual((st, r["leaseEpoch"], r["layoutRevision"], r["stateRev"]), (201, 1, 1, 0))
        p = s.providers[self.pid]
        self.assertEqual((p.event_epoch, p.online), (1, True))
        # Another instance cannot claim while the lease is fresh.
        for epoch in (None, 0):
            with self.assertRaises(ApiError) as cm:
                s.publish(self.pid, "procB", epoch, self.body)
            self.assertEqual((cm.exception.status, cm.exception.code), (409, "already_claimed"))
            self.assertGreater(cm.exception.extra["retryAfterMs"], 0)
            self.assertLessEqual(cm.exception.extra["retryAfterMs"], 30000)
        # A non-zero epoch from a different instance is treated as a stale fencing token.
        with self.assertRaises(ApiError) as cm:
            s.publish(self.pid, "procB", 1, self.body)
        self.assertEqual((cm.exception.status, cm.exception.code, cm.exception.extra.get("leaseEpoch")),
                         (409, "superseded", 1))
        self.assertEqual(s.snapshot_seq, 1)
        # Same instance must present the current epoch.
        for bad_epoch in (None, 0, 2):
            with self.assertRaises(ApiError) as cm:
                s.publish(self.pid, "procA", bad_epoch, self.body)
            self.assertEqual((cm.exception.status, cm.exception.code), (409, "superseded"))
        # Identical manifest + current epoch = noop.
        st2, r2 = s.publish(self.pid, "procA", 1, self.body)
        self.assertEqual((st2, r2["noop"], r2["layoutRevision"], r2["stateRev"], s.snapshot_seq), (200, True, 1, 0, 1))
        # Patch + pending event.
        s.apply_state(self.pid, "procA", 1, {"layoutRev": 1, "stateRev": 1, "rows": {"fan": {"main": {"value": 65}}}})
        self.assertTrue(s.on_hook_event(_ev_for(s, self.pid, "procA", 1, 1, row="fan", slot="main", type="change", value=50)))
        self.assertEqual(s.debug_snapshot()["providers"][0]["pendingEvents"], 1)
        # Same instance, changed manifest: layoutRev bumps, state resets, event epoch bumps, pending cleared.
        changed = fx.manifest([fx.fixed_row("fan", [fx.icon(), fx.slider(value=45), fx.detail("45%")])],
                              [fx.tile("power", "toggle", active=False)], title="Fan", order=2)
        st3, r3 = s.publish(self.pid, "procA", 1, changed)
        self.assertEqual((st3, r3.get("noop"), r3["layoutRevision"], r3["stateRev"], r3["leaseEpoch"]), (200, None, 2, 0, 1))
        self.assertEqual(s.snapshot_seq, 3)
        p = s.providers[self.pid]
        self.assertEqual((p.event_epoch, p.online), (2, True))
        self.assertEqual(p.rows["fan"]["items"][1]["state"], {"value": 45, "enabled": True})
        dbg = s.debug_snapshot()["providers"][0]
        self.assertEqual((dbg["pendingEvents"], dbg["pendingSlider"]), (0, 0))
        self.assertFalse(s.on_hook_event(_ev_for(s, self.pid, "procA", 1, 1, row="fan", slot="main", type="commit", value=60)))
        self.assertTrue(s.on_hook_event(_ev_for(s, self.pid, "procA", 1, 2, row="fan", slot="main", type="commit", value=60)))
        self.assertEqual(s.poll_events(self.pid, "procA", 1, 0)["events"][0]["value"], 60)
        # Still online -> still cannot be claimed by another instance.
        with self.assertRaises(ApiError) as cm:
            s.publish(self.pid, "procB", None, changed)
        self.assertEqual(cm.exception.code, "already_claimed")

        # Expire the lease without calling sweep: an expired lease may be taken over atomically.
        p.last_heartbeat = time.monotonic() - (s.ttl + 1.0)
        self.assertTrue(s.on_hook_event(_ev_for(s, self.pid, "procA", 1, 2, row="fan", slot="main", type="change", value=70)))
        self.assertEqual(p.slider_pending[("fan", "main")]["value"], 70)
        takeover = fx.manifest([fx.fixed_row("fan", [fx.icon(), fx.slider(value=80), fx.detail("80%")])],
                               [fx.tile("power", "toggle", active=True)], title="Fan B", order=3)
        st4, r4 = s.publish(self.pid, "procB", None, takeover)
        self.assertEqual((st4, r4["leaseEpoch"], r4["layoutRevision"], r4["stateRev"]), (201, 2, 3, 0))
        p = s.providers[self.pid]
        self.assertEqual((p.instance, p.title, p.order, p.online, p.event_epoch), ("procB", "Fan B", 3, True, 3))
        self.assertEqual(p.slider_pending, {})
        self.assertEqual(p.last_state_sig, None)
        snap = s.snapshot_locked()
        self.assertEqual(snap["rows"][0]["items"][1]["state"]["value"], 80)
        self.assertEqual(snap["rows"][0]["leaseEpoch"], 2)
        self.assertEqual(snap["tiles"][0]["active"], True)
        self.assertEqual(snap["tiles"][0]["leaseEpoch"], 2)
        self.assertEqual(snap["tiles"][0]["providerTitle"], "Fan B")
        seq_after_takeover = s.snapshot_seq
        # Old instance/epoch is fenced everywhere and never mutates or retires the new provider.
        calls = [
            lambda: s.heartbeat(self.pid, "procA", 1),
            lambda: s.heartbeat(self.pid, "procB", 1),
            lambda: s.apply_state(self.pid, "procA", 1, {"layoutRev": 2, "stateRev": 1, "rows": {"fan": {"main": {"value": 50}}}}),
            lambda: s.apply_state(self.pid, "procB", 1, {"layoutRev": 3, "stateRev": 1, "rows": {"fan": {"main": {"value": 50}}}}),
            lambda: s.retire(self.pid, "procA", 1),
            lambda: s.retire(self.pid, "procA", 2),
            lambda: s.publish(self.pid, "procA", 1, self.body),
            lambda: s.poll_events(self.pid, "procA", 1, 0),
            lambda: s.poll_events(self.pid, "procB", 1, 0),
        ]
        for call in calls:
            with self.assertRaises(ApiError) as cm:
                call()
            self.assertEqual((cm.exception.status, cm.exception.code), (409, "superseded"))
            self.assertEqual(cm.exception.extra.get("leaseEpoch"), 2)
        self.assertIn(self.pid, s.providers)
        self.assertEqual(s.snapshot_seq, seq_after_takeover)
        self.assertEqual(s.snapshot_locked()["rows"][0]["items"][1]["state"]["value"], 80)
        # Events from the old epoch/layout are rejected; the new owner can report events.
        self.assertFalse(s.on_hook_event(_ev_for(s, self.pid, "procA", 1, 2, row="fan", slot="main", type="commit", value=55)))
        self.assertFalse(s.on_hook_event(_ev_for(s, self.pid, "procB", 2, 2, row="fan", slot="main", type="commit", value=55)))
        self.assertTrue(s.on_hook_event(_ev_for(s, self.pid, "procB", 2, 3, row="fan", slot="main", type="commit", value=85)))
        self.assertEqual(s.poll_events(self.pid, "procB", 2, 0)["events"][0]["value"], 85)
        # Heartbeat/same-epoch publish keep working for the new owner; retire is fenced and idempotent.
        self.assertEqual(s.heartbeat(self.pid, "procB", 2)["online"], True)
        stn, rn = s.publish(self.pid, "procB", 2, takeover)
        self.assertEqual((stn, rn.get("noop"), rn["layoutRevision"], rn["leaseEpoch"]), (200, True, 3, 2))
        ret = s.retire(self.pid, "procB", 2)
        self.assertEqual(ret, {"ok": True, "provider": self.pid, "retired": True})
        self.assertNotIn(self.pid, s.providers)
        self.assertEqual(s.snapshot_locked()["rows"], [])
        self.assertEqual(s.snapshot_locked()["tiles"], [])
        self.assertEqual(s.retire(self.pid, "procB", 2), {"ok": True, "provider": self.pid, "retired": True, "alreadyRetired": True})
        for call in (lambda: s.retire(self.pid, "procB", 1), lambda: s.heartbeat(self.pid, "procB", 2),
                     lambda: s.apply_state(self.pid, "procB", 2, {"layoutRev": 3, "stateRev": 1, "rows": {"fan": {"main": {"value": 50}}}})):
            with self.assertRaises(ApiError) as cm:
                call()
            self.assertEqual((cm.exception.status, cm.exception.code), (404, "provider_not_found"))
        # A fresh provider with the same id starts a new lease lineage; the old retire tombstone is cleared.
        st5, r5 = s.publish(self.pid, "procC", None, self.body)
        self.assertEqual((st5, r5["leaseEpoch"], r5["layoutRevision"], r5["stateRev"]), (201, 1, 1, 0))
        with self.assertRaises(ApiError) as cm:
            s.retire(self.pid, "procB", 2)
        self.assertEqual((cm.exception.status, cm.exception.code, cm.exception.extra.get("leaseEpoch")), (409, "superseded", 1))
        self.assertIn(self.pid, s.providers)

    def test_waiting_poll_is_superseded_by_takeover(self):
        s = self.s
        st, _ = s.publish(self.pid, "procA", None, self.body)
        self.assertEqual(st, 201)
        result = {}

        def poller():
            try:
                result["ok"] = s.poll_events(self.pid, "procA", 1, 2.0)
            except ApiError as e:
                result["err"] = e

        th = threading.Thread(target=poller)
        th.start()
        time.sleep(0.15)
        s.providers[self.pid].last_heartbeat = time.monotonic() - (s.ttl + 1.0)
        t0 = time.monotonic()
        st2, r2 = s.publish(self.pid, "procB", None, self.body)
        self.assertEqual((st2, r2["leaseEpoch"]), (201, 2))
        th.join(3.0)
        self.assertFalse(th.is_alive())
        self.assertLess(time.monotonic() - t0, 1.5)
        err = result.get("err")
        self.assertIsInstance(err, ApiError)
        self.assertEqual((err.status, err.code, err.extra.get("leaseEpoch")), (409, "superseded", 2))
        self.assertEqual(s.snapshot_locked()["rows"][0]["leaseEpoch"], 2)
        self.assertEqual(s.poll_events(self.pid, "procB", 2, 0)["events"], [])


class RateLimitTests(unittest.TestCase):
    def test_rate_limit_429_does_not_advance_state_and_heartbeat_is_not_limited(self):
        cat = load_catalog_bytes(fx.catalog_bytes())
        s = HubState("9" * 32, ttl=30.0, catalog=cat)
        st, _ = s.publish("local.rl", "procA", None, fx.manifest([fx.fixed_row("fan")]))
        self.assertEqual(st, 201)
        p = s.providers["local.rl"]
        applied = 0
        for i in range(1, 2000):
            try:
                s.apply_state("local.rl", "procA", 1, {"layoutRev": 1, "stateRev": i,
                                                       "rows": {"fan": {"main": {"value": 40 + (i % 5) * 5}}}})
                applied = i
            except ApiError as e:
                self.assertEqual((e.status, e.code), (429, "rate_limited"))
                self.assertGreaterEqual(e.extra["retryAfterMs"], 1)
                break
        else:
            self.fail("rate limiter did not reject after the burst capacity")
        self.assertGreaterEqual(applied, int(RATE_CAP))
        self.assertEqual(p.state_rev, applied)
        # A rejected request is not applied.
        p.rate_tokens = 0.0
        p.rate_time = time.monotonic()
        with self.assertRaises(ApiError) as cm:
            s.apply_state("local.rl", "procA", 1, {"layoutRev": 1, "stateRev": applied + 7,
                                                   "rows": {"fan": {"main": {"value": 90}}}})
        self.assertEqual((cm.exception.status, cm.exception.code), (429, "rate_limited"))
        self.assertEqual(p.state_rev, applied)
        self.assertNotEqual(p.rows["fan"]["items"][1]["state"]["value"], 90)
        # Republish by the same instance is also rate limited and does not bump the layout.
        with self.assertRaises(ApiError) as cm:
            s.publish("local.rl", "procA", 1, fx.manifest([fx.fixed_row("fan", [fx.slider(value=55)])]))
        self.assertEqual((cm.exception.status, cm.exception.code), (429, "rate_limited"))
        self.assertEqual(p.layout_revision, 1)
        self.assertEqual(p.state_rev, applied)
        # Heartbeat/retire are lease operations, not write-rate-limited.
        self.assertEqual(s.heartbeat("local.rl", "procA", 1)["ok"], True)
        # After tokens refill the next state rev applies normally.
        p.rate_time = time.monotonic() - 10.0
        r = s.apply_state("local.rl", "procA", 1, {"layoutRev": 1, "stateRev": applied + 7,
                                                    "rows": {"fan": {"main": {"value": 90}}}})
        self.assertEqual(r["stateRev"], applied + 7)
        self.assertEqual(p.rows["fan"]["items"][1]["state"]["value"], 90)
        self.assertEqual(s.retire("local.rl", "procA", 1)["retired"], True)


class QuotaTests(unittest.TestCase):
    def fresh(self, hub_id="7" * 32, cat=None):
        cat = cat or load_catalog_bytes(fx.catalog_bytes())
        return HubState(hub_id, ttl=60.0, catalog=cat)

    def test_rows_per_provider_and_total_rows(self):
        s = self.fresh()
        with self.assertRaises(ApiError) as cm:
            s.publish("p0", "procA", None, fx.manifest([fx.fixed_row(f"r{i}", [fx.slider()]) for i in range(17)]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "row_limit"))
        self.assertEqual(s.providers, {})
        self.assertEqual(s.snapshot_seq, 0)
        for pi in range(4):
            st, res = s.publish(f"p{pi}", "procA", None,
                                fx.manifest([fx.fixed_row(f"r{i}", [fx.slider()]) for i in range(16)]))
            self.assertEqual((st, len(res["acceptedRows"])), (201, 16))
        self.assertEqual(len(s.snapshot_locked()["rows"]), MAX_ROWS_TOTAL)
        before = copy.deepcopy(s.snapshot_locked())
        with self.assertRaises(ApiError) as cm:
            s.publish("p4", "procA", None, fx.manifest([fx.fixed_row("r0", [fx.slider()])]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "row_limit"))
        self.assertNotIn("p4", s.providers)
        self.assertEqual(s.snapshot_locked(), before)

    def test_primitives_total_and_per_row(self):
        s = self.fresh()
        with self.assertRaises(ApiError) as cm:
            s.publish("p0", "procA", None, fx.manifest([fx.flex_row("r0", [fx.icon(slot=f"s{i}") for i in range(5)])]))
        self.assertEqual(cm.exception.code, "item_limit")
        self.assertEqual(s.providers, {})

        def quad_row(i):
            return fx.flex_row(f"r{i}", [fx.icon(slot="i"), fx.slider(slot="s"), fx.button("b"),
                                         fx.detail("ok", slot="d")])

        for pi in range(2):
            st, res = s.publish(f"p{pi}", "procA", None, fx.manifest([quad_row(i) for i in range(16)]))
            self.assertEqual(st, 201)
        dbg = s.debug_snapshot()
        total_items = sum(len(it["items"]) for p in s.providers.values() for it in p.rows.values())
        self.assertEqual(total_items, MAX_PRIMITIVES_TOTAL)
        self.assertEqual(sum(d["sliderSlots"] for d in dbg["providers"]), 32)
        self.assertEqual(sum(d["discreteSlots"] for d in dbg["providers"]), 32)
        before = copy.deepcopy(s.snapshot_locked())
        seq_before = s.snapshot_seq
        with self.assertRaises(ApiError) as cm:
            s.publish("p2", "procA", None, fx.manifest([fx.fixed_row("r0", [fx.slider()])]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "primitive_limit"))
        self.assertNotIn("p2", s.providers)
        self.assertEqual(s.snapshot_locked(), before)
        self.assertEqual(s.snapshot_seq, seq_before)

    def test_tiles_per_provider_and_total(self):
        s = self.fresh()
        with self.assertRaises(ApiError) as cm:
            s.publish("p0", "procA", None, fx.manifest([], [fx.tile(f"t{i}", "action") for i in range(5)]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "tile_limit"))
        self.assertEqual(s.providers, {})
        for pi in range(4):
            st, res = s.publish(f"p{pi}", "procA", None, fx.manifest([], [fx.tile(f"t{i}", "action") for i in range(4)]))
            self.assertEqual((st, len(res["acceptedTiles"])), (201, 4))
        self.assertEqual(len(s.snapshot_locked()["tiles"]), MAX_TILES_TOTAL)
        self.assertEqual(s.snapshot_locked()["rows"], [])
        before = copy.deepcopy(s.snapshot_locked())
        with self.assertRaises(ApiError) as cm:
            s.publish("p4", "procA", None, fx.manifest([], [fx.tile("t0", "action")]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "tile_limit"))
        self.assertNotIn("p4", s.providers)
        self.assertEqual(s.snapshot_locked(), before)

    def test_provider_limit(self):
        s = self.fresh()
        for pi in range(32):
            st, _ = s.publish(f"p{pi}", "procA", None, fx.manifest([]))
            self.assertEqual(st, 201)
        self.assertEqual(len(s.providers), 32)
        seq_before = s.snapshot_seq
        with self.assertRaises(ApiError) as cm:
            s.publish("p32", "procA", None, fx.manifest([]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "provider_limit"))
        self.assertEqual(len(s.providers), 32)
        self.assertEqual(s.snapshot_seq, seq_before)

    def test_slider_slot_total_quota_with_quad_slider_catalog(self):
        d = fx.base_catalog()
        d["templates"]["quad-slider"] = {
            "kind": "fixed",
            "row": [{"slot": f"s{i}", "primitive": "slider.main", "required": True} for i in range(1, 5)],
        }
        cat = load_catalog_bytes(fx.catalog_bytes(d))

        def quad_row(rid):
            return fx.fixed_row(rid, [fx.slider(0, 10, 1, 5, label=f"L{i}", unit="", slot=f"s{i}") for i in range(1, 5)],
                                template="quad-slider")

        s = self.fresh("6" * 32, cat)
        for pi in range(2):
            st, res = s.publish(f"p{pi}", "procA", None, fx.manifest([quad_row(f"r{i}") for i in range(16)]))
            self.assertEqual((st, len(res["acceptedRows"])), (201, 16))
        dbg = s.debug_snapshot()
        self.assertEqual(sum(p["sliderSlots"] for p in dbg["providers"]), 128)
        before = copy.deepcopy(s.snapshot_locked())
        with self.assertRaises(ApiError) as cm:
            s.publish("p2", "procA", None, fx.manifest([quad_row("r0")]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "slider_slot_limit"))
        self.assertNotIn("p2", s.providers)
        self.assertEqual(s.snapshot_locked(), before)

    def test_discrete_slot_total_quota_and_atomic_republish(self):
        def two_button_row(rid):
            return fx.flex_row(rid, [fx.button("a"), fx.button("b")])

        s = self.fresh("5" * 32)
        base_rows = [two_button_row(f"r{i}") for i in range(16)]
        for pi in range(4):
            st, _ = s.publish(f"p{pi}", "procA", None, fx.manifest(copy.deepcopy(base_rows)))
            self.assertEqual(st, 201)
        dbg = s.debug_snapshot()
        self.assertEqual([p["discreteSlots"] for p in dbg["providers"]], [32, 32, 32, 32])
        self.assertEqual(sum(p["sliderSlots"] for p in dbg["providers"]), 0)
        before = copy.deepcopy(s.snapshot_locked())
        seq_before = s.snapshot_seq
        # Adding one action tile to p0 would need 129 discrete slots in total -> whole republish rejected.
        with self.assertRaises(ApiError) as cm:
            s.publish("p0", "procA", 1, fx.manifest(copy.deepcopy(base_rows), [fx.tile("sync", "action")]))
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "discrete_slot_limit"))
        p0 = s.providers["p0"]
        self.assertEqual((p0.layout_revision, p0.state_rev, list(p0.tiles.keys())), (1, 0, []))
        self.assertEqual(s.snapshot_locked(), before)
        self.assertEqual(s.snapshot_seq, seq_before)
        # Swapping a button row for a toggle tile keeps the same total and is accepted.
        swapped = [fx.flex_row(f"r{i}", [fx.button("a")]) for i in range(16)]
        # 3 other providers * 32 = 96, p0 has 16 buttons + 4 toggle-splits (8 slots) = 24 -> total 120 <= 128.
        st, r = s.publish("p0", "procA", 1, fx.manifest(swapped, [fx.tile(f"split{i}", "toggle-split") for i in range(4)]))
        self.assertEqual((st, r["layoutRevision"], r["layoutRevision"]), (200, 2, 2))
        self.assertEqual(s.debug_snapshot()["providers"][0]["discreteSlots"], 24)


class LiveBase(unittest.TestCase):
    lease_ttl = 1.0
    log_to_file = False

    def make_catalog_raw(self):
        return fx.catalog_bytes(self.make_catalog_doc())

    def make_catalog_doc(self):
        return fx.base_catalog()

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="wcb2-live-")
        self.state_dir = os.path.join(self.tmp, "state")
        self.catdir = os.path.join(self.tmp, "catalog")
        self.catpath, self.cathash = fx.write_catalog(self.catdir, raw=self.make_catalog_raw())
        self.hub = Hub(self.state_dir, catalog_file=self.catpath, lease_ttl=self.lease_ttl,
                       no_bridge=False, log_to_file=self.log_to_file)
        self.hub.start()

    def tearDown(self):
        try:
            if getattr(self, "hub", None) is not None:
                self.hub.stop()
        finally:
            shutil.rmtree(getattr(self, "tmp", ""), ignore_errors=True)

    def request(self, method, path, body=None, token=True, headers=None, raw_body=None,
                content_type="application/json"):
        conn = http.client.HTTPConnection("127.0.0.1", self.hub.port, timeout=6)
        h = dict(headers or {})
        if token is True:
            h["Authorization"] = "Bearer " + self.hub.http_token
        elif isinstance(token, str):
            h["Authorization"] = "Bearer " + token
        data = None
        if raw_body is not None:
            data = raw_body
        elif body is not None:
            data = json.dumps(body).encode("utf-8")
        if data is not None:
            h.setdefault("Content-Type", content_type)
            h["Content-Length"] = str(len(data))
        try:
            conn.request(method, path, body=data, headers=h)
            resp = conn.getresponse()
            raw = resp.read()
            status = resp.status
            hdrs = {k.lower(): v for k, v in resp.getheaders()}
        finally:
            conn.close()
        parsed = None
        if raw:
            try:
                parsed = json.loads(raw.decode("utf-8"))
            except Exception:
                parsed = None
        return status, hdrs, parsed, raw

    def prow(self, instance="procA", epoch=None):
        h = {"X-WCB-Instance": instance}
        if epoch is not None:
            h["X-WCB-Epoch"] = str(epoch)
        return h


class HTTPTests(LiveBase):
    def test_health_discovery_auth_and_catalog_identity(self):
        hub = self.hub
        hub_json_raw = open(os.path.join(self.state_dir, "hub.json"), "rb").read()
        br_json_raw = open(os.path.join(self.state_dir, "bridge.json"), "rb").read()
        hub_json = json.loads(hub_json_raw)
        br = json.loads(br_json_raw)
        self.assertEqual(hub_json["api"], 2)
        self.assertEqual(hub_json["proto"], 2)
        self.assertEqual(hub_json["url"], f"http://127.0.0.1:{hub.port}")
        self.assertEqual((hub_json["port"], hub_json["pid"], hub_json["leaseTtlSec"]), (hub.port, os.getpid(), 1.0))
        self.assertEqual(hub_json["token"], hub.http_token)
        self.assertEqual(hub_json["hubInstanceId"], hub.hub_instance_id)
        self.assertEqual((hub_json["schemaVersion"], hub_json["catalogVersion"], hub_json["catalogHash"]),
                         (2, "2026.12.26.2", self.cathash))
        self.assertIs(hub_json["catalogAvailable"], True)
        self.assertNotIn("bridgeToken", hub_json)
        self.assertNotIn(hub.bridge_token, hub_json_raw.decode())
        self.assertEqual((br["proto"], br["api"], br["host"]), (2, 2, "127.0.0.1"))
        self.assertEqual((br["port"], br["bridgeToken"], br["hubInstanceId"]), (hub.bridge.port, hub.bridge_token, hub.hub_instance_id))
        self.assertEqual((br["schemaVersion"], br["catalogVersion"], br["catalogHash"]), (2, "2026.12.26.2", self.cathash))
        self.assertNotIn(hub.http_token, br_json_raw.decode())
        self.assertNotEqual(hub.http_token, hub.bridge_token)

        status, hdrs, health, raw = self.request("GET", "/v2/health", token=False)
        self.assertEqual(status, 200)
        self.assertEqual(set(health), {"ok", "name", "api", "catalogAvailable", "schemaVersion",
                                       "catalogVersion", "catalogHash"})
        self.assertEqual((health["ok"], health["name"], health["api"], health["catalogAvailable"]), (True, "wincontrolbar-deck", 2, True))
        self.assertEqual((health["schemaVersion"], health["catalogVersion"], health["catalogHash"]), (2, "2026.12.26.2", self.cathash))
        self.assertEqual(hdrs.get("cache-control"), "no-store")
        self.assertNotIn(hub.http_token, raw.decode())
        self.assertNotIn(hub.bridge_token, raw.decode())
        self.assertNotIn(hub.hub_instance_id, raw.decode())
        # Health is GET-only and unauthenticated.
        status, hdrs, err, _ = self.request("POST", "/v2/health", body={}, token=False)
        self.assertEqual((status, err["error"]["code"], hdrs.get("allow")), (405, "method_not_allowed", "GET"))

        # Everything else requires the bearer token.
        for path in ("/v2/catalog", "/v2/snapshot", "/v2/providers/local.x/events?wait=0", "/v2/nope"):
            status, _, err, _ = self.request("GET", path, token=False)
            self.assertEqual((status, err["error"]["code"]), (401, "unauthorized"), msg=path)
            status, _, err, _ = self.request("GET", path, token="0" * 64)
            self.assertEqual((status, err["error"]["code"]), (401, "unauthorized"), msg=path)
        status, _, err, _ = self.request("POST", "/v2/providers/local.x/publish", body={}, token=False, headers=self.prow("local.x"))
        self.assertEqual((status, err["error"]["code"]), (401, "unauthorized"))

        status, _, cat, raw = self.request("GET", "/v2/catalog", token=True)
        self.assertEqual(status, 200)
        self.assertEqual(cat, hub.state.catalog.document())
        self.assertEqual(cat["catalogHash"], self.cathash)
        self.assertEqual(cat["schemaVersion"], 2)
        self.assertNotIn(hub.http_token, raw.decode())
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual(status, 200)
        self.assertEqual((snap["catalogAvailable"], snap["snapshot"]["proto"], snap["snapshot"]["schemaVersion"]), (True, 2, 2))
        self.assertEqual((snap["snapshot"]["rows"], snap["snapshot"]["tiles"], snap["providers"]), ([], [], []))
        self.assertIs(snap["hookConnected"], False)
        self.assertEqual((snap["snapshotSeq"], snap["eventSeq"], snap["totalRejectedEvents"]), (0, 0, 0))
        self.assertEqual(snap["snapshot"]["catalogHash"], self.cathash)

    def test_catalog_is_strictly_read_only_over_http(self):
        path = self.catpath
        original = open(path, "rb").read()
        original_stat = os.stat(path)
        doc = self.hub.state.catalog.document()
        for method in ("POST", "PUT", "PATCH", "DELETE", "OPTIONS"):
            for token in (False, True):
                status, hdrs, err, raw = self.request(method, "/v2/catalog",
                                                      body={"schemaVersion": 2} if method in ("POST", "PUT", "PATCH") else None,
                                                      token=token)
                self.assertEqual(status, 405, msg=f"{method} token={token}")
                self.assertEqual(hdrs.get("allow"), "GET")
                self.assertEqual(hdrs.get("content-type"), "application/json; charset=utf-8")
                self.assertEqual(err["error"]["code"], "catalog_read_only")
        status, hdrs, _, raw = self.request("HEAD", "/v2/catalog", token=True)
        self.assertEqual((status, hdrs.get("allow")), (405, "GET"))
        # Trailing slash / alternate spellings are not catalog routes at all; writes are never 2xx.
        variants = [
            ("POST", "/v2/catalog/"), ("PUT", "/v2/catalog.json"), ("DELETE", "/v2/catalog/reload"),
            ("PATCH", "/v2/Catalog"), ("PUT", "/v2/%63atalog"), ("POST", "/v2//catalog"),
            ("PUT", "/v1/catalog"), ("DELETE", "/v2/providers/local.x/catalog"),
            ("POST", "/v2/providers/local.x/catalog/reload"), ("PUT", "/v2/catalog?x=1"),
            ("POST", "/v2/%2e%2e/catalog"), ("POST", "/v2/catalog%2f"),
        ]
        for method, p in variants:
            status, hdrs, err, raw = self.request(method, p, body={"catalogVersion": "evil"}, token=True)
            self.assertGreaterEqual(status, 400, msg=f"{method} {p} -> {status}")
            self.assertNotIn(status, range(200, 300))
            self.assertEqual(hdrs.get("content-type"), "application/json; charset=utf-8", msg=f"{method} {p}")
            self.assertIsInstance(err, dict)
            self.assertIn("error", err)
        for p in ("/v2/catalog/", "/v2/catalog.json", "/v2/catalog/reload", "/v2/Catalog", "/v2/%63atalog", "/v1/catalog"):
            status, _, err, _ = self.request("GET", p, token=True)
            self.assertEqual((status, err["error"]["code"]), (404, "not_found"), msg=p)
        # Query strings never turn a GET into a write; the view is identical.
        status, _, cat2, _ = self.request("GET", "/v2/catalog?reload=1", token=True)
        self.assertEqual((status, cat2), (200, doc))
        # A provider literally named "catalog" is a normal provider namespace, not the catalog file.
        status, _, res, _ = self.request("POST", "/v2/providers/catalog/publish", token=True,
                                         headers=self.prow("procA"), body=fx.manifest([fx.fixed_row("fan")]))
        self.assertEqual(status, 201)
        self.assertIn("catalog", self.hub.state.providers)
        status, _, cat3, _ = self.request("GET", "/v2/catalog", token=True)
        self.assertEqual((status, cat3), (200, doc))
        after = open(path, "rb").read()
        self.assertEqual(hashlib.sha256(after).hexdigest(), self.cathash)
        self.assertEqual(after, original)
        self.assertEqual(os.stat(path).st_size, original_stat.st_size)
        self.assertEqual(os.stat(path).st_mtime_ns, original_stat.st_mtime_ns)
        self.assertEqual(os.listdir(self.catdir), ["catalog.json"])
        # Unknown routes are JSON 404 with auth; with auth but wrong verb on provider routes -> JSON 405.
        status, _, err, _ = self.request("GET", "/v2/nope", token=True)
        self.assertEqual((status, err["error"]["code"]), (404, "not_found"))
        status, hdrs, err, _ = self.request("GET", "/v2/providers/local.x/publish", token=True)
        self.assertEqual((status, err["error"]["code"], hdrs.get("allow")), (405, "method_not_allowed", "POST"))
        status, hdrs, err, _ = self.request("DELETE", "/v2/snapshot", token=True)
        self.assertEqual((status, err["error"]["code"], hdrs.get("allow")), (405, "method_not_allowed", "GET"))

    def test_full_http_lifecycle(self):
        hub = self.hub
        base = "/v2/providers/local.http"
        body = fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="HTTP Demo", order=5)
        # Header/body validation.
        status, _, err, _ = self.request("POST", base + "/publish", token=True, body=body)
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_instance"))
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"),
                                         raw_body=json.dumps(body).encode(), content_type="text/plain")
        self.assertEqual((status, err["error"]["code"]), (415, "unsupported_media_type"))
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"),
                                         raw_body=b"{not-json", content_type="application/json")
        self.assertEqual((status, err["error"]["code"]), (400, "invalid_json"))
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"),
                                         raw_body=b"[1,2]", content_type="application/json")
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_manifest"))
        bad = copy.deepcopy(body); bad["styleProfile"] = {"accent": "red"}
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"), body=bad)
        self.assertEqual((status, err["error"]["code"]), (422, "unknown_field"))
        bad = copy.deepcopy(body); bad["rows"].append(fx.fixed_row("broken", [fx.icon()]))
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"), body=bad)
        self.assertEqual((status, err["error"]["code"]), (422, "missing_slot"))
        self.assertEqual(hub.state.providers, {})
        status, hdrs, res, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"), body=body)
        self.assertEqual(status, 201, msg=str(res))
        self.assertEqual((res["ok"], res["provider"], res["revision"], res["layoutRevision"], res["leaseEpoch"], res["stateRev"]),
                         (True, "local.http", 1, 1, 1, 0))
        self.assertEqual(res["leaseTtlSec"], 1.0)
        self.assertEqual(res["acceptedRows"], ["fan", "pump", "ctl", "readout"])
        self.assertEqual(res["acceptedTiles"], ["mode", "power", "sync"])
        self.assertNotIn("token", json.dumps(res))
        # Same epoch + same manifest is a noop; other instance is rejected while online.
        status, _, res_noop, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA", 1), body=body)
        self.assertEqual((status, res_noop.get("noop"), res_noop["layoutRevision"]), (200, True, 1))
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procB"), body=body)
        self.assertEqual((status, err["error"]["code"]), (409, "already_claimed"))
        self.assertGreater(err["error"]["retryAfterMs"], 0)
        status, _, err, _ = self.request("POST", base + "/publish", token=True, headers=self.prow("procA"), body=body)
        self.assertEqual((status, err["error"]["code"], err["error"].get("leaseEpoch")), (409, "superseded", 1))

        # Snapshot debug view.
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual(status, 200)
        self.assertIs(snap["hookConnected"], False)
        prov = snap["providers"][0]
        self.assertEqual((prov["id"], prov["online"], prov["instance"], prov["leaseEpoch"], prov["layoutRevision"],
                          prov["stateRev"], prov["eventEpoch"]), ("local.http", True, "procA", 1, 1, 0, 1))
        self.assertEqual((prov["pendingEvents"], prov["pendingSlider"], prov["pendingDiscrete"], prov["dropped"],
                          prov["rejectedEvents"], prov["sliderSlots"], prov["discreteSlots"]),
                         (0, 0, 0, 0, 0, 3, 7))
        self.assertEqual((prov["rows"], prov["tiles"]), (["fan", "pump", "ctl", "readout"], ["mode", "power", "sync"]))
        s = snap["snapshot"]
        self.assertEqual((s["seq"], s["hubInstanceId"], len(s["rows"]), len(s["tiles"])), (1, hub.hub_instance_id, 4, 3))
        self.assertEqual(s["rows"][0]["title"], "HTTP Demo")
        self.assertEqual(s["rows"][0]["items"][1]["state"], {"value": 40, "enabled": True})
        self.assertEqual([t["id"] for t in s["tiles"]], ["mode", "power", "sync"])

        # Heartbeat with JSON and with an empty body.
        hb_headers = self.prow("procA", 1)
        status, _, hb, _ = self.request("POST", base + "/heartbeat", token=True, headers=hb_headers, body={})
        self.assertEqual((status, hb["ok"], hb["online"], hb["leaseEpoch"], hb["leaseTtlSec"]), (200, True, True, 1, 1.0))
        self.assertIsInstance(hb["serverTime"], float)
        status, _, hb2, _ = self.request("POST", base + "/heartbeat", token=True, headers=hb_headers)
        self.assertEqual((status, hb2["ok"]), (200, True))
        # Events: empty, then validation and method checks.
        status, _, ev, _ = self.request("GET", base + "/events?wait=0", token=True, headers=hb_headers)
        self.assertEqual((status, ev["events"], ev["cursor"], ev["eventEpoch"], ev["dropped"]), (200, [], 0, 1, 0))
        status, _, err, _ = self.request("GET", base + "/events?wait=0", token=True)
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_instance"))
        status, _, err, _ = self.request("GET", base + "/events?wait=0", token=True, headers={"X-WCB-Instance": "procA", "X-WCB-Epoch": "abc"})
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_epoch"))
        status, _, err, _ = self.request("GET", base + "/events?wait=0", token=True, headers={"X-WCB-Instance": "procA", "X-WCB-Epoch": "-1"})
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_epoch"))
        status, _, err, _ = self.request("GET", base + "/events?wait=0", token=True, headers=self.prow("procA", 2))
        self.assertEqual((status, err["error"]["code"], err["error"].get("leaseEpoch")), (409, "superseded", 1))
        for bad_q, st, code in [("?wait=abc", 422, "invalid_wait"), ("?wait=-0.5", 422, "invalid_wait"),
                                ("?wait=nan", 422, "invalid_wait"), ("?foo=1", 400, "bad_request"),
                                ("?wait=1&wait=2", 400, "bad_request")]:
            status, _, err, _ = self.request("GET", base + "/events" + bad_q, token=True, headers=hb_headers)
            self.assertEqual((status, err["error"]["code"]), (st, code), msg=bad_q)
        status, hdrs, err, _ = self.request("POST", base + "/events", token=True, headers=hb_headers, body={})
        self.assertEqual((status, err["error"]["code"], hdrs.get("allow")), (405, "method_not_allowed", "GET"))

        # State patch over HTTP (camelCase frozen wire).
        state_headers = self.prow("procA", 1)
        r1_body = {"layoutRev": 1, "stateRev": 1, "rows": {"fan": {"main": {"value": 57.56}}, "ctl": {"boost": {"enabled": False}}},
                   "tiles": {"power": {"active": True}}}
        status, _, r1, _ = self.request("POST", base + "/state", token=True, headers=state_headers, body=r1_body)
        self.assertEqual(status, 200, msg=str(r1))
        self.assertEqual(r1, {"ok": True, "stateRev": 1, "layoutRev": 1, "changed": [
            "rows.fan.main.value", "rows.ctl.boost.enabled", "tiles.power.active"], "snapshotSeq": 2})
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual(snap["snapshot"]["rows"][0]["items"][1]["state"], {"value": 60, "enabled": True})
        self.assertEqual(snap["snapshot"]["rows"][0]["items"][1]["props"]["value"], 40)
        self.assertEqual([t for t in snap["snapshot"]["tiles"] if t["id"] == "power"][0]["active"], True)
        status, _, replay, _ = self.request("POST", base + "/state", token=True, headers=state_headers, body=r1_body)
        self.assertEqual((status, replay), (200, r1))
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual(snap["snapshot"]["seq"], 2)
        conflict = {"layoutRev": 1, "stateRev": 1, "tiles": {"power": {"active": False}}}
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers, body=conflict)
        self.assertEqual((status, err["error"]["code"]), (409, "revision_conflict"))
        self.assertEqual((err["error"]["currentStateRev"], err["error"]["currentLayoutRevision"]), (1, 1))
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                         body={"layoutRev": 99, "stateRev": 2, "tiles": {"power": {"active": False}}})
        self.assertEqual((status, err["error"]["code"], err["error"]["currentLayoutRevision"]), (409, "stale_layout", 1))
        status, _, r2, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                        body={"layoutRev": 1, "stateRev": 2, "tiles": {"mode": {"active": True}}})
        self.assertEqual((status, r2["stateRev"], r2["changed"], r2["snapshotSeq"]), (200, 2, ["tiles.mode.active"], 3))
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                         body={"layoutRev": 1, "stateRev": 1, "tiles": {"mode": {"active": False}}})
        self.assertEqual((status, err["error"]["code"], err["error"]["currentStateRev"]), (409, "stale_revision", 2))
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                         body={"layout_revision": 1, "revision": 3, "updates": {"fan": {"main": {"value": 70}}}})
        self.assertEqual((status, err["error"]["code"]), (422, "unknown_field"))
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                         body={"layoutRev": 1, "stateRev": 3, "rows": {"fan": {"main": {"glyph": "x"}}}})
        self.assertEqual((status, err["error"]["code"]), (422, "unknown_patch_field"))
        status, _, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                         body={"layoutRev": 1, "stateRev": 3, "rows": {"ghost": {"main": {"value": 1}}}})
        self.assertEqual((status, err["error"]["code"]), (404, "row_not_found"))
        # Rate limit surfaces as HTTP 429 + Retry-After and does not advance state.
        p = hub.state.providers["local.http"]
        p.rate_tokens = 0.0
        p.rate_time = time.monotonic()
        status, hdrs, err, _ = self.request("POST", base + "/state", token=True, headers=state_headers,
                                            body={"layoutRev": 1, "stateRev": 3, "tiles": {"power": {"active": False}}})
        self.assertEqual((status, err["error"]["code"], hdrs.get("retry-after")), (429, "rate_limited", "1"))
        self.assertGreaterEqual(err["error"]["retryAfterMs"], 1)
        self.assertEqual(p.state_rev, 2)
        self.assertEqual([t for t in hub.state.snapshot_locked()["tiles"] if t["id"] == "power"][0]["active"], True)
        p.rate_tokens = RATE_CAP

        # Hook events through the real state path, then poll over HTTP.
        def hev(**kw):
            return _ev_for(hub.state, "local.http", "procA", 1, 1, **kw)
        frames = [
            hev(row="fan", slot="main", type="commit", value=70),
            hev(row="ctl", slot="boost", type="click"),
            hev(tile="sync", slot="click", type="click"),
            hev(tile="mode", slot="more", type="more"),
            hev(tile="mode", slot="click", type="click"),
        ]
        for f in frames:
            self.assertTrue(hub.state.on_hook_event(f), msg=str(f))
        status, _, ev, _ = self.request("GET", base + "/events?wait=0", token=True, headers=hb_headers)
        self.assertEqual(status, 200)
        self.assertEqual([e["seq"] for e in ev["events"]], [1, 2, 3, 4, 5])
        self.assertEqual(ev["cursor"], 5)
        self.assertEqual((ev["eventEpoch"], ev["dropped"]), (1, 0))
        e0, e1, e2, e3, e4 = ev["events"]
        self.assertEqual(list(e0), ["seq", "provider", "row", "slot", "type", "value", "ts"])
        self.assertEqual((e0["provider"], e0["row"], e0["slot"], e0["type"], e0["value"]), ("local.http", "fan", "main", "commit", 70))
        self.assertEqual(list(e1), ["seq", "provider", "row", "slot", "type", "ts"])
        self.assertEqual((e1["row"], e1["slot"], e1["type"]), ("ctl", "boost", "click"))
        self.assertNotIn("value", e1)
        self.assertEqual((e2["tile"], e2["slot"], e2["type"]), ("sync", "click", "click"))
        self.assertEqual((e3["tile"], e3["slot"], e3["type"]), ("mode", "more", "more"))
        self.assertEqual((e4["tile"], e4["slot"], e4["type"]), ("mode", "click", "click"))
        for e in (e2, e3, e4):
            self.assertEqual(list(e), ["seq", "provider", "tile", "slot", "type", "ts"])
            self.assertNotIn("value", e)
            self.assertNotIn("row", e)
        status, _, ev2, _ = self.request("GET", base + "/events?wait=0", token=True, headers=hb_headers)
        self.assertEqual((ev2["events"], ev2["cursor"]), ([], 5))

        # Retire: fenced, idempotent for the same instance/epoch, removes rows and tiles from snapshots.
        status, _, err, _ = self.request("POST", base + "/retire", token=True, headers=self.prow("procA", 2), body={})
        self.assertEqual((status, err["error"]["code"], err["error"].get("leaseEpoch")), (409, "superseded", 1))
        self.assertIn("local.http", hub.state.providers)
        status, _, ret, _ = self.request("POST", base + "/retire", token=True, headers=hb_headers, body={})
        self.assertEqual((status, ret), (200, {"ok": True, "provider": "local.http", "retired": True}))
        status, _, ret2, _ = self.request("POST", base + "/retire", token=True, headers=hb_headers)
        self.assertEqual((status, ret2), (200, {"ok": True, "provider": "local.http", "retired": True, "alreadyRetired": True}))
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual((snap["providers"], snap["snapshot"]["rows"], snap["snapshot"]["tiles"]), ([], [], []))
        status, _, err, _ = self.request("POST", base + "/heartbeat", token=True, headers=hb_headers, body={})
        self.assertEqual((status, err["error"]["code"]), (404, "provider_not_found"))
        status, _, err, _ = self.request("GET", base + "/events?wait=0", token=True, headers=hb_headers)
        self.assertEqual((status, err["error"]["code"]), (404, "provider_not_found"))
        # Catalog file was never touched by any of this.
        self.assertEqual(hashlib.sha256(open(self.catpath, "rb").read()).hexdigest(), self.cathash)


class CatalogUnavailableTests(LiveBase):
    def make_catalog_raw(self):
        return b'{"schemaVersion":2,'

    def test_invalid_catalog_fails_closed_but_hub_stays_up(self):
        hub = self.hub
        self.assertFalse(hub.catalog_available)
        self.assertEqual(hub.catalog_error["code"], "catalog_invalid_json")
        status, _, health, raw = self.request("GET", "/v2/health", token=False)
        self.assertEqual(status, 200)
        self.assertEqual((health["ok"], health["api"], health["catalogAvailable"]), (True, 2, False))
        self.assertEqual((health["schemaVersion"], health["catalogVersion"], health["catalogHash"]), (None, None, None))
        self.assertEqual(health["catalogError"]["code"], "catalog_invalid_json")
        self.assertNotIn(hub.http_token, raw.decode())
        self.assertNotIn(hub.bridge_token, raw.decode())
        hub_json = json.load(open(os.path.join(self.state_dir, "hub.json")))
        self.assertIs(hub_json["catalogAvailable"], False)
        self.assertEqual((hub_json["schemaVersion"], hub_json["catalogVersion"], hub_json["catalogHash"]), (None, None, None))
        br = json.load(open(os.path.join(self.state_dir, "bridge.json")))
        self.assertEqual((br["proto"], br["schemaVersion"], br["catalogVersion"], br["catalogHash"]), (2, None, None, None))
        self.assertEqual(br["bridgeToken"], hub.bridge_token)
        # Catalog-dependent routes fail closed.
        status, _, err, _ = self.request("GET", "/v2/catalog", token=True)
        self.assertEqual((status, err["error"]["code"]), (503, "catalog_unavailable"))
        status, _, err, _ = self.request("POST", "/v2/providers/local.x/publish", token=True,
                                         headers=self.prow("procA"), body=fx.manifest([fx.fixed_row("fan")]))
        self.assertEqual((status, err["error"]["code"]), (503, "catalog_unavailable"))
        status, _, err, _ = self.request("POST", "/v2/providers/local.x/state", token=True,
                                         headers=self.prow("procA", 1),
                                         body={"layoutRev": 1, "stateRev": 1, "tiles": {"power": {"active": True}}})
        self.assertEqual((status, err["error"]["code"]), (503, "catalog_unavailable"))
        status, _, err, _ = self.request("POST", "/v2/providers/local.x/heartbeat", token=True,
                                         headers=self.prow("procA", 1), body={})
        self.assertEqual((status, err["error"]["code"]), (404, "provider_not_found"))
        status, _, snap, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertEqual(status, 200)
        self.assertIs(snap["catalogAvailable"], False)
        self.assertEqual((snap["snapshot"]["rows"], snap["snapshot"]["tiles"], snap["providers"]), ([], [], []))
        self.assertEqual((snap["snapshot"]["catalogVersion"], snap["snapshot"]["catalogHash"]), (None, None))
        self.assertEqual((snap["snapshot"]["proto"], snap["snapshot"]["schemaVersion"]), (2, 2))
        # proto2 bridge refuses new hellos with catalog_unavailable, without touching any (nonexistent) active link.
        sock = socket.create_connection(("127.0.0.1", br["port"]), timeout=3)
        try:
            hello = {"proto": 2, "op": "hello", "hubInstanceId": br["hubInstanceId"], "token": br["bridgeToken"],
                     "schemaVersion": 2, "catalogVersion": "2026.12.26.2", "catalogHash": "a" * 64, "contract": 2}
            sock.sendall(json.dumps(hello).encode() + b"\n")
            reader = _LineReader(sock)
            frame = reader.read_json(timeout=3)
            self.assertEqual(frame, {"proto": 2, "op": "reject", "code": "catalog_unavailable"})
            self.assertIsNone(reader.read_line(timeout=2))
            self.assertFalse(hub.bridge.hook_connected)
        finally:
            sock.close()
        # Repairing the file at runtime must not reload anything: restart is required.
        with open(self.catpath, "wb") as f:
            f.write(fx.catalog_bytes())
        status, _, health2, _ = self.request("GET", "/v2/health", token=False)
        self.assertEqual((health2["catalogAvailable"], health2["catalogError"]["code"]), (False, "catalog_invalid_json"))
        status, _, err, _ = self.request("POST", "/v2/providers/local.x/publish", token=True,
                                         headers=self.prow("procA"), body=fx.manifest([]))
        self.assertEqual((status, err["error"]["code"]), (503, "catalog_unavailable"))
        self.assertEqual(hub.state.providers, {})
        # A missing default-explicit catalog path reports catalog_missing in health.
        tmp2 = tempfile.mkdtemp(prefix="wcb2-missing-")
        try:
            h2 = Hub(os.path.join(tmp2, "state"), catalog_file=os.path.join(tmp2, "absent.json"),
                     lease_ttl=1.0, no_bridge=True, log_to_file=False)
            h2.start()
            try:
                self.assertFalse(h2.catalog_available)
                self.assertEqual(h2.health()["catalogError"]["code"], "catalog_missing")
                self.assertIsNone(h2.bridge)
                self.assertFalse(os.path.exists(os.path.join(tmp2, "state", "bridge.json")))
            finally:
                h2.stop()
            self.assertFalse(os.path.exists(os.path.join(tmp2, "state", "hub.json")))
        finally:
            shutil.rmtree(tmp2, ignore_errors=True)
        # A second Hub on the same locked state dir is refused.
        with self.assertRaises(ApiError) as cm:
            Hub(self.state_dir, catalog_file=self.catpath, log_to_file=False).start()
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "already_running"))


class LogSanitizationTests(LiveBase):
    log_to_file = True

    def test_logs_and_errors_never_contain_tokens(self):
        hub = self.hub
        self.request("GET", "/v2/health", token=False)
        self.request("GET", "/v2/catalog", token=False)
        self.request("GET", "/v2/catalog", token=True)
        self.request("GET", "/v2/catalog", token="f" * 64)
        status, _, res, _ = self.request("POST", "/v2/providers/local.log/publish", token=True,
                                         headers=self.prow("procA"), body=fx.manifest([fx.fixed_row("fan")]))
        self.assertEqual(status, 201, msg=str(res))
        self.request("POST", "/v2/providers/local.log/state", token=True, headers=self.prow("procA", 1),
                     body={"layoutRev": 1, "stateRev": 1, "rows": {"fan": {"main": {"value": 65}}}})
        self.request("GET", "/v2/providers/local.log/events?wait=0", token=True, headers=self.prow("procA", 1))
        br = json.load(open(os.path.join(self.state_dir, "bridge.json")))
        # Failed hellos: wrong token (silent close), wrong hash (reject frame), proto1 (reject frame).
        for mangle in (
            lambda h: h.update({"token": "0" * len(hub.bridge_token)}),
            lambda h: h.update({"catalogHash": "0" * 64}),
            lambda h: h.update({"proto": 1}),
        ):
            hello = {"proto": 2, "op": "hello", "hubInstanceId": br["hubInstanceId"], "token": br["bridgeToken"],
                     "schemaVersion": 2, "catalogVersion": br["catalogVersion"], "catalogHash": br["catalogHash"], "contract": 2}
            mangle(hello)
            s = socket.create_connection(("127.0.0.1", br["port"]), timeout=3)
            try:
                s.sendall(json.dumps(hello).encode() + b"\n")
                s.settimeout(1.0)
                try:
                    s.recv(4096)
                except OSError:
                    pass
            finally:
                s.close()
        time.sleep(0.1)
        log_path = os.path.join(self.state_dir, "hub.log")
        hub.stop()
        self.assertTrue(os.path.exists(log_path))
        text = open(log_path, "r", encoding="utf-8").read()
        raw_bytes = open(log_path, "rb").read()
        self.assertNotIn(hub.http_token, text)
        self.assertNotIn(hub.bridge_token, text)
        self.assertNotIn("Bearer", text)
        self.assertNotIn(hub.http_token.encode(), raw_bytes)
        self.assertNotIn(hub.bridge_token.encode(), raw_bytes)
        events = []
        for line in text.splitlines():
            obj = json.loads(line)
            self.assertIsInstance(obj, dict)
            self.assertIn("ts", obj); self.assertIn("event", obj)
            events.append(obj["event"])
        self.assertIn("hub_started", events)
        self.assertIn("hub_stopped", events)
        self.assertIn("http", events)
        self.assertIn("bridge_hello_rejected", events)
        self.assertIn("bridge_hello_closed", events)
        for obj in map(json.loads, text.splitlines()):
            self.assertNotIn(hub.http_token, json.dumps(obj))
            self.assertNotIn(hub.bridge_token, json.dumps(obj))
            if obj["event"] == "bridge_hello_rejected":
                self.assertIn(obj.get("code"), ("catalog_mismatch", "unsupported_proto", "catalog_unavailable"))
                self.assertNotIn("token", obj)
        # Discovery files legitimately hold their own secrets, but never each other's.
        hub_txt = open(os.path.join(self.state_dir, "hub.json"), "r", encoding="utf-8").read() if os.path.exists(os.path.join(self.state_dir, "hub.json")) else ""
        self.assertNotIn(hub.bridge_token, hub_txt)
        self.assertNotIn(hub.http_token, open(self.catpath, "r", encoding="utf-8").read())


class _LineReader:
    """Newline-frame reader that preserves leftovers between reads."""

    def __init__(self, sock):
        self.sock = sock
        self.buf = bytearray()

    def read_line(self, timeout=2.0):
        self.sock.settimeout(timeout)
        while b"\n" not in self.buf:
            try:
                chunk = self.sock.recv(65536)
            except socket.timeout:
                raise
            except OSError:
                return None
            if not chunk:
                return None
            self.buf.extend(chunk)
        nl = self.buf.find(b"\n")
        line = bytes(self.buf[:nl])
        del self.buf[:nl + 1]
        return line

    def read_json(self, timeout=2.0):
        line = self.read_line(timeout)
        if line is None:
            return None
        return json.loads(line.decode("utf-8"))


_DROP = object()


class BridgeTests(LiveBase):
    def setUp(self):
        super().setUp()
        self.socks = []
        self.br = json.load(open(os.path.join(self.state_dir, "bridge.json")))
        st, _ = self.hub.state.publish("local.br", "hookA", None,
                                       fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="Bridge Demo", order=4))
        self.assertEqual(st, 201)

    def tearDown(self):
        for s in getattr(self, "socks", []):
            try:
                s.close()
            except OSError:
                pass
        super().tearDown()

    def hello(self, **over):
        d = {"proto": 2, "op": "hello", "hubInstanceId": self.br["hubInstanceId"],
             "token": self.br["bridgeToken"], "schemaVersion": 2,
             "catalogVersion": self.br["catalogVersion"], "catalogHash": self.br["catalogHash"], "contract": 2}
        for k, v in over.items():
            if v is _DROP:
                d.pop(k, None)
            else:
                d[k] = v
        return d

    def connect(self, obj=None, raw=None):
        s = socket.create_connection(("127.0.0.1", self.br["port"]), timeout=3)
        self.socks.append(s)
        data = raw if raw is not None else (json.dumps(obj).encode("utf-8") + b"\n")
        s.sendall(data)
        return s, _LineReader(s)

    def event(self, **kw):
        return _ev_for(self.hub.state, "local.br", "hookA", 1, 1, **kw)

    def send_events(self, sock, frames):
        sock.sendall(b"".join(json.dumps(f).encode("utf-8") + b"\n" for f in frames))

    def wait_pending(self, count, timeout=3.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if self.hub.state.debug_snapshot()["providers"][0]["pendingEvents"] >= count:
                return True
            time.sleep(0.02)
        return False

    def wait_snapshot(self, reader, pred, timeout=3.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            remaining = max(0.05, deadline - time.monotonic())
            try:
                obj = reader.read_json(timeout=remaining)
            except socket.timeout:
                break
            if obj is None:
                self.fail("bridge connection closed while waiting for snapshot")
            if pred(obj):
                return obj
        self.fail("expected snapshot did not arrive")

    def wait_disconnected(self, timeout=2.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if not self.hub.bridge.hook_connected:
                return True
            time.sleep(0.02)
        return False

    def poll_http(self, wait="0"):
        status, _, ev, _ = self.request("GET", f"/v2/providers/local.br/events?wait={wait}", token=True,
                                        headers={"X-WCB-Instance": "hookA", "X-WCB-Epoch": "1"})
        self.assertEqual(status, 200, msg=str(ev))
        return ev

    def test_proto2_first_snapshot_events_and_updates(self):
        c1, r1 = self.connect(self.hello())
        snap = r1.read_json(timeout=2.0)
        self.assertEqual(set(snap), {"proto", "schemaVersion", "catalogVersion", "catalogHash", "hubInstanceId",
                                     "seq", "connected", "rows", "tiles"})
        self.assertEqual((snap["proto"], snap["schemaVersion"], snap["catalogVersion"], snap["catalogHash"]),
                         (2, 2, "2026.12.26.2", self.cathash))
        self.assertEqual(snap["catalogVersion"], self.br["catalogVersion"])
        self.assertEqual(snap["catalogHash"], self.br["catalogHash"])
        self.assertEqual((snap["hubInstanceId"], snap["seq"], snap["connected"]), (self.hub.hub_instance_id, 1, True))
        self.assertEqual(len(snap["rows"]), 4)
        row = snap["rows"][0]
        self.assertEqual((row["provider"], row["title"], row["order"], row["online"], row["id"], row["template"]),
                         ("local.br", "Bridge Demo", 4, True, "fan", "inline-slider"))
        self.assertEqual(row["items"][1]["state"], {"value": 40, "enabled": True})
        self.assertEqual([t["id"] for t in snap["tiles"]], ["mode", "power", "sync"])
        power = [t for t in snap["tiles"] if t["id"] == "power"][0]
        self.assertEqual((power["provider"], power["providerTitle"], power["title"], power["active"]),
                         ("local.br", "Bridge Demo", "Power", False))
        self.assertNotIn("active", [t for t in snap["tiles"] if t["id"] == "sync"][0])
        self.assertTrue(self.wait_connected())
        status, _, dbg, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertIs(dbg["hookConnected"], True)

        # Malformed line is ignored; a click carrying value is rejected; valid frames are queued in arrival order.
        c1.sendall(b"this is not json\n")
        valid = [
            self.event(row="fan", slot="main", type="commit", value=70),
            self.event(row="ctl", slot="boost", type="click"),
            self.event(row="ctl", slot="boost", type="click"),
            self.event(tile="mode", slot="more", type="more"),
            self.event(tile="sync", slot="click", type="click"),
        ]
        bad = self.event(row="power", slot="click", type="click", value=True)
        self.send_events(c1, valid[:2] + [bad] + valid[2:])
        self.assertTrue(self.wait_pending(5))
        ev = self.poll_http()
        self.assertEqual([e["seq"] for e in ev["events"]], [1, 2, 3, 4, 5])
        self.assertEqual([(e.get("row", e.get("tile")), e["slot"], e["type"], e.get("value")) for e in ev["events"]], [
            ("fan", "main", "commit", 70), ("ctl", "boost", "click", None), ("ctl", "boost", "click", None),
            ("mode", "more", "more", None), ("sync", "click", "click", None)])
        self.assertNotIn("value", ev["events"][1])
        self.assertNotIn("value", ev["events"][3])
        self.assertEqual(self.hub.state.debug_snapshot()["providers"][0]["rejectedEvents"], 1)
        self.assertEqual(self.poll_http()["events"], [])

        # Hub -> Hook snapshot push after an authoritative state patch.
        r = self.hub.state.apply_state("local.br", "hookA", 1, {
            "layoutRev": 1, "stateRev": 1,
            "rows": {"fan": {"main": {"value": 65}}}, "tiles": {"power": {"active": True}}})
        self.assertEqual((r["stateRev"], r["snapshotSeq"]), (1, 2))
        upd = self.wait_snapshot(r1, lambda o: o.get("proto") == 2 and o.get("seq") == 2)
        self.assertEqual((upd["catalogHash"], upd["hubInstanceId"]), (self.cathash, self.hub.hub_instance_id))
        fan = [x for x in upd["rows"] if x["id"] == "fan"][0]["items"][1]
        self.assertEqual((fan["state"]["value"], fan["props"]["value"]), (65, 40))
        self.assertEqual([t for t in upd["tiles"] if t["id"] == "power"][0]["active"], True)
        self.assertEqual(upd["tiles"][0]["providerTitle"], "Bridge Demo")
        # Same connection still reports events after receiving snapshots.
        self.send_events(c1, [self.event(row="pump", slot="main", type="commit", value=8)])
        self.assertTrue(self.wait_pending(1))
        ev = self.poll_http(wait="1.0")
        self.assertEqual([(e["seq"], e["row"], e["value"]) for e in ev["events"]], [(6, "pump", 8)])
        c1.close()
        self.assertTrue(self.wait_disconnected())
        status, _, dbg, _ = self.request("GET", "/v2/snapshot", token=True)
        self.assertIs(dbg["hookConnected"], False)

    def wait_connected(self, timeout=2.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if self.hub.bridge.hook_connected:
                return True
            time.sleep(0.02)
        return False

    def test_mismatched_hellos_rejected_without_touching_old_connection(self):
        c1, r1 = self.connect(self.hello())
        first = r1.read_json(timeout=2.0)
        self.assertEqual(first["seq"], 1)
        hub_hash = self.hub.catalog.catalog_hash
        flipped = ("0" if self.br["catalogHash"][0] != "0" else "1") + self.br["catalogHash"][1:]

        mismatch_cases = [
            {"catalogHash": "0" * 64}, {"catalogHash": flipped}, {"catalogHash": self.br["catalogHash"].upper()},
            {"catalogVersion": "2026.12.26.3"}, {"catalogVersion": "other"}, {"schemaVersion": 1},
            {"schemaVersion": 3}, {"schemaVersion": "2"}, {"schemaVersion": True},
            {"schemaVersion": _DROP}, {"catalogVersion": _DROP}, {"catalogHash": _DROP},
            {"catalogHash": None}, {"catalogHash": 123}, {"catalogVersion": None}, {"catalogVersion": 5},
        ]
        for over in mismatch_cases:
            s, r = self.connect(self.hello(**over))
            frame = r.read_json(timeout=2.0)
            self.assertEqual(frame, {"proto": 2, "op": "reject", "code": "catalog_mismatch", "hubCatalogHash": hub_hash},
                             msg=f"overrides={over}")
            self.assertIsNone(r.read_line(timeout=2.0), msg=f"connection should close after reject {over}")
            self.assertTrue(self.hub.bridge.hook_connected)
        proto_cases = [
            {"proto": 1}, {"proto": 3}, {"proto": "2"}, {"proto": True}, {"proto": _DROP},
            {"contract": 1}, {"contract": 3}, {"contract": "2"}, {"contract": _DROP},
            {"op": "hello2"}, {"op": _DROP},
        ]
        for over in proto_cases:
            s, r = self.connect(self.hello(**over))
            frame = r.read_json(timeout=2.0)
            self.assertEqual(frame, {"proto": 2, "op": "reject", "code": "unsupported_proto"},
                             msg=f"overrides={over}")
            self.assertIsNone(r.read_line(timeout=2.0))
            self.assertTrue(self.hub.bridge.hook_connected)
        silent_cases = [
            {"token": "0" * len(self.br["bridgeToken"])}, {"token": "\u00e9" * 16}, {"token": 123}, {"token": _DROP},
            {"hubInstanceId": "0" * 32}, {"hubInstanceId": 5}, {"hubInstanceId": _DROP},
        ]
        for over in silent_cases:
            s, r = self.connect(self.hello(**over))
            self.assertIsNone(r.read_line(timeout=2.0), msg=f"wrong credentials must close silently: {over}")
            self.assertTrue(self.hub.bridge.hook_connected)
        for raw in (b"not json\n", b"[1,2,3]\n", b'"str"\n', b"\xff\xfe\n", b"{}\n"):
            s, r = self.connect(raw=raw)
            self.assertIsNone(r.read_line(timeout=2.0), msg=repr(raw))
            self.assertTrue(self.hub.bridge.hook_connected)

        # The old connection was never replaced or kicked: it still receives pushes and can send events.
        r = self.hub.state.apply_state("local.br", "hookA", 1, {"layoutRev": 1, "stateRev": 1,
                                                                 "rows": {"fan": {"main": {"value": 72}}}})
        self.assertEqual(r["snapshotSeq"], 2)
        upd = self.wait_snapshot(r1, lambda o: o.get("proto") == 2 and o.get("seq") == 2)
        self.assertEqual([x for x in upd["rows"] if x["id"] == "fan"][0]["items"][1]["state"]["value"], 70)  # 72 quantizes to 70
        self.send_events(c1, [self.event(row="pump", slot="main", type="commit", value=9)])
        self.assertTrue(self.wait_pending(1))
        self.assertEqual([(e["seq"], e["value"]) for e in self.poll_http()["events"]], [(1, 9)])
        self.assertTrue(self.hub.bridge.hook_connected)

        # A fully matching new hello replaces the active connection; the old socket is closed.
        c2, r2 = self.connect(self.hello())
        snap2 = r2.read_json(timeout=2.0)
        self.assertEqual((snap2["proto"], snap2["schemaVersion"], snap2["catalogHash"], snap2["seq"]),
                         (2, 2, self.cathash, 2))
        self.assertEqual([x for x in snap2["rows"] if x["id"] == "fan"][0]["items"][1]["state"]["value"], 70)
        self.assertTrue(self.wait_connected())
        deadline = time.monotonic() + 2.0
        closed = False
        while time.monotonic() < deadline:
            try:
                if r1.read_line(timeout=0.3) is None:
                    closed = True
                    break
            except socket.timeout:
                continue
        self.assertTrue(closed, "old active connection should be closed after a matching replacement hello")
        self.send_events(c2, [self.event(tile="mode", slot="more", type="more")])
        self.assertTrue(self.wait_pending(1))
        self.assertEqual([(e["seq"], e.get("tile"), e["type"]) for e in self.poll_http()["events"]], [(2, "mode", "more")])
        # The new active connection also gets pushed updates.
        self.hub.state.apply_state("local.br", "hookA", 1, {"layoutRev": 1, "stateRev": 2, "tiles": {"power": {"active": False}}})
        upd2 = self.wait_snapshot(r2, lambda o: o.get("proto") == 2 and o.get("seq") == 3)
        self.assertEqual([t for t in upd2["tiles"] if t["id"] == "power"][0]["active"], False)
        c2.close()
        self.assertTrue(self.wait_disconnected())


class CLITests(unittest.TestCase):
    def test_module_entry_with_explicit_state_dir_and_catalog_file(self):
        tmp = tempfile.mkdtemp(prefix="wcb2-cli-")
        proc = None
        try:
            state_dir = os.path.join(tmp, "state")
            catpath, sha = fx.write_catalog(os.path.join(tmp, "cat"))
            env = os.environ.copy()
            env["PYTHONPATH"] = os.path.join(ROOT, "src") + os.pathsep + env.get("PYTHONPATH", "")
            proc = subprocess.Popen(
                [sys.executable, "-m", "deckhub2", "--state-dir", state_dir, "--catalog-file", catpath,
                 "--lease-ttl", "2.0", "--no-log-file"],
                cwd=ROOT, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace")
            hubfile = os.path.join(state_dir, "hub.json")
            deadline = time.monotonic() + 10.0
            while not os.path.exists(hubfile) and proc.poll() is None and time.monotonic() < deadline:
                time.sleep(0.05)
            self.assertTrue(os.path.exists(hubfile), msg="hub.json was not written by the CLI process")
            self.assertIsNone(proc.poll(), msg="CLI process exited before becoming ready")
            d = json.load(open(hubfile))
            self.assertEqual((d["api"], d["proto"], d["catalogHash"], d["catalogAvailable"]), (2, 2, sha, True))
            self.assertGreater(d["port"], 0)
            self.assertEqual(d["leaseTtlSec"], 2.0)
            conn = http.client.HTTPConnection("127.0.0.1", d["port"], timeout=4)
            try:
                conn.request("GET", "/v2/health")
                resp = conn.getresponse()
                health = json.loads(resp.read().decode())
                self.assertEqual((resp.status, health["api"], health["catalogAvailable"], health["catalogHash"]),
                                 (200, 2, True, sha))
                body = fx.manifest([fx.fixed_row("fan")])
                conn.request("POST", "/v2/providers/local.cli/publish", body=json.dumps(body).encode(),
                             headers={"Authorization": "Bearer " + d["token"], "X-WCB-Instance": "procA",
                                      "Content-Type": "application/json"})
                resp2 = conn.getresponse()
                pub = json.loads(resp2.read().decode())
                self.assertEqual((resp2.status, pub["ok"], pub["leaseEpoch"], pub["layoutRevision"], pub["acceptedRows"]),
                                 (201, True, 1, 1, ["fan"]))
            finally:
                conn.close()
            proc.terminate()
            out, err = proc.communicate(timeout=8.0)
            self.assertIn("WCB-HUB2-READY", out)
            self.assertIn("catalog=available", out)
            self.assertNotIn(d["token"], out + err)
        finally:
            if proc is not None and proc.poll() is None:
                proc.kill()
                proc.wait(timeout=5.0)
            shutil.rmtree(tmp, ignore_errors=True)
