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
PLUGIN_CFG = os.path.join(WD, "tshock", "TerrariaBot", "peizhiwenjian.json")
WORLD = r"worlds\TerrariaBotTest.wld"
REST_PORT = 7878
TOKEN = "smoke-" + secrets.token_hex(8)
TOKEN_LOW = "smokelow-" + secrets.token_hex(8)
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
    had_plugin_cfg = os.path.isfile(PLUGIN_CFG)
    if had_plugin_cfg:
        shutil.copy2(PLUGIN_CFG, os.path.join(bdir, "peizhiwenjian.json"))
    return bdir, had_plugin_cfg


def restore_files(bdir, had_plugin_cfg):
    for name, dst in (("config.json", TSHOCK_CFG), ("tshock.sqlite", TSHOCK_DB)):
        shutil.copy2(os.path.join(bdir, name), dst)
    if had_plugin_cfg:
        shutil.copy2(os.path.join(bdir, "peizhiwenjian.json"), PLUGIN_CFG)
    elif os.path.isfile(PLUGIN_CFG):
        os.remove(PLUGIN_CFG)


def enable_rest():
    with open(TSHOCK_CFG, encoding="utf-8") as f:
        data = json.load(f)
    s = data["Settings"]
    s["RestApiEnabled"] = True
    s["RestApiPort"] = REST_PORT
    s["ApplicationRestTokens"] = {
        TOKEN: {"Username": "smoke", "UserGroupName": "owner"},
        TOKEN_LOW: {"Username": "smokelow", "UserGroupName": "default"},
    }
    with open(TSHOCK_CFG, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, indent=4, ensure_ascii=False)

    con = sqlite3.connect(TSHOCK_DB)
    for group, perms in (
        ("owner", ("tshock.rest.command", "tshock.rest.maintenance", "fake.use", "fake.admin", "tshock.npc.butcher")),
        # низкопривилегированный токен: REST и fake.use есть, fake.admin (нужного для /bot add) нет
        ("default", ("tshock.rest.command", "tshock.rest.maintenance", "fake.use")),
    ):
        row = con.execute("select Commands from GroupList where GroupName=?", (group,)).fetchone()
        if row is None:
            con.execute("insert into GroupList (GroupName, Commands) values (?, ?)", (group, ""))
            # на случай другой схемы колонок просто добавим группу не критично: тест ниже пропустится
            row = ("",)
        parts = [p for p in (row[0] if row[0] else "").split(",") if p]
        for perm in perms:
            if perm not in parts:
                parts.append(perm)
        con.execute("update GroupList set Commands=? where GroupName=?", (",".join(parts), group))
    con.commit()
    con.close()


