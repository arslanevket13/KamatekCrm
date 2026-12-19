#!/usr/bin/env python3
"""codemap.py — zero-dependency CodeMap & symbol line indexer (KamatekCRM).

Usage:
  python scripts/codemap.py build [--quiet]
  python scripts/codemap.py find <query...> [--module <slug>] [--kind <k>] [--top 15]
  python scripts/codemap.py peek <RelPath:Start-End | SymbolName> [--pad 5] [--max-lines 80]
  python scripts/codemap.py module <ModuleSlug>
  python scripts/codemap.py stale-check
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
INDEX_DIR = ROOT / ".codemap"
INDEX_FILE = INDEX_DIR / "symbols.json"
MODULE_DIR = ROOT / "docs" / "codemap" / "modules"

SCAN_ROOTS = [
    "KamatekCRM",
    "KamatekCrm.Application",
    "KamatekCrm.Infrastructure",
    "KamatekCrm.Shared",
]
SKIP_DIRS = {
    "bin", "obj", ".vs", "Migrations", "graphify-out",
    ".codemap", "TestResults", "PostgresRuntime", "node_modules", ".git",
}
CODE_EXT = {".cs", ".xaml"}
MAX_INDEXED_LINE = 400000  # safety valve

# ---------------------------------------------------------------- folding ---
_FOLD = str.maketrans({
    "İ": "i", "I": "i", "ı": "i", "Î": "i", "î": "i",
    "Ş": "s", "ş": "s", "Ğ": "g", "ğ": "g", "Ü": "u", "ü": "u",
    "Ö": "o", "ö": "o", "Ç": "c", "ç": "c", "Â": "a", "â": "a",
})


def fold(text: str) -> str:
    return text.translate(_FOLD).lower()


# ------------------------------------------------------------- modül eşleme --
MODULES = {
    "shell-nav": [
        "mainviewmodel", "maincontentviewmodel", "mainwindow", "app.xaml",
        "workspacetabengine", "workspacetablauncher", "workspacetabservice",
        "eventaggregator", "navigationservice", "toastservice", "themeservice",
        "detachedmodulewindow",
    ],
    "customers-dms": [
        "customer", "customerdetail", "customeradd", "customerdocument",
        "dms", "customerreadservice", "customerappservice", "customercodegenerator",
        "customeractivity",
    ],
    "repair-list": [
        "repairlist", "servicejobevidence", "deliverygate", "bench",
        "servicejobcommandservice", "repairstatus", "servicestatuspolicy",
        "handover", "deliveryeditor",
    ],
    "fault-ticket": [
        "faultticket", "deviceprofile", "repeatrepair", "faultticketviewmodel",
    ],
    "service-jobs": [
        "servicejob", "newservicejob", "workorderworkspace", "scheduleplanning",
        "workorderintelligence", "routeplanning", "fieldjoblist",
    ],
    "quotes": [
        "quote", "quotation", "projectquote", "standardquote", "pdfservice",
        "quotationlauncher", "projectquoteeditor",
    ],
    "interactions-agenda": [
        "customerinteraction", "interaction", "manageragenda", "agenda",
        "interactioneventnotifier", "activitytimeline",
    ],
    "inventory-finance": [
        "inventory", "product", "stockcount", "stock", "purchas", "directsales",
        "finance", "transaction", "supplier", "retailtransaction", "return",
        "barcode",
    ],
}

MODULE_EXCLUDES = {
    "customers-dms": ["interaction", "quot", "invoice", "purchas", "servicejob"],
    "repair-list": ["workorderworkspace", "faultticket", "quotation", "benchmark"],
    "fault-ticket": ["workorderworkspace", "repairlist", "benchmark"],
    "service-jobs": ["repairlist", "faultticket", "customerinteraction"],
    "quotes": ["stockcount", "purchas", "benchmark"],
    "interactions-agenda": ["faultticket", "deviceprofile", "benchmark"],
    "inventory-finance": ["customerdocument", "faultticket", "benchmark"],
    "shell-nav": ["benchmark"],
}

# Manual curation of the 7 rows each module table must surface first.
MODULE_PRIMARY = {
    "shell-nav": ["MainWindow", "MainViewModel", "MainContentViewModel",
                  "WorkspaceTabEngine", "WorkspaceTabLauncher", "EventAggregator",
                  "NavigationService"],
    "customers-dms": ["CustomersView", "CustomersViewModel", "CustomerDetailView",
                      "CustomerDetailViewModel", "CustomerAppService",
                      "CustomerReadService", "CustomerDocumentService"],
    "repair-list": ["RepairListView", "RepairListViewModel", "ServiceJobCommandService",
                    "ServiceJobReadService", "ServiceJobEvidence",
                    "DeliveryEditorViewModel", "DeliveryEditorWindow"],
    "fault-ticket": ["FaultTicketView", "FaultTicketWindow", "FaultTicketViewModel",
                     "DeviceProfileData", "SaveFaultTicket"],
    "service-jobs": ["ServiceJobsView", "ServiceJobViewModel", "WorkOrderWorkspaceView",
                     "WorkOrderWorkspaceViewModel", "NewServiceJobView",
                     "SchedulePlanningViewModel", "CompleteDeliveryAsync"],
    "quotes": ["QuoteListView", "QuoteListViewModel", "ProjectQuoteEditorWindow",
               "ProjectQuoteEditorViewModel", "WorkOrderQuotationViewModel",
               "PdfService", "GenerateWorkOrderQuotationPdf"],
    "interactions-agenda": ["CustomerInteractionsView", "CustomerInteractionsViewModel",
                            "ManagerAgendaView", "ManagerAgendaViewModel",
                            "CustomerInteractionCommandService",
                            "CustomerInteractionReadService", "InteractionEventNotifier"],
    "inventory-finance": ["ProductsView", "ProductViewModel", "StockCountView",
                          "StockCountViewModel", "PurchasingViewModel", "FinanceViewModel",
                          "InventoryDomainService"],
}

# --------------------------------------------------------------- masking ----
def mask_csharp(text: str) -> str:
    """Blank out comments/strings (keeping newlines + delimiters) for braces."""
    out = list(text)
    n = len(text)

    def blank(a: int, b: int) -> None:
        for k in range(max(0, a), min(b, n)):
            if out[k] not in "\r\n":
                out[k] = " "

    i = 0
    while i < n:
        c = text[i]
        if c == "/" and i + 1 < n:
            if text[i + 1] == "/":
                j = text.find("\n", i)
                j = n if j < 0 else j
                blank(i, j)
                i = j
                continue
            if text[i + 1] == "*":
                j = text.find("*/", i + 2)
                j = n if j < 0 else j + 2
                blank(i, j)
                i = j
                continue
        if c == '"':
            if text.startswith('"""', i):
                j = text.find('"""', i + 3)
                j = n if j < 0 else j + 3
                blank(i + 3, max(i + 3, j - 3))
                i = j
                continue
            if i > 0 and text[i - 1] == "@":
                j = i + 1
                while j < n:
                    if text[j] == '"':
                        if j + 1 < n and text[j + 1] == '"':
                            j += 2
                            continue
                        break
                    j += 1
                blank(i + 1, j)
                i = j + 1
                continue
            j = i + 1
            while j < n:
                if text[j] == "\\":
                    j += 2
                    continue
                if text[j] in '"\n':
                    break
                j += 1
            blank(i + 1, j)
            i = j + 1
            continue
        if c == "'":
            j = i + 1
            while j < n and j < i + 8 and text[j] != "\n":
                if text[j] == "\\":
                    j += 2
                    continue
                if text[j] == "'":
                    break
                j += 1
            if j < n and text[j] == "'":
                blank(i + 1, j)
                i = j + 1
                continue
            i += 1
            continue
        i += 1
    return "".join(out)


