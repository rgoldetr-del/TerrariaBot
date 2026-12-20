# -*- coding: utf-8 -*-
"""Интеграционный тест: сервер TShock + плагин TerrariaBot + локальная LLM.

Запускает сервер, ждёт входа бота Bot 00001, создаёт второго фейка Bot 00002
и от его имени пишет в чат команды боту («бот иди за мной» и т.д.).
Проверяет по логу сервера, что мост «чат → LLM → действие» сработал.
"""
import os, subprocess, sys, time, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WD = os.path.join(ROOT, "vendor", "TShock-1.4.6", "TShockLauncher", "bin", "Release", "net9.0")
WORLD = os.path.join(WD, "worlds", "TerrariaBotTest.wld")
OUT = os.path.join(WD, "bot-server.out.log")
ERR = os.path.join(WD, "bot-server.err.log")


class Session:
    def __init__(self):
        for p in (OUT, ERR):
            if os.path.exists(p):
                os.remove(p)
        self.out = open(OUT, "wb")
        self.err = open(ERR, "wb")
        self.pos = 0
        self.text = ""
        self.p = subprocess.Popen(
            [os.path.join(WD, "TShock.Server.exe"), "-world", WORLD, "-port", "7777", "-maxplayers", "8", "-forceupdate"],
            cwd=WD, stdin=subprocess.PIPE, stdout=self.out, stderr=self.err,
            creationflags=0x08000000,
        )

    def read_new(self):
        with open(OUT, "rb") as f:
            f.seek(self.pos)
            data = f.read()
            self.pos += len(data)
        self.text += data.decode("utf-8", "replace")
        return self.text

    def wait_for(self, pattern, timeout=40, start=0):
        rx = re.compile(pattern)
        t0 = time.time()
        while time.time() - t0 < timeout:
            txt = self.read_new()
            m = rx.search(txt, start)
            if m:
                return m
            time.sleep(0.25)
        return None

    def send(self, line):
        # Консоль TShock читает stdin в кодировке OEM (cp866).
        self.p.stdin.write((line + "\r\n").encode("cp866", "replace"))
        self.p.stdin.flush()

    def stop(self):
        try:
            self.send("save")
            time.sleep(5)
        except Exception:
            pass
        try:
            self.p.terminate()
            self.p.wait(10)
        except Exception:
            try: self.p.kill()
            except Exception: pass
        self.out.close(); self.err.close()


def main():
    summary_path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ.get("TEMP", "."), "bot_smoke_summary.txt")
    lines = []
    def log(msg):
        lines.append(msg)

    s = Session()
    try:
        ok = s.wait_for(r"Auto-start call finished", 40)
        log(f"server up + autostart: {'OK' if ok else 'FAIL'}")
        # ждём, пока бот войдёт в мир (StartPlaying)
        m = s.wait_for(r"\[Bot 00001\] StartPlaying", 40, start=ok.end() if ok else 0)
        log(f"bot StartPlaying: {'OK' if m else 'FAIL'}")
        time.sleep(10)

        s.send("f status"); time.sleep(1)
        s.send("f add")
        m = s.wait_for(r"\[Bot 00002\] StartPlaying", 40, start=m.end() if m else 0)
        log(f"second fake StartPlaying: {'OK' if m else 'FAIL'}")
        time.sleep(8)
        s.send("f status"); time.sleep(1)

        def chat_and_expect(text, expect, timeout=30, pause=3.0):
            base = len(s.text)
            s.send(f"f chat 1 {text}")
            got = s.wait_for(re.escape(expect), timeout, start=base)
            time.sleep(pause)
            s.send("f status"); time.sleep(1)
            log(f"chat '{text}' -> expect '{expect}': {'OK' if got else 'FAIL'}")
            return got

        chat_and_expect("бот иди за мной", "-> FOLLOW", pause=4)
        chat_and_expect("бот стой", "-> STOP", pause=2)
        chat_and_expect("бот прыгни", "-> JUMP", pause=2)
        chat_and_expect("бот скажи привет всем", "-> SAY", pause=1)
        chat_and_expect("бот как дела?", "-> NONE", pause=1)

        s.send("f status"); time.sleep(1)
        log("---- log excerpt (last 12000 chars) ----")
        log(s.text[-12000:])
    finally:
        s.stop()
    with open(summary_path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))
    print("summary written:", summary_path)


if __name__ == "__main__":
    main()
