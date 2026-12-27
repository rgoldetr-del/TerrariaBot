# COPILOT.md — автономная дореализация гибрида «мозг + тело» (бот = человек)

## 0. Как ты работаешь (автономность и гейты)
- **Единственная ветка — `main`.** Другие ветки не создавать, не переключать, не удалять. Каждый коммит → `git push origin main`.
- **Цикл на каждую подзадачу:**
  1. реализуй подзадачу;
  2. собери ОБА проекта:
     `dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release`
     `dotnet build client\BotClient\BotClient.csproj -c Release`
  3. если 0 ошибок → `git add -A; git commit -m "<P#>: <суть>"; git push origin main` → **сам переходи к следующей подзадаче**;
  4. если ошибки → чини и пересобирай (до 5 попыток); стало зелено → коммит+push+дальше;
  5. если после 5 попыток красно ИЛИ merge-конфликт, который не решить ИЛИ семантика пакета неясна → **СТОП**, отчёт-блокер, не продолжай.
- **Сервер/игру НЕ запускай.** Runtime-приёмку делает человек. В конце каждой фазы печатай её runtime-чеклист (накопительно), но НЕ жди человека — переходи к следующей фазе.
- Одна подзадача = один коммит. Префикс коммита = фаза (`P1.3:`, `P2:` …).
- Комментарии только кириллица; шапки GPLv3 сохранять; новые зависимости только из `lib/`.
- **НЕ трогать строковые ключи**: case-метки `Utils.CheckCond`, коды результатов handlers, ключи конфигов (`peizhiwenjian.json`, `juesemuban`). Прошлая транслитерация уже ломала сборку коллизией `shihou` — не повторяй.
- **Поля пакетов — только рефлексией `lib/TrProtocol.dll`** (или существующим использованием в коде). Не выдумывать поля/типы.
- Уважать античит TShock: без телепортов/скачков позиции; тайлы/подбор/удары в ванильных радиусах; скорости в ванильных пределах.
- Отчёт по подзадаче: коммит-hash, результат сборки обоих, изменённые файлы+суть, что проверить человеку, риски.

## 1. Контекст и текущее состояние
Проект: TerrariaBot, TShock-плагин (форк FakePlayer, GPLv3), Terraria 1.4.6.2 / TShock 6.2.2, протокол 329.
Цель: **бот неотличим от игрока**. Гибрид:
- **Мозг** = TShock-плагин (сервер): цели/выживание/прогрессия/память/LLM-диспетчер/чат-логика. Доступ к `Main.*`.
- **Тело** = `client/BotClient` (net9.0, отдельный процесс) на `lib/TrProtocol.dll`: честный вход как игрок, клиентская физика/визуал нативно.
Мозг решает ЧТО, тело КАК. Мозг не шлёт игровые пакеты.

