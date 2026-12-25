#!/usr/bin/env python3
"""MrDeX companion protocol v1: reference implementation and test-vector generator.

This file is the executable form of shared/protocol/PROTOCOL.md. The Kotlin
(android/) and C# (windows/) implementations are tested against the JSON it
produces, so all three stay byte-for-byte compatible.

    python3 gen_vectors.py           # rewrite test-vectors.json
    python3 gen_vectors.py --check   # exit 1 if the file is stale or any
                                     # schema sample is classified wrongly
"""
import argparse
import hashlib
import json
import pathlib
import re
import struct
import sys

HERE = pathlib.Path(__file__).resolve().parent
VECTORS = HERE / "test-vectors.json"
SCHEMA = HERE.parent / "schemas" / "mrdex-protocol-v1.schema.json"

MAGIC = 0x4D58  # "MX"
VERSION = 1
HEADER_SIZE = 18
MAX_PAYLOAD = 1_048_576
DEFAULT_PORT = 47653
FRAME_TYPES = {
    "HELLO": 1, "HELLO_OK": 2, "PAIR": 3, "REQUEST": 4, "RESPONSE": 5,
    "DATA": 6, "EVENT": 7, "PING": 8, "PONG": 9, "BYE": 10, "ERROR": 11,
}


class ProtocolError(Exception):
    def __init__(self, code):
        super().__init__(code)
        self.code = code


# ---------------------------------------------------------------- framing
def encode_frame(ftype, seq, payload, *, magic=MAGIC, version=VERSION, flags=0):
    return struct.pack(">HBBHIQ", magic, version, ftype, flags, len(payload), seq) + payload


def decode_header(buf, expected_seq):
    """Validation order is normative: magic, version, type, flags, length, seq."""
    if len(buf) < HEADER_SIZE:
        raise ProtocolError("truncated")
    magic, version, ftype, flags, length, seq = struct.unpack(">HBBHIQ", buf[:HEADER_SIZE])
    if magic != MAGIC:
        raise ProtocolError("bad_magic")
    if version != VERSION:
        raise ProtocolError("bad_version")
    if ftype not in FRAME_TYPES.values():
        raise ProtocolError("bad_type")
    if flags != 0:
        raise ProtocolError("bad_flags")
    if length > MAX_PAYLOAD:
        raise ProtocolError("too_large")
    if seq != expected_seq:
        raise ProtocolError("bad_seq")
    return ftype, length, seq


def decode_frame(buf, expected_seq):
    ftype, length, seq = decode_header(buf, expected_seq)
    if len(buf) < HEADER_SIZE + length:
        raise ProtocolError("truncated")
    return ftype, seq, buf[HEADER_SIZE:HEADER_SIZE + length]


def encode_data(transfer_id, offset, data):
    return struct.pack(">IQ", transfer_id, offset) + data


# ---------------------------------------------------------------- pairing
def commit(nonce):
    return hashlib.sha256(b"MrDeX-commit-v1" + nonce).digest()


def sas(fp_pc, fp_ph, nonce_pc, nonce_ph):
    d = hashlib.sha256(b"MrDeX-sas-v1" + fp_pc + fp_ph + nonce_pc + nonce_ph).digest()
    return f"{int.from_bytes(d[:4], 'big') % 1_000_000:06d}"


# ---------------------------------------------------------------- paths
_BIDI = set(range(0x202A, 0x202F)) | set(range(0x2066, 0x206A))


def split_relative(path):
    """Protocol-level relative path -> segments, or ProtocolError('bad_request')."""
    if path == "":
        return []
    if path.startswith("/"):
        raise ProtocolError("bad_request")
    segments = path.split("/")
    for seg in segments:
        if seg == "" or seg in (".", ".."):
            raise ProtocolError("bad_request")
        if len(seg.encode("utf-8")) > 255:
            raise ProtocolError("bad_request")
        for ch in seg:
            o = ord(ch)
            if ch == "\\" or o < 0x20 or o == 0x7F or o in _BIDI:
                raise ProtocolError("bad_request")
    return segments


_PKG = re.compile(r"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+\Z")  # \Z: "$" would accept a trailing newline


def valid_package_name(name):
    return len(name) <= 255 and _PKG.match(name) is not None