_RX_XML_COMMENT = re.compile(r"<!--.*?-->", re.S)


def mask_xaml(text: str) -> str:
    return _RX_XML_COMMENT.sub(
        lambda m: re.sub(r"[^\n]", " ", m.group(0)), text
    )


# ---------------------------------------------------------------- C# parse ---
RX_TYPE = re.compile(
    r"^\s*(?:\[[^\]]*\]\s*)*"
    r"(?:(?:public|private|protected|internal|static|abstract|sealed|partial|"
    r"unsafe|file|readonly|ref)\s+)*"
    r"(?P<kind>class|record|interface|enum|struct)\s+(?P<name>[A-Za-z_]\w*)"
)
RX_METHOD = re.compile(
    r"^\s*(?P<mods>(?:(?:public|private|protected|internal|static|async|virtual|"
    r"override|sealed|abstract|new|extern|unsafe|partial|required)\s+)+)"
    r"(?P<ret>[A-Za-z_][\w\.<>\[\]\?\,]*?(?:\s*<[^>\n]*>)?(?:\[\])?)\s+"
    r"(?P<name>[A-Za-z_]\w*)\s*(?:<[^>\n]*>)?\s*\("
)
RX_CTOR = re.compile(
    r"^\s*(?:public|private|protected|internal)\s+(?P<name>[A-Z]\w*)\s*\("
)
RX_CMD_PROP = re.compile(
    r"^\s*(?:public|private|protected|internal)\s+(?:static\s+)?(?:readonly\s+)?"
    r"(?:I?AsyncRelayCommand|I?RelayCommand|ICommand|DelegateCommand)"
    r"(?:<[^>\n]*>)?\s+(?P<name>[A-Za-z_]\w*)\s*(?:\{|=>|;)"
)
RX_RELAY = re.compile(r"\[\s*RelayCommand\b")
RX_ANCHOR_CS = re.compile(r"//\s*@anchor:\s*(?P<tag>\S+)\s*(?P<note>.*)$")
RX_EVENT = re.compile(r"\bEventAggregator\b[^\n]*?\.\s*(?:Publish|Subscribe)\s*(?:<[^>\n]*>)?\s*\(")
RX_DBWRITE = re.compile(r"\b(?:SaveChangesAsync|SaveChanges)\s*\(|\bAppDbContext\b")


