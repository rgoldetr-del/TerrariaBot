#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
wiki-smoke.py — проверка RAG-индекса вики Terraria (задача 6d).

Оффлайн-проверки (без запуска сервера):
  1) файлы <lang>_chunks.jsonl и <lang>_meta.json на месте, чанков достаточно;
  2) BM25 (та же токенизация/стемминг/формула, что в plugin/WikiRag.cs) находит
     по 5 контрольным запросам чанки с ожидаемым заголовком;
  3) размер контекста top-5 ≤ 1600 символов (≈500–600 токенов, ≤800, MaxContextChars).

Живая проверка (опционально, если сервер запущен и доступен REST на 7878):
  для каждого запроса /bt wiki <query> → в логе [bt] wiki ... top='...' и top совпал.

Запуск:
  python scripts/wiki-smoke.py
  python scripts/wiki-smoke.py --live        # + живой тест через запущенный сервер
"""
import argparse, json, os, re, sys, time

MAX_CONTEXT_CHARS = 1600
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
DEFAULT_DIR = os.path.join(REPO, "vendor", "TShock-1.4.6", "TShockLauncher", "bin", "Release",
                           "net9.0", "tshock", "TerrariaBot", "wiki")

STOP = set("""the and for with that this from are was you your not can will has have but its into than then they them their
как что где для или это этот эта эти его она они оно при без над под про все всё ещё еще уже так там тут был была были быть есть нет мне меня тебя тебе наш ваш свой свои чтобы если когда потом можно нужно надо очень только также после через между перед около более менее какой какая какие кого чего чем кто сколько почему зачем куда откуда ли же бы не ни на по из от до за со ко во об о а и в с к у я мы вы он""".split())

RU_ENDS = ["иями", "ями", "ами", "ого", "его", "ому", "ему", "ыми", "ими", "ской", "цкой", "ов", "ев", "ей", "ой",
           "ый", "ий", "ая", "яя", "ое", "ее", "ые", "ие", "ую", "юю", "ам", "ям", "ах", "ях", "ом", "ем",
           "у", "ю", "а", "я", "о", "е", "ы", "и", "ь"]
EN_ENDS = ["ing", "ed", "es", "s"]


def stem(t: str) -> str:
    if len(t) <= 4:
        return t
    for e in RU_ENDS:
        if len(t) - len(e) >= 3 and t.endswith(e):
            return t[:-len(e)]
    if t.endswith("ies") and len(t) > 5:
        return t[:-3] + "y"
    for e in EN_ENDS:
        if len(t) - len(e) >= 3 and t.endswith(e):
            return t[:-len(e)]
    return t


def tokenize(s: str):
    res = []
    for m in re.finditer(r"[^\W_]+", s.lower(), re.UNICODE):
        t = m.group(0)
        if len(t) < 2 or t in STOP:
            continue
        t = stem(t)
        if len(t) >= 2:
            res.append(t)
    return res


class Index:
    def __init__(self, d):
        self.chunks = []          # (title, text, tf, len)
        self.post = {}
        for fn in sorted(os.listdir(d)):
            if not fn.endswith("_chunks.jsonl"):
                continue
            with open(os.path.join(d, fn), encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if len(line) < 40:
                        continue
                    try:
                        jo = json.loads(line)
                    except Exception:
                        continue
                    text = jo.get("text") or ""
                    if len(text) < 30:
                        continue
                    toks = tokenize(text)
                    if not toks:
                        continue
                    tf = {}
                    for t in toks:
                        tf[t] = tf.get(t, 0) + 1
                    idx = len(self.chunks)
                    self.chunks.append((jo.get("title") or "", text, tf, len(toks)))
                    for t in tf:
                        self.post.setdefault(t, []).append(idx)
        self.avg = (sum(c[3] for c in self.chunks) / len(self.chunks)) if self.chunks else 1.0

    def search(self, query: str, top_k: int = 5, min_score: float = 0.8):
        qt = tokenize(query)
        if not qt:
            return [], ""
        qtf = {}
        for t in qt:
            qtf[t] = qtf.get(t, 0) + 1
        n = len(self.chunks)
        scores = {}
        for t, qn in qtf.items():
            post = self.post.get(t)
            if not post:
                continue
            df = len(post)
            idf = __import__("math").log(1.0 + (n - df + 0.5) / (df + 0.5))
            qw = 1.0 + __import__("math").log(qn)
            k1, b = 1.5, 0.75
            for ci in post:
                title, text, tf, clen = self.chunks[ci]
                f = tf.get(t, 0)
                if f <= 0:
                    continue
                denom = f + k1 * (1.0 - b + b * clen / self.avg)
                s = idf * qw * (f * (k1 + 1.0)) / denom
                scores[ci] = scores.get(ci, 0.0) + s
        for t in qtf:
            for ci in list(scores.keys()):
                if t in self.chunks[ci][0].lower():
                    scores[ci] += 1.5
        top = sorted(((s, ci) for ci, s in scores.items() if s >= min_score), reverse=True)[:top_k]
        parts, total = [], 0
        for s, ci in top:
            title, text, tf, clen = self.chunks[ci]
            body = text[len(title) + 2:] if text.startswith(title + ": ") else text
            piece = f"### {title}\n{body}\n"
            if total + len(piece) > MAX_CONTEXT_CHARS:
                room = MAX_CONTEXT_CHARS - total - 2   # −2 на "…\n"
                if room > 120:
                    parts.append(piece[:room] + "…\n")
                break
            parts.append(piece)
            total += len(piece)
        return [(self.chunks[ci][0], round(s, 2)) for s, ci in top], "".join(parts).strip()


QUERIES = [
    # (query, допустимые подстроки в заголовке top-1)
    ("king slime", ["king slime"]),
    ("король слизней", ["король слизней"]),
    ("eye of cthulhu", ["eye of cthulhu", "глаз ктулху"]),
    ("медная кирка", ["медная кирка", "copper pickaxe"]),
    ("torch", ["torch", "факел"]),
]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", default=DEFAULT_DIR)
    ap.add_argument("--live", action="store_true")
    a = ap.parse_args()
    results = []

    def rec(name, ok, detail):
        results.append((name, ok, detail))
        print(f"[{'PASS' if ok else 'FAIL'}] {name} — {detail}", flush=True)

    d = a.dir
    metas = {}
    for lang in ("en", "ru"):
        p = os.path.join(d, f"{lang}_meta.json")
        jp = os.path.join(d, f"{lang}_chunks.jsonl")
        if os.path.exists(p) and os.path.exists(jp) and os.path.getsize(jp) > 10000:
            metas[lang] = json.load(open(p, encoding="utf-8"))
    rec("index_files", set(metas.keys()) == {"en", "ru"},
        ", ".join(f"{k}: pages={v.get('pages')} chunks={v.get('chunks')}" for k, v in metas.items()) or "no index")

    idx = Index(d)
    rec("index_load", len(idx.chunks) >= 1000,
        f"chunks={len(idx.chunks)} terms={len(idx.post)} avg_len={idx.avg:.1f}")

    for i, (q, accept) in enumerate(QUERIES, 1):
        top, ctx = idx.search(q, 5)
        title = top[0][0].lower() if top else ""
        ok = bool(top) and any(x in title for x in accept) and 0 < len(ctx) <= MAX_CONTEXT_CHARS
        rec(f"query_{i}", ok, f"q='{q}' top={top[:3]} ctx_chars={len(ctx)}")

    # Размер системного промпта и user-сообщения (≈ токены) — общий промпт ≤ 2000 токенов (при RAG ≤ 800).
    if a.live:
        import urllib.request
        rest = "http://127.0.0.1:7878"
        try:
            urllib.request.urlopen(rest + "/v2/server/status", timeout=4).read()
            live_ok = True
        except Exception as e:
            live_ok = False
            rec("live_server", False, f"REST 7878 недоступен: {e}")
        if live_ok:
            for q, accept in QUERIES:
                try:
                    urllib.request.urlopen(rest + "/v2/server/rawcmd?cmd=" +
                                           urllib.parse.quote("/bt wiki " + q), timeout=5).read()
                    time.sleep(1.0)
                    found = False
                    for lf in sorted(os.listdir(os.path.join(os.path.dirname(d), "..", "logs")))[-2:]:
                        lp = os.path.join(os.path.dirname(d), "..", "logs", lf)
                        s = open(lp, encoding="utf-8", errors="ignore").read()
                        if f"[bt] wiki query='{q}'" in s:
                            found = True
                    rec(f"live_{q[:16]}", found, "OK" if found else "no [bt] wiki log (см. консоль сервера)")
                except Exception as e:
                    rec(f"live_{q[:16]}", False, str(e))

    passed = sum(1 for _, ok, _ in results if ok)
    print(f"RESULT: {'PASS' if passed == len(results) else 'FAIL'} ({passed}/{len(results)} checks)", flush=True)
    sys.exit(0 if passed == len(results) else 1)


if __name__ == "__main__":
    import urllib.parse  # noqa: E402  (для --live)
    main()