def enable_hybrid():
    os.makedirs(os.path.dirname(PLUGIN_CFG), exist_ok=True)
    try:
        with open(PLUGIN_CFG, encoding="utf-8") as f:
            data = json.load(f)
    except FileNotFoundError:
        data = {}
    data["HybridMode"] = True
    with open(PLUGIN_CFG, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, indent=4, ensure_ascii=False)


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

    def rawcmd(self, cmd, token=None):
        url = f"http://127.0.0.1:{REST_PORT}/v3/server/rawcmd?" + urllib.parse.urlencode(
            {"token": token or TOKEN, "cmd": cmd}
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
        "hybrid_mode": os.environ.get("TERRARIABOT_HYBRID", "0") == "1",
        "two_bodies": os.environ.get("TERRARIABOT_TWO_BODIES", "0") == "1",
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

    bdir, had_plugin_cfg = backup_files()
    srv = Server()
    all_ok = False
    try:
        enable_rest()
        if summary["hybrid_mode"]:
            enable_hybrid()
        srv.start()
        # п.1 ТЗ: AutoStart по умолчанию выключен — бот заходит только по /bot add (админ).
        ok_rest, body = srv.wait_rest(90)
        record("rest_api_ready", ok_rest, "" if ok_rest else f"rawcmd failed: {body[:200]}")
        # REST поднимается раньше загрузки мира; ждём первый игровой тик, иначе /bot add
        # пытается подключиться к ещё не открытому порту 7777 (SocketException connection refused).
        wready = srv.wait_log(r"\[TerrariaBot\] tick=1 world=", 90, start=0)
        record("world_loaded", bool(wready), "first tick logged" if wready else "no tick=1 log within 90s")
        time.sleep(1)
        no_auto = "[Bot 00001] StartPlaying" not in srv.log() and "[Bot 00001] starting kit" not in srv.log()
        record("no_autostart_by_default", no_auto, "no bot before /bot add" if no_auto else "bot auto-started!")

        base = len(srv.log())
        add_cmd = "/bot add 2" if summary["two_bodies"] else "/bot add"
        code, body = srv.rawcmd(add_cmd)
        m = srv.wait_log(r"\[Bot 00001\] StartPlaying", 60, start=base)
        kit = srv.wait_log(r"\[kit\] Bot 00001 starting kit verified in server inventory", 20, start=base) if m else None
        record("bot_add_creates_bot1", code == 200 and bool(m), f"HTTP {code}" + (", Bot 00001 joined" if m else f", timeout; body={body[:200]!r}"))
        record("starting_kit_bot1", bool(kit), "copper shortsword/pickaxe/axe slots=0..2" if kit else "no [kit] log")
        if summary["hybrid_mode"]:
            order = srv.wait_log(r"\[brain\]|[[]order[]]|[[]tel[]]", 20, start=base)
            record("hybrid_http_contract", bool(order), "brain/order/tel marker observed" if order else "no HTTP contract marker")
        if summary["two_bodies"]:
            second_join = srv.wait_log(r"\[Bot 00002\] StartPlaying", 60, start=base)
            second = srv.wait_log(r"\[bot\] process started.*name='Bot 00002'", 30, start=base)
            record("bot_add_creates_bot2", bool(second_join), "Bot 00002 joined" if second_join else "Bot 00002 did not join")
            record("two_hybrid_bodies", bool(second), "second process started" if second else "second process not observed")
        if summary["hybrid_mode"]:
            for bot_name in ("Bot 00001", "Bot 00002") if summary["two_bodies"] else ("Bot 00001",):
                order = srv.wait_log(
                    r"\[needs-hybrid\] " + re.escape(bot_name) + r":",
                    35, start=base,
                )
                record("hybrid_order_" + bot_name.replace(" ", "_"), bool(order),
                       order.group(0).strip() if order else "no deterministic hybrid order")
            listing_code, listing_body = srv.rawcmd("/bot list")
            list_ok = listing_code == 200 and "body=running" in listing_body.lower()
            record("hybrid_bot_list_processes", list_ok,
                   f"HTTP {listing_code}; body-running={'yes' if list_ok else 'no'}")
            move_base = len(srv.log())
            srv.rawcmd("/bt goto-name Bot 00001 100 100")
            move_order = srv.wait_log(
                r"\[order\] seq=\d+ kind=goto target=\(100,100\)",
                20, start=move_base,
            )
            record("hybrid_movement_order", bool(move_order),
                   move_order.group(0).strip() if move_order else "no goto order marker")
            telemetry = srv.wait_log(
                r"\[tel\] state=(moving|arrived)",
                20, start=move_base,
            )
            record("hybrid_telemetry_state", bool(telemetry),
                   telemetry.group(0).strip() if telemetry else "no telemetry state marker")
            say_base = len(srv.log())
            srv.rawcmd("/bt act SAY free:гибрид тест")
            say_order = srv.wait_log(
                r"\[order\] say text='гибрид тест'",
                20, start=say_base,
            )
            record("hybrid_say_order", bool(say_order),
                   say_order.group(0).strip() if say_order else "no /say order marker")
            remove_indices = (1, 0) if summary["two_bodies"] else (0,)
            for index in remove_indices:
                remove_base = len(srv.log())
                remove_code, _ = srv.rawcmd(f"/bot remove {index}")
                removed = srv.wait_log(
                    r"\[bot\] remove slot=" + str(index) + r" name=",
                    15, start=remove_base,
                )
                record(f"hybrid_remove_{index}", remove_code == 200 and bool(removed),
                       f"HTTP {remove_code}; removed={'yes' if removed else 'no'}")
            all_ok = all(x["status"] == "PASS" for x in steps)
            summary["passed"] = all_ok
            return
        if not m:
            print(srv.log()[-3000:])
            return
        # Задача 5: детерминированный NeedsDriver сам начинает прогрессию сразу после входа;
        # для проверок стартового инвентаря и чата удерживаем бота на месте.
        srv.rawcmd("/bt act STOP")
        time.sleep(0.5)

        # clear enemies before chat tests (stable world)
        srv.rawcmd("/butcher")
        time.sleep(2)

        # 1. f status
        base = len(srv.log())
        code, body = srv.rawcmd("/f status")
        m = srv.wait_log(r"\[TerrariaBot\] status slot=0 ", 10, start=base)
        record("f_status", code == 200 and bool(m), f"HTTP {code}" + (f", {m.group(0).strip()}" if m else ""))

        # 2. /bot add (админ) — второй бот для синтетического чата через /f chat 1
        base = len(srv.log())
        code, body = srv.rawcmd("/bot add")
        m2 = srv.wait_log(r"\[Bot 00002\] StartPlaying", 40, start=base)
        kit2 = srv.wait_log(r"\[kit\] Bot 00002 starting kit verified in server inventory", 20, start=base) if m2 else None
        record("bot_add_creates_bot2", code == 200 and bool(m2) and bool(kit2),
               f"HTTP {code}" + (", Bot 00002 joined with kit" if m2 and kit2 else f", bot2={bool(m2)} kit={bool(kit2)}"))
        time.sleep(2)

        # 3. /bot add без fake.admin (группа default) — отклоняется, новых ботов нет
        base = len(srv.log())
        low_code, low_body = srv.rawcmd("/bot add", token=TOKEN_LOW)
        time.sleep(2.5)
        denied = "[Bot 00003] StartPlaying" not in srv.log()[base:] and "[bot] add requested" not in srv.log()[base:]
        record("bot_add_denied_without_admin", denied,
               f"HTTP {low_code}; no Bot 00003 created" if denied else f"HTTP {low_code}; body={low_body[:160]!r} tail={srv.log()[base:][-200:]!r}")

        # 4. /bot remove 1 (админ) и повторный /bot add возвращает Bot 00002
        base = len(srv.log())
        rc, rb = srv.rawcmd("/bot remove 1")
        rm = srv.wait_log(r"\[bot\] remove slot=1 name='Bot 00002'", 10, start=base)
        record("bot_remove_slot1", rc == 200 and bool(rm), f"HTTP {rc}" + (", removed" if rm else f", body={rb[:120]!r}"))
        time.sleep(1.5)
        base = len(srv.log())
        rc, rb = srv.rawcmd("/bot add")
        re2 = srv.wait_log(r"\[Bot 00002\] StartPlaying", 40, start=base)
        record("bot_add_after_remove", rc == 200 and bool(re2), f"HTTP {rc}" + (", Bot 00002 joined" if re2 else ", timeout"))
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
        # Задача 1: FOLLOW удалён. «иди за мной» и отрицание → NONE, в логе не должно быть -> FOLLOW.
        for nm, phrase in (("chat_follow_removed", "бот иди за мной"),
                           ("chat_negated_follow_none", "бот не иди за мной")):
            base = len(srv.log())
            code, body = srv.rawcmd("/f chat 1 " + phrase)
            act = srv.wait_log(r"\[TerrariaBot\] action \[(llm|fallback)\] .* -> NONE\b", 25, start=base)
            segment = srv.log()[base:]
            no_follow = "-> FOLLOW" not in segment
            detail = f"HTTP {code}; action=NONE={'yes' if act else 'no'}; follow={'absent' if no_follow else 'PRESENT'}"
            if not act:
                detail += f"; last={segment[-260:]!r}"
            record(nm, code == 200 and bool(act) and no_follow, detail)
            time.sleep(1.5)

        # ---- детерминированные проверки новых handlers в обход LLM (/bt act) ----
        def act_case(name, fn, arg, result_pattern, reply_pattern=None, extra_pattern=None, timeout=20):
            base = len(srv.log())
            cmd = f"/bt act {fn} {arg}".strip()
            code, body = srv.rawcmd(cmd)
            res_re = result_pattern.lstrip("^")
            line = srv.wait_log(r"\[bt\] act fn=" + re.escape(fn) + r" arg=.* result=" + res_re, timeout, start=base)
            reply = srv.wait_log(reply_pattern, timeout, start=base) if reply_pattern else True
            extra = srv.wait_log(extra_pattern, timeout, start=base) if extra_pattern else True
            segment = srv.log()[base:]
            ok = code == 200 and bool(line) and bool(reply) and bool(extra)
            detail = f"HTTP {code}; result={'yes' if line else 'no'}; reply={'yes' if reply else 'no'}"
            if not ok:
                detail += f"; tail={segment[-400:]!r}"
            record(name, ok, detail)
            time.sleep(0.8)
            return segment

        act_case("act_stop", "STOP", "", r"^ok\b", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Стою\.")
        act_case("act_check_inventory", "CHECK", "inventory", r"^check-inv\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: В сумке: Медный короткий меч x1, Медная кирка x1, Медный топор x1\.")
        act_case("act_remember_home", "REMEMBER", "home", r"^remember-ok\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: Запомнил: home \(\d+, \d+\)\.")
        # зелье в стартовый набор не входит: при полном HP — "Я здоров", при уроне — "Нет лечебных зелий"
        act_case("act_rest_heal_full", "REST", "heal", r"^(rest-heal-full|rest-heal-no-potion)\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: (Я здоров\.|Нет лечебных зелий в сумке\.)")
        # чистим врагов непосредственно перед FIGHT, чтобы детерминированно проверить no-target
        srv.rawcmd("/butcher")
        time.sleep(1.2)
        # FIGHT nearest: результат — либо цель взята в бой (target ...), либо сразу finished (no-target/killed).
        base = len(srv.log())
        code, body = srv.rawcmd("/bt act FIGHT nearest")
        fres = srv.wait_log(r"\[bt\] act fn=FIGHT arg='nearest' result=goal-fight", 10, start=base)
        freply = srv.wait_log(r"\[TerrariaBot\] -> \[Bot 00001\] chat: (Атакую\.|Иду на босса\.|Не вижу подходящей цели\.)", 10, start=base)
        fgoal = srv.wait_log(r"\[goal\] (fight 'nearest': target |Bot 00001 fight 'nearest' finished:)", 20, start=base)
        record("act_fight_nearest", code == 200 and bool(fres) and bool(freply) and bool(fgoal),
               f"HTTP {code}; result={'yes' if fres else 'no'}; reply={'yes' if freply else 'no'}; goal={'yes' if fgoal else 'no'}"
               + (f" ({fgoal.group(0).strip()[:120]})" if fgoal else ""))
        srv.rawcmd("/bt act STOP")
        time.sleep(0.8)
        act_case("act_chest_list", "CHEST", "list", r"^(ok-list:\d+|no-chests)\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: (Вижу: |Сундуков рядом не вижу\.)")
        act_case("act_craft_torch_missing", "CRAFT", "Факел", r"^missing-items\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: Не хватает: .*")
        act_case("act_item_drop_axe", "ITEM", "drop Медный топор", r"^ok\b|^not-found\b")
        act_case("act_item_pickup_axe", "ITEM", "pickup Медный топор", r"^ok\b")
        act_case("act_check_inventory_after_pickup", "CHECK", "inventory", r"^check-inv\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: В сумке: .*Медный топор")
        # EXPLORE: ставит цель, строит A*-путь к waypoint; затем STOP снимает цель.
        act_case("act_explore_east_start", "EXPLORE", "east", r"^goal-explore\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: Иду исследовать: east\.")
        explore = srv.wait_log(r"\[goal\] explore 'east':", 20)
        record("act_explore_east_path", bool(explore), explore.group(0).strip() if explore else "no [goal] explore log")
        act_case("act_explore_stop", "STOP", "", r"^ok\b", r"\[TerrariaBot\] -> \[Bot 00001\] chat: Стою\.")
        # GATHER wood: ищем дерево, идём/копаем; ждём реального события mined/finished.
        # чистим врагов перед GATHER, чтобы зомби не отвлекали бота от копки (флак smoke).
        srv.rawcmd("/butcher")
        time.sleep(1.2)
        base = len(srv.log())
        code, body = srv.rawcmd("/bt act GATHER wood")
        gstart = srv.wait_log(r"\[bt\] act fn=GATHER arg='wood' result=goal-gather", 15, start=base)
        greet = srv.wait_log(r"\[TerrariaBot\] -> \[Bot 00001\] chat: Добываю: wood\.", 15, start=base)
        record("act_gather_wood_start", code == 200 and bool(gstart) and bool(greet),
               f"HTTP {code}; result={'yes' if gstart else 'no'}; reply={'yes' if greet else 'no'}")
        gather = srv.wait_log(
            r"\[goal\] gather 'wood': mined tile=|\[goal\] Bot 00001 gather 'wood' finished:",
            75, start=base)
        record("act_gather_wood_progress", bool(gather), gather.group(0).strip()[:180] if gather else "no mined/finished log within 60s")
        srv.rawcmd("/bt act STOP")
        time.sleep(0.8)

        # CHECK ground/nearby — просто smoke, что handlers отвечают
        act_case("act_check_ground", "CHECK", "ground", r"^check-ground\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: (На земле: |На земле пусто\.)")
        act_case("act_check_nearby", "CHECK", "nearby", r"^check-nearby\b",
                 r"\[TerrariaBot\] -> \[Bot 00001\] chat: (Враги: |Никого рядом\.)")

        # ---- задача 5/6: план (blocks+wait+goal), on_fail, RAG-вики, проактив ----
        import base64 as _b64
        def _plan_cmd(js):
            return "/bt plan " + _b64.urlsafe_b64encode(js.encode("utf-8")).decode("ascii").rstrip("=")

        base = len(srv.log())
        plan_json = '{"blocks":[{"type":"say","value":"free:план ок"},{"type":"wait","value":"0.3"},{"type":"do","value":"STATUS"}],"goal":{"fn":"NONE","arg":""},"on_fail":""}'
        code, body = srv.rawcmd(_plan_cmd(plan_json))
        p_done = srv.wait_log(r"\[plan\] done: blocks only", 15, start=base)
        p_say = srv.wait_log(r"\[TerrariaBot\] -> \[Bot 00001\] chat: план ок", 15, start=base)
        seg = srv.log()[base:]
        p_steps = ("[plan] step 1/3 say" in seg) and ("[plan] wait done" in seg) and ("[plan] step 3/3 do" in seg)
        record("plan_blocks_say_wait_do", code == 200 and bool(p_done) and bool(p_say) and p_steps,
               f"HTTP {code}; done={'yes' if p_done else 'no'}; say={'yes' if p_say else 'no'}; steps={'yes' if p_steps else 'no'}")

        base = len(srv.log())
        fail_json = '{"blocks":[{"type":"do","value":"ITEM drop Diamond"}],"goal":{"fn":"NONE","arg":""},"on_fail":"free:Не вышло"}'
        code, body = srv.rawcmd(_plan_cmd(fail_json))
        p_abort = srv.wait_log(r"\[plan\] abort: block 1/1 do", 15, start=base)
        p_fail_say = srv.wait_log(r"\[TerrariaBot\] -> \[Bot 00001\] chat: Не вышло", 15, start=base)
        p_onfail = srv.wait_log(r"\[plan\] on_fail 'free:Не вышло'", 15, start=base)
        record("plan_on_fail", code == 200 and bool(p_abort) and bool(p_fail_say) and bool(p_onfail),
               f"HTTP {code}; abort={'yes' if p_abort else 'no'}; on_fail={'yes' if p_onfail else 'no'}; say={'yes' if p_fail_say else 'no'}")

        base = len(srv.log())
        goal_json = '{"blocks":[],"goal":{"fn":"JUMP","arg":""},"on_fail":""}'
        code, body = srv.rawcmd(_plan_cmd(goal_json))
        p_goal = srv.wait_log(r"\[plan\] goal JUMP -> ok", 15, start=base)
        record("plan_goal_jump", code == 200 and bool(p_goal), f"HTTP {code}; goal={'yes' if p_goal else 'no'}")

        base = len(srv.log())
        bad_json = '{"blocks":[{"type":"do","value":"GATHER wood"}],"goal":{"fn":"NONE","arg":""},"on_fail":""}'
        code, body = srv.rawcmd(_plan_cmd(bad_json))
        p_inv = srv.wait_log(r"\[bt\] plan invalid: block\[0\]:do-not-instant:GATHER", 10, start=base)
        record("plan_invalid_do_rejected", code == 200 and bool(p_inv), f"HTTP {code}; invalid={'yes' if p_inv else 'no'}")

        base = len(srv.log())
        code, body = srv.rawcmd("/bt wiki король слизней")
        w_hit = srv.wait_log(r"\[bt\] wiki query='король слизней' chunks=\d+ chars=[1-9]\d* top='", 20, start=base)
        w_log = srv.log()[base:]
        w_pos = w_log.find("[bt] wiki query=")
        w_top = bool(w_hit) and w_pos >= 0 and ("Король слизней" in w_log[w_pos:w_pos + 400])
        record("wiki_rag_query_ru", code == 200 and bool(w_hit) and w_top,
               (w_hit.group(0).strip()[:160] if w_hit else "no [bt] wiki log"))

        base = len(srv.log())
        code, body = srv.rawcmd("/bt proactive")
        pr = srv.wait_log(r"\[plan\] proactive trigger:", 10, start=base)
        pr_ans = srv.wait_log(r"\[plan\] (queued|start) source=llm|action \[(llm|fallback|plan|llm-invalid|llm-bad)\] 'Бот простаивает", 45, start=base)
        record("proactive_llm_choice", code == 200 and bool(pr) and bool(pr_ans),
               f"HTTP {code}; trigger={'yes' if pr else 'no'}; answer={'yes' if pr_ans else 'no'}")
        srv.rawcmd("/bt act STOP")
        time.sleep(0.8)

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
        restore_files(bdir, had_plugin_cfg)
        shutil.rmtree(bdir, ignore_errors=True)
        record("restore_config_and_db", True, "config.json + tshock.sqlite restored byte-for-byte")
        all_ok = all(x["status"] == "PASS" for x in steps)
        summary["passed"] = all_ok
        summary["log_excerpt"] = [
            line for line in srv.log().splitlines()
            if any(k in line for k in ("[TerrariaBot] action", "[TerrariaBot] chat [", "chat rejected",
                                       "StartPlaying", "status slot=", "-> [Bot 00001] chat:",
                                       "[goal]", "[kit]", "[bt] act", "[craft]", "[chest]", "[path]", "[plan]", "[wiki]", "[stage]", "[bt] plan",
                                       "[needs-hybrid]", "[order]", "[tel]"))
        ][-80:]
        with open(SUMMARY_PATH, "w", encoding="utf-8") as f:
            json.dump(summary, f, ensure_ascii=False, indent=2)
        print(f"RESULT: {'PASS' if all_ok else 'FAIL'} ({sum(1 for x in steps if x['status'] == 'PASS')}/{len(steps)} steps)")
        print("summary written:", SUMMARY_PATH)
        sys.exit(0 if all_ok else 1)


if __name__ == "__main__":
    main()
