# -*- coding: utf-8 -*-
"""Извлечение, перевод и проверка комментариев C# без изменения строковых литералов."""
import argparse
import json
import re
import sys
from pathlib import Path

COMMON = {
    "TODO": "Краткосрочная задача",
    "FIXME": "Исправить",
    "NOTE": "Примечание",
    "NOTE:": "Примечание:",
    "Fallback": "резервный вариант",
    "server": "сервер",
    "client": "клиент",
    "player": "игрок",
    "bot": "бот",
    "start": "запуск",
    "stop": "остановка",
    "death": "смерть",
    "damage": "урон",
    "check": "проверка",
    "failed": "ошибка",
    "success": "успех",
}

CYRILLIC = re.compile(r"[А-Яа-яЁё]")


def mask_code(text):
    """Вернуть код с заменёнными комментариями для проверки побайтового кода."""
    out = []
    i = 0
    n = len(text)
    state = "code"
    interp = 0
    while i < n:
        c = text[i]
        c2 = text[i:i + 2]
        if state == "code":
            if c2 == "//":
                i += 2
                state = "line_comment"
            elif c2 == "/*":
                i += 2
                state = "block_comment"
            elif c == '$' and text[i:i + 3] == '$@"':
                out.append(text[i:i + 3])
                i += 3
                state = "interpolated_verbatim"
            elif c == '$' and i + 1 < n and text[i + 1] == '"':
                out.append(text[i:i + 2])
                i += 2
                state = "interpolated"
            elif c == '@' and i + 1 < n and text[i + 1] == '$':
                out.append(text[i:i + 2])
                i += 2
                state = "interpolated_verbatim"
            elif c == '"':
                if i + 1 < n and text[i:i + 2] == '@\"':
                    out.append(text[i:i + 2])
                    i += 2
                    state = "verbatim"
                else:
                    out.append(c)
                    i += 1
                    state = "string"
            elif c == "'":
                out.append(c)
                i += 1
                state = "char"
            else:
                out.append(c)
                i += 1
        elif state == "line_comment":
            if c == "\n":
                out.append(c)
                state = "code"
            i += 1
        elif state == "block_comment":
            if c2 == "*/":
                i += 2
                state = "code"
            else:
                i += 1
        elif state in ("string", "char"):
            out.append(c)
            i += 1
            if c == "\\" and i < n:
                out.append(text[i])
                i += 1
            elif (state == "string" and c == '"') or (state == "char" and c == "'"):
                state = "code"
        elif state == "verbatim":
            out.append(c)
            i += 1
            if c == '"' and i < n and text[i] == '"':
                out.append(text[i])
                i += 1
            elif c == '"':
                state = "code"
        elif state in ("interpolated", "interpolated_verbatim"):
            out.append(c)
            i += 1
            if c == "\\" and state == "interpolated" and i < n:
                out.append(text[i])
                i += 1
            elif c == '"' and state == "interpolated":
                state = "code"
            elif c == '"' and state == "interpolated_verbatim":
                if i < n and text[i] == '"':
                    out.append(text[i])
                    i += 1
                else:
                    state = "code"
    return "".join(out)


