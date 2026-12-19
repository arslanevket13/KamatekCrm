#!/usr/bin/env python3
"""local_worker_mcp.py - zero-dependency MCP stdio server for KamatekCRM.

Newline-delimited JSON-RPC 2.0 over stdin/stdout. Exactly five tools:
  codemap_locate, codemap_peek, local_batch_map,
  local_preflight_check, local_triage_log

All diagnostics go to stderr. stdout carries protocol messages only.
"""
from __future__ import annotations

import difflib
import json
import os
import re
import subprocess
import sys
import time
import urllib.error
import urllib.request
from collections import Counter
from pathlib import Path

SERVER_NAME = "kamatek-local-worker"
SERVER_VERSION = "2.0.0"
PROTOCOL_VERSION = "2024-11-05"

ROOT = Path(os.environ.get("KAMATEK_ROOT", Path(__file__).resolve().parent.parent)).resolve()
CODEMAP = ROOT / "scripts" / "codemap.py"
INDEX_FILE = ROOT / ".codemap" / "symbols.json"
LESSONS_FILE = ROOT / ".agents" / "memory" / "lessons-learned.md"
TEST_ROOT = ROOT / "KamatekCrm.Tests"

HEALTH_URL = os.environ.get("KAMATEK_WORKER_HEALTH", "http://127.0.0.1:9931/health")
WORKER_URL = os.environ.get(
    "KAMATEK_WORKER_URL", "http://127.0.0.1:9931/v1/chat/completions"
)

MAX_READ_BYTES = 4_000_000
PEEK_CAP = 120
BATCH_MAX_FILES = 8
MAP_TOTAL_CHARS = 48_000
MAP_CHUNK_CHARS = 32_000
MAP_MAX_CHUNKS_PER_FILE = 3
TRIAGE_MAX_LINES = 400
TRIAGE_TOP = 20
TRIAGE_PROMPT_CHARS = 24_000
BLOCKED_DIRS = {"bin", "obj", ".codemap"}
KINDS = {"class", "method", "cmd", "xaml", "event", "anchor", "dbwrite"}
CSharp_KEYWORDS = {
    "public", "private", "protected", "internal", "static", "readonly", "class",
    "interface", "enum", "record", "struct", "void", "string", "bool", "int",
    "long", "decimal", "double", "float", "task", "async", "await", "return",
    "get", "set", "new", "this", "base", "var", "using", "namespace", "true",
    "false", "null", "override", "virtual", "sealed", "partial", "where",
    "object", "func", "action", "value", "type",
}
MEMBER_HINTS = {
    ("Result", "ErrorMessage"): "Error",
    ("Result", "Message"): "Error",
    ("IDialogService", "ShowConfirmation"): "ShowConfirmationAsync",
    ("WorkspaceTabItem", "Content"): "ViewModel",
}

OFFLINE_MSG = "YEREL SUNUCU KAPALI (9931): scripts/start-local-worker.ps1 çalıştırılmalı."
LOADING_MSG = (
    "YEREL SUNUCU YÜKLENİYOR (9931): birkaç saniye sonra tekrar dene veya "
    "scripts/ensure-local-worker.ps1 çalıştır."
)


def log(message: str) -> None:
    try:
        print(f"[{SERVER_NAME}] {message}", file=sys.stderr, flush=True)
    except Exception:
        pass


def _clamp(value, low: int, high: int, default: int) -> int:
    try:
        number = int(value)
    except (TypeError, ValueError):
        number = default
    return max(low, min(high, number))


TOOLS = [
    {
        "name": "codemap_locate",
        "description": "Locate KamatekCRM symbols and files with the CodeMap index.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "Symbol or file text to search for."},
                "module": {"type": "string", "description": "Optional module slug filter, e.g. customers."},
                "kind": {"type": "string", "enum": sorted(KINDS), "description": "Optional symbol kind filter."},
                "top": {
                    "type": "integer",
                    "minimum": 1,
                    "maximum": 20,
                    "description": "Maximum hits to return (default 10).",
                },
            },
            "required": ["query"],
            "additionalProperties": False,
        },
    },
    {
        "name": "codemap_peek",
        "description": "Peek a bounded line range from one repository file (hard cap 120 lines).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "target": {"type": "string", "description": "RelPath:Start-End or a symbol name."},
                "pad": {
                    "type": "integer",
                    "minimum": 0,
                    "maximum": 40,
                    "description": "Extra context lines around the range (default 3).",
                },
                "max_lines": {
                    "type": "integer",
                    "minimum": 1,
                    "maximum": PEEK_CAP,
                    "description": "Hard line cap, never above 120 (default 120).",
                },
            },
            "required": ["target"],
            "additionalProperties": False,
        },
    },
    {
        "name": "local_batch_map",
        "description": (
            "Map 1-8 repo files with the local worker. >48000 chars auto map-reduce. "
            "fast=no thinking/0.1/550 tokens, deep=thinking/0.2/1200 tokens. "
            "Returns an exact actionable message when port 9931 is closed."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "relative_paths": {
                    "type": "array",
                    "items": {"type": "string"},
                    "minItems": 1,
                    "maxItems": BATCH_MAX_FILES,
                    "description": "1-8 repository-relative files (bin/obj/.codemap rejected).",
                },
                "goal": {
                    "type": "string",
                    "minLength": 1,
                    "description": "What to extract: flow, bindings, DB calls, risks, line ranges.",
                },
                "mode": {
                    "type": "string",
                    "enum": ["fast", "deep"],
                    "default": "fast",
                    "description": "fast=quick digest; deep=reasoned cross-module map.",
                },
            },
            "required": ["relative_paths", "goal"],
            "additionalProperties": False,
        },
    },
    {
        "name": "local_preflight_check",
        "description": (
            "Deterministic 0-cloud-token preflight: declarations, implementations, "
            "test mocks, missing members/enum values (CS1061/CS0117/CS0535) and "
            "relevant lessons; reminds G04 3-theme parity when Theme.*.xaml is touched."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "target_files": {
                    "type": "array",
                    "items": {"type": "string"},
                    "maxItems": 12,
                    "description": "Files you plan to edit (repo-relative or basename).",
                },
                "planned_symbols": {
                    "type": "array",
                    "items": {"type": "string"},
                    "maxItems": 25,
                    "description": "Types or Type.Member / Type.EnumValue you plan to use.",
                },
            },
            "required": ["target_files", "planned_symbols"],
            "additionalProperties": False,
        },
    },
    {
        "name": "local_triage_log",
        "description": (
            "Read a repo or %LocalAppData%\\KamatekCrm\\logs log, dedupe the last "
            "400 unique lines, focus on errors/warnings, and summarize locally. "
            "Falls back to a deterministic top-20 when the worker is offline."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "log_path": {
                    "type": "string",
                    "minLength": 1,
                    "description": "Log file under the repo or %LocalAppData%\\KamatekCrm\\logs.",
                },
                "focus": {
                    "type": "string",
                    "default": "errors",
                    "description": "errors, warnings, or a keyword/phrase.",
                },
            },
            "required": ["log_path"],
            "additionalProperties": False,
        },
    },
]


