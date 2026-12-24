#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
build-wiki.py — сборка RAG-индекса вики Terraria для бота (задача 6d).

Источники:
  en — https://terraria.wiki.gg (актуальная 1.4.x, официальная) — очищенные extracts.
  ru — https://terraria.fandom.com/ru (русская вики, архивная) — очищенный wikitext.

Выход (в tshock/TerrariaBot/wiki по умолчанию — указывается --out):
  <lang>_chunks.jsonl  — по одному чанку на строку: {"id":..,"title":"..","text":".."}
  <lang>_meta.json     — статистика сборки.

Чанк ~ 300–500 токенов (до ~1400 символов), с разбиением по абзацам/заголовкам.

Использование:
  python scripts/build-wiki.py --lang en --max 1500
  python scripts/build-wiki.py --lang ru --max 800
  python scripts/build-wiki.py --lang en --max 0          # все статьи (долго)
"""
import argparse, html, json, os, re, sys, time
import requests

UA = {"User-Agent": "TerrariaBotWikiRag/1.0 (local Terraria bot; offline index)"}
CHUNK_CHARS = 1400


def default_out():
    here = os.path.dirname(os.path.abspath(__file__))
    repo = os.path.dirname(here)
    return os.path.join(repo, "vendor", "TShock-1.4.6", "TShockLauncher", "bin", "Release",
                        "net9.0", "tshock", "TerrariaBot", "wiki")


# ---------------- cleaning ----------------

def clean_wikitext(s: str) -> str:
    s = re.sub(r"<!--.*?-->", " ", s, flags=re.S)
    s = re.sub(r"<ref[^>/]*?>.*?</ref>", " ", s, flags=re.S)
    s = re.sub(r"<ref[^>]*/>", " ", s)
    # templates {{...}} (innermost first, repeat)
    for _ in range(8):
        s2 = re.sub(r"\{\{[^{}]*\}\}", " ", s)
        if s2 == s:
            break
        s = s2
    s = re.sub(r"\{\|.*?\|\}", " ", s, flags=re.S)          # tables
    s = re.sub(r"\[\[(?:File|Файл|Image|Изображение|Category|Категория):[^\]]*\]\]", " ", s, flags=re.I)
    s = re.sub(r"\[\[[^\]|]*\|([^\]]*)\]\]", r"\1", s)       # [[a|b]] -> b
    s = re.sub(r"\[\[([^\]]*)\]\]", r"\1", s)                # [[a]] -> a
    s = re.sub(r"\[https?://\S+\s+([^\]]*)\]", r"\1", s)
    s = re.sub(r"\[https?://\S+\]", " ", s)
    s = re.sub(r"''+", "", s)
    s = re.sub(r"^[=]+\s*(.*?)\s*[=]+\s*$", r"\n\1:\n", s, flags=re.M)
    s = re.sub(r"<[^>]+>", " ", s)
    s = html.unescape(s)
    s = re.sub(r"[ \t]+", " ", s)
    s = re.sub(r"\n\s*\n+", "\n", s)
    return s.strip()


def clean_text(s: str) -> str:
    s = html.unescape(s or "")
    s = re.sub(r"[ \t]+", " ", s)
    s = re.sub(r"\n\s*\n+", "\n", s)
    return s.strip()


# ---------------- chunking ----------------

def chunk_text(title: str, text: str, chunk_chars: int = CHUNK_CHARS):
    text = clean_text(text)
    if len(text) < 40:
        return []
    paras = [p.strip() for p in text.split("\n") if p.strip()]
    chunks, cur = [], ""
    for p in paras:
        if len(cur) + len(p) + 1 <= chunk_chars:
            cur = (cur + "\n" + p).strip()
        else:
            if len(cur) >= 120:
                chunks.append(cur)
                cur = ""
            while len(p) > chunk_chars:
                cut = p.rfind(". ", 0, chunk_chars)
                if cut < chunk_chars // 2:
                    cut = chunk_chars
                else:
                    cut += 1
                chunks.append(p[:cut].strip())
                p = p[cut:].strip()
            cur = p
    if len(cur) >= 120:
        chunks.append(cur)
    return [f"{title}: {c}" for c in chunks]


# ---------------- sources ----------------

def _en_titles(sess, api):
    """Список статей en-вики: allpages по 500 (ns=0, nonredirects)."""
    titles, cont = [], {}
    while True:
        params = {"action": "query", "list": "allpages", "aplimit": "500", "apnamespace": "0",
                  "apfilterredir": "nonredirects", "format": "json", "formatversion": "2"}
        params.update(cont)
        r = None
        for attempt in range(4):
            try:
                r = sess.get(api, params=params, timeout=40)
                if r.status_code == 200:
                    break
                time.sleep(2 + attempt * 2)
            except Exception as e:
                print("retry titles", e, file=sys.stderr); time.sleep(2 + attempt * 2)
        if r is None or r.status_code != 200:
            break
        j = r.json()
        for it in j.get("query", {}).get("allpages", []):
            t = it.get("title", "")
            if t and ":" not in t and "/" not in t:   # без служебных подстраниц (King Slime/vi, /id и т.п.)
                titles.append(t)
        if "continue" not in j:
            break
        cont = j["continue"]
    return titles


def build_en(out_dir: str, max_pages: int):
    api = "https://terraria.wiki.gg/api.php"
    sess = requests.Session(); sess.headers.update(UA)
    titles = _en_titles(sess, api)
    # версионные страницы (1.4.4.8, 1.3.0.1, ...) — шум для RAG, пропускаем
    titles = [t for t in titles if not re.match(r"^\d+(\.\d+)+", t)]
    print(f"en: titles={len(titles)}", flush=True)
    if max_pages:
        titles = titles[:max_pages]
    pages, chunks, reqs = 0, [], 0
    BATCH = 50   # викитекст: до 50 статей на запрос (prop=revisions)
    for i in range(0, len(titles), BATCH):
        batch = titles[i:i + BATCH]
        params = {"action": "query", "titles": "|".join(batch), "prop": "revisions",
                  "rvprop": "content", "rvslots": "main", "format": "json", "formatversion": "2"}
        j = None
        for attempt in range(4):
            try:
                r = sess.get(api, params=params, timeout=60); reqs += 1
                if r.status_code == 200:
                    j = r.json(); break
                time.sleep(2 + attempt * 2)
            except Exception as e:
                print("retry revisions", e, file=sys.stderr); time.sleep(2 + attempt * 2)
        if j is None:
            continue
        for p in j.get("query", {}).get("pages", []):
            title = p.get("title", "")
            revs = p.get("revisions") or []
            raw = ""
            if revs:
                raw = (revs[0].get("slots", {}).get("main", {}) or {}).get("content", "") or ""
            if not title or not raw:
                continue
            pages += 1
            for c in chunk_text(title, clean_wikitext(raw)):
                chunks.append({"id": len(chunks), "title": title, "text": c})
        if (i // BATCH) % 10 == 0:
            print(f"en: pages={pages} chunks={len(chunks)} reqs={reqs}", flush=True)
    return pages, chunks, reqs


def build_ru(out_dir: str, max_pages: int):
    api = "https://terraria.fandom.com/ru/api.php"
    sess = requests.Session(); sess.headers.update(UA)
    cont, pages, chunks, reqs = {}, 0, [], 0
    while True:
        params = {
            "action": "query", "generator": "allpages", "gaplimit": "50",
            "gapfilterredir": "nonredirects", "prop": "revisions", "rvprop": "content",
            "rvslots": "main", "format": "json", "formatversion": "2",
            "gapnamespace": "0",
        }
        params.update(cont)
        for attempt in range(3):
            try:
                r = sess.get(api, params=params, timeout=40); reqs += 1
                if r.status_code == 200:
                    break
                time.sleep(2 + attempt * 2)
            except Exception as e:
                print("retry", e, file=sys.stderr); time.sleep(2 + attempt * 2)
        else:
            break
        j = r.json()
        for p in j.get("query", {}).get("pages", []):
            title = p.get("title", "")
            if not title or ":" in title:
                continue
            revs = p.get("revisions") or []
            raw = ""
            if revs:
                raw = (revs[0].get("slots", {}).get("main", {}) or {}).get("content", "") or ""
            if not raw:
                continue
            pages += 1
            for c in chunk_text(title, clean_wikitext(raw)):
                chunks.append({"id": len(chunks), "title": title, "text": c})
            if max_pages and pages >= max_pages:
                break
        print(f"ru: pages={pages} chunks={len(chunks)} reqs={reqs}", flush=True)
        if max_pages and pages >= max_pages:
            break
        if "continue" not in j:
            break
        cont = j["continue"]
    return pages, chunks, reqs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", choices=["en", "ru", "both"], default="both")
    ap.add_argument("--max", type=int, default=1200, help="0 = все страницы")
    ap.add_argument("--out", default=default_out())
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    langs = ["en", "ru"] if a.lang == "both" else [a.lang]
    for lang in langs:
        t0 = time.time()
        pages, chunks, reqs = build_en(a.out, a.max) if lang == "en" else build_ru(a.out, a.max)
        path = os.path.join(a.out, f"{lang}_chunks.jsonl")
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            for c in chunks:
                f.write(json.dumps(c, ensure_ascii=False) + "\n")
        meta = {"lang": lang, "pages": pages, "chunks": len(chunks), "requests": reqs,
                "seconds": round(time.time() - t0, 1), "built_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
        with open(os.path.join(a.out, f"{lang}_meta.json"), "w", encoding="utf-8") as f:
            json.dump(meta, f, ensure_ascii=False, indent=2)
        print(f"DONE {lang}: pages={pages} chunks={len(chunks)} -> {path} ({meta['seconds']}s)", flush=True)


if __name__ == "__main__":
    main()