def _find_open(masked_lines, start_i, pos, max_scan=8):
    """Locate first '{' or ';' from (start_i, pos). Returns (line, char) or None."""
    n = len(masked_lines)
    line = start_i
    col = pos
    while line < n and line < start_i + max_scan:
        s = masked_lines[line]
        a = col if line == start_i else 0
        j1 = s.find("{", a)
        j2 = s.find(";", a)
        if j1 >= 0 and (j2 < 0 or j1 < j2):
            return (line, "{", j1)
        if j2 >= 0:
            return (line, ";", j2)
        line += 1
    return None


def _decl_end(masked_lines, depth_before, depth_after, start_i, pos):
    n = len(masked_lines)
    start_i = min(start_i, n - 1)
    hit = _find_open(masked_lines, start_i, pos)
    if not hit:
        return start_i
    line, kind, _ = hit
    if kind == ";":
        # abstract / expression-bodied / field: end at terminating ';'
        k = line
        while k < n:
            if ";" in masked_lines[k]:
                return k
            k += 1
        return n - 1
    base = depth_before[line]
    if depth_after[line] == base:
        return line
    for k in range(line + 1, n):
        if depth_after[k] == base:
            return k
    return n - 1


def _short(text: str, limit: int = 78) -> str:
    text = re.sub(r"\s+", " ", (text or "").strip())
    return text if len(text) <= limit else text[: limit - 1] + "…"


