# -*- coding: utf-8 -*-
"""Регрессионный автотест TerrariaBot через TShock REST (stdin сервера не работает).

Что делает скрипт:
  1. Временно сохраняет <WD>/tshock/config.json и tshock.sqlite (бэкап во временную папку).
  2. Включает REST (Settings.RestApiEnabled=true, порт 7878), добавляет временный
     app-token и права owner: tshock.rest.command, tshock.rest.maintenance, fake.use.
  3. Запускает TShock.Server.exe, ждёт AutoStart бота Bot 00001.
  4. Через POST /v3/server/rawcmd?token=...&cmd=... выполняет:
     f status, f add, f chat 1 бот прыгни / где ты? / скажи привет / стой / иди за мной.
  5. Проверяет по логу маркеры action [llm]/[fallback] -> FN и ответы бота в чате.
  6. Пишет summary в JSON-файл (путь — argv[1] или %TEMP%/bot-smoke-summary.json).
  7. Гасит сервер командой /exit через REST и восстанавливает config.json/tshock.sqlite
     байт-в-байт (даже при ошибке).

Запуск (из корня репо, при поднятом llama-server на :8080 для пути [llm]):
    python scripts\\bot-smoke.py
"""
import json
import os
import re
import secrets
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WD = os.path.join(ROOT, "vendor", "TShock-1.4.6", "TShockLauncher", "bin", "Release", "net9.0")
SERVER_EXE = os.path.join(WD, "TShock.Server.exe")
TSHOCK_CFG = os.path.join(WD, "tshock", "config.json")
TSHOCK_DB = os.path.join(WD, "tshock", "tshock.sqlite")
WORLD = r"worlds\TerrariaBotTest.wld"
REST_PORT = 7878
TOKEN = "smoke-" + secrets.token_hex(8)
LOG_PATH = os.path.join(tempfile.gettempdir(), "bot-smoke-server.log")

if len(sys.argv) > 1:
    SUMMARY_PATH = sys.argv[1]
else:
    SUMMARY_PATH = os.path.join(tempfile.gettempdir(), "bot-smoke-summary.json")


def now():
    return datetime.now().strftime("%H:%M:%S")


def backup_files():
    bdir = tempfile.mkdtemp(prefix="terrariabot-smoke-")
    for src, name in ((TSHOCK_CFG, "config.json"), (TSHOCK_DB, "tshock.sqlite")):
        shutil.copy2(src, os.path.join(bdir, name))
    return bdir


def restore_files(bdir):
    for name, dst in (("config.json", TSHOCK_CFG), ("tshock.sqlite", TSHOCK_DB)):
        shutil.copy2(os.path.join(bdir, name), dst)


def enable_rest():
    with open(TSHOCK_CFG, encoding="utf-8") as f:
        data = json.load(f)
    s = data["Settings"]
    s["RestApiEnabled"] = True
    s["RestApiPort"] = REST_PORT
    s["ApplicationRestTokens"] = {TOKEN: {"Username": "smoke", "UserGroupName": "owner"}}
    with open(TSHOCK_CFG, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, indent=4, ensure_ascii=False)

    con = sqlite3.connect(TSHOCK_DB)
    row = con.execute("select Commands from GroupList where GroupName='owner'").fetchone()
    parts = [p for p in (row[0] if row and row[0] else "").split(",") if p]
    for perm in ("tshock.rest.command", "tshock.rest.maintenance", "fake.use"):
        if perm not in parts:
            parts.append(perm)
    con.execute("update GroupList set Commands=? where GroupName='owner'", (",".join(parts),))
    con.commit()
    con.close()


class Server:
    def __init__(self):
        self.p = None
        self.fh = None

    def start(self):
        self.fh = open(LOG_PATH, "wb")
        self.p = subprocess.Popen(
            [SERVER_EXE, "-world", WORLD, "-port", "7777", "-maxplayers", "8", "-forceupdate"],
            cwd=WD, stdin=subprocess.DEVNULL, stdout=self.fh, stderr=subprocess.STDOUT,
        )

    def log(self):
        try:
            with open(LOG_PATH, encoding="utf-8", errors="replace") as f:
                return f.read()
        except OSError:
            return ""

    def wait_log(self, pattern, timeout=60, start=0):
        rx = re.compile(pattern)
        t0 = time.time()
        while time.time() - t0 < timeout:
            m = rx.search(self.log(), start)
            if m:
                return m
            if self.p is not None and self.p.poll() is not None and time.time() - t0 > 2:
                return None
            time.sleep(0.25)
        return None

    def rawcmd(self, cmd):
        url = f"http://127.0.0.1:{REST_PORT}/v3/server/rawcmd?" + urllib.parse.urlencode(
            {"token": TOKEN, "cmd": cmd}
        )
        req = urllib.request.Request(url, data=b"", method="POST")
        try:
            with urllib.request.urlopen(req, timeout=15) as r:
                return r.status, r.read().decode("utf-8", "replace")
        except urllib.error.HTTPError as e:
            return e.code, e.read().decode("utf-8", "replace")
        except Exception as e:
            return None, f"{type(e).__name__}: {e}"

    def wait_rest(self, timeout=30):
        t0 = time.time()
        while time.time() - t0 < timeout:
            code, body = self.rawcmd("/f status")
            if code == 200:
                return True, body
            time.sleep(0.5)
        return False, ""

    def stop_via_exit(self, timeout=30):
        code, body = self.rawcmd("/exit")
        try:
            self.p.wait(timeout=timeout)
            return True, f"/exit -> HTTP {code}"
        except Exception:
            try:
                self.p.kill()
                self.p.wait(timeout=10)
            except Exception:
                pass
            return False, f"server did not exit after /exit (HTTP {code})"


