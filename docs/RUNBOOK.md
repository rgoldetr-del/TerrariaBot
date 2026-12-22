# TerrariaBot — RUNBOOK

Бот для Terraria 1.4.6.2 (протокол 329) на TShock 6.2.2.0 / Terraria API 2.1.
Плагин — форк [FakePlayer](https://github.com/) (C#, net9.0, TShock API 2.1).
Лицензия: **GPLv3** (см. `plugin/TerrariaBot/LICENSE`).

## Происхождение зависимостей

- `plugin/TerrariaBot/lib/TrProtocol.dll` — собран из `vendor/TrProtocol-src` (исходники в `vendor`, в репозиторий не входят).
- `plugin/TerrariaBot/lib/FixShock.dll` — вспомогательная библиотека, нужна для сборки плагина.
- Обе DLL лежат в репозитории намеренно: правило `*.dll` в `.gitignore` перекрыто исключением
  `!plugin/TerrariaBot/lib/*.dll`, чтобы сборка из свежего клона была возможна.

## Пути

| Что | Путь |
|---|---|
| Корень проекта | `C:\Users\Пользователь\Desktop\дипсик\TerrariaBot` |
| Плагин | `plugin\TerrariaBot` |
| Проект сборки | `plugin\TerrariaBot\TerrariaBot.csproj` |
| Собранный плагин | `plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll` |
| Сервер (WD) | `vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0` |
| Исполняемый файл сервера | `<WD>\TShock.Server.exe` |
| Плагины сервера | `<WD>\ServerPlugins\` |
| Мир для теста | `<WD>\worlds\TerrariaBotTest.wld` |
| Конфиг TShock | `<WD>\tshock\config.json` |
| База TShock | `<WD>\tshock\tshock.sqlite` |
| Конфиг плагина | `<WD>\tshock\TerrariaBot\配置文件.json` |
| Роли ботов | `<WD>\tshock\TerrariaBot\角色模板` |
| LLM-модель | `models\qwen2.5-3b-instruct-q4_k_m.gguf` |
| llama.cpp (CUDA) | `vendor\llama.cpp\cuda\llama-server.exe` |

## Сборка

```powershell
dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release
```

Ожидается 0 ошибок. Два старых предупреждения (`CS8625` в `PxUtil.cs`, `CS8604` в `DummyPlayer.cs`)
не относятся к изменениям и не трогаются.

## Деплой

```powershell
$wd = "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
Copy-Item "plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll" "$wd\ServerPlugins\TerrariaBot.dll" -Force
```

## Запуск сервера

Из папки WD:

```powershell
.\TShock.Server.exe -world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate
```

Если мир был ранее закрыт аварийно, при старте в логе будет:
`TShock was improperly shut down. Please use the exit command in the future to prevent this.`

Остановка — **только** командой `exit` (в консоли или через REST rawcmd `/exit`).

## Локальная LLM (llama.cpp)

Плагин обращается к OpenAI-совместимому endpoint `http://127.0.0.1:8080/v1/chat/completions`.
Запуск из корня проекта (в фоне, лог в файл):

```powershell
Start-Process -FilePath "vendor\llama.cpp\cuda\llama-server.exe" `
  -ArgumentList @("-m","models\qwen2.5-3b-instruct-q4_k_m.gguf","--host","127.0.0.1","--port","8080",
                  "-c","4096","-ngl","99","--cache-type-k","q8_0","--cache-type-v","q8_0","-fa","on") `
  -RedirectStandardOutput "$env:TEMP\llama-bot.out.log" `
  -RedirectStandardError  "$env:TEMP\llama-bot.err.log" `
  -WindowStyle Hidden -PassThru
```

Правила запуска:

- **Правило оффлоада (VRAM).** На машине всего 3072 MiB VRAM. Перед запуском проверить
  `nvidia-smi --query-gpu=memory.free --format=csv,noheader` (в MiB). Если свободно
  хотя бы ~2500 MiB — можно `-ngl 99` (полный оффлоад слоёв на GPU; в тесте было 2625 MiB
  свободно, после загрузки осталось ~563 MiB). Если свободно меньше — сначала освободить GPU
  (закрыть лишние процессы) или запускать без `-ngl 99` (CPU, медленнее), а не вытеснять чужие процессы.
- **`-fa on`, а не голый `-fa`.** Эта сборка llama.cpp требует значение у флага flash-attention.
  На этом CUDA-сборке при `-fa on` в лог пишется предупреждение, что flash attention для K/V rows
  не поддерживается и отключается — на работу не влияет.
- Старт занимает ~1.5–2 минуты (загрузка модели на GPU). Готовность:
  `Invoke-WebRequest http://127.0.0.1:8080/health` → `{"status":"ok"}`.
- Если LLM не поднята/недоступна, плагин не падает: в логе
  `LLM unavailable (...); using fallback`, действие выполняет детерминированный fallback.

Проверка LLM-схемы (11 сценариев, без сервера):

```powershell
python scripts\llm-smoke.py
```

Ожидается `score 11/11`, скорость ~37–42 tok/s. Скрипт печатает итоговый счёт и проверенные действия
(`JUMP`, `STATUS`, `SAY`, `FOLLOW`, `STOP`, `DIG`, `NONE`); ответы бота в чат: `Прыгаю!`,
`Я на (2096, 237), HP 100/100.`, `привет` и т.п.

## Команды `bt` (консоль/REST-safe)

Штатные `/f ...` (`MyCmd`) требуют `RealPlayer` (проверка `InGame`) и через REST не работают
(`TSRestPlayer.RealPlayer=false`). Для управления ботом из консоли/REST добавлена команда `bt`
(право `fake.use`, без проверки `InGame`):

```
bt equip <index> <role>      # надеть роль из 角色模板 на активного фейка (например: bt equip 0 战士)
bt boss <name|id>            # заспавнить NPC рядом с ботом slot 0 (kingslime, eye, eoc, queen bee, moon lord, ... или числовой type)
bt hold <index> <on|off>     # удержание позиции ботом
bt status <index>            # HP, позиция, hold, предмет в слоте 0, dealt/taken/deaths/dodges, ближайшие NPC
```

Примеры:

```
bt equip 0 战士
bt hold 0 off
bt boss kingslime
bt status 0
```

Что пишется в лог:

- `[bt] equip slot=0 name='Bot 00001' role='战士' tier=... item0=...`
- `[bt] boss spawn type=50 name='Король слизней' npcIndex=... anchor=slot 0 (Bot 00001) tile=(x,y)`
- `[bt] hold slot=0 name='Bot 00001' hold=False`
- `[bt] status slot=0 ... dealt=... taken=... deaths=... dodges=... npcs=[...]`

Телеметрия боя идёт в лог с префиксом `[combat]`:
`hit npc=... dmg=... totalDealt=...`, `hurt dmg=... totalTaken=...`, `died ...`, `dodge #...`.

## Навык DIG (копать)

Команда в чат (нужен префикс `бот`, говорит любой разрешённый игрок/бот):

```
бот копай вниз       -> {"fn":"DIG","arg":"down"}   (один тайл под ногами бота)
бот копай            -> {"fn":"DIG","arg":"front"}  (один тайл перед ботом)
бот копай 2100,240   -> {"fn":"DIG","arg":"2100,240"} (конкретный тайл мира)
```

- Работает через LLM (в схеме/enum и system prompt есть `DIG`), а при недоступной LLM — через
  fallback-ключи: «копай», «копать», «копни», «dig» (+ «вниз»/«down» для `down`, иначе `front`;
  `x,y` извлекается регуляркой).
- На сервере удаляется **ровно один** активный тайл: `tile.active(false)` + `WorldGen.SquareTileFrame`
  + `TSPlayer.All.SendTileSquareCentered(x, y, 3)`. Дропа предметов нет (предметы не создаются).
- Проверки: `WorldGen.InWorld`, границы мира, кулдаун 30 тиков (~0.5 с).
- Лог: `action [llm|fallback] '...' -> DIG 'down'` и
  `[dig] Bot 00001 arg='down' removed tile=(x,y) oldType=2 oldWall=False stillActive=False`.
  `stillActive=False` — подтверждение, что тайл реально удалён.

## Ручная процедура теста

1. Запустить сервер (см. выше).
2. Дождаться в логе строк `Auto-start call finished` и `[Bot 00001] StartPlaying`.
3. В консоли сервера: `f status` (или `bt status 0`).
4. В консоли сервера: `f add` → дождаться `[Bot 00002] StartPlaying`.
5. В консоли сервера: `f chat 1 бот где ты?` (индекс с нуля: `1` = Bot 00002 говорит).
6. Ожидать в логе:
   - `[TerrariaBot] chat [Bot 00002] -> '...'`
   - `[TerrariaBot] action [llm] ... -> STATUS` или `[TerrariaBot] action [fallback] ... -> STATUS`
   - ответ бота в чат: `Я на (x, y), HP 100/100.`
7. Остановить сервер командой `exit` **обязательно** — иначе мир помечается как improperly shut down.

### Автоматический REST-тест (`scripts\bot-smoke.py`)

`TShock.Server.exe` в этом окружении не читает команды из stdin-пайпа, поэтому регрессионный
smoke-тест полностью REST-driven и самодостаточен:

```powershell
python scripts\bot-smoke.py [путь к summary.json]
```

Что делает скрипт:

- делает резервные копии `<WD>\tshock\config.json` и `<WD>\tshock\tshock.sqlite`;
- временно включает REST (`Settings.RestApiEnabled=true`, порт 7878), создаёт временный токен
  `smoke-<hex>` в `Settings.ApplicationRestTokens`, добавляет группе `owner` права
  `tshock.rest.command`, `tshock.rest.maintenance`, `fake.use`;
- запускает сервер, ждёт `[Bot 00001] StartPlaying`, дергает через rawcmd
  `f status` / `f add` / `f chat 1 бот ...` (jump/status/say/stop/follow);
- проверяет наличие `action [(llm|fallback)] -> FN` и ответов в чате;
- останавливает сервер через REST rawcmd `/exit`, восстанавливает `config.json` и `tshock.sqlite`
  байт-в-байт, пишет итоговый JSON (по умолчанию `%TEMP%\bot-smoke-summary.json`).

Ожидаемый результат: `PASS 11/11 steps`, код выхода 0.

### Ручная REST-процедура (для `bt`, боевых тестов и DIG)

1. **Бэкап**: скопировать `tshock\config.json` и `tshock\tshock.sqlite` (побайтово вернуть после теста).
2. В `config.json` (формат TShock 6: `{"Settings": {...}}`) временно выставить:
   `Settings.RestApiEnabled=true`, `Settings.RestApiPort=7878`,
   `Settings.ApplicationRestTokens: {"<токен>": {"Username": "<имя>", "UserGroupName": "owner"}}`.
   Токен генерировать случайно (например, `smoke-<hex>`); **не коммитить и не писать в отчёт**.
3. В `tshock.sqlite` (таблица `GroupList`) группе `owner` добавить права
   `tshock.rest.command,tshock.rest.maintenance,fake.use`
   (`fake.use` нужно и для `/f`, и для `/bt`; для `/spawnboss` понадобились бы `tshock.npc.spawnboss`, но `bt boss` их не требует).
4. Запустить сервер, ждать `[Bot 00001] StartPlaying`.
5. Команды слать POST-запросом (параметры — в query/form, не в JSON-теле; ведущий `/` обязателен):
   `POST http://127.0.0.1:7878/v3/server/rawcmd?token=<token>&cmd=/bt%20equip%200%20战士`
   (URL-encoded). Ответ — JSON `{"status":"200","response":[...]}`.
6. После теста остановить сервер: тот же rawcmd с `cmd=/exit` (чистое завершение, мир не помечается
   как improperly shut down).
7. Восстановить `config.json`, `tshock.sqlite` и все временно изменённые файлы (например,
   `tshock\TerrariaBot\角色模板\默认.json`) байт-в-байт; убедиться, что `RestApiEnabled=false` и токены пусты.

## Маркеры лога

- `[TerrariaBot] chat [<имя>] -> '<текст>'` — чат-сообщение принято мостом.
- `[TerrariaBot] action [llm] '<текст>' from <имя> -> <FN> '<arg>'` — действие получено от LLM.
- `[TerrariaBot] action [fallback] '<текст>' from <имя> -> <FN> '<arg>'` — LLM недоступна, сработал детерминированный разбор.
- `[TerrariaBot] LLM unavailable (...); using fallback` — причина перехода на fallback.
- `[TerrariaBot] chat rejected: not in whitelist` / `chat rejected: cooldown` — отказ по правилам безопасности.
- `[TerrariaBot] [bt] ...` — выполнение консольных/REST-команд `bt`.
- `[TerrariaBot] [combat] ...` — телеметрия боя (удары по NPC, полученный урон, смерть, уклонение).
- `[TerrariaBot] [dig] ...` — удаление тайла навыком DIG.

## Известные косметические проблемы

- `Failed to load native lib: msvcr100.dll` / `msvcp100.dll` (Error Code 126) — отсутствуют библиотеки
  VC++ 2010; на работу сервера и плагина не влияет.
- Кракозябры в китайской справке плагина (сообщения `/f`, UsageNotes) — проблема кодировки консоли,
  на логику не влияет.
- Обязательный `exit` перед остановкой сервера — иначе мир помечается как improperly shut down.
- Предупреждение llama.cpp о неподдерживаемом flash attention для K/V rows при `-fa on` — не влияет.

## Решение частых проблем

- **`git push` → 403 `Write access to repository not granted`** — у токена нет права Contents: write
  (или он не передан). Токен берётся только из переменной окружения, в файлы/логи не пишется;
  после push проверить `git remote -v` (URL без токена). Это блокер инфраструктуры, не кода.
- **`f chat` через REST не срабатывает** — сообщение должно начинаться с `бот ` (префикс-триггер);
  говорящий должен пройти whitelist (пустой = все) и cooldown 800 мс; слот в `f chat <index>`
  начинается с 0 (`1` = Bot 00002, а действие применяется к первому активному боту Bot 00001).
- **LLM отвечает медленно/таймаут** — проверить `/health`, VRAM и что llama-server догрузился
  (~1.5–2 мин после старта); при недоступности автоматически включится fallback.
