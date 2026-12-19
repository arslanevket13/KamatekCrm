import argparse
import json
import sys
import time
import urllib.parse
import urllib.request
from datetime import datetime, timezone
from pathlib import Path
from hindsight_client import Hindsight

DEFAULT_SOURCES = [
    Path(r"D:\Kasa\Kasa"),
    Path(r"D:\Antigravity\KamatekCrm\docs\audits"),
    Path(r"D:\Antigravity\KamatekCrm\.agents\memory"),
]


def _api_get(base_url: str, path: str) -> dict:
    with urllib.request.urlopen(f"{base_url.rstrip('/')}{path}", timeout=20) as r:
        return json.loads(r.read().decode("utf-8"))


def get_existing_doc_ids(base_url: str, bank_id: str) -> set[str]:
    enc = urllib.parse.quote(bank_id, safe="")
    existing: set[str] = set()
    offset = 0
    while True:
        data = _api_get(base_url, f"/v1/default/banks/{enc}/documents?limit=100&offset={offset}")
        items = data.get("items", data.get("documents", []))
        if not items:
            break
        for item in items:
            doc_id = item.get("id")
            if doc_id:
                existing.add(doc_id)
        if len(items) < 100:
            break
        offset += 100
    return existing


def get_active_doc_ids(base_url: str, bank_id: str) -> set[str]:
    enc = urllib.parse.quote(bank_id, safe="")
    ops = _api_get(base_url, f"/v1/default/banks/{enc}/operations?limit=100&offset=0").get("operations", [])
    return {
        o.get("document_id")
        for o in ops
        if o.get("status") in ("pending", "processing", "running", "in_progress") and o.get("document_id")
    }


def wait_for_document_done(base_url: str, bank_id: str, doc_id: str, op_id: str | None, max_wait_sec: int = 2700) -> str:
    enc = urllib.parse.quote(bank_id, safe="")
    started = time.monotonic()
    while time.monotonic() - started < max_wait_sec:
        time.sleep(10)
        try:
            ops = _api_get(base_url, f"/v1/default/banks/{enc}/operations?limit=50&offset=0").get("operations", [])
            if op_id:
                matching = [o for o in ops if o.get("operation_id") == op_id or o.get("id") == op_id]
            else:
                matching = [o for o in ops if o.get("document_id") == doc_id][:2]
            if not matching:
                continue
            statuses = {o.get("status") for o in matching}
            if any(s in ("pending", "processing", "running", "in_progress") for s in statuses):
                continue
            if "completed" in statuses:
                return "completed"
            if "failed" in statuses:
                err = next((o.get("error_message") or o.get("error") or "" for o in matching if o.get("status") == "failed"), "")
                return f"failed: {str(err)[:160]}"
            return ",".join(sorted(str(s) for s in statuses))
        except Exception as ex:
            print(f"  [POLL UYARI] {ex}", flush=True)
    return "timeout"


def main() -> int:
    parser = argparse.ArgumentParser(description="Obsidian ve proje dokumanlarini Hindsight'a sirali aktarir.")
    parser.add_argument("--bank", default="coding-agent::KamatekCrm", help="Hedef Hindsight bank_id")
    parser.add_argument("--base-url", default="http://127.0.0.1:8888", help="Hindsight API URL")
    parser.add_argument("--only-project", action="store_true", help="Yalnizca docs/audits ve .agents/memory aktar")
    parser.add_argument("--force", action="store_true", help="Bankada zaten olan dokumanlari da tekrar aktar")
    args = parser.parse_args()

    sources = DEFAULT_SOURCES[1:] if args.only_project else DEFAULT_SOURCES
    client = Hindsight(base_url=args.base_url, timeout=900.0)

    existing_docs = set() if args.force else get_existing_doc_ids(args.base_url, args.bank)

    candidates: list[tuple[int, Path, Path, str, str]] = []
    for root in sources:
        if not root.exists():
            print(f"[ATLA] Yol bulunamadi: {root}")
            continue
        for md in sorted(root.rglob("*.md")):
            rel_parts = md.relative_to(root).parts
            if any(p in (".obsidian", ".trash", ".agents", "node_modules", ".git") for p in rel_parts):
                continue
            text = md.read_text(encoding="utf-8", errors="ignore").strip()
            if len(text) < 30:
                continue
            rel = md.relative_to(root).as_posix()
            doc_id = f"obsidian:{root.name}:{rel}"
            if doc_id in existing_docs:
                continue
            candidates.append((len(text), root, md, rel, doc_id))

    # Kucuk dosyalardan buyuklere sirala (hizli kazanim + tek slot guvenligi)
    candidates.sort(key=lambda x: x[0])

    total = len(candidates)
    print(f"Hedef bank: {args.bank} | Bankada mevcut: {len(existing_docs)} | Aktarilacak kalan: {total}", flush=True)
    ok = 0
    failed = 0

    for idx, (char_len, root, md, rel, doc_id) in enumerate(candidates, start=1):
        text = md.read_text(encoding="utf-8", errors="ignore").strip()
        mtime = datetime.fromtimestamp(md.stat().st_mtime, tz=timezone.utc).isoformat()
        t0 = time.monotonic()
        print(f"[{idx}/{total}] Isleniyor: {rel} ({char_len} karakter)", flush=True)
        try:
            resp = client.retain(
                bank_id=args.bank,
                content=f"[Kaynak: {rel}]\n\n{text}",
                context=f"obsidian-migration:{root.name}",
                timestamp=mtime,
                document_id=doc_id,
                retain_async=False,
            )
            elapsed = int(time.monotonic() - t0)
            items_cnt = getattr(resp, "items_count", None)
            ok += 1
            print(f"  [OK] {rel} ({elapsed}s, items={items_cnt})", flush=True)
        except Exception as ex:
            elapsed = int(time.monotonic() - t0)
            failed += 1
            print(f"  [HATA] {rel} ({elapsed}s): {ex}", file=sys.stderr, flush=True)
            time.sleep(2)

    print(f"Tamamlandi -> Basarili: {ok} | Hata: {failed} | Toplam bankada: {len(existing_docs) + ok}", flush=True)
    print("Dogrulama: http://localhost:9999", flush=True)
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