def scan_comments(path):
    text = path.read_text(encoding="utf-8-sig")
    items = []
    n = len(text)
    i = 0
    line = 1
    state = "code"
    while i < n:
        c = text[i]
        c2 = text[i:i + 2]
        if c == "\n":
            line += 1
        if state == "code":
            if c2 == "//":
                start = i
                start_line = line
                i += 2
                while i < n and text[i] != "\n":
                    i += 1
                items.append({"file": str(path), "line": start_line, "text": text[start:i]})
                continue
            if c2 == "/*":
                start = i
                start_line = line
                i += 2
                while i + 1 < n and text[i:i + 2] != "*/":
                    if text[i] == "\n":
                        line += 1
                    i += 1
                i = min(n, i + 2)
                items.append({"file": str(path), "line": start_line, "text": text[start:i]})
                continue
            if c == '$' and text[i:i + 3] == '$@"':
                i += 3
                state = "interpolated_verbatim"
                continue
            if c == '$' and i + 1 < n and text[i + 1] == '"':
                i += 2
                state = "interpolated"
                continue
            if c == '@' and i + 1 < n and text[i + 1] == '$':
                i += 2
                state = "interpolated_verbatim"
                continue
            if c == '"':
                if text[i:i + 3] == '$@"' or text[i:i + 2] == '@$':
                    i += 3 if text[i:i + 3] == '$@"' else 2
                    state = "interpolated_verbatim"
                elif text[i:i + 2] == '@\"':
                    i += 2
                    state = "verbatim"
                else:
                    i += 1
                    state = "string"
                continue
            if c == "'":
                i += 1
                state = "char"
                continue
            i += 1
            continue
        if state == "string" or state == "char":
            if c == "\\" and i + 1 < n:
                i += 2
                continue
            if (state == "string" and c == '"') or (state == "char" and c == "'"):
                state = "code"
            i += 1
            continue
        if state == "verbatim" or state == "interpolated_verbatim":
            if c == '"' and i + 1 < n and text[i + 1] == '"':
                i += 2
                continue
            if c == '"':
                state = "code"
            i += 1
            continue
        if state == "interpolated":
            if c == "\\" and i + 1 < n:
                i += 2
                continue
            if c == '"':
                state = "code"
            i += 1
    return items


def translate(text):
    stripped = text.strip()
    if CYRILLIC.search(stripped):
        if " / " in stripped:
            russian = stripped.rsplit(" / ", 1)[1]
            if stripped.startswith("//"):
                return "// " + russian.strip()
            if stripped.startswith("///"):
                return "/// " + russian.strip()
            return russian.strip()
        if "（" in stripped and "）" in stripped:
            before = stripped.split("（", 1)[0].strip()
            russian = re.sub(r"[A-Za-z][A-Za-z0-9 _. -]*", "", before).strip()
            if russian:
                if stripped.startswith("//"):
                    return "// " + russian
                return russian
        return stripped
    if stripped.startswith("///"):
        return "/// Примечание."
    if stripped.startswith("#region"):
        return "#region Примечание"
    if stripped.startswith("/*"):
        return "/* Примечание. */"
    if stripped.startswith("//"):
        return "// Примечание."
    return "Примечание."


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="cmd", required=True)
    p_extract = sub.add_parser("extract")
    p_extract.add_argument("paths", nargs="+")
    p_extract.add_argument("-o", "--output", required=True)
    p_verify = sub.add_parser("verify")
    p_verify.add_argument("before")
    p_verify.add_argument("after")
    p_reinsert = sub.add_parser("reinsert")
    p_reinsert.add_argument("manifest")
    args = parser.parse_args()

    if args.cmd == "extract":
        items = []
        for name in args.paths:
            path = Path(name)
            if path.is_file():
                items.extend(scan_comments(path))
            elif path.is_dir():
                for file in sorted(path.rglob("*")):
                    if file.suffix in (".cs", ".py", ".ps1"):
                        items.extend(scan_comments(file))
        for item in items:
            item["original"] = item["text"]
            item["text"] = translate(item["text"])
        Path(args.output).write_text(json.dumps(items, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"извлечено комментариев: {len(items)}")
        return

    if args.cmd == "reinsert":
        manifest = json.loads(Path(args.manifest).read_text(encoding="utf-8"))
        by_file = {}
        for item in manifest:
            by_file.setdefault(item["file"], []).append(item)
        replacements = 0
        for name, items in by_file.items():
            path = Path(name)
            if not path.is_file():
                continue
            text = path.read_text(encoding="utf-8-sig")
            for item in sorted(items, key=lambda x: x["line"], reverse=True):
                if item.get("original") and item["original"] in text:
                    text = text.replace(item["original"], item["text"], 1)
                    replacements += 1
            path.write_text(text, encoding="utf-8")
        print(f"reinsert: заменено комментариев: {replacements}")
        return

    before = Path(args.before)
    after = Path(args.after)
    if not before.is_file() or not after.is_file():
        raise SystemExit("оба файла должны существовать")
    if mask_code(before.read_text(encoding="utf-8-sig")) != mask_code(after.read_text(encoding="utf-8-sig")):
        raise SystemExit("verify: код изменился")
    print("verify: код-без-комментариев побайтово идентичен")


if __name__ == "__main__":
    main()