# --------------------------------------------------------------- codemap ----
def run_codemap(argv):
    if not CODEMAP.is_file():
        return f"codemap bulunamadi: {CODEMAP}"
    env = dict(os.environ)
    env["PYTHONIOENCODING"] = "utf-8"
    try:
        proc = subprocess.run(
            [sys.executable, str(CODEMAP)] + argv,
            cwd=str(ROOT),
            capture_output=True,
            timeout=120,
            env=env,
        )
    except subprocess.TimeoutExpired:
        return "codemap zaman asimi (120s)"
    except OSError as exc:
        return f"codemap calistirilamadi: {exc}"
    out = proc.stdout.decode("utf-8", "replace").strip()
    err = proc.stderr.decode("utf-8", "replace").strip()
    if err:
        log(f"codemap stderr: {err[:400]}")
    if proc.returncode != 0 and not out:
        return f"codemap hata (exit {proc.returncode}): {err or 'bilinmeyen'}"
    return out or "(bos cikti)"


def tool_locate(args):
    query = args.get("query")
    if isinstance(query, list):
        query = " ".join(str(item) for item in query)
    query = str(query or "").strip()
    if not query:
        raise ValueError("query zorunlu")
    argv = ["find", query]
    module = str(args.get("module") or "").strip()
    if module:
        argv += ["--module", module]
    kind = str(args.get("kind") or "").strip()
    if kind:
        if kind not in KINDS:
            raise ValueError(f"gecersiz kind: {kind}")
        argv += ["--kind", kind]
    top = _clamp(args.get("top", 10), 1, 20, 10)
    argv += ["--top", str(top)]
    return run_codemap(argv)


def tool_peek(args):
    target = str(args.get("target") or "").strip()
    if not target:
        raise ValueError("target zorunlu")
    pad = _clamp(args.get("pad", 3), 0, 40, 3)
    max_lines = _clamp(args.get("max_lines", PEEK_CAP), 1, PEEK_CAP, PEEK_CAP)
    return run_codemap(
        ["peek", target, "--pad", str(pad), "--max-lines", str(max_lines)]
    )


# ---------------------------------------------------------------- worker ----
def worker_status():
    try:
        with urllib.request.urlopen(HEALTH_URL, timeout=1.5) as response:
            body = response.read().decode("utf-8", "replace")
            try:
                data = json.loads(body or "{}")
            except ValueError:
                data = {}
            if response.status == 200 and str(data.get("status", "ok")).lower() == "ok":
                return "ok"
            return "loading"
    except urllib.error.HTTPError as exc:
        return "loading" if exc.code in (500, 503) else "down"
    except Exception:
        return "down"


def clean_text(text: str) -> str:
    text = re.sub(r"(?is)<think\b[^>]*>.*?</think\s*>", "", text)
    text = re.sub(r"(?is)\[start thinking\].*?\[/(?:start|end) thinking\]", "", text)
    text = re.sub(r"(?i)</?think[^>]*>", "", text)
    text = re.sub(r"(?i)\[(?:start|end) thinking\]", "", text)
    return text.strip()