def parse_csharp(rel: str, text: str):
    masked = mask_csharp(text)
    m_lines = masked.split("\n")
    o_lines = text.split("\n")
    n = len(m_lines)
    if n > MAX_INDEXED_LINE:
        return []
    depth_before = [0] * n
    depth_after = [0] * n
    d = 0
    for i, ln in enumerate(m_lines):
        depth_before[i] = d
        for ch in ln:
            if ch == "{":
                d += 1
            elif ch == "}":
                d -= 1
        depth_after[i] = d

    syms = []
    pending_relay = False
    pending_attrs = 0

    for i, ml in enumerate(m_lines):
        raw = o_lines[i].rstrip("\r")

        # anchors (written as comments -> masked lines are blank)
        am = RX_ANCHOR_CS.search(raw)
        if am:
            syms.append({
                "kind": "anchor", "name": am.group("tag"),
                "parent": "", "start": i + 1, "end": i + 1,
                "sig": _short(am.group("note") or "anchor"),
                "tag": am.group("tag"),
            })
            continue

        stripped = ml.strip()
        if not stripped:
            continue

        # attributes
        if stripped.startswith("["):
            if RX_RELAY.search(ml):
                pending_relay = True
            pending_attrs += 1
            continue

        t = RX_TYPE.match(ml)
        if t and (t.group("kind") != "record" or True):
            end = _decl_end(m_lines, depth_before, depth_after, i, t.end())
            syms.append({
                "kind": "class", "name": t.group("name"), "parent": "",
                "start": i + 1, "end": end + 1,
                "sig": _short(raw.replace("{", "").strip()),
            })
            pending_attrs = 0
            pending_relay = False
            continue

        m = RX_METHOD.match(ml)
        if m:
            end = _decl_end(m_lines, depth_before, depth_after, i, m.end() - 1)
            kind = "cmd" if pending_relay else "method"
            syms.append({
                "kind": kind, "name": m.group("name"), "parent": "",
                "start": i + 1, "end": end + 1,
                "sig": _short(f"{m.group('ret').strip()} {m.group('name')}(...)"),
            })
            pending_attrs = 0
            pending_relay = False
            continue

        c = RX_CTOR.match(ml)
        if c:
            end = _decl_end(m_lines, depth_before, depth_after, i, c.end() - 1)
            syms.append({
                "kind": "method", "name": c.group("name"), "parent": "",
                "start": i + 1, "end": end + 1,
                "sig": _short(raw.replace("{", "").strip()),
            })
            pending_attrs = 0
            pending_relay = False
            continue

        p = RX_CMD_PROP.match(ml)
        if p:
            end = _decl_end(m_lines, depth_before, depth_after, i, p.end() - 1)
            syms.append({
                "kind": "cmd", "name": p.group("name"), "parent": "",
                "start": i + 1, "end": end + 1,
                "sig": _short(raw),
            })
            pending_attrs = 0
            pending_relay = False
            continue

        if pending_attrs and not stripped.startswith(("}", "{")):
            pending_attrs = 0
            pending_relay = False

    # parent assignment (innermost enclosing type)
    types = [s for s in syms if s["kind"] == "class"]
    for s in syms:
        if s["kind"] in ("method", "cmd") and not s["parent"]:
            best = None
            for t in types:
                if t["start"] <= s["start"] <= t["end"]:
                    if best is None or (t["start"] >= best["start"] and t["end"] <= best["end"]):
                        if t["name"] != s["name"]:
                            best = t
            if best:
                s["parent"] = best["name"]

    # event / dbwrite scopes (statement line, widened to enclosing member)
    members = [s for s in syms if s["kind"] in ("method", "cmd")]
    for i, ml in enumerate(m_lines):
        line_no = i + 1
        for kind, rx in (("event", RX_EVENT), ("dbwrite", RX_DBWRITE)):
            if not rx.search(ml):
                continue
            host = None
            for mb in members:
                if mb["start"] <= line_no <= mb["end"]:
                    if host is None or (mb["end"] - mb["start"]) < (host["end"] - host["start"]):
                        host = mb
            s0 = host["start"] if host else line_no
            e0 = host["end"] if host else line_no
            o_raw = o_lines[i].rstrip("\r").strip()
            syms.append({
                "kind": kind,
                "name": (host["name"] if host else o_raw[:40]),
                "parent": (host["parent"] if host else ""),
                "start": s0, "end": e0,
                "sig": _short(o_raw),
            })

    _dedupe(syms)
    syms.sort(key=lambda s: (s["start"], s["end"]))
    return syms


# -------------------------------------------------------------- XAML parse ---
RX_XNAME = re.compile(r'\bx:Name="([^"]+)"')
RX_TAG = re.compile(r"<([A-Za-z_][\w:\.]*)")
RX_TABITEM = re.compile(r'<TabItem\b[^>]*\bHeader="([^"]+)"')
RX_CMDBIND = re.compile(r'\bCommand="\{Binding\s+(?P<path>[^}"\s][^}"]*)[^"]*"')
RX_DTTYPE = re.compile(r'<DataTemplate\b[^>]*\bDataType="\{x:Type\s+([\w:\.]+)\}"')
RX_KEYBIND = re.compile(r"<KeyBinding\b[^>]*>")
RX_ANCESTOR = re.compile(r"AncestorType\s*=\s*(?:\{x:Type\s+)?([\w:\.]+)")
RX_ANCHOR_XAML = re.compile(r"<!--\s*@anchor:\s*(?P<tag>\S+)\s*(?P<note>.*?)-->")