# ------------------------------------------------- windows file-name rules
_RESERVED = {"CON", "PRN", "AUX", "NUL"} | {f"COM{i}" for i in range(1, 10)} | {f"LPT{i}" for i in range(1, 10)}
_INVALID = set('<>:"/\\|?*')


def sanitize_windows_name(name, max_len=200):
    out = "".join("_" if (c in _INVALID or ord(c) < 32 or ord(c) in _BIDI) else c for c in name)
    out = out.rstrip(" .")
    if out == "":
        return "_"
    if out.split(".")[0].upper() in _RESERVED:
        out = "_" + out
    if len(out) > max_len:
        dot = out.rfind(".")
        ext = out[dot:] if 0 < dot and len(out) - dot <= 20 else ""
        stem = out[: max_len - len(ext)].rstrip(" .")
        out = (stem if stem else "_") + ext
    return out


# ---------------------------------------------------------------- vectors
def b(label):
    return hashlib.sha256(label.encode()).digest()


def build_vectors():
    hello = json.dumps(
        {"protocol": 1, "role": "windows", "name": "DESKTOP-TEST", "appVersion": "1.0.0", "mode": "session"},
        separators=(",", ":"),
    ).encode()
    request = json.dumps(
        {"id": 1, "op": "files.list", "args": {"rootId": "root1", "path": "DCIM"}}, separators=(",", ":")
    ).encode()
    frames = []
    for name, ftype, seq, payload in [
        ("hello_seq1", FRAME_TYPES["HELLO"], 1, hello),
        ("request_seq2", FRAME_TYPES["REQUEST"], 2, request),
        ("ping_empty_seq3", FRAME_TYPES["PING"], 3, b""),
        ("bye_large_seq", FRAME_TYPES["BYE"], 0x0102030405060708, b"{}"),
    ]:
        frames.append({
            "name": name, "type": ftype, "seq": seq,
            "payloadHex": payload.hex(), "frameHex": encode_frame(ftype, seq, payload).hex(),
        })

    good = encode_frame(FRAME_TYPES["PING"], 1, b"")
    invalid = [
        ("bad_magic", encode_frame(1, 1, b"", magic=0x4142), 1, "bad_magic"),
        ("bad_version", encode_frame(1, 1, b"", version=2), 1, "bad_version"),
        ("bad_type_zero", encode_frame(0, 1, b""), 1, "bad_type"),
        ("bad_type_unknown", encode_frame(12, 1, b""), 1, "bad_type"),
        ("bad_flags", encode_frame(8, 1, b"", flags=1), 1, "bad_flags"),
        ("too_large_header_only",
         struct.pack(">HBBHIQ", MAGIC, VERSION, 6, 0, MAX_PAYLOAD + 1, 1), 1, "too_large"),
        ("bad_seq_replay", good, 2, "bad_seq"),
        ("bad_seq_skip", encode_frame(8, 5, b""), 1, "bad_seq"),
        ("truncated_header", good[:10], 1, "truncated"),
        ("truncated_payload", encode_frame(4, 1, b"abcd")[:-2], 1, "truncated"),
    ]
    invalid_frames = [{"name": n, "hex": h.hex(), "expectedSeq": s, "error": e} for n, h, s, e in invalid]

    chunk_data = bytes(range(16))
    data_chunks = [
        {"transferId": 7, "offset": 0, "dataHex": chunk_data.hex(),
         "payloadHex": encode_data(7, 0, chunk_data).hex()},
        {"transferId": 0xFFFFFFFF, "offset": 5_368_709_120, "dataHex": "ff",
         "payloadHex": encode_data(0xFFFFFFFF, 5_368_709_120, b"\xff").hex()},
    ]

    commits = []
    for label in ("nonce-a", "nonce-b"):
        n = b(label)
        commits.append({"nonceHex": n.hex(), "commitHex": commit(n).hex()})

    sas_vectors = []
    for i in range(3):
        fp_pc, fp_ph = b(f"pc-fp-{i}"), b(f"phone-fp-{i}")
        n_pc, n_ph = b(f"pc-nonce-{i}"), b(f"phone-nonce-{i}")
        sas_vectors.append({
            "fpPcHex": fp_pc.hex(), "fpPhHex": fp_ph.hex(),
            "noncePcHex": n_pc.hex(), "noncePhHex": n_ph.hex(),
            "sas": sas(fp_pc, fp_ph, n_pc, n_ph),
        })
    # Swapping roles must change the code (inputs are ordered, not a set).
    swapped = sas(b("phone-fp-0"), b("pc-fp-0"), b("pc-nonce-0"), b("phone-nonce-0"))
    assert swapped != sas_vectors[0]["sas"]

    valid_paths = ["", "a", "a/b/c.txt", "DCIM/Camera/IMG_0001.jpg", "na\u00efve/\u0444\u0430\u0439\u043b.txt",
                   " ..", "dots.in.name.", "a b/c d"]
    invalid_paths = ["/abs", "a//b", "a/", ".", "..", "../x", "a/../b", "a/./b", "a\\b", "a\u0000b",
                     "a\nb", "x/\u202eevil.txt", "a" * 256, "tab\there", "del\u007fx"]
    for p in valid_paths:
        split_relative(p)
    for p in invalid_paths:
        try:
            split_relative(p)
        except ProtocolError:
            continue
        raise AssertionError(f"path should be rejected: {p!r}")

    pkg_valid = ["com.android.chrome", "com.oneplus.camera", "a.b", "org.mozilla.firefox_beta", "com.example.App2"]
    pkg_invalid = ["", "com", "com..x", "1com.x", "com.x;rm -rf /", "com.x y", "../x", "com.x$", ".com.x", "com.x.", "com.x\n", "com.x\r\n", "\ncom.x"]
    for p in pkg_valid:
        assert valid_package_name(p), p
    for p in pkg_invalid:
        assert not valid_package_name(p), p

    win_inputs = ["report.pdf", "a<b>c.txt", "con", "CON.txt", "nul.tar.gz", "trailing. . ", "....", "",
                  "a:b", "COM1", "COM10", "LPT9.log", "evil\u202egpj.exe", "x" * 300 + ".jpg", "tab\tname.txt"]
    windows_names = [{"input": s, "output": sanitize_windows_name(s)} for s in win_inputs]

    sha = [{"inputUtf8": s, "hex": hashlib.sha256(s.encode()).hexdigest()} for s in ("", "abc", "MrDeX")]

    return {
        "version": 1,
        "constants": {"magic": MAGIC, "headerSize": HEADER_SIZE, "maxPayload": MAX_PAYLOAD,
                      "defaultPort": DEFAULT_PORT, "frameTypes": FRAME_TYPES},
        "frames": frames,
        "invalidFrames": invalid_frames,
        "dataChunks": data_chunks,
        "commit": commits,
        "sas": sas_vectors,
        "sha256": sha,
        "relativePaths": {"valid": valid_paths, "invalid": invalid_paths},
        "packageNames": {"valid": pkg_valid, "invalid": pkg_invalid},
        "windowsNames": windows_names,
        "schemaSamples": SCHEMA_SAMPLES,
    }


