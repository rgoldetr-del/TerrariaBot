# SESSION REPORT — TerrariaBot

Дата: 22.12.2026. Репозиторий: `github.com/rgoldetr-del/TerrariaBot`, ветка `main`.
Базовый коммит до сессии: `dd6b84a`. Локальный `main` содержит все коммиты сессии;
удалённый `origin/main` остался на `dd6b84a` (см. T1 — push заблокирован).

## Итоговая таблица T1–T7

| Задача | Статус | Коммит |
|---|---|---|
| T1 — push существующих коммитов | **blocked** (403 write access) | — (push не проходит) |
| T2 — валидация локального LLM-пути `[llm]` | **done** | без изменений кода (`llm-smoke` 11/11) |
| T3 — переписать `scripts\bot-smoke.py` на REST | **done** | `8bef982` |
| T4 — команда `bt` (`equip` / `boss` / `hold`) | **done** | `cd93430` |
| T5 — 90-секундный боевой тест с King Slime | **done** | `cbf4445` (телеметрия + `bt status`) |
| T6 — навык `DIG` (опционально) | **done** | `13b8957` |
| T7 — `docs/RUNBOOK.md` + `docs/SESSION_REPORT.md` | **done** | HEAD (этот коммит) |

Ранее в `main` уже были коммиты `e9f53ea`, `be920b8`, `c06bd4b`, `0102a17` (прошлая сессия).
`git remote -v` после всех попыток push: чистые URL без токена
(`https://github.com/rgoldetr-del/TerrariaBot.git`).

## T1 — push существующих коммитов: BLOCKED

Токен передан через переменную окружения, в файлы/логи/отчёт не записывался.
Токен проходит аутентификацию GitHub API (пользователь `rgoldetr-del`, API показывает admin/push)
и `git ls-remote`, но любой `git push` (через `x-access-token`, basic, `credential.helper=`) возвращает:

```
remote: Write access to repository not granted.
fatal: unable to access 'https://github.com/rgoldetr-del/TerrariaBot.git/': The requested URL returned error: 403
```

Push повторялся после каждого зелёного коммита (T3–T7) — результат тот же. Вероятная причина:
у fine-grained токена нет права **Contents: write** на репозиторий. Это инфраструктурный блокер,
не блокирует локальные задачи. Локальные коммиты готовы к push:

```
13b8957 Add DIG skill: LLM/fallback action, server-side single tile removal with cooldown
cbf4445 Add combat telemetry logs and bt status for 90s boss test
cd93430 Add REST/console-safe bt command: equip, boss, hold
8bef982 Rewrite bot-smoke.py: REST-driven end-to-end regression test
0102a17 Add session report
c06bd4b Add command whitelist and cooldown for bot chat commands
be920b8 Repo hygiene: clean .gitignore, add RUNBOOK.md, commit lib DLLs needed for build
e9f53ea Fix STATUS skill: read coordinates and HP from Terraria.Player
dd6b84a Initial commit (origin/main)
```

## T2 — валидация локального LLM-пути `[llm]`: done

- llama.cpp запущен в фоне:
  `vendor\llama.cpp\cuda\llama-server.exe -m models\qwen2.5-3b-instruct-q4_k_m.gguf --host 127.0.0.1 --port 8080 -c 4096 -ngl 99 --cache-type-k q8_0 --cache-type-v q8_0 -fa on`.
  Готовность `/health` → `{"status":"ok"}` (старт ~1.5–2 мин). VRAM до запуска ~2625 MiB свободно,
  после загрузки ~563 MiB (из 3072 MiB) — оффлоад `-ngl 99` допустим по правилу «≥ ~2500 MiB свободно».
  Сборка llama.cpp требует значение у `-fa` (голый `-fa` отвергается); `-fa on` работает,
  но CUDA-сборка пишет предупреждение и отключает flash attention для K/V rows — на работу не влияет.
- `python scripts\llm-smoke.py`: **score 11/11**, скорость **38.0–41.6 tok/s** (повторный прогон в конце сессии;
  в первом прогоне T2 было 37.5–41.9). Все ответы — корректный JSON `{"fn":...,"arg":...}`.