def _xaml_end(mlines, start_i, tag, limit=400):
    # opening tag may span several lines -> find the closing '>' first
    tag_end_line = None
    tag_end_col = 0
    k = start_i
    while k < len(mlines) and k < start_i + 30:
        j = mlines[k].find(">")
        if j >= 0:
            tag_end_line, tag_end_col = k, j
            break
        k += 1
    if tag_end_line is None:
        return start_i
    if mlines[tag_end_line][:tag_end_col].rstrip().endswith("/"):
        return start_i  # self-closing element
    depth = 1
    open_rx = re.compile(r"<" + re.escape(tag) + r"(?=[\s/>])")
    close_rx = re.compile(r"</" + re.escape(tag) + r"\s*>")
    for k in range(tag_end_line, min(len(mlines), start_i + limit)):
        seg = mlines[k] if k > tag_end_line else mlines[k][tag_end_col + 1:]
        depth += len(open_rx.findall(seg)) - len(close_rx.findall(seg))
        if depth <= 0:
            return k
    return min(len(mlines) - 1, start_i + limit - 1)


def parse_xaml(rel: str, text: str):
    masked = mask_xaml(text)
    mlines = masked.split("\n")
    olines = text.split("\n")
    syms = []
    for i, ml in enumerate(mlines):
        raw = olines[i].rstrip("\r")
        line_no = i + 1

        am = RX_ANCHOR_XAML.search(raw)
        if am:
            syms.append({
                "kind": "anchor", "name": am.group("tag"), "parent": "",
                "start": line_no, "end": line_no,
                "sig": _short(am.group("note") or "anchor"), "tag": am.group("tag"),
            })

        tm = RX_TAG.search(ml)
        tag = tm.group(1) if tm else ""

        nm = RX_XNAME.search(ml)
        if nm:
            end = _xaml_end(mlines, i, tag) if tag else i
            syms.append({
                "kind": "xaml", "name": nm.group(1), "parent": "",
                "start": line_no, "end": end + 1,
                "sig": _short(f"{tag} x:Name"),
            })

        tab = RX_TABITEM.search(ml)
        if tab:
            syms.append({
                "kind": "xaml", "name": tab.group(1), "parent": "",
                "start": line_no, "end": line_no, "sig": "TabItem Header",
            })

        dt = RX_DTTYPE.search(ml)
        if dt:
            end = _xaml_end(mlines, i, "DataTemplate")
            tname = dt.group(1).split(":")[-1]
            syms.append({
                "kind": "xaml", "name": tname, "parent": "",
                "start": line_no, "end": end + 1, "sig": "DataTemplate DataType",
            })

        for cm in RX_CMDBIND.finditer(ml):
            expr = cm.group(1).replace("Path=", "").split(",")[0].strip()
            expr = expr.replace("DataContext.", "")
            if not expr:
                continue
            syms.append({
                "kind": "cmd", "name": expr, "parent": "",
                "start": line_no, "end": line_no, "sig": _short(raw),
            })

        kb = RX_KEYBIND.search(ml)
        if kb:
            sig = re.sub(r'Command="[^"]*"', 'Command=…', kb.group(0))
            key = re.search(r'\bKey="([^"]+)"', kb.group(0))
            mod = re.search(r'\bModifiers="([^"]+)"', kb.group(0))
            label = "+".join(x for x in [(mod.group(1) if mod else ""), (key.group(1) if key else "")] if x)
            syms.append({
                "kind": "xaml", "name": label or "KeyBinding", "parent": "",
                "start": line_no, "end": line_no, "sig": _short(sig),
            })

        for anc in RX_ANCESTOR.finditer(ml):
            syms.append({
                "kind": "xaml", "name": anc.group(1).split(":")[-1], "parent": "",
                "start": line_no, "end": line_no,
                "sig": _short(f"AncestorType={anc.group(1)}"),
            })

    _dedupe(syms)
    syms.sort(key=lambda s: (s["start"], s["end"]))
    return syms


def _dedupe(syms):
    seen = set()
    keep = []
    for s in syms:
        key = (s["kind"], s["name"], s["start"], s["end"])
        if key in seen:
            continue
        seen.add(key)
        keep.append(s)
    syms[:] = keep


# ----------------------------------------------------------------- build ----
def iter_source_files():
    for root_name in SCAN_ROOTS:
        base = ROOT / root_name
        if not base.is_dir():
            continue
        for dirpath, dirnames, filenames in os.walk(base):
            dirnames[:] = [
                d for d in dirnames
                if d not in SKIP_DIRS and "_wpftmp" not in d
            ]
            for fn in filenames:
                if "_wpftmp" in fn:
                    continue
                ext = os.path.splitext(fn)[1].lower()
                if ext not in CODE_EXT:
                    continue
                p = Path(dirpath) / fn
                yield p