H64 = "a" * 64
SCHEMA_SAMPLES = {
    "hello": {
        "valid": [
            {"protocol": 1, "role": "windows", "name": "PC", "appVersion": "1.0.0", "mode": "session"},
            {"protocol": 1, "role": "windows", "name": "PC", "appVersion": "1.0.0", "mode": "pair"},
        ],
        "invalid": [
            {"protocol": 2, "role": "windows", "name": "PC", "appVersion": "1.0.0", "mode": "session"},
            {"protocol": 1, "role": "windows", "name": "", "appVersion": "1.0.0", "mode": "session"},
            {"protocol": 1, "role": "windows", "name": "PC", "appVersion": "1.0.0", "mode": "admin"},
            {"protocol": 1, "role": "windows", "name": "PC", "appVersion": "1.0.0", "mode": "session", "extra": 1},
        ],
    },
    "helloOk": {
        "valid": [{"protocol": 1, "name": "OnePlus CPH2653", "androidVersion": "16", "sdk": 36,
                   "appVersion": "1.0.0", "serverTimeMs": 1766000000000,
                   "capabilities": ["files", "apps", "status"]}],
        "invalid": [{"protocol": 1, "name": "x", "androidVersion": "16", "sdk": 36, "appVersion": "1.0.0",
                     "serverTimeMs": 1, "capabilities": ["root"]}],
    },
    "pair": {
        "valid": [
            {"step": "commit", "commit": H64},
            {"step": "nonce", "nonce": H64},
            {"step": "reveal", "nonce": H64},
            {"step": "decision", "accepted": True},
            {"step": "done"},
        ],
        "invalid": [
            {"step": "commit", "commit": "abc"},
            {"step": "nonce", "nonce": "Z" * 64},
            {"step": "decision", "accepted": "yes"},
            {"step": "skip"},
        ],
    },
    "request": {
        "valid": [
            {"id": 1, "op": "files.list", "args": {"rootId": "r", "path": ""}},
            {"id": 9, "op": "device.status", "args": {}},
        ],
        "invalid": [
            {"id": 0, "op": "device.status", "args": {}},
            {"id": 1, "op": "shell.exec", "args": {"cmd": "id"}},
            {"id": 1, "op": "files.list"},
        ],
    },
    "response": {
        "valid": [
            {"id": 1, "ok": True, "result": {}},
            {"id": 1, "ok": False, "error": {"code": "not_found", "message": "No such file"}},
        ],
        "invalid": [
            {"id": 1, "ok": False, "error": {"code": "weird", "message": "x"}},
            {"id": 1, "ok": True},
        ],
    },
    "errorFrame": {
        "valid": [
            {"code": "untrusted", "message": "This computer is not paired"},
            {"code": "replay_or_reorder", "message": "Bad sequence number"},
        ],
        "invalid": [
            {"code": "weird", "message": "x"},
            {"code": "internal"},
            {"code": "internal", "message": "x", "detail": "extra"},
        ],
    },
    "event": {
        "valid": [
            {"event": "transfer.end", "transferId": 3, "sha256": H64},
            {"event": "session.terminated", "reason": "owner_request"},
            {"event": "transfer.error", "transferId": 3, "code": "no_space", "message": "Storage full"},
        ],
        "invalid": [{"event": "transfer.end", "transferId": 3, "sha256": "short"}],
    },
}