Уже сделано (НЕ переделывать): P0 (каркас тела: ProtocolConnection/TileGrid/Program, рукопожатие, секции, `[pos]`, `/bot creds`); P1.1 (TileGrid свойства/полублоки/склоны/лава/TileSquare + хелперы); P1.2 (PlayerBody AABB 60 Гц, двери, PlayerControls 60 Гц, PlayerActive убран); `--server-password`; патчи симптомов; T1–T5 (NeedsDriver/GoalDriver/StageManager/BotBridge/BotMemory/WikiRag/Phrases, безопасность, лимиты снапшота, EXPLORE по координатам); scan_myplayer.ps1.
Деплой (человек): dll → `vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\ServerPlugins\`. Остановка сервера только `exit`.

Контракт мозг↔тело (фиксирован, расширять только добавлением):
```
GET  /order?name=<bot>  -> {"seq":N,"kind":"goto|idle|gather|fight|explore|build|craft|chest|item|rest|say|stop","x":..,"y":..,"arg":"..","ttlTicks":..}
POST /telemetry         <- {"name":..,"seq":N,"state":"moving|arrived|failed|idle|acting","posTile":[x,y],"hp":..,"maxHp":..}
POST /say               <- {"name":..,"text":..}
```
Тело опрашивает `/order` ~200 мс; новый `seq` = новый приказ; идемпотентно по `seq`; смена состояния → `/telemetry`.

Сверенные поля пакетов (использовать, остальное — рефлексия):
- `SyncTilePicking{ PlayerSlot:byte, Position:Point16(short,short), Damage:byte }`
- `PlayerHurtV2{ OtherPlayerSlot:byte, Reason:PlayerDeathReason, Damage:short, HitDirection:byte, Bits1:BitsByte, CoolDown:sbyte }`
- `TileChange{ ChangeType, Position, TileType, Style }`; `ChangeDoor{ ChangeType, Position, Direction }`
- `SyncProjectile{ Key, Position, Velocity, ProjType, Bit1, Bit2, AI1, AI2, BannerId, Damage, Knockback, OriginalDamage, AI3 }`; `KillProjectile{ Key, FinalPosition }`
- `SyncItem{ ItemSlot, Position, Velocity, Stack, Prefix, Flags, ItemType, ... }`; `SyncItemDespawn{ ItemSlot }`; `ItemOwner{ ItemSlot, OtherPlayerSlot, ... }`

## 2. Фаза P1.3 — навигация + минимальный HTTP (сначала ДЕТЕКТИРУЙ)
Проверь наличие `client/BotClient/PathFinder.cs`, `client/BotClient/PathExecutor.cs`, `plugin/TerrariaBot/BrainHttp.cs` и опроса `/order` в Program. Если всё есть и собирается — проверь корректность и переходи к P2. Если чего-то нет — реализуй:
1. `PathFinder` (тело): A* поверх TileGrid, порт серверного `plugin/TerrariaBot/PathFinder.cs` без типов Terraria. Узел=тайл центра; тело 2 тайла (центр+голова); шаг dy0 / прыжок 1–2 / падение до 10 через пустые; лава impassable; копка вес 8; закрытая дверь 2; вода 2; платформы/верёвки/открытые двери проходимы. Границы через `grid.InWorld`, клетки через `grid.TryGetTile`.
2. `PathExecutor` (тело): путь+индекс; advance при ≤40px до центра waypoint; выставляет `PlayerBody.ControlLeft/Right/Jump/Down`; `State` idle/moving/arrived/failed; `SetPath/Clear/Tick`.
3. `Program`: поля `_exec/_brain/_brainTimer/_lastOrderSeq/_lastTelState`; таймер 200мс `PollBrain()` (GET /order; при goto — FindPath+SetPath, при idle — Clear); в `TickControl` вызывать `_exec.Tick(_body)` перед `_body.Tick`; `MaybeTelemetry()` при смене состояния (POST /telemetry).
4. `BrainHttp` (плагин): HttpListener `http://127.0.0.1:{BrainPort}/`; GET /order (per-bot приказ, seq инкремент), POST /telemetry (хранить); старт в `Plugin.Initialize`, стоп при выгрузке; конфиг `BrainPort=7778`.
5. `BtCmd`: `goto-name <name> <x> <y>`, `idle-name <name>` (+ index-варианты) для выдачи приказа.
Runtime-чеклист P1.3 (человек): тело под `HybridTest` доходит до GOTO по рельефу без телепортов; второй клиент видит естественное движение/прыжки/двери; `[order]`/`[tel]` в логе; TShock без киков за час.

## 3. Фаза P2 — взаимодействие с миром (клиентскими пакетами)
1. Копка: замах в темпе `useAnimation` инструмента; каждый замах слать `SyncTilePicking{PlayerSlot, Position=тайл, Damage=pickPower}`; сервер сам ломает/дропает. НЕ ломать тайл серверным кодом и НЕ слать ручной TileSquare для разрушения.
2. Стройка: постановка тайлов клиентскими `TileChange`(PlaceTile)/`PlaceObject` для multi-tile, в радиусе досягаемости; расход предметов из инвентаря тела.
3. Сундуки: `RequestChestOpen`/`SyncChestItem`/`SyncPlayerChest`; брать/класть клиентскими пакетами.
4. Предметы: естественный клиентский подбор/дроп (`SyncItem`/`SyncItemDespawn`); убрать серверные граббер-костыли для тела (EncumberingStone/itemGrabRange не применять к телу).
Runtime-чеклист P2: трещины видны второму клиенту; выброшенный предмет поднимает ЛЮБОЙ игрок; дупов/призраков нет; сундук открывается/берётся корректно.

## 4. Фаза P3 — бой и урон (нативно)
1. Порт `AutoAttack` в тело: прицеливание, темп замахов `useAnimation`/`useTime`, `StrikeNPC` с уважением локального иммунитета `npc.immune[whoAmI]`; снаряды через `SyncProjectile`/`KillProjectile`.
2. Урон телу считает сервер нативно (тело получает `PlayerHurtV2`); респаун как у игрока (`SpawnPlayer`/`PlayerDeathV2`). НЕ эмулировать урон серверным кодом для тела.
3. Крит ванильный ×2; отдача ванильная (не завышать).
Runtime-чеклист P3: красные цифры урона видны второму клиенту; отдача/крит/DPS как у игрока с тем же оружием; смерть/респаун штатные.