def build_index(quiet: bool = False):
    t0 = time.perf_counter()
    files = {}
    n_sym = 0
    n_anchor = 0
    for p in iter_source_files():
        try:
            st = p.stat()
            text = p.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        rel = p.relative_to(ROOT).as_posix()
        line_count = text.count("\n") + (0 if text.endswith("\n") else 1)
        parser = parse_csharp if p.suffix.lower() == ".cs" else parse_xaml
        try:
            syms = parser(rel, text)
        except Exception as exc:  # never break the build on one bad file
            syms = []
            if not quiet:
                print(f"[codemap] warn {rel}: {exc}", file=sys.stderr)
        files[rel] = {
            "mtime": round(st.st_mtime, 3),
            "size": st.st_size,
            "lines": line_count,
            "symbols": syms,
        }
        n_sym += len(syms)
        n_anchor += sum(1 for s in syms if s["kind"] == "anchor")

    INDEX_DIR.mkdir(parents=True, exist_ok=True)
    payload = {
        "generated_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "root": ROOT.as_posix(),
        "roots": SCAN_ROOTS,
        "file_count": len(files),
        "symbol_count": n_sym,
        "files": files,
    }
    tmp = INDEX_FILE.with_suffix(".tmp")
    tmp.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    tmp.replace(INDEX_FILE)
    elapsed = int((time.perf_counter() - t0) * 1000)
    if not quiet:
        print(f"files={len(files)} symbols={n_sym} anchors={n_anchor} elapsed_ms={elapsed}")
    return payload