def _post_worker(payload, timeout):
    request = urllib.request.Request(
        WORKER_URL,
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            body = response.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as exc:
        return "", "", None, f"HTTP {exc.code}"
    except urllib.error.URLError as exc:
        return "", "", None, f"baglanti yok ({exc.reason})"
    except (TimeoutError, OSError) as exc:
        return "", "", None, f"zaman asimi ({exc})"
    try:
        data = json.loads(body)
        choice = data["choices"][0]
        message = choice["message"]
        content = message["content"]
        reasoning = message.get("reasoning_content", "")
        finish = choice.get("finish_reason")
    except (ValueError, KeyError, IndexError, TypeError):
        return "", "", None, "gecersiz worker yaniti"
    if isinstance(content, list):
        content = "".join(
            str(part.get("text", "")) for part in content if isinstance(part, dict)
        )
    return str(content or ""), str(reasoning or ""), finish, None


def _text_of(content) -> str:
    if isinstance(content, list):
        content = "".join(
            str(part.get("text", "")) for part in content if isinstance(part, dict)
        )
    return clean_text(str(content or ""))


def dedupe_output_lines(text: str) -> str:
    seen = set()
    result = []
    for line in text.splitlines():
        key = re.sub(r"^\s*(?:[-*]|\d+[.)])\s*", "", line).strip().lower()
        if len(key) >= 40 and key in seen:
            continue
        if key:
            seen.add(key)
        result.append(line)
    return "\n".join(result).strip()


def call_worker(prompt: str, mode: str = "fast", max_tokens=None, timeout=None):
    deep = str(mode).lower() == "deep"
    payload = {
        "model": "local-worker",
        "messages": [{"role": "user", "content": prompt}],
        "temperature": 0.2 if deep else 0.1,
        "max_tokens": max_tokens or (1200 if deep else 550),
        "stream": False,
        "chat_template_kwargs": {"enable_thinking": deep},
    }
    wait = timeout or (120 if deep else 60)
    content, reasoning, finish, error = _post_worker(payload, wait)
    if error:
        return None, error
    text = dedupe_output_lines(_text_of(content))
    # Deep thinking can consume the whole 1200-token budget. Retry once with
    # thinking off so the caller still gets a useful 1200-token answer.
    needs_retry = deep and (
        not text
        or text.lower().startswith("thinking process")
        or (bool(reasoning) and len(text) < 400)
        or (finish == "length" and len(text) < 400)
    )
    if needs_retry:
        retry = dict(payload)
        retry["chat_template_kwargs"] = {"enable_thinking": False}
        content2, _reasoning2, _finish2, error2 = _post_worker(retry, wait)
        if error2 is None:
            text2 = dedupe_output_lines(_text_of(content2))
            if text2:
                text = text2
    return text or "(model bos yanit dondurdu)", None


# ----------------------------------------------------------------- paths ----
def resolve_repo_path(raw):
    text = str(raw or "").strip()
    if not text:
        raise ValueError("path zorunlu")
    candidate = Path(text)
    if not candidate.is_absolute():
        candidate = ROOT / candidate
    candidate = candidate.resolve()
    try:
        rel = candidate.relative_to(ROOT)
    except ValueError:
        raise ValueError("repo koku disindaki yollar reddedilir")
    if any(part.lower() in BLOCKED_DIRS for part in rel.parts):
        raise ValueError("bin/obj/.codemap yollari reddedilir")
    if not candidate.is_file():
        raise ValueError(f"dosya bulunamadi: {rel.as_posix()}")
    return candidate, rel.as_posix()


def read_limited(path, max_bytes=MAX_READ_BYTES):
    with path.open("rb") as handle:
        data = handle.read(max_bytes + 1)
    truncated = len(data) > max_bytes
    text = data[:max_bytes].decode("utf-8-sig", "replace")
    return text, truncated


def numbered_text(text: str) -> str:
    return "\n".join(f"{number:6d}| {line}" for number, line in enumerate(text.splitlines(), 1))


def numbered_chunks(text: str, limit: int):
    lines = text.splitlines()
    chunks = []
    current = []
    current_len = 0
    start = 1
    previous = 0
    for number, line in enumerate(lines, 1):
        rendered = f"{number:6d}| {line}"
        if len(rendered) + 1 > limit:
            if current:
                chunks.append((start, previous, "\n".join(current)))
                current = []
                current_len = 0
            offset = 0
            while offset < len(rendered):
                chunks.append((number, number, rendered[offset:offset + limit]))
                offset += limit
            start = number + 1
            previous = number
            continue
        if current and current_len + len(rendered) + 1 > limit:
            chunks.append((start, previous, "\n".join(current)))
            current = []
            current_len = 0
            start = number
        current.append(rendered)
        current_len += len(rendered) + 1
        previous = number
    if current:
        chunks.append((start, previous, "\n".join(current)))
    return chunks


def tool_batch_map(args):
    raw_paths = args.get("relative_paths")
    if isinstance(raw_paths, str):
        raw_paths = [raw_paths]
    if not isinstance(raw_paths, list) or not raw_paths:
        raise ValueError("relative_paths 1-8 dosya olmali")
    if len(raw_paths) > BATCH_MAX_FILES:
        raise ValueError(f"en fazla {BATCH_MAX_FILES} dosya kabul edilir")
    goal = str(args.get("goal") or "").strip()
    if not goal:
        raise ValueError("goal zorunlu")
    goal = goal[:800]
    mode = str(args.get("mode") or "fast").strip().lower()
    if mode not in ("fast", "deep"):
        mode = "fast"

    resolved = [resolve_repo_path(raw) for raw in raw_paths]

    status = worker_status()
    if status == "down":
        return OFFLINE_MSG
    if status == "loading":
        return LOADING_MSG

    files = []
    total_chars = 0
    for path, rel in resolved:
        text, truncated = read_limited(path)
        numbered = numbered_text(text)
        total_chars += len(numbered)
        files.append(
            {
                "rel": rel,
                "numbered": numbered,
                "lines": len(text.splitlines()),
                "truncated": truncated,
            }
        )

    strategy = "map-reduce" if total_chars > MAP_TOTAL_CHARS else "single-pass"
    header = (
        f"# Batch Map ({mode}, {strategy}) - {len(files)} dosya, {total_chars} karakter\n"
        f"# Hedef: {goal}\n"
    )

    if total_chars <= MAP_TOTAL_CHARS:
        parts = [
            "KAMATEK CRM - DOSYA HARITASI",
            f"HEDEF: {goal}",
            f"MOD: {mode}",
            f"DOSYALAR: {len(files)}",
            f"TOPLAM: {total_chars} karakter",
            "",
        ]
        for item in files:
            parts.append(
                f"=== FILE: {item['rel']} | satir 1-{item['lines']} ==="
            )
            parts.append(item["numbered"])
            if item["truncated"]:
                parts.append("[not: dosya 4MB sinirinda kesildi]")
            parts.append("")
        parts.append(
            "GOREV: Sembolleri, sorumluluklari, DB/binding cagrilarini, "
            "capraz modul akisini, riskleri ve kesin satir araliklarini cikar. "
            "En fazla 14 kisa madde. Dusunme yazma."
        )
        brief, error = call_worker("\n".join(parts), mode)
        if brief is None:
            return f"YEREL SUNUCU HATASI (9931): {error}. scripts/ensure-local-worker.ps1 calistir."
        return header + "\n" + brief

    max_chunks = 8 if len(files) == 1 else MAP_MAX_CHUNKS_PER_FILE
    digests = []
    for item in files:
        chunks = numbered_chunks(item["numbered"], MAP_CHUNK_CHARS)
        if not chunks:
            digests.append((item["rel"], "(bos dosya)"))
            continue
        pieces = []
        for first, last, body in chunks[:max_chunks]:
            prompt = (
                "KAMATEK CRM - PARCA HARITASI\n"
                f"Dosya: {item['rel']}\n"
                f"Satir: {first}-{last} (bastaki sayilar gercek 1-tabanli satir numaralaridir)\n"
                f"Hedef: {goal}\n"
                "Gorev: Bu parcadaki sembolleri, sorumluluklari, DB/binding cagrilarini, "
                "riskleri ve kesin satir araliklarini cikar. Her madde benzersiz; "
                "en fazla 10 kisa madde. Dusunme yazma.\n\n```\n"
                + body
                + "\n```"
            )
            brief, error = call_worker(prompt, mode)
            if brief is None:
                return f"YEREL SUNUCU HATASI (9931): {error}. scripts/ensure-local-worker.ps1 calistir."
            pieces.append(f"### satir {first}-{last}\n{brief}")
        if len(chunks) > max_chunks:
            pieces.append(
                f"[not: {len(chunks) - max_chunks} parca sinir nedeniyle atlandi]"
            )
        digests.append((item["rel"], "\n".join(pieces)))

    reduce_parts = [
        "KAMATEK CRM - MAP-REDUCE SENTEZ",
        f"HEDEF: {goal}",
        f"MOD: {mode}",
        "",
    ]
    budget = 40_000
    for rel, digest in digests:
        take = digest[: max(2_000, budget // max(1, len(digests)))]
        budget -= len(take)
        reduce_parts.append(f"## FILE: {rel}\n{take}")
        if budget <= 0:
            reduce_parts.append("[not: sentez butcesi doldu; bazi ozetler kirpildi]")
            break
    reduce_parts.append(
        "GOREV: Dosya ozetlerini tek haritada birlestir. Tekrar eden maddeleri "
        "birlestir; her madde benzersiz olsun. Capraz modul akisini, sembol -> "
        "satir araligini, DB/binding cagrilarini, 2-5 riski ve eksik kenarlari yaz. "
        "En fazla 14 kisa madde. Dusunme yazma."
    )
    brief, error = call_worker("\n".join(reduce_parts), mode)
    if brief is None:
        return f"YEREL SUNUCU HATASI (9931): {error}. scripts/ensure-local-worker.ps1 calistir."
    return header + "\n" + brief


# -------------------------------------------------------------- preflight ---
def load_symbol_index():
    if not INDEX_FILE.is_file():
        if not CODEMAP.is_file():
            return {}
        try:
            subprocess.run(
                [sys.executable, str(CODEMAP), "build", "--quiet"],
                cwd=str(ROOT),
                capture_output=True,
                timeout=120,
            )
        except (OSError, subprocess.TimeoutExpired) as exc:
            log(f"codemap build failed: {exc}")
            return {}
    try:
        with INDEX_FILE.open("r", encoding="utf-8") as handle:
            data = json.load(handle)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError) as exc:
        log(f"index read failed: {exc}")
        return {}


def iter_index_symbols(index):
    files = index.get("files", {}) if isinstance(index, dict) else {}
    if not isinstance(files, dict):
        return
    for rel, info in files.items():
        if not isinstance(info, dict):
            continue
        symbols = info.get("symbols", [])
        if not isinstance(symbols, list):
            continue
        for symbol in symbols:
            if isinstance(symbol, dict):
                yield str(rel), symbol


_TEST_CACHE = {"ts": 0.0, "files": []}
_EXTRA_CACHE = {"ts": 0.0, "files": []}


def _scan_cs_root(root):
    files = []
    if not root.is_dir():
        return files
    for path in root.rglob("*.cs"):
        if any(part.lower() in BLOCKED_DIRS for part in path.parts):
            continue
        try:
            if path.stat().st_size > 2_000_000:
                continue
            text = path.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        files.append((path.relative_to(ROOT).as_posix(), text))
    return files


def get_extra_files():
    """Cover repo roots that codemap.py does not index (e.g. the API project)."""
    now = time.time()
    if now - _EXTRA_CACHE["ts"] < 5.0:
        return _EXTRA_CACHE["files"]
    files = _scan_cs_root(ROOT / "KamatekCrm.API")
    _EXTRA_CACHE["ts"] = now
    _EXTRA_CACHE["files"] = files
    return files


def get_test_files():
    now = time.time()
    if now - _TEST_CACHE["ts"] < 5.0:
        return _TEST_CACHE["files"]
    files = []
    if TEST_ROOT.is_dir():
        for path in TEST_ROOT.rglob("*.cs"):
            if any(part.lower() in BLOCKED_DIRS for part in path.parts):
                continue
            try:
                if path.stat().st_size > 2_000_000:
                    continue
                text = path.read_text(encoding="utf-8-sig", errors="replace")
            except OSError:
                continue
            files.append((path.relative_to(ROOT).as_posix(), text))
    _TEST_CACHE["ts"] = now
    _TEST_CACHE["files"] = files
    return files


def normalize_type(symbol: str) -> str:
    base = re.sub(r"<.*>", "", str(symbol or "")).strip()
    return base.split(".")[-1].strip()


def _line_of(text: str, position: int) -> int:
    return text.count("\n", 0, position) + 1


def find_type_decls(type_name: str, index):
    hits = []
    for rel, symbol in iter_index_symbols(index):
        if symbol.get("kind") in ("class", "record", "struct", "interface", "enum") and symbol.get("name") == type_name:
            try:
                start = int(symbol.get("start", 0))
                end = int(symbol.get("end", start))
            except (TypeError, ValueError):
                continue
            hits.append((rel, start, end, str(symbol.get("sig", ""))))
    if hits:
        return _unique_decls(hits)
    pattern = re.compile(
        r"\b(?:class|interface|enum|record|struct)\s+" + re.escape(type_name) + r"\b[^\n{]*"
    )
    for rel, text in get_test_files() + get_extra_files():
        for match in pattern.finditer(text):
            line = _line_of(text, match.start())
            hits.append((rel, line, line, match.group(0).strip()))
    return _unique_decls(hits)


def _unique_decls(hits):
    seen = set()
    result = []
    for item in hits:
        key = (item[0], item[1])
        if key in seen:
            continue
        seen.add(key)
        result.append(item)
    return result


def _decl_kind(sig: str) -> str:
    match = re.search(r"\b(interface|enum|record|struct|class)\b", sig)
    return match.group(1) if match else "class"


def _format_decls(decls) -> str:
    return ", ".join(f"{rel}:{start}" for rel, start, _end, _sig in decls[:4])


def _format_hits(hits) -> str:
    return ", ".join(f"{rel}:{line}" for rel, line in hits[:6])


def find_app_impls(type_name: str, index):
    pattern = re.compile(r":\s*[^;{]*\b" + re.escape(type_name) + r"\b")
    hits = []
    for rel, symbol in iter_index_symbols(index):
        if symbol.get("kind") not in ("class", "record", "struct") or symbol.get("name") == type_name:
            continue
        sig = str(symbol.get("sig", ""))
        if not pattern.search(sig):
            continue
        try:
            hits.append((rel, int(symbol.get("start", 0))))
        except (TypeError, ValueError):
            continue
    impl_pattern = re.compile(
        r"\b(?:class|record|struct)\s+\w+\s*(?:<[^>{]*>)?\s*:\s*[^;{]*\b"
        + re.escape(type_name)
        + r"\b"
    )
    for rel, text in get_extra_files():
        for match in impl_pattern.finditer(text):
            hits.append((rel, _line_of(text, match.start())))
    seen = set()
    unique = []
    for item in hits:
        if item not in seen:
            seen.add(item)
            unique.append(item)
    return unique


def find_test_impls(type_name: str):
    pattern = re.compile(
        r"\b(?:class|record|struct)\s+\w+\s*(?:<[^>{]*>)?\s*:\s*[^;{]*\b"
        + re.escape(type_name)
        + r"\b"
    )
    hits = []
    for rel, text in get_test_files():
        for match in pattern.finditer(text):
            hits.append((rel, _line_of(text, match.start())))
    return hits


def find_test_mocks(type_name: str):
    pattern = re.compile(
        r"\b(?:Mock|Substitute\.For)\s*<\s*" + re.escape(type_name) + r"\s*>"
    )
    hits = []
    for rel, text in get_test_files():
        for match in pattern.finditer(text):
            hits.append((rel, _line_of(text, match.start())))
    return hits


def _body_text(rel: str, start: int, end: int, cache):
    if rel not in cache:
        try:
            cache[rel] = (ROOT / rel).read_text(
                encoding="utf-8-sig", errors="replace"
            ).splitlines()
        except OSError:
            cache[rel] = []
    lines = cache[rel]
    if not lines or start < 1:
        return ""
    return "\n".join(lines[start - 1:max(start - 1, end)])


def _member_line(rel: str, start: int, end: int, member: str, cache):
    body = _body_text(rel, start, end, cache)
    if not body:
        return None
    match = re.search(r"\b" + re.escape(member) + r"\b", body)
    if not match:
        return None
    return start + body.count("\n", 0, match.start())


def _suggest_member(type_name: str, member: str, bodies) -> list:
    names = set()
    for body in bodies:
        names.update(re.findall(r"\b[A-Za-z_][A-Za-z0-9_]*\b", body))
    names = {name for name in names if len(name) > 2 and name.lower() not in CSharp_KEYWORDS}
    ordered = []
    hint = MEMBER_HINTS.get((type_name, member))
    if hint:
        ordered.append(hint)
    low = member.lower()
    ordered.extend(
        name for name in names if name.lower().startswith(low) or low.startswith(name.lower())
    )
    ordered.extend(difflib.get_close_matches(member, sorted(names), n=6, cutoff=0.45))
    result = []
    seen = set()
    for name in ordered:
        key = name.lower()
        if name in names and key not in seen:
            seen.add(key)
            result.append(name)
        if len(result) >= 4:
            break
    return result


def _enum_values(decls, cache) -> list:
    values = []
    for rel, start, end, _sig in decls[:2]:
        body = _body_text(rel, start, end, cache)
        for match in re.finditer(
            r"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*(?:=\s*[^,\n]+)?\s*,?\s*$", body, re.M
        ):
            name = match.group(1)
            if name.lower() not in CSharp_KEYWORDS and name not in values:
                values.append(name)
    return values


def check_symbol(raw, index):
    text = str(raw or "").strip()
    if not text:
        return None
    type_part, member = (text.rsplit(".", 1) if "." in text else (text, None))
    type_name = normalize_type(type_part)
    if not type_name:
        return None
    if member:
        member = member.split("(")[0].strip()
    decls = find_type_decls(type_name, index)
    if not decls:
        return f"- {text}: BULUNAMADI/EXTERNAL (index + testlerde tip yok; NuGet/harici olabilir)"
    kind = _decl_kind(decls[0][3])
    cache = {}
    if member:
        found = []
        bodies = []
        for rel, start, end, _sig in decls:
            bodies.append(_body_text(rel, start, end, cache))
            line = _member_line(rel, start, end, member, cache)
            if line:
                found.append(f"{rel}:{line}")
        if found:
            return f"- {text}: VAR ({', '.join(found[:3])}) | tip={_format_decls(decls)}"
        suggestions = _suggest_member(type_name, member, bodies)
        hint = f"; oneri: {', '.join(suggestions)}" if suggestions else ""
        return (
            f"- {text}: EKSIK (CS1061/CS0117 riski){hint} | tip={_format_decls(decls)}"
        )

    impls = find_app_impls(type_name, index)
    test_impls = find_test_impls(type_name)
    mocks = find_test_mocks(type_name)
    line = f"- {text} [{kind}] decl={_format_decls(decls)}; impl={len(impls)}"
    if impls:
        line += f" [{_format_hits(impls)}]"
    if test_impls:
        line += f"; test_impl={len(test_impls)} [{_format_hits(test_impls)}]"
    line += f"; test_mocks={len(mocks)}"
    if mocks:
        line += f" [{_format_hits(mocks)}]"
    if kind == "interface" and not impls and not test_impls:
        line += " | CS0535 riski: implementasyon yok"
    if kind == "enum":
        values = _enum_values(decls, cache)
        if values:
            line += f"; values={len(values)} [{', '.join(values[:10])}]"
    return line


def _is_under(path, root) -> bool:
    try:
        path.relative_to(root)
        return True
    except ValueError:
        return str(path).lower().startswith(str(root).lower().rstrip("\\/") + os.sep)


def resolve_target_name(raw, index):
    text = str(raw or "").strip()
    if not text:
        return "", False
    try:
        _path, rel = resolve_repo_path(text)
        return rel, True
    except ValueError:
        pass
    if Path(text).is_absolute():
        return text, False
    norm = text.replace("\\", "/").lstrip("./")
    matches = []
    for rel in (index.get("files", {}) if isinstance(index, dict) else {}):
        rel_text = str(rel).replace("\\", "/")
        if rel_text == norm or rel_text.endswith("/" + norm) or rel_text.split("/")[-1] == norm:
            matches.append(rel_text)
    for rel, _text in get_test_files() + get_extra_files():
        rel_text = rel.replace("\\", "/")
        if rel_text == norm or rel_text.endswith("/" + norm) or rel_text.split("/")[-1] == norm:
            matches.append(rel_text)
    matches = sorted(set(matches))
    if len(matches) == 1:
        return matches[0], True
    return text, False


def _is_theme(rel: str) -> bool:
    low = str(rel).lower().replace("\\", "/")
    name = low.rsplit("/", 1)[-1]
    return name.startswith("theme.") and name.endswith(".xaml")


def relevant_lessons(targets, planned):
    if not LESSONS_FILE.is_file():
        return ["- (lessons-learned.md yok; once .agents/memory/lessons-learned.md olustur)"]
    context = " ".join(list(targets) + list(planned)).lower()
    target_text = " ".join(targets).lower().replace("\\", "/")
    selected = []
    try:
        lines = LESSONS_FILE.read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError as exc:
        return [f"- (lessons okunamadi: {exc})"]
    for line in lines:
        stripped = line.strip()
        if not stripped.startswith("- "):
            continue
        tag_match = re.search(r"\[([^\]]+)\]", stripped)
        if not tag_match:
            continue
        tag = tag_match.group(1).lower()
        relevant = False
        if "cs1061/result" in tag:
            relevant = "result" in context
        elif "cs1061/dialog" in tag:
            relevant = "dialog" in context
        elif "cs1061/tabs" in tag:
            relevant = "tab" in context or "workspace" in context
        elif "cs0117/enum" in tag:
            line_low = stripped.lower()
            relevant = (
                ("customerdocumentcategory" in context and "customerdocumentcategory" in line_low)
                or ("symbolregular" in context and "symbolregular" in line_low)
                or ("enum" in context and "enum" in line_low)
            )
        elif "cs0535/mocks" in tag:
            relevant = any(
                str(item).strip().lower().startswith("i") and len(str(item).strip()) > 1
                for item in planned
            ) or "test" in context or "mock" in context
        elif "g04/themes" in tag:
            relevant = "themes" in target_text or ".xaml" in target_text
        elif "dpi/1366" in tag:
            relevant = (
                ".xaml" in target_text
                or "/views/" in target_text
                or "window" in target_text
            )
        elif "db/scale" in tag:
            relevant = any(
                key in target_text
                for key in ("viewmodel", "service", "infrastructure", "database", "db")
            )
        elif "dms/sync" in tag:
            dms_context = target_text + " " + " ".join(str(item) for item in planned).lower()
            relevant = any(
                key in dms_context
                for key in ("document", "pdf", "attachment", "servicejob", "customer", "timeline", "dms")
            )
        if relevant:
            selected.append(stripped)
    if not selected:
        return ["- (bu hedefe ozel ders yok; genel preflight gecerli)"]
    return selected


def tool_preflight_check(args):
    raw_targets = args.get("target_files") or []
    if isinstance(raw_targets, str):
        raw_targets = [raw_targets]
    raw_symbols = args.get("planned_symbols") or []
    if isinstance(raw_symbols, str):
        raw_symbols = [raw_symbols]
    if not isinstance(raw_targets, list):
        raise ValueError("target_files liste olmali")
    if not isinstance(raw_symbols, list):
        raise ValueError("planned_symbols liste olmali")

    index = load_symbol_index()
    targets = []
    missing = []
    for raw in raw_targets[:12]:
        if not str(raw or "").strip():
            continue
        resolved, found = resolve_target_name(raw, index)
        if resolved and resolved not in targets:
            targets.append(resolved)
        if not found:
            missing.append(str(raw))

    symbol_lines = []
    for raw in raw_symbols[:25]:
        if not str(raw or "").strip():
            continue
        line = check_symbol(raw, index)
        if line:
            symbol_lines.append(line)

    lesson_lines = relevant_lessons(targets, [str(item) for item in raw_symbols])

    warnings = []
    if any(_is_theme(rel) for rel in targets):
        warnings.append(
            "G04: Theme.*.xaml dokunuluyor; her yeni x:Key PremiumLight + "
            "MidnightDark + Glassmorphism ucunde birebir ve >=4.5:1 olmali; "
            "0 sabit #hex, 0 ham emoji."
        )
    if missing:
        warnings.append("Hedef bulunamadi: " + ", ".join(missing[:6]))
    if not index:
        warnings.append("CodeMap index yok/okunamadi; preflight yalnizca test taramasi yapti.")

    out = ["PREFLIGHT (deterministic; codemap index + lessons; 0 bulut tokeni)"]
    out.append("Hedefler:")
    out.extend([f"- {rel}" for rel in targets] or ["- (yok)"])
    out.append("Semboller:")
    out.extend(symbol_lines or ["- (planlanan sembol yok)"])
    out.append("Dersler:")
    out.extend(lesson_lines)
    out.append("Uyarilar:")
    out.extend([f"- {item}" for item in warnings] or ["- yok"])
    return "\n".join(out)


# ----------------------------------------------------------------- triage ---
def _line_priority(line: str) -> int:
    low = line.lower()
    if any(key in low for key in ("fatal", "critical", "unhandled", "crash")):
        return 0
    if any(key in low for key in ("error", "exception", "fail", "hata")):
        return 1
    if "warn" in low or "uyar" in low:
        return 2
    return 3


def _apply_focus(lines, focus: str):
    text = str(focus or "").strip().lower()
    if not text or text in ("all", "hepsi", "tumu", "tümü"):
        return lines
    if "error" in text or "hata" in text:
        hits = [line for line in lines if _line_priority(line) <= 1]
        return hits or lines
    if "warn" in text or "uyar" in text:
        hits = [line for line in lines if _line_priority(line) == 2]
        return hits or lines
    keys = [key for key in re.split(r"[\s,;]+", text) if len(key) >= 3]
    if keys:
        hits = [line for line in lines if any(key in line.lower() for key in keys)]
        return hits or lines
    return lines


def dedupe_last(lines, limit):
    seen = set()
    kept = []
    for line in reversed(lines):
        if line in seen:
            continue
        seen.add(line)
        kept.append(line)
        if len(kept) >= limit:
            break
    kept.reverse()
    return kept


def resolve_log_path(raw):
    text = str(raw or "").strip()
    if not text:
        raise ValueError("log_path zorunlu")
    candidate = Path(os.path.expandvars(os.path.expanduser(text)))
    if not candidate.is_absolute():
        candidate = ROOT / candidate
    candidate = candidate.resolve()

    roots = [ROOT]
    local_appdata = os.environ.get("LOCALAPPDATA")
    if local_appdata:
        roots.append((Path(local_appdata) / "KamatekCrm" / "logs").resolve())
    if not any(_is_under(candidate, root) for root in roots):
        raise ValueError(
            "log_path repo veya %LocalAppData%\\KamatekCrm\\logs altinda olmali"
        )
    try:
        rel = candidate.relative_to(ROOT)
    except ValueError:
        pass
    else:
        if any(part.lower() in BLOCKED_DIRS for part in rel.parts):
            raise ValueError("bin/obj/.codemap log yollari reddedilir")

    if candidate.is_dir():
        logs = sorted(
            candidate.glob("*.log"), key=lambda item: item.stat().st_mtime, reverse=True
        )
        if logs:
            candidate = logs[0]
    if not candidate.is_file():
        parent = candidate.parent
        if parent.is_dir():
            logs = sorted(
                parent.glob("*.log"), key=lambda item: item.stat().st_mtime, reverse=True
            )
            if logs:
                candidate = logs[0]
        if not candidate.is_file():
            raise ValueError(f"log bulunamadi: {candidate}")
    return candidate


def tool_triage_log(args):
    path = resolve_log_path(args.get("log_path"))
    focus = str(args.get("focus") or "errors").strip()[:120]
    text, truncated = read_limited(path, 2_000_000)
    lines = [line.rstrip() for line in text.splitlines() if line.strip()]
    if not lines:
        raise ValueError("log bos")
    unique = dedupe_last(lines, TRIAGE_MAX_LINES)
    focused = _apply_focus(unique, focus)
    counts = Counter(focused or unique)
    last_index = {}
    for index, line in enumerate(lines):
        last_index[line] = index

    status = worker_status()
    if status == "ok":
        buffer = []
        used = 0
        for number, line in enumerate(focused, 1):
            entry = f"{number:3d}| {line[:300]}"
            if used + len(entry) + 1 > TRIAGE_PROMPT_CHARS:
                break
            buffer.append(entry)
            used += len(entry) + 1
        prompt = (
            "Bu log satirlarini triyaj et. Odak: "
            + focus
            + ". Tekrarlari ve en onemli 20 sorunu onem sirasina gore grupla. "
            "Her madde: kisa neden + oneri; satir numaralarini kullan. "
            "Dusunme yazma.\n\n"
            + "\n".join(buffer)
        )
        brief, error = call_worker(prompt, "fast", 550, 60)
        if brief is not None:
            return (
                f"# Log triyaji: {path.name} ({len(lines)} satir, "
                f"{len(set(lines))} tekil, odak={focus})\n\n{brief}"
            )
    else:
        error = "worker kapali" if status == "down" else "worker yukleniyor"

    ranked = sorted(
        counts.items(),
        key=lambda item: (
            _line_priority(item[0]),
            -item[1],
            -last_index.get(item[0], 0),
            item[0],
        ),
    )
    output = [
        f"[deterministik triyaj] {path.name} | toplam={len(lines)} "
        f"tekil={len(set(lines))} odak={focus} | model={error}",
    ]
    if truncated:
        output.append("[not: log 2MB sinirinda kesildi]")
    for number, (line, count) in enumerate(ranked[:TRIAGE_TOP], 1):
        output.append(f"{number:2d}. ({count}x) {line[:300]}")
    return "\n".join(output)


HANDLERS = {
    "codemap_locate": tool_locate,
    "codemap_peek": tool_peek,
    "local_batch_map": tool_batch_map,
    "local_preflight_check": tool_preflight_check,
    "local_triage_log": tool_triage_log,
}


# --------------------------------------------------------------- protocol ---
def send(message):
    sys.stdout.write(
        json.dumps(message, ensure_ascii=False, separators=(",", ":")) + "\n"
    )
    sys.stdout.flush()


def error_response(message_id, code, text):
    return {
        "jsonrpc": "2.0",
        "id": message_id,
        "error": {"code": code, "message": text},
    }


def tool_result(text, is_error=False):
    return {
        "content": [{"type": "text", "text": text}],
        "isError": bool(is_error),
    }


def handle(message):
    if not isinstance(message, dict):
        return error_response(None, -32600, "invalid request")
    has_id = "id" in message
    message_id = message.get("id")
    method = message.get("method")
    if not isinstance(method, str) or not method:
        if has_id:
            return error_response(message_id, -32600, "invalid request")
        return None

    if method == "initialize":
        params = message.get("params") or {}
        result = {
            "protocolVersion": params.get("protocolVersion") or PROTOCOL_VERSION,
            "capabilities": {"tools": {}},
            "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
        }
        return {"jsonrpc": "2.0", "id": message_id, "result": result} if has_id else None

    if method == "ping":
        return {"jsonrpc": "2.0", "id": message_id, "result": {}} if has_id else None

    if method == "tools/list":
        return (
            {"jsonrpc": "2.0", "id": message_id, "result": {"tools": TOOLS}}
            if has_id
            else None
        )

    if method == "tools/call":
        params = message.get("params") or {}
        name = params.get("name")
        arguments = params.get("arguments") or {}
        handler = HANDLERS.get(name)
        if handler is None:
            if has_id:
                return error_response(message_id, -32602, f"unknown tool: {name}")
            return None
        if not isinstance(arguments, dict):
            return (
                error_response(message_id, -32602, "arguments must be an object")
                if has_id
                else None
            )
        try:
            text = handler(arguments)
            result = tool_result(text, False)
        except ValueError as exc:
            result = tool_result(str(exc), True)
        except Exception as exc:  # keep the server alive
            log(f"tool {name} failed: {exc!r}")
            result = tool_result(f"arac hatasi: {exc}", True)
        return {"jsonrpc": "2.0", "id": message_id, "result": result} if has_id else None

    if method.startswith("notifications/"):
        return None

    if has_id:
        return error_response(message_id, -32601, f"method not found: {method}")
    return None


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass
    log(f"start root={ROOT} worker={WORKER_URL}")
    for raw in sys.stdin.buffer:
        line = raw.decode("utf-8", "replace").strip()
        if not line:
            continue
        try:
            message = json.loads(line)
        except ValueError as exc:
            log(f"parse error: {exc}")
            send(error_response(None, -32700, "parse error"))
            continue
        if isinstance(message, list):
            responses = []
            for item in message:
                response = handle(item)
                if response is not None:
                    responses.append(response)
            if responses:
                send(responses)
        else:
            response = handle(message)
            if response is not None:
                send(response)
    log("stdin closed")


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
    except Exception as exc:
        log(f"fatal: {exc!r}")
        raise SystemExit(1)