## 5. Фаза P4 — полный контракт + процессы + чат + HybridMode
1. HTTP мозга: /order, /telemetry, /say; хранить приказы/телеметрию per-bot.
2. `/bot add` запускает процесс тела (`Plugin` стартует `BotClient.exe` с реквизитами из `DummyInfo`: host/port/name/password/uuid/brainUrl); `/bot remove` убивает процесс; `/bot list` = процессы+состояние.
3. `NeedsDriver`/`GoalDriver`/`StageManager` выдают приказы (kind+arg+x/y) вместо прямых манипуляций миром; LLM-диспетчер (`BotBridge`) выбирает цели/чат как раньше, но исполнение через приказы телу.
4. Чат: мозг читает серверный чат-хук; ответ отдаёт `/say` → тело шлёт чат-пакет от имени игрока; `Phrases` — мгновенные реплики без LLM.
5. Конфиг `HybridMode` (default off): on — управление телом; off — старый фейк (для отката).
Runtime-чеклист P4: с ВЫКЛЮЧЕННЫМ llama-server бот сам прогрессирует (лечится/добывает/крафтит станции/уходит ночью); с включённым — отвечает в чат и берёт цели из AVAILABLE GOALS; `/bot add/remove/list` управляют процессами.

## 6. Фаза P5 — зачистка server-side фейка (под HybridMode=on)
Удалить (только когда P1.3–P4 приняты сборкой и фича-флаг работает): `DummyWork`-движение/бой, `RepelNpc`/`RepelFake`, `SimulateIncomingDamage`, ручные `PlayerHurtV2`/`SyncTilePicking`/`StrikeNPC`-отправки, `SetNoPick`/EncumberingStone, `itemGrabRange`-костыли.
Оставить: `DummyInfo`/аккаунты, `RoleMgr` (как приказы «надень лучшее»), `StartingKit`, `BotMemory`, `BotBridge`, `WikiRag`, `Phrases`.
Обновить README (раздел архитектуры), docs/RUNBOOK.md (запуск мозг+тело), TASKS.md.
Runtime-чеклист P5: grep удалённых имён пуст; HybridMode=on стабилен; старый фейк выключен.

## 7. Фаза P6 — приёмка «бот = человек»
1. Расширить `scripts/bot-smoke.py` под гибрид; добавить прогон ДВУХ тел одновременно.
2. Собрать итоговый runtime-чеклист (человек, второй клиент, 1 час): вход/выход естественный; движение без рывков; копка с трещинами/дропом; стройка; бой с цифрами/отдачей как у игрока; смерть/респаун штатные; предметы поднимаются всеми; сундуки; чат без артефактов; в логе TShock ноль античит-предупреждений; 2 тела не конфликтуют.

## 8. Фаза P7 — комментарии только кириллица (задача 1.2)
1. Написать `scripts/comments_tool.py` (extract/reinsert/verify). Парсер ОБЯЗАН учитывать строковые литералы (обычные/verbatim/интерполированные/char) и НЕ трогать их содержимое.
2. extract: все `//`, `/* */`, `///` и пиньинь-`#region` в JSON {file,line,text}.
3. Перевести пиньинь/английские комментарии на русский (уже русские не трогать); reinsert.
4. verify: код-без-комментариев до/после побайтово идентичен + сборка 0 ошибок.
Runtime/приёмка P7: пиньинь-комментариев не осталось; код неизменен; сборка зелёная.

## 9. Фаза P8 — nullable-warning (финал)
Починить 5 warning корректными null-проверками/аннотациями без изменения поведения: PxUtil:221 (CS8625), BotBridge (CS8602), BtCmd (CS8602), DummyWork:123 (CS8602), DummyPlayer (CS8604).
Приёмка P8: сборка 0 ошибок 0 warning.

## 10. Определение готовности и финальный отчёт
Готово когда: все фазы P1.3–P8 закоммичены в `main` и запушены; сборка обоих 0 ошибок (P8 — 0 warning); HybridMode=on; серверные артефакты фейка удалены; комментарии кириллица; код-ключи не тронуты.
Финальный отчёт: список коммитов по фазам, итог сборки, агрегированный runtime-чеклист человека (P1.3–P6), список рисков/неясностей по пакетам (если остались).