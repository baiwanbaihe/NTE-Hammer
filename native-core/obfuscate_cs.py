"""Clean, AV-friendly C# source obfuscator for public single-file builds.

Performs:
1. Comment stripping (preserving preprocessor directives).
2. Renaming internal implementation class names to opaque identifiers while
   preserving serialized DTO field names, WinForms UI contracts and reflection keys.
3. Runtime XOR-masking of sensitive ASCII/protocol string literals so static
   binary/IL inspection cannot grep endpoints, headers or internal symbols.
"""
import argparse
from pathlib import Path
import re
import secrets


RENAME_CLASSES = [
    "NativeCore",
    "EmbeddedAssets",
    "TelemetryUploader",
    "TelemetryConfig",
    "CompetitionCapture",
    "RevealTracker",
    "RevealEvidenceWindow",
    "AuctionEngine",
    "NativeGame",
    "BidModelV2",
    "BidModelHistory",
    "PatternLibrary",
    "PixelFrame",
    "LotSizeVision",
    "BidInputVision",
    "BidInputTemplate",
    "FinanceVision",
    "FinanceGlyphs",
    "ActivityEntryVision",
    "ActivityEntryTemplate",
    "AuctionPageVision",
    "GlyphOcr",
    "Recovery",
    "GlobalKeyListener",
    "RunLog",
]

SENSITIVE_STRINGS = [
    "X-Ingest-Token",
    "Content-Encoding",
    "HAMMER_TELEMETRY_ENDPOINT",
    "HAMMER_TELEMETRY_TOKEN",
    "Hammer.Assets.core.bin",
    "Hammer.Assets.a",
    "Hammer.Assets.activity-entry.json",
    "Hammer.Assets.bid-input.json",
    "Hammer.Assets.digits.json",
    "Hammer.Assets.finance-glyphs.json",
    "Hammer.Assets.glyphs.json",
    "Hammer.Assets.patterns.json",
    "Hammer.Assets.tails.json",
    "hc_init",
    "hc_meta",
    "hc_decide",
    "hc_secret",
    "hc_decrypt_blob",
    "REPLACE_WITH_YOUR_WORKER",
    "REPLACE_WITH_YOUR_INGEST_TOKEN",
    "JikeLuochui",
    "HammerStandaloneEditable",
    "kernel32.dll",
]


def strip_comments(code):
    out = []
    i = 0
    n = len(code)
    while i < n:
        ch = code[i]
        # Verbatim string @"..."
        if ch == "@" and i + 1 < n and code[i + 1] == '"':
            out.append('@"')
            i += 2
            while i < n:
                if code[i] == '"':
                    out.append('"')
                    if i + 1 < n and code[i + 1] == '"':
                        out.append('"')
                        i += 2
                        continue
                    i += 1
                    break
                out.append(code[i])
                i += 1
            continue
        # Normal string "..."
        if ch == '"':
            out.append('"')
            i += 1
            while i < n:
                if code[i] == "\\" and i + 1 < n:
                    out.append(code[i:i + 2])
                    i += 2
                    continue
                out.append(code[i])
                i += 1
                if code[i - 1] == '"':
                    break
            continue
        # Char literal '...'
        if ch == "'":
            out.append("'")
            i += 1
            while i < n:
                if code[i] == "\\" and i + 1 < n:
                    out.append(code[i:i + 2])
                    i += 2
                    continue
                out.append(code[i])
                i += 1
                if code[i - 1] == "'":
                    break
            continue
        # Line comment
        if ch == "/" and i + 1 < n and code[i + 1] == "/":
            i += 2
            while i < n and code[i] != "\n":
                i += 1
            continue
        # Block comment
        if ch == "/" and i + 1 < n and code[i + 1] == "*":
            i += 2
            while i + 1 < n and not (code[i] == "*" and code[i + 1] == "/"):
                if code[i] == "\n":
                    out.append("\n")
                i += 1
            i += 2
            continue
        out.append(ch)
        i += 1
    return "".join(out)


def mask_sensitive_strings(code, helper_name, xor_key):
    # Replace exact non-attribute string literals matching SENSITIVE_STRINGS.
    # Skip lines containing [DllImport or const string.
    lines = code.splitlines(True)
    result = []
    for line in lines:
        stripped = line.lstrip()
        if "[DllImport" in line or "const string" in line or stripped.startswith("case "):
            result.append(line)
            continue
        updated = line
        for target in SENSITIVE_STRINGS:
            lit = '"' + target + '"'
            if lit in updated:
                raw = target.encode("utf-8")
                enc = ",".join(str(b ^ ((xor_key + idx * 19) & 0xFF)) for idx, b in enumerate(raw))
                expr = f"Hammer.{helper_name}.D(new byte[]{{{enc}}})"
                updated = updated.replace(lit, expr)
        result.append(updated)
    return "".join(result)


def rename_identifiers(code, mapping):
    # Tokenize keeping string/char literals untouched, replace exact identifier tokens.
    pattern = re.compile(r'@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'|\b[A-Za-z_][A-Za-z0-9_]*\b')
    def repl(m):
        tok = m.group(0)
        if tok[0] in ('"', "'", "@"):
            return tok
        return mapping.get(tok, tok)
    return pattern.sub(repl, code)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--src-dir", type=Path, required=True)
    parser.add_argument("--out-dir", type=Path, required=True)
    parser.add_argument("--files", nargs="+", required=True)
    args = parser.parse_args()

    args.out_dir.mkdir(parents=True, exist_ok=True)
    xor_key = secrets.randbelow(200) + 23
    helper_name = "_S" + secrets.token_hex(3)

    # Generate randomized short opaque names per build.
    mapping = {}
    used = {helper_name}
    for name in RENAME_CLASSES:
        while True:
            alias = "_x" + secrets.token_hex(3)
            if alias not in used:
                used.add(alias)
                mapping[name] = alias
                break

    helper_cs = (
        "namespace Hammer {\n"
        f"    internal static class {helper_name} {{\n"
        "        internal static string D(byte[] a) {\n"
        "            var b = new byte[a.Length];\n"
        f"            for (int i = 0; i < a.Length; i++) b[i] = (byte)(a[i] ^ (({xor_key} + i * 19) & 0xFF));\n"
        "            return System.Text.Encoding.UTF8.GetString(b);\n"
        "        }\n"
        "    }\n"
        "}\n"
    )
    (args.out_dir / f"{helper_name}.cs").write_text(helper_cs, encoding="utf-8")

    for idx, fname in enumerate(args.files):
        src_path = Path(fname)
        code = src_path.read_text(encoding="utf-8-sig")
        code = strip_comments(code)
        code = mask_sensitive_strings(code, helper_name, xor_key)
        code = rename_identifiers(code, mapping)
        (args.out_dir / f"m{idx:02d}.cs").write_text(code, encoding="utf-8")

    print(f"Obfuscated {len(args.files)} C# files into {args.out_dir}")


if __name__ == "__main__":
    main()