- Живой тест через TShock REST: сообщения от `Bot 00002` дали `action [llm]` для `JUMP`, `STATUS`, `SAY`;
  ответы в чат: `Прыгаю!`, `Я на (2096, 237), HP 100/100.`, `привет`.
- Сервер остановлен через REST rawcmd `/exit`; `config.json`/`tshock.sqlite` восстановлены
  (`RestApiEnabled=false`, токены `{}`). Изменений в репозитории не требовалось.

## T3 — `scripts\bot-smoke.py` переписан на REST: done (`8bef982`)

- Скрипт полностью самодостаточен: бэкапит `tshock\config.json` и `tshock\tshock.sqlite`,
  временно включает REST, создаёт токен `smoke-<hex>` и права `owner`
  (`tshock.rest.command, tshock.rest.maintenance, fake.use`), стартует сервер, ждёт
  `[Bot 00001] StartPlaying`, выполняет через rawcmd `f status`, `f add`, `f chat 1 бот ...`
  (jump / status / say / stop / follow), проверяет `action [(llm|fallback)] -> FN` и ответы в чате,
  останавливает сервер через `/exit`, восстанавливает конфиг и БД байт-в-байт и пишет JSON-summary
  (по умолчанию `%TEMP%\bot-smoke-summary.json`, можно передать путь аргументом).
- Финальный прогон после всех изменений (T5/T6, задеплоенная DLL): **PASS (11/11 steps)**, exit code 0,
  все 5 чат-действий (`JUMP`, `STATUS`, `SAY`, `STOP`, `FOLLOW`) получены источником `llm` с ответом в чат,
  `restore_config_and_db — config.json + tshock.sqlite restored byte-for-byte`.
- Причина переписывания: `TShock.Server.exe` в этом окружении не читает stdin-пайп; REST-путь работает.

## T4 — команда `bt` (`equip` / `boss` / `hold`): done (`cd93430`)

- Добавлен `plugin\TerrariaBot\BtCmd.cs`: консольные/REST-safe команды без проверки `RealPlayer`:
  - `bt equip <index> <role>` — `RoleMgr.Load` + `MyCmd.ApplyRole` + `RoleTier`, лог `[bt] equip ...`;
  - `bt boss <name|id>` — алиасы (`kingslime`, `eye`, `eoc`, `moon lord`, ...), числовой NPC type или
    `TShock.Utils.GetNPCByIdOrName`, спавн `NPC.NewNPC(..., x*16, y*16, type)` рядом с активным ботом slot 0,
    лог `[bt] boss spawn type=... name='...' npcIndex=...`;
  - `bt hold <index> <on|off>` — `fake.HoldPosition`, лог `[bt] hold ...`.
  - (позже в T5 добавлена `bt status <index>`).
- Регистрация в `Plugin.cs`: `Commands.ChatCommands.Add(new Command(MyCmd.prem, BtCmd.MainCmd, BtCmd.cmd))`
  (право `fake.use`), удаление в `Dispose`.
- Сборка `dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release`: **0 ошибок**, 2 старых
  предупреждения (`CS8625` PxUtil.cs, `CS8604` DummyPlayer.cs) не трогались. DLL задеплоена в
  `<WD>\ServerPlugins\TerrariaBot.dll`.
- REST-проверка (через временный harness, конфиг/БД восстановлены):
```
CMD /bt equip 0 zhanshi
 -> "[bt] equipped role 'zhanshi' on Bot 00001 (slot 0: (none))"
лог: [TerrariaBot] [bt] equip slot=0 name='Bot 00001' role='zhanshi' tier=-1 item0=(none)
CMD /bt boss kingslime
 -> "[bt] spawned Король слизней (type=50, npc=3) near slot 0 (Bot 00001) at tile (2087,238)"
лог: [TerrariaBot] [bt] boss spawn type=50 name='Король слизней' npcIndex=3 ...
CMD /bt hold 0 off
 -> "[bt] hold slot=0 name='Bot 00001' -> off"
```

## T5 — 90-секундный боевой тест: done (`cbf4445`)

Для сбора доказательств добавлена телеметрия (коммит `cbf4445`): счётчики и логи `[combat]` в
`DummyPlayer.cs` (`StrikeNPC`, `PlayerHurtV2`, `PlayerDeathV2`) и `DummyWork.cs` (`Dodge`),
плюс `bt status <index>` в `BtCmd.cs`.