def check_schema_samples(vectors):
    try:
        import jsonschema
    except ImportError:
        print("jsonschema not installed; skipping schema sample check", file=sys.stderr)
        return True
    schema = json.loads(SCHEMA.read_text(encoding="utf-8"))
    ok = True
    for name, samples in vectors["schemaSamples"].items():
        validator = jsonschema.Draft202012Validator({"$ref": f"#/$defs/{name}", "$defs": schema["$defs"]})
        for kind, expect in (("valid", True), ("invalid", False)):
            for sample in samples[kind]:
                accepted = validator.is_valid(sample)
                if accepted != expect:
                    ok = False
                    print(f"SCHEMA MISMATCH {name}/{kind}: {json.dumps(sample)}", file=sys.stderr)
    return ok


def self_test():
    for f in build_vectors()["frames"]:
        ftype, seq, payload = decode_frame(bytes.fromhex(f["frameHex"]), f["seq"])
        assert (ftype, seq, payload.hex()) == (f["type"], f["seq"], f["payloadHex"])
    for f in build_vectors()["invalidFrames"]:
        try:
            decode_frame(bytes.fromhex(f["hex"]), f["expectedSeq"])
        except ProtocolError as e:
            assert e.code == f["error"], (f["name"], e.code)
        else:
            raise AssertionError(f"{f['name']} decoded successfully")
    # Cross-check against well-known SHA-256("abc") so a typo in the hash primitive is caught.
    assert hashlib.sha256(b"abc").hexdigest() == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true")
    args = ap.parse_args()
    self_test()
    vectors = build_vectors()
    text = json.dumps(vectors, indent=2, sort_keys=True) + "\n"
    ok = check_schema_samples(vectors)
    if args.check:
        current = VECTORS.read_text(encoding="utf-8") if VECTORS.exists() else ""
        if current != text:
            print("test-vectors.json is stale; run: python3 shared/protocol/gen_vectors.py", file=sys.stderr)
            ok = False
        print("OK" if ok else "FAILED")
        sys.exit(0 if ok else 1)
    VECTORS.write_text(text, encoding="utf-8")
    print(f"wrote {VECTORS} ({len(text)} bytes); schema samples {'OK' if ok else 'MISMATCH'}")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
