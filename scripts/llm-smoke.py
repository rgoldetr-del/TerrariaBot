# -*- coding: utf-8 -*-
"""Проверка локальной LLM (llama-server) на диспетчеризации действий бота."""
import json, sys, time, urllib.request

URL = "http://127.0.0.1:8080/v1/chat/completions"

def chat(messages, schema=None, max_tokens=64, temperature=0.0):
    body = {"model": "bot", "messages": messages, "temperature": temperature, "max_tokens": max_tokens}
    if schema is not None:
        body["response_format"] = {"type": "json_schema", "json_schema": {"name": "act", "strict": True, "schema": schema}}
    req = urllib.request.Request(URL, data=json.dumps(body, ensure_ascii=False).encode("utf-8"), headers={"Content-Type": "application/json"})
    t = time.time()
    with urllib.request.urlopen(req, timeout=180) as r:
        d = json.load(r)
    return d, time.time() - t

SCHEMA = {
    "type": "object",
    "properties": {
        "fn": {"type": "string", "enum": ["STOP", "JUMP", "SAY", "DIG", "NONE"]},
        "arg": {"type": "string"}
    },
    "required": ["fn", "arg"],
    "additionalProperties": False
}

SYS_RU = (
    "Ты диспетчер действий игрового бота в Terraria. Преврати сообщение игрока в одно действие.\n"
    "Отвечай ТОЛЬКО JSON вида {\"fn\":\"ID\",\"arg\":\"...\"}.\n"
    "Действия:\n"
    "STOP — остановиться: «стой», «стоп», «остановись», «хватит».\n"
    "JUMP — прыгнуть: «прыгни», «прыгай», «прыжок».\n"
    "SAY — написать сообщение в чат: «скажи ...», «напиши ...», «ответь ...». arg: текст сообщения без слов «скажи/напиши».\n"
    "DIG — копать: «копай вниз» -> arg down, «копай» -> arg front, «копай x,y» -> arg x,y.\n"
    "NONE — всё остальное: вопросы, болтовня, непонятные просьбы, а также «иди за мной», «следуй за мной», «подойди ко мне» (это действие удалено).\n"
    "Примеры:\n"
    "«прыгни» -> {\"fn\":\"JUMP\",\"arg\":\"\"}\n"
    "«скажи привет» -> {\"fn\":\"SAY\",\"arg\":\"привет\"}\n"
    "«копай вниз» -> {\"fn\":\"DIG\",\"arg\":\"down\"}\n"
    "«как дела?» -> {\"fn\":\"NONE\",\"arg\":\"\"}"
)

def main():
    out = sys.stdout
    tests = [
        ("иди за мной", "NONE"),
        ("следуй за мной", "NONE"),
        ("стой", "STOP"),
        ("остановись", "STOP"),
        ("прыгни", "JUMP"),
        ("прыгай", "JUMP"),
        ("скажи привет всем", "SAY"),
        ("напиши в чат: я бот", "SAY"),
        ("как дела?", "NONE"),
        ("расскажи анекдот", "NONE"),
        ("какой сегодня день?", "NONE"),
        ("копай вниз", "DIG", "down"),
    ]
    ok = 0
    for test in tests:
        user, expected = test[0], test[1]
        expected_arg = test[2] if len(test) > 2 else None
        d, dt = chat([{"role": "system", "content": SYS_RU}, {"role": "user", "content": user}], SCHEMA)
        content = d["choices"][0]["message"]["content"]
        tm = d.get("timings", {})
        try:
            obj = json.loads(content)
            fnv = obj.get("fn")
            argv = obj.get("arg")
        except Exception:
            obj = None; fnv = None; argv = None
        good = fnv == expected and (expected_arg is None or argv == expected_arg)
        ok += good
        exp_text = expected if expected_arg is None else f"{expected} arg={expected_arg}"
        out.write(f"{'OK ' if good else 'BAD'} {dt:4.2f}s tps={tm.get('predicted_per_second',0):4.1f} user={user!r} -> {content!r} (expected {exp_text})\n")
    out.write(f"score {ok}/{len(tests)}\n")

if __name__ == "__main__":
    out_path = sys.argv[1] if len(sys.argv) > 1 else None
    if out_path:
        sys.stdout = open(out_path, "w", encoding="utf-8")
    main()