def load_index():
    try:
        return json.loads(INDEX_FILE.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def stale_files(idx):
    if not idx:
        return ["<index-missing>"]
    bad = []
    for rel, meta in idx.get("files", {}).items():
        p = ROOT / rel
        try:
            st = p.stat()
        except OSError:
            bad.append(rel + " (missing)")
            continue
        if abs(st.st_mtime - float(meta.get("mtime", 0))) > 0.0005 or st.st_size != meta.get("size"):
            bad.append(rel)
    if len(bad) > 40:
        return bad
    # detect freshly added sources
    indexed = set(idx.get("files", {}))
    for p in iter_source_files():
        rel = p.relative_to(ROOT).as_posix()
        if rel not in indexed:
            if len(bad) > 40:
                break
            bad.append(rel + " (new)")
    return bad


def ensure_fresh():
    idx = load_index()
    bad = stale_files(idx)
    if bad:
        idx = build_index(quiet=True)
    return idx


# ---------------------------------------------------------------- search ----
def haystack(rel, s):
    parts = [rel, s.get("name", ""), s.get("parent", ""), s.get("sig", "")]
    if s.get("tag"):
        parts.append(s["tag"])
    return fold(" ".join(parts))


def module_match(slug, rel, s):
    tokens = MODULES.get(slug)
    if not tokens:
        return True
    hay = fold(rel + " " + s.get("name", "") + " " + s.get("parent", ""))
    for ex in MODULE_EXCLUDES.get(slug, ()):
        if ex in hay:
            return False
    return any(t in hay for t in tokens)


def _is_primary_file(rel, name):
    fn = Path(rel).name
    return fn in (name + ".cs", name + ".xaml.cs")


def module_score(slug, rel, s):
    """Module table ranking: curated primaries first, nested/DTO symbols last."""
    tokens = MODULES.get(slug)
    if not tokens or not module_match(slug, rel, s):
        return 0
    name_hay = fold(s.get("name", ""))
    path_hay = fold(rel)
    name_hits = [t for t in tokens if t in name_hay]
    path_hits = [t for t in tokens if t in path_hay and t not in name_hits]
    # commands/views living in another module's file are noise for this table
    if s.get("kind") in ("cmd", "xaml") and not path_hits:
        return 0
    score = 0
    if name_hits:
        score += 8
    score += 4 * min(len(path_hits), 2)
    score += {"class": 3, "xaml": 2, "cmd": 1}.get(s.get("kind"), 0)
    if s.get("kind") == "class" and _is_primary_file(rel, s.get("name", "")):
        score += 10
    if tokens[0] in name_hay:
        score += 6
    slug_key = slug.split("-")[0].rstrip("s")
    if slug_key and name_hay.startswith(slug_key):
        score += 12
    primary = MODULE_PRIMARY.get(slug, ())
    if s.get("name") in primary:
        score += 90 - 6 * primary.index(s["name"])
    low = rel.lower()
    if "/views/" in low:
        score += 6
    elif "/viewmodels/" in low:
        score += 5
    elif "/services/" in low:
        score += 4
    if low.count("/") == 1:
        score += 8  # project-root lifecycle files (App, MainWindow)
    if low.endswith("app.xaml"):
        score -= 8  # DataTemplate registration, not module code
    return score


def rank(s, rel, tokens, slug):
    hay = haystack(rel, s)
    if slug and not module_match(slug, rel, s):
        return -1
    total = 0
    name = fold(s.get("name", ""))
    parent = fold(s.get("parent", ""))
    path = fold(rel)
    sig = fold(s.get("sig", ""))
    for tok in tokens:
        sub = 0
        if name == tok:
            sub += 140
        elif name.startswith(tok):
            sub += 90
        elif tok in name:
            sub += 65
        if tok in parent:
            sub += 30
        if tok in path:
            sub += 24
        if tok in sig:
            sub += 10
        if s.get("kind") == "anchor" and tok in name:
            sub += 40
        if sub == 0:
            return -1
        total += sub
    total += {"class": 8, "cmd": 6, "method": 4, "xaml": 3, "event": 2,
              "dbwrite": 2, "anchor": 5}.get(s.get("kind"), 0)
    return total


def do_find(args):
    idx = ensure_fresh()
    tokens = [fold(t) for t in args.query if t.strip()]
    if not tokens:
        print("usage: codemap.py find <query...>")
        return
    slugs = None
    if args.module:
        slugs = [m for m in re.split(r"[,\s]+", args.module) if m]
    hits = []
    for rel, meta in idx.get("files", {}).items():
        if args.kind and args.kind not in ("class", "method", "cmd", "xaml", "event", "anchor", "dbwrite"):
            pass
        for s in meta.get("symbols", []):
            if args.kind and s.get("kind") != args.kind:
                continue
            if slugs:
                if not any(module_match(sl, rel, s) for sl in slugs):
                    continue
            sc = rank(s, rel, tokens, None)
            if sc < 0:
                continue
            hits.append((sc, rel, s))
    if not hits:
        print(f"no hits for: {' '.join(args.query)}")
        return
    hits.sort(key=lambda h: (-h[0], h[1], h[2]["start"]))
    out = []
    chars = 0
    for sc, rel, s in hits[: max(1, args.top)]:
        parent = s.get("parent") or ""
        label = f"{parent}.{s['name']}" if parent else s["name"]
        line = f"[{s['kind']}] {rel}:{s['start']}-{s['end']} | {label} | {s.get('sig','')}"
        if chars + len(line) + 1 > 1000 and out:
            break
        out.append(line)
        chars += len(line) + 1
        if len(out) >= 20:
            break
    print("\n".join(out))


# ------------------------------------------------------------------ peek ----
RX_RANGE = re.compile(r"^(?P<path>.+?):(?P<a>\d+)-(?P<b>\d+)$")


def resolve_peek_target(idx, target):
    m = RX_RANGE.match(target)
    if m and not target.startswith(("http://", "https://")):
        return m.group("path"), int(m.group("a")), int(m.group("b")), None
    tokens = [fold(t) for t in re.split(r"[\s,]+", target) if t]
    best = None
    best_sc = -1
    for rel, meta in idx.get("files", {}).items():
        for s in meta.get("symbols", []):
            if not tokens:
                continue
            name = fold(s.get("name", ""))
            if all(t in name or t in fold(rel) for t in tokens):
                sc = 200 if name == " ".join(tokens) else (120 if name.startswith(tokens[0]) else 40)
                sc += {"class": 6, "cmd": 4, "method": 3}.get(s.get("kind"), 0)
                if sc > best_sc:
                    best_sc = sc
                    best = (rel, s["start"], s["end"], s)
    if not best:
        return None
    return best


def do_peek(args):
    idx = ensure_fresh()
    tgt = resolve_peek_target(idx, args.target)
    if not tgt:
        print(f"not found: {args.target}")
        return
    rel, a, b, sym = tgt
    if args.pad:
        a = max(1, a - args.pad)
        b = b + args.pad
    path = ROOT / rel
    try:
        lines = path.read_text(encoding="utf-8-sig", errors="replace").split("\n")
    except OSError as exc:
        print(f"cannot read {rel}: {exc}")
        return
    total = len(lines)
    if lines and lines[-1] == "":
        total -= 1
    a = max(1, min(a, total))
    b = max(a, min(b, total))
    cap = max(1, args.max_lines)
    shown_end = b
    truncated = False
    if b - a + 1 > cap:
        shown_end = a + cap - 1
        truncated = True
    print(f"{rel}:{a}-{shown_end}" + (f" ({sym['name']})" if sym else ""))
    for n in range(a, shown_end + 1):
        print(f"{n:5d}| {lines[n-1].rstrip()}")
    if truncated:
        print(f"[truncated: narrow range] requested {b - a + 1} lines, cap {cap} -> peek {rel}:{shown_end + 1}-{b}")


# ---------------------------------------------------------------- module ----
def do_module(args):
    idx = ensure_fresh()
    slug = args.slug.strip()
    md_path = MODULE_DIR / f"{slug}.md"
    if not md_path.is_file():
        print(f"no manual: docs/codemap/modules/{slug}.md")
        print("available: " + ", ".join(sorted(MODULES)))
        return
    body = md_path.read_text(encoding="utf-8", errors="replace").rstrip()
    if len(body) > 1180:  # keep manual + live table inside ~450 tokens
        cut = body.rfind("\n", 0, 1180)
        body = (body[:cut] if cut > 0 else body[:1180]).rstrip() + " …"

    rows = []
    for rel, meta in idx.get("files", {}).items():
        for s in meta.get("symbols", []):
            if s.get("kind") not in ("class", "cmd", "xaml"):
                continue
            sc = module_score(slug, rel, s)
            if sc > 0:
                rows.append((sc, rel, s["start"], s))
    rows.sort(key=lambda r: (
        -r[0],
        0 if _is_primary_file(r[1], r[3]["name"]) else 1,
        r[1], r[2],
    ))
    seen = set()
    table = []
    cmds = 0
    for _, rel, _, s in rows:
        if s["name"] in seen:
            continue
        if s["kind"] == "cmd":
            if cmds >= 2:
                continue
            cmds += 1
        seen.add(s["name"])
        table.append(
            f"- {s['kind']:<5} {rel}:{s['start']}-{s['end']} {_short(s['name'], 34)}"
        )
        if len(table) >= 7:
            break

    print(body)
    print("\n### CANLI SATIRLAR")
    print("\n".join(table))


# ------------------------------------------------------------ stale-check ---
def do_stale(args):
    idx = load_index()
    bad = stale_files(idx)
    if not bad:
        gen = (idx or {}).get("generated_utc", "?")
        print(f"fresh | generated={gen} | files={len((idx or {}).get('files', {}))}")
        return
    print(f"stale | {len(bad)} changed (e.g. {', '.join(Path(b).stem for b in bad[:3])})")
    payload = build_index(quiet=True)
    print(f"rebuilt | files={payload['file_count']} symbols={payload['symbol_count']}")


# ------------------------------------------------------------------- main ---
def main(argv=None):
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

    ap = argparse.ArgumentParser(prog="codemap.py", description="KamatekCRM code map indexer")
    sub = ap.add_subparsers(dest="cmd")

    b = sub.add_parser("build", help="scan sources and write .codemap/symbols.json")
    b.add_argument("--quiet", action="store_true")

    f = sub.add_parser("find", help="ranked symbol search")
    f.add_argument("query", nargs="+")
    f.add_argument("--module", default=None)
    f.add_argument("--kind", default=None,
                   choices=["class", "method", "cmd", "xaml", "event", "anchor", "dbwrite"])
    f.add_argument("--top", type=int, default=15)

    p = sub.add_parser("peek", help="read one exact line slice")
    p.add_argument("target")
    p.add_argument("--pad", type=int, default=5)
    p.add_argument("--max-lines", type=int, default=80, dest="max_lines")

    m = sub.add_parser("module", help="module manual + live line table")
    m.add_argument("slug")

    sub.add_parser("stale-check", help="detect stale index and rebuild")

    args = ap.parse_args(argv)
    if args.cmd == "build":
        build_index(quiet=args.quiet)
    elif args.cmd == "find":
        do_find(args)
    elif args.cmd == "peek":
        do_peek(args)
    elif args.cmd == "module":
        do_module(args)
    elif args.cmd == "stale-check":
        do_stale(args)
    else:
        ap.print_help()
    return 0


if __name__ == "__main__":
    sys.exit(main())