def main():
    summary = {
        "timestamp": datetime.now().isoformat(timespec="seconds"),
        "mode": "rest",
        "rest_port": REST_PORT,
        "steps": [],
        "passed": False,
        "log_excerpt": [],
    }
    steps = summary["steps"]

    def record(name, ok, detail=""):
        status = "PASS" if ok else "FAIL"
        steps.append({"step": name, "status": status, "detail": detail})
        print(f"[{status}] {name}" + (f" — {detail}" if detail else ""))
        return ok

    bdir = backup_files()
    srv = Server()
    all_ok = False
    try:
        enable_rest()
        srv.start()
        m = srv.wait_log(r"\[Bot 00001\] StartPlaying", 120)
        record("server_start_bot1_joined", bool(m), "AutoStart Bot 00001" if m else "timeout waiting StartPlaying")
        if not m:
            print(srv.log()[-3000:])
            return

        ok_rest, body = srv.wait_rest(30)
        record("rest_api_ready", ok_rest, "" if ok_rest else f"rawcmd failed: {body[:200]}")

        # 1. f status
        base = len(srv.log())
        code, body = srv.rawcmd("/f status")
        m = srv.wait_log(r"\[TerrariaBot\] status slot=0 ", 10, start=base)
        record("f_status", code == 200 and bool(m), f"HTTP {code}" + (f", {m.group(0).strip()}" if m else ""))

        # 2. f add
        base = len(srv.log())
        code, body = srv.rawcmd("/f add")
        m = srv.wait_log(r"\[Bot 00002\] StartPlaying", 40, start=base)
        record("f_add_bot2", code == 200 and bool(m), f"HTTP {code}" + (", Bot 00002 joined" if m else ", Bot 00002 not joined"))
        time.sleep(2)

        def chat_case(name, text, fn, reply_pattern):
            base = len(srv.log())
            code, body = srv.rawcmd("/f chat 1 " + text)
            act = srv.wait_log(
                r"\[TerrariaBot\] action \[(llm|fallback)\] .* -> " + re.escape(fn) + r"\b",
                25, start=base,
            )
            reply = srv.wait_log(reply_pattern, 15, start=base) if act else None
            segment = srv.log()[base:]
            source = ""
            if act:
                sm = re.search(r"action \[(llm|fallback)\]", act.group(0))
                source = sm.group(1) if sm else ""
            detail = f"HTTP {code}; action={fn} source={source or 'none'}; reply={'yes' if reply else 'no'}"
            if not act:
                detail += f"; last={segment[-300:]!r}"
            record(name, code == 200 and bool(act) and bool(reply), detail)
            # cooldown 800 ms + время на применение действия
            time.sleep(1.5)

        chat_case("chat_jump", "бот прыгни", "JUMP", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Прыгаю!")
        chat_case("chat_status", "бот где ты?", "STATUS", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Я на \(\d+, \d+\), HP \d+/\d+\.")
        chat_case("chat_say", "бот скажи привет", "SAY", r"\[TerrariaBot\] -> \[Bot 00001\] chat: привет")
        chat_case("chat_stop", "бот стой", "STOP", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Стою\.")
        chat_case("chat_follow", "бот иди за мной", "FOLLOW", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Иду за ")

        all_ok = all(x["status"] == "PASS" for x in steps)
        summary["passed"] = all_ok
    except Exception as e:
        record("exception", False, f"{type(e).__name__}: {e}")
    finally:
        ok_exit, exit_detail = srv.stop_via_exit(30)
        record("server_exit_via_exit", ok_exit, exit_detail)
        if srv.fh:
            try:
                srv.fh.close()
            except Exception:
                pass
        restore_files(bdir)
        shutil.rmtree(bdir, ignore_errors=True)
        record("restore_config_and_db", True, "config.json + tshock.sqlite restored byte-for-byte")

    all_ok = all(x["status"] == "PASS" for x in steps)
    summary["passed"] = all_ok
    summary["log_excerpt"] = [
        line for line in srv.log().splitlines()
        if any(k in line for k in ("[TerrariaBot] action", "[TerrariaBot] chat [", "chat rejected",
                                   "StartPlaying", "status slot=", "-> [Bot 00001] chat:"))
    ][-80:]
    with open(SUMMARY_PATH, "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    print(f"RESULT: {'PASS' if all_ok else 'FAIL'} ({sum(1 for x in steps if x['status'] == 'PASS')}/{len(steps)} steps)")
    print("summary written:", SUMMARY_PATH)
    sys.exit(0 if all_ok else 1)


if __name__ == "__main__":
    main()