Процедура через REST (LLM запущена, сервер стартует с Bot 00001, затем `/f add` создаёт Bot 00002):
`/bt equip 0 zhanshi`, `/bt hold 0 off`, `/bt boss kingslime`; далее 18 опросов `/bt status 0` каждые 5 с
(итого 90 с), затем `/f status`, остановка `/exit`, восстановление конфига/БД.

Наблюдённые факты (из лога `%TEMP%\t5-full.log`, ключевые строки):

- Спавн: `[bt] boss spawn type=50 name='Король слизней' npcIndex=2 anchor=slot 0 (Bot 00001) tile=(2080,230)`.
- Бот экипирован (`[bt] equip slot=0 ... role='zhanshi' tier=-1 item0=3507x1`), `hold=False`,
  оружие ближнего боя в слоте 0 (`item0=24x1(dmg=7)` в статусах после начала боя).
- Бот активно атаковал: **137 ударов**, суммарно `dealt=1953`; обычный удар **14**, крит **21**
  (`crit=True`). Лог: `[combat] Bot 00001 hit npc=2 type=50 name='Король слизней' dmg=14 crit=False ...`.
- King Slime (type=50, npc=2): HP **2000 → 981** за 90 с, **не убит**. Параллельно King Slime
  спавнил синих слизней (type=1, npc=3/4/5, HP 25) — бот бил и их (в логе есть попадания по type=1).
- Позиция бота менялась в диапазоне примерно тайлов X 2034–2083, Y 236–239 (бот двигался/сближался,
  не стоял на месте): например T+5s `pos=(2080,238)`, T+30s `pos=(2062,236)`, T+60s `pos=(2045,237)`,
  T+90s `pos=(2070,236)`.
- По телеметрии: `taken=0/0hits`, `deaths=0`, `dodges=0`, HP бота всё время **100/100**.
  Событий `[combat] ... hurt` / `died` / `dodge` в логе нет — за 90 с бот не получил урона
  (и триггеров уклонения от опасных снарядов не возникло).
- Последний статус T+90s:
  `[bt] status slot=0 name='Bot 00001' hp=100/100 dead=False pos=(2070,236) ... item0=24x1(dmg=7) dealt=1953/137hits taken=0/0hits deaths=0 dodges=0 npcs=[Король слизней(type=50,hp=981/2000,npc=2,dist=11,8t)]`.
- Сервер остановлен через `/exit`; конфиг/БД восстановлены.

## T6 — навык `DIG` (опционально): done (`13b8957`)

Реализовано в `plugin\TerrariaBot\BotBridge.cs`:

- `ValidFns`: добавлен `DIG`; JSON-схема `fn.enum`: `["FOLLOW","STOP","JUMP","SAY","STATUS","DIG","NONE"]`.
- System prompt: описание `DIG` (`arg`: `"down"` / `"front"` / `"x,y"`) и пример
  `«копай вниз» -> {"fn":"DIG","arg":"down"}`.
- Fallback: ключи «копай», «копать», «копни», «dig»; «вниз»/«down»/«в пол»/«под себя» → `down`,
  иначе `front`; координаты `x,y` извлекаются регуляркой.
- `Apply`: `case "DIG"` → `Dig(dummy, arg)`.
- Серверное удаление **одного** тайла: проверка `WorldGen.InWorld` и границ мира, кулдаун 30 тиков (~0.5 с);
  `down` ищет первый активный тайл под ногами (до 3 тайлов вниз), `front` — перед ботом (до 3 тайлов),
  `x,y` — точно. Удаление: `tile.active(false); tile.type = 0; tile.halfBrick(false); tile.slope(0);`
  + `WorldGen.SquareTileFrame(tx, ty, true)` + `TSPlayer.All.SendTileSquareCentered(tx, ty, 3)`.
  Предметы не создаются (дропа нет).
- Замечание по ходу: первая версия использовала `WorldGen.KillTile(tx, ty, false, false, true)` —
  в логе тайл оставался активным (`stillActive=True`). Заменено на прямое серверное удаление тайла;
  после исправления `stillActive=False`.

Приёмка через REST:

```
CMD /f add -> создан Bot 00002, дождались [Bot 00002] StartPlaying
CMD /f chat 1 бот копай вниз -> 200
лог:
[TerrariaBot] chat [Bot 00002] -> 'копай вниз'
[TerrariaBot] action [llm] 'копай вниз' from Bot 00002 -> DIG 'down'
[TerrariaBot] [dig] Bot 00001 arg='down' removed tile=(2097,240) oldType=2 oldWall=False stillActive=False
EXIT: (200, ...)
```

Сервер остановлен через `/exit`, конфиг/БД восстановлены. Сборка 0 ошибок (2 старых предупреждения),
DLL задеплоена.

## T7 — документация: done (HEAD)

- `docs/RUNBOOK.md` обновлён: запуск локальной LLM (команда, `-fa on`, правило оффлоада по VRAM,
  время старта, `/health`), `scripts\llm-smoke.py` и `scripts\bot-smoke.py`, полная REST-процедура
  (формат конфига TShock 6, токен, права `owner`, rawcmd query-параметры, `/exit`, побайтовое восстановление),
  команды `bt`, навык `DIG`, маркеры лога `[bt]`/`[combat]`/`[dig]`, частые проблемы.
- `docs/SESSION_REPORT.md` перезаписан (этот файл).

## Финальная проверка

- `dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release`: 0 ошибок, 2 старых предупреждения
  (не трогались); DLL задеплоена в `<WD>\ServerPlugins\TerrariaBot.dll`.
- `python scripts\llm-smoke.py`: 11/11.
- `python scripts\bot-smoke.py`: PASS 11/11, exit 0, конфиг и `tshock.sqlite` восстановлены байт-в-байт.
- После тестов: `RestApiEnabled=false`, токены пусты, процессов `TShock.Server` не осталось.
- Токен GitHub нигде не сохранён (ни в файлах, ни в коммитах, ни в отчёте, ни в логах).

## Блокеры

1. **Push (T1 и все последующие):** `remote: Write access to repository not granted` / HTTP 403
   при валидном токене (`rgoldetr-del`, API подтверждает admin/push). Нужно выдать токену право
   **Contents: write** (или запушить вручную с машины с доступом). Все коммиты локально готовы.

## Расхождения с переданным контекстом

1. Задачи T1–T7 в этом прогоне переопределены относительно старого `SESSION_REPORT.md`
   (там T1–T4 были про STATUS/гигиену/whitelist/боевой тест). Отчёт переписан под актуальный список T1–T7.
2. В контексте упоминался «REST-based `scripts\bot-smoke.py`» — на старте он ещё использовал stdin-пайп;
   переписан в T3 и проверен (PASS 11/11).
3. `-fa` без значения эта сборка llama.cpp не принимает — используется `-fa on`
   (с предупреждением об отключении flash attention для K/V rows).
4. `f chat` через REST по-прежнему требует префикс `бот ` и работает от слота 1 (Bot 00002),
   а действие применяется к первому активному боту Bot 00001 — это не менялось.
5. Права REST: `tshock.rest.command`, `tshock.rest.maintenance`, `fake.use`; токен — query-параметр
   `token`, команда — `cmd=/...`; конфиг TShock 6 — `{"Settings": {...}}`.
6. LLM-путь `[llm]` живьём проверен (в отличие от прошлой сессии, где был только fallback).

## Открытые вопросы

1. Выдать токену/пользователю право записи в репозиторий и выполнить push (или запушить вручную).
2. King Slime за 90 с не убит (осталось 981/2000 HP, DPS ~17): для убийства нужно ~2+ минуты боя
   или усиление роли; нужно ли добивать босса в следующем тесте?
3. Урон боту: за 90 с `taken=0` и `dodges=0` — не зафиксировано ни одного попадания King Slime по боту.
   Стоит проверить отдельно (например, при `hold on` или большей выборке), действительно ли урон не проходит
   из-за дистанции/движения или телеметрия `PlayerHurtV2` не ловит этот тип урона.
4. В `scripts\llm-smoke.py` нет кейса для `DIG` (11 базовых сценариев); сейчас `DIG` проверен живым тестом
   через сервер. При желании можно добавить 12-й кейс.
5. `bt boss` спавнит любым именем из алиасов или числовым ID без проверки `tshock.npc.spawnboss`;
   при необходимости ограничить правами это стоит решить осознанно.
