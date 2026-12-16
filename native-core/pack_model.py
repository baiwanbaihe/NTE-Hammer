"""Compile bid-model-v2.json, secrets and vision assets into ChaCha20-encrypted native blobs."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
import struct


ASSET_NAMES = [
    ("activity-entry", "activity-entry.json"),
    ("bid-input", "bid-input.json"),
    ("digits", "digits.json"),
    ("finance-glyphs", "finance-glyphs.json"),
    ("glyphs", "glyphs.json"),
    ("patterns", "patterns.json"),
    ("tails", "随机尾数.json"),
]


def rotl32(v, c):
    return ((v << c) & 0xFFFFFFFF) | (v >> (32 - c))


def chacha20_block(key32, counter, nonce12):
    const = (0x61707865, 0x3320646E, 0x79622D32, 0x6B206574)
    k = struct.unpack("<8I", key32)
    n = struct.unpack("<3I", nonce12)
    state = list(const) + list(k) + [counter & 0xFFFFFFFF] + list(n)
    w = list(state)

    def qr(a, b, c, d):
        w[a] = (w[a] + w[b]) & 0xFFFFFFFF; w[d] = rotl32(w[d] ^ w[a], 16)
        w[c] = (w[c] + w[d]) & 0xFFFFFFFF; w[b] = rotl32(w[b] ^ w[c], 12)
        w[a] = (w[a] + w[b]) & 0xFFFFFFFF; w[d] = rotl32(w[d] ^ w[a], 8)
        w[c] = (w[c] + w[d]) & 0xFFFFFFFF; w[b] = rotl32(w[b] ^ w[c], 7)

    for _ in range(10):
        qr(0, 4, 8, 12); qr(1, 5, 9, 13); qr(2, 6, 10, 14); qr(3, 7, 11, 15)
        qr(0, 5, 10, 15); qr(1, 6, 11, 12); qr(2, 7, 8, 13); qr(3, 4, 9, 14)

    out = [(w[i] + state[i]) & 0xFFFFFFFF for i in range(16)]
    return struct.pack("<16I", *out)


def chacha20_xor(key32, nonce12, data, counter=1):
    res = bytearray(len(data))
    pos = 0
    blk = counter
    while pos < len(data):
        ks = chacha20_block(key32, blk, nonce12)
        chunk = data[pos:pos + 64]
        for i, b in enumerate(chunk):
            res[pos + i] = b ^ ks[i]
        pos += len(chunk)
        blk = (blk + 1) & 0xFFFFFFFF
    return bytes(res)


def encode_tier(value):
    if value == "少":
        return 1
    if value == "中等":
        return 2
    if value == "多":
        return 3
    return 0


def encode_period(value):
    if value == "night":
        return 1
    if value == "day":
        return 2
    return 0


def encode_policy(value):
    if value == "balanced":
        return 0
    if value == "loss_averse":
        return 1
    if value == "capital_preserving":
        return 2
    raise ValueError(f"Unknown policy: {value}")


def pack_model_binary(model_json_path):
    raw_obj = json.loads(model_json_path.read_text(encoding="utf-8-sig"))
    raw_obj.pop("trained_auctions", None)
    canonical_bytes = json.dumps(raw_obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    model_id = hashlib.sha256(canonical_bytes).hexdigest()[:16]

    policy_id = encode_policy(raw_obj["policy"])
    flags = (
        (1 if raw_obj.get("round_aware") else 0)
        | (2 if raw_obj.get("market_aware") else 0)
        | (4 if raw_obj.get("round_two_guard") else 0)
    )
    trained_before = (raw_obj.get("trained_before") or "").encode("ascii")[:16]
    examples = [
        e for e in raw_obj["examples"]
        if (e.get("estimate") or 0) > 0 and e.get("rival") is not None and e.get("value") is not None
    ]

    buf = bytearray()
    # Magic + version + policy + flags + reserved
    buf += b"HMC2"
    buf += struct.pack("<BBBB", 2, policy_id, flags, 0)
    buf += model_id.encode("ascii").ljust(16, b"\x00")
    buf += trained_before.ljust(16, b"\x00")
    buf += struct.pack("<I", len(examples))

    # Each example record:
    # uint16 presence_mask, uint8 number, uint8 tier, uint8 period, int8 instrument_used (-1=null,0=false,1=true),
    # int16 previous_rank, int64[9] amounts, double sample_weight
    # presence_mask bits:
    # 0: previous_rival, 1: earlier_rival, 2: previous_own, 3: previous_estimate,
    # 4: previous_rank, 5: rival_second, 6: next_close_price
    for e in examples:
        mask = 0
        def opt_i64(key, bit):
            nonlocal mask
            v = e.get(key)
            if v is not None:
                mask |= (1 << bit)
                return int(v)
            return 0

        pr = opt_i64("previous_rival", 0)
        er = opt_i64("earlier_rival", 1)
        po = opt_i64("previous_own", 2)
        pe = opt_i64("previous_estimate", 3)
        rank = e.get("previous_rank")
        if rank is not None:
            mask |= (1 << 4)
            rank_val = int(rank)
        else:
            rank_val = 0
        rs = opt_i64("rival_second", 5)
        ncp = opt_i64("next_close_price", 6)
        iu = e.get("instrument_used")
        iu_val = -1 if iu is None else (1 if iu else 0)
        sw = float(e.get("sample_weight", 1.0))

        buf += struct.pack(
            "<HBBBbhiqqqqqqqqqd",
            mask,
            int(e["number"]),
            encode_tier(e.get("tier")),
            encode_period(e.get("market_period")),
            iu_val,
            rank_val,
            0,
            int(e["estimate"]),
            pr,
            er,
            po,
            pe,
            int(e["rival"]),
            int(e["value"]),
            rs,
            ncp,
            sw,
        )

    def pack_round_dict(d):
        d = d or {}
        items = []
        for k, vals in sorted(d.items(), key=lambda kv: int(kv[0])):
            if vals is None:
                continue
            items.append((int(k), [int(v) for v in vals]))
        buf.extend(struct.pack("<I", len(items)))
        for rnum, vals in items:
            buf.extend(struct.pack("<II", rnum, len(vals)))
            for v in vals:
                buf.extend(struct.pack("<q", v))

    pack_round_dict(raw_obj.get("style_steps"))
    pack_round_dict(raw_obj.get("style_motifs"))
    pack_round_dict(raw_obj.get("style_tail_edits"))
    return bytes(buf), model_id


def c_array(name, data, cols=16):
    lines = [f"static const uint8_t {name}[{len(data)}] = {{"]
    for i in range(0, len(data), cols):
        chunk = ", ".join(f"0x{b:02x}" for b in data[i:i + cols])
        lines.append("    " + chunk + ",")
    lines.append("};")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", type=Path, required=True)
    parser.add_argument("--out-header", type=Path, required=True)
    parser.add_argument("--out-assets", type=Path, required=True)
    parser.add_argument("--endpoint", default="https://REPLACE_WITH_YOUR_WORKER.workers.dev/v1/ingest")
    parser.add_argument("--token", default="REPLACE_WITH_YOUR_INGEST_TOKEN")
    args = parser.parse_args()

    model_blob, model_id = pack_model_binary(args.data_dir / "bid-model-v2.json")

    # Fresh per-build 256-bit key split across two XOR shares so key never appears contiguously.
    key = secrets.token_bytes(32)
    mask_a = secrets.token_bytes(32)
    mask_b = bytes(key[i] ^ mask_a[i] ^ ((i * 37 + 0x5A) & 0xFF) for i in range(32))

    model_nonce = secrets.token_bytes(12)
    enc_model = chacha20_xor(key, model_nonce, model_blob)

    ep_nonce = secrets.token_bytes(12)
    enc_ep = chacha20_xor(key, ep_nonce, args.endpoint.encode("utf-8"))

    tok_nonce = secrets.token_bytes(12)
    enc_tok = chacha20_xor(key, tok_nonce, args.token.encode("utf-8"))

    args.out_assets.mkdir(parents=True, exist_ok=True)
    asset_nonces = []
    for idx, (alias, filename) in enumerate(ASSET_NAMES):
        plain = (args.data_dir / filename).read_bytes()
        nonce = secrets.token_bytes(12)
        cipher = chacha20_xor(key, nonce, plain)
        (args.out_assets / f"{alias}.enc").write_bytes(cipher)
        asset_nonces.append(nonce)

    flat_nonces = b"".join(asset_nonces)

    header = [
        "#pragma once",
        "#include <stdint.h>",
        f"// Model ID: {model_id}",
        c_array("VAULT_SHARE_A", mask_a),
        c_array("VAULT_SHARE_B", mask_b),
        c_array("MODEL_NONCE", model_nonce),
        c_array("MODEL_CIPHER", enc_model),
        c_array("EP_NONCE", ep_nonce),
        c_array("EP_CIPHER", enc_ep),
        c_array("TOK_NONCE", tok_nonce),
        c_array("TOK_CIPHER", enc_tok),
        c_array("ASSET_NONCES", flat_nonces),
        f"static const int ASSET_COUNT = {len(ASSET_NAMES)};",
        "",
    ]
    args.out_header.parent.mkdir(parents=True, exist_ok=True)
    args.out_header.write_text("\n".join(header), encoding="utf-8")
    print(f"Packed model ({len(model_blob)} bytes, id={model_id}) and {len(ASSET_NAMES)} encrypted assets.")


if __name__ == "__main__":
    main()
