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
| Конфиг плагина | `<WD>\tshock\TerrariaBot\peizhiwenjian.json` |
| Роли ботов | `<WD>\tshock\TerrariaBot\juesemuban` |
| LLM-модель | `models\qwen2.5-3b-instruct-q4_k_m.gguf` |
| llama.cpp (CUDA) | `vendor\llama.cpp\cuda\llama-server.exe` |

## Сборка

Плагин нужно собирать против DLL **той же самой сборки TShock**, на которой он будет
запущен. Каталог `vendor/` не входит в Git, поэтому укажи путь к локальной сборке сервера.
Скрипт рекурсивно ищет `TShockAPI.dll` и `TerrariaServer.dll`, убеждается, что найден
ровно один файл каждого типа, и передаёт MSBuild точные пути:

```powershell
.\scripts\build-plugin.ps1 -TShockRoot "D:\путь\к\TShock\bin\Release\net9.0"
```

Если DLL расположены в разных каталогах или в корне найдено несколько сборок, передай
точные пути:

```powershell
.\scripts\build-plugin.ps1 `
  -TShockApiDll "D:\TShock\ServerPlugins\TShockAPI.dll" `
  -TerrariaServerDll "D:\TShock\bin\TerrariaServer.dll"
```

Альтернатива — прямой вызов MSBuild:

```powershell
dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release `
  -p:TShockApiDll="D:\TShock\ServerPlugins\TShockAPI.dll" `
  -p:TerrariaServerDll="D:\TShock\bin\TerrariaServer.dll"
```

Если DLL отсутствует, сборка выдаст конкретное сообщение `TShockAPI.dll was not found`
или `TerrariaServer.dll was not found`, а не каскад ошибок `CS0246`.

## Деплой

```powershell
$wd = "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
Copy-Item "plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll" "$wd\ServerPlugins\TerrariaBot.dll" -Force
Copy-Item "client\BotClient\bin\Release\net9.0\BotClient.dll" "$wd\BotClient.dll" -Force
```

## Гибридный режим мозг+тело

Гибридный режим является основным режимом запуска.

Собрать тело:

```powershell
dotnet build client\BotClient\BotClient.csproj -c Release
```

`HybridMode` включён по умолчанию. После деплоя перезапустить сервер и дождаться загрузки мира.

Команды управления:

```text
/bot add [count]
/bot remove <index>
/bot list
/bt goto-name <name> <x> <y>
/bt idle-name <name>
```

Тело опрашивает `http://127.0.0.1:7778/order` каждые 200 мс. При `HybridMode=true`
серверный игровой цикл не управляет движением, копкой, бой или уроном бота.

Полный запуск:

1. Разместить собранные DLL по путям деплоя.
2. Перезапустить TShock сервер командой `exit`, затем обычным запуском `TShock.Server.exe`.
3. Подождать загрузку мира и выполнить `/bot add`.
4. Проверить запуск окна/процесса тела для каждого бота и логи `[order]`, `[tel]`, `[door]`, `[pos]`.

## Запуск сервера

Из папки WD:

```powershell
.\TShock.Server.exe -world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate
```

Если мир был ранее закрыт аварийно, при старте в логе будет:
`TShock was improperly shut down. Please use the exit command in the future to prevent this.`

Остановка — штатной командой `exit` в консоли либо через REST API. Панель запускает TShock с параметрами `-ip 127.0.0.1 -rest-enabled true -rest-port 7878 -rest-token <случайный-токен>` и выключает его запросом `/v2/server/off?confirm=true&nosave=false`; `nosave=false` требует сохранить мир. Токен генерируется при каждом запуске панели, не сохраняется в конфиге и не записывается в журналы. TShock использует тот же IP для REST и игрового сокета, поэтому `-ip 127.0.0.1` намеренно ограничивает оба интерфейса этим компьютером. Экземпляр, запущенный без этих REST-параметров, нельзя штатно остановить через REST панели.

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
(`JUMP`, `SAY`, `STOP`, `NONE`; запросы «иди за мной»/«следуй за мной» должны давать `NONE` —
FOLLOW удалён по задаче 1); ответы бота в чат: `Прыгаю!`, `привет` и т.п.

## Runtime-чеклист гибридного приёмочного прогона

- Запустить: `TERRARIABOT_HYBRID=1 TERRARIABOT_TWO_BODIES=1 python scripts/bot-smoke.py`
- Гибридный режим smoke временно включает `HybridMode` в конфиге плагина, запускает два тела и проверяет выдачу приказов, `/bot list` и удаление обоих процессов; конфиги и база восстанавливаются после прогона.
- Проверить естественный вход/выход двух тел и отсутствие дубликатов/призраков предметов.
- Проверить `[order]`, `[tel]`, `[door]` и `[pos]` в логах обоих процессов.
- Проверить копку с трещинами, стройку, сундуки, бой с цифрами урона и штатный респаун.
- Проверить чат-пакеты от имени бота и отсутствие античит-предупреждений TShock за 1 час.

Надёжность LLM (задача 6a):
- при таймауте/HTTP-ошибке плагин делает 1 повтор через 2 с; если и он не удался — детерминированный `Fallback`;
- каждая реплика LLM пишется в `<WD>\tshock\TerrariaBot\logs\llm.jsonl`
  (`ts`, `latency_ms`, `prompt_tokens`, `completion_tokens`, `source`: `llm`/`plan`/`fallback`/`invalid`/`error`, `answer`);
- невалидный JSON/план → `Fallback` (если он что-то распознал) или `NONE` с `source=llm-invalid`/`llm-bad`.

## Команды `bt` (консоль/REST-safe)

Штатные `/f ...` (`MyCmd`) требуют `RealPlayer` (проверка `InGame`) и через REST не работают
(`TSRestPlayer.RealPlayer=false`). Для управления ботом из консоли/REST добавлена команда `bt`
(право `fake.use`, без проверки `InGame`):

```
bt equip <index> <role>      # надеть роль из juesemuban на активного фейка (например: bt equip 0 zhanshi)
bt boss <name|id>            # заспавнить NPC рядом с ботом slot 0 (kingslime, eye, eoc, queen bee, moon lord, ... или числовой type)
bt hold <index> <on|off>     # удержание позиции ботом
bt status <index>            # HP, позиция, hold, предмет в слоте 0, dealt/taken/deaths/dodges, ближайшие NPC
bt ask <message>              # передать сообщение от имени первого подключённого обычного игрока в чат/LLM bridge
bt act <FN> [arg]            # выполнить действие в обход LLM (детерминированные тесты), напр. bt act GATHER wood
bt plan <base64-json>        # выполнить план (задача 5): TShock вырезает кавычки, поэтому JSON передаётся в base64url
bt wiki <query>              # поиск по RAG-вики (задача 6d): top-заголовок и размер контекста в логе [bt] wiki
bt proactive                 # тестовый проактивный вызов LLM в обход гейта «реальный игрок онлайн»
```

Примеры:

```
bt equip 0 zhanshi
bt hold 0 off
bt boss kingslime
bt status 0
```

Что пишется в лог:

- `[bt] equip slot=0 name='Bot 00001' role='zhanshi' tier=... item0=...`
- `[bt] boss spawn type=50 name='Король слизней' npcIndex=... anchor=slot 0 (Bot 00001) tile=(x,y)`
- `[bt] hold slot=0 name='Bot 00001' hold=False`
- `[bt] status slot=0 ... dealt=... taken=... deaths=... dodges=... npcs=[...]`

Телеметрия боя идёт в лог с префиксом `[combat]`:
`hit npc=... dmg=... totalDealt=...`, `hurt dmg=... totalTaken=...`, `died ...`, `dodge #...`.

## Навык DIG и копка (задача 3)

Команда в чат (нужен префикс `бот`):

```
бот копай вниз       -> DIG down   (колонка вниз от бота, dy=0,-1)
бот копай            -> DIG front  (тайл перед ботом)
бот копай 2100,240   -> DIG x,y    (конкретный тайл мира)
```

- В плане LLM `DIG` — это **instant-блок** (`{"type":"do","value":"DIG down"}`); сам процесс копки идёт в
  детерминированном слое (`TileDigger`), LLM не управляет тиками.
- `TileDigger`: прогресс по тикам `total = max(8, ceil(hardness*60/power))`; инструмент выбирается
  автоматически (топор — дерево/кактус/пальма/стволы, кирка — остальное); радиус начала ≤5.5 тайла,
  удержания ≤7.0; лава запрещена; ошибки `no-pick`/`no-axe`/`too-far`/`lava`/`empty`.
- По завершении тайл удаляется, из него выпадает предмет (`WorldGen.KillTile_GetItemDrops`, фолбэк для
  дерева/базовых блоков, `Item.NewItem` + `SendData(PacketTypes.ItemDrop)` + `SendTileSquareCentered`),
  бот подбирает дроп (`FinishGatherTile`: `ItemHandler.PickupNearby(dp, 8f, gainType)` + фолбэк без фильтра).
- Логи: `[dig] start/cancel/broke tile=(x,y) drops=[...]`, `[goal] gather '<trade>': mined tile=(x,y) +N total=M`.
- `bot-smoke.py`: `act_dig_down`, `act_gather_wood_start`, `act_gather_wood_progress` (реальный прогресс копки и дроп).

## Умное движение (задача 2)

- `PathFinder` — тайловый A*: тело 2 тайла (body+head), ходьба, прыжок вверх на 1–2 (`dy=-1,-2`),
  падение вниз до 10 тайлов через свободные клетки, платформы/верёвки/открытые двери проходимы,
  закрытые двери `CostDoor=2`, вода `+2`, лава непроходима, твёрдые тайлы копаемы (`CostDigSoft=8`),
  радиус 120, лимит 20000 шагов. Общие предикаты — `TileUtil.cs`.
- `PathExecutor`: пока `TileDigger.Active(dp)` — индекс пути не двигается; режимы ходьбы пишутся в лог
  `[move] walk/jump/fall/door`.
- Анти-застревание: `BlockedTimer > 20` без активной копки → `GoalStuckCount++`; при ≥6 — пересчёт A*;
  после 3 событий — `Finish(..., "stuck")`. Поля `GoalStuckCount/GoalStuckEvents/LastMoveMode`.

## Стройка BUILD и GOTO (задача 4)

```
BUILD pillar | bridge | wall | torch
GOTO x,y
```

- `Builder.Start`: `pillar` — прыжок + блоки под ноги (до 10, выход из ямы); `bridge` — мост через пропасть
  (до 24 блоков + переход); `wall` — стена 3 блока от врага; `torch` — до 3 факелов по поверхности.
  `PlaceBlock`: проверка границ/лавы рядом/достижимости (≤5 тайлов)/наличия предмета, `WorldGen.PlaceTile`,
  `InventoryUtil.Consume`, `SendTileSquareCentered`. Лог `[build] ...`.
- `GOTO x,y` (`GoalKind="goto"`, `GoalDriver.DriveGoto`) — замена удалённой FOLLOW для «иди на точку»;
  «иди за мной»/«следуй» → `NONE` (FOLLOW удалён, задача 1).
- У `bot-smoke.py`: детерминированные проверки `act_build_*`, `act_goto_*` (если включены в прогон).

## План LLM, проактивные цели и стадии (задача 5, 6b)

LLM отвечает строго JSON-планом (strict json_schema `MenuBuilder.BuildPlanSchema()`):

```json
{"blocks":[{"type":"say|do|wait","value":"..."}],"goal":{"fn":"GATHER","arg":"wood"},"on_fail":"free:Не вышло"}
```

- `blocks` — 0–4 мгновенных блока: `say` (`free:<текст>` или `phrase:<cat>:<idx>`), `do` (только instant-функции:
  `STOP, JUMP, STATUS, SAY, DIG, CHECK, CHEST, ITEM, CRAFT, REST, REMEMBER`), `wait` (0.1–10 с).
- `goal` — одно главное действие (любая функция из `MenuBuilder.Functions`) или `NONE`.
- `on_fail` — реплика при ошибке блока/goal (`phrase:...` или `free:<текст>`); необязательна.
- Валидация в `PlanExecutor.Parse`; пустой план (`blocks=[]`, `goal.fn=NONE`) — валидный no-op.
  Старый формат `{"fn","arg"}` ещё принимается (совместимость).
- Логи: `[plan] queued source=... blocks=... goal=...`, `[plan] start ...`, `[plan] step i/n ... -> ...`,
  `[plan] goal FN arg -> ...`, `[plan] wait done`, `[plan] abort: ...`, `[plan] on_fail '...'`, `[plan] done: blocks only`.
- `STOP` сбрасывает очередь планов (`PlanExecutor.Reset()`) и `CurrentGoal`.
- Проактив (`BotBridge.ProactiveTick`): события завершения/провала цели (`GoalDriver.Finish -> OnGoalFinished`),
  смена стадии (`StageManager -> OnStageChanged`), простой 90 с; кулдаун 45 с. Вызывается только когда есть
  реальный (не фейковый) игрок онлайн, нет активной цели/вопроса и не занят `PlanExecutor`; при `NONE` не спамит.
- `WorldSnapshot.AvailableGoals` — 3–5 кандидатов (`GATHER wood/copper/iron/stone`, `FIGHT nearest|boss`,
  `EXPLORE east/west/cave`, `BUILD torch`) → в промпте `AVAILABLE GOALS:`; порядок ресурсов зависит от стадии.
- Стадии (`StageManager`, поле `BotState.CurrentStage`): `wood_age` → `copper_age` (медь/олово или кирка ≥35)
  → `iron_age` (железо/свинец/серебро/золото/платина или кирка ≥40) → `hardmode`. Лог `[stage] bot: old -> new`,
  запись в дневник `BotMemory.AddDiary(name, "stage", ...)`.

## RAG-вики (задача 6d)

- Сборка индекса: `python scripts\build-wiki.py --lang both --max 1200` (en — `terraria.wiki.gg`, все статьи
  кроме версионных; ru — `terraria.fandom.com/ru`, до 1200 статей). Чанки ~300–500 токенов →
  `<WD>\tshock\TerrariaBot\wiki\{en,ru}_chunks.jsonl` + `{en,ru}_meta.json`. Скрипт качает сам, повторяет
  запросы при ошибках.
- Поиск: `WikiRag.Search(query, topK=5)` — BM25 без внешних ML-зависимостей (стемминг ru/en, бонус за
  совпадение заголовка), ищет по обоим языкам, контекст ≤ `MaxContextChars=1600` символов (~500–600 токенов, ≤800).
  Индекс лениво грузится и перечитывается при изменении файлов; логи `[wiki] loaded ...`, `[wiki] index ready ...`,
  `[wiki] query='...' tokens=... hits=... top='...' chars=...`.
- Вставка в промпт: `PromptTemplate.BuildUserMessage(..., wikiContext)` → блок `WIKI CONTEXT` (для запросов
  длиной ≥12 символов или с `?`); LLM отвечает `SAY` с фактом из контекста либо `NONE`.
- Проверка: `python scripts\wiki-smoke.py` (файлы индекса, загрузка, 5 контрольных запросов, размер контекста);
  `--live` — дополнительно через REST `/bt wiki <query>` на запущенном сервере.
- Ограничение: общий промпт ≤ ~2000 токенов (system ~850 + snapshot/chat ~500 + RAG ≤ 600 + ответ 64); фактические `prompt_tokens` пишутся в `logs/llm.jsonl`.

## Ревизия багов главной системы (задача 6c)

- `LoadConfig`: `Config = Configuration.Read(); Config.Write();` теперь **до** `DummyInfo.Init/SetDefault`.
- `RoleLocked`/`RoleTier` сохраняются в `FInfo` (`/bt equip`), восстанавливаются при создании `DummyPlayer`.
- `OnNpcKilled`: `Utils.CheckConds(x.role.Limit, botWho)` — проверка условий от имени бота.
- Дефолтные роли (`RoleMgr.SetDefaultRoles`) имеют `Tier = -1` — только ручной `/bt equip`, авто-выбором
  в `OnNpcKilled` не применяются (иначе любой убитый босс затирал бы инвентарь бота). Для авто-ролей:
  `/f sv <имя> <tier>`.
- `VerifyEquipTicks`: выставляется (30 тиков) в `MyCmd.ApplyRole`, отложенная проверка `[bt] equip-verify` в `DummyWork.DoWork`.
- `PlayerHurtV2`: дедуп с `RegisterHurt` (`LastHurtTick`, окно 3 тика) — нет двойного счёта урона.
- `PxUtil.GetRngFloat/GetRngVec`: формула `min + rnd*(max-min)` корректна и при перепутанных min/max (свап не нужен).
- `ActiveNPCs`: чистка `!active || life<=0` в `AddActiveNPC` + лимит 50; `MyProj`: чистка по `active/owner/generation`
  в `ClearProj`/`UpdateProj`; `OnLeave` чистит `MyProj` и `Fakes`.
- `bot-smoke.py` восстанавливает `config.json` и `tshock.sqlite` в `finally` (try/except).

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
  `f status` / `f add` / `f chat 1 бот ...` (jump/status/say/stop; «иди за мной»/«не иди за мной» → NONE);
  детерминированные `/bt act`, `/bt plan`, `/bt wiki`, `/bt proactive`;
- проверяет наличие `action [(llm|fallback)] -> FN`, ответов в чате, планов (`[plan] ...`), RAG (`[bt] wiki`)
  и событий движения/копки/целей (`[goal]`, `[dig]`, `[move]`);
- останавливает сервер через REST rawcmd `/exit`, восстанавливает `config.json` и `tshock.sqlite`
  байт-в-байт, пишет итоговый JSON (по умолчанию `%TEMP%\bot-smoke-summary.json`).

Ожидаемый результат: `RESULT: PASS (41/41 steps)`, код выхода 0 (число шагов может расти с новыми проверками).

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
   `POST http://127.0.0.1:7878/v3/server/rawcmd?token=<token>&cmd=/bt%20equip%200%20zhanshi`
   (URL-encoded). Ответ — JSON `{"status":"200","response":[...]}`.
6. После теста остановить сервер: тот же rawcmd с `cmd=/exit` (чистое завершение, мир не помечается
   как improperly shut down).
7. Восстановить `config.json`, `tshock.sqlite` и все временно изменённые файлы (например,
   `tshock\TerrariaBot\juesemuban\moren.json`) байт-в-байт; убедиться, что `RestApiEnabled=false` и токены пусты.

## Маркеры лога

- `[TerrariaBot] chat [<имя>] -> '<текст>'` — чат-сообщение принято мостом.
- `[TerrariaBot] action [llm] '<текст>' from <имя> -> <FN> '<arg>'` — действие получено от LLM.
- `[TerrariaBot] action [fallback] '<текст>' from <имя> -> <FN> '<arg>'` — LLM недоступна, сработал детерминированный разбор.
- `[TerrariaBot] LLM unavailable (...); using fallback` — причина перехода на fallback.
- `[TerrariaBot] chat rejected: not in whitelist` / `chat rejected: cooldown` — отказ по правилам безопасности.
- `[TerrariaBot] [bt] ...` — выполнение консольных/REST-команд `bt`.
- `[TerrariaBot] [combat] ...` — телеметрия боя (удары по NPC, полученный урон, смерть, уклонение).
- `[TerrariaBot] [dig] ...` — копка (`start/cancel/broke`, дроп).
- `[TerrariaBot] [move] ...` — режимы пути (`walk/jump/fall/door`).
- `[TerrariaBot] [goal] ...` — цели (`gather/fight/explore/goto/build`) и события (`mined`, `finished`, `stuck`).
- `[TerrariaBot] [build] ...` — стройка (`pillar/bridge/wall/torch`).
- `[TerrariaBot] [plan] ...` — исполнение плана LLM (`queued/start/step/goal/wait/abort/on_fail/done`, `proactive trigger`).
- `[TerrariaBot] [wiki] ...` / `[bt] wiki ...` — RAG-поиск.
- `[TerrariaBot] [stage] ...` — смена стадии развития.
- `[TerrariaBot] [plan] invalid ...` / `LLM raw: '...'` — сырой ответ LLM и причины отказа от плана.
- Файл `<WD>\tshock\TerrariaBot\logs\llm.jsonl` — метрики каждого вызова LLM (latency, tokens, source, error).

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

## Проверка исправлений P0/P1/P2 в main

Перед деплоем пересоберите обе части на той же машине и тех же DLL, которые использует тестовый сервер:

```powershell
dotnet build client\BotClient\BotClient.csproj -c Release
dotnet run --project client\BotClient\BotClient.csproj -c Release --no-build -- --selftest
.\scripts\build-plugin.ps1 -TShockRoot "<путь-к-каталогу-сборки-TShock-1.4.6.2>"
python -m py_compile scripts\bot-smoke.py scripts\llm-smoke.py scripts\wiki-smoke.py scripts\build-wiki.py
```

Плагин и BotClient должны быть собраны против целевого окружения Terraria 1.4.6.2; не используйте DLL от другой версии TShock. В гибридном режиме BotCmd запускает BotClient с фактическим `Netplay.ListenPort`, паролем аккаунта и отдельным `--server-password`, если пароль сервера задан.

Перед первым приказом BotClient загружает с локального `/tilemeta` таблицы collision flags работающего Terraria API и опрашивает `/npcmeta` для актуальных размеров, координат, HP и contact damage активных враждебных NPC. Поэтому после этих исправлений обязательно обновить **и плагин, и BotClient**; одной замены BotClient DLL недостаточно. При сообщении об ошибке версии контракта проверьте, что DLL плагина и BotClient собраны из одного commit.

После деплоя на **копию** мира и базы проверьте:

- `/bot add` → `/bot list`: состояние connected/pending и `body=running`;
- лог `[kit] ... starting kit verified in server inventory`;
- `/bt goto-name ...`: движение и terminal telemetry;
- добычу дерева/руды, серверный pickup, расход/создание предметов;
- лечение, ночной отдых, отступление от врагов, установку верстака;
- два тела, удаление pending/connected бота, disconnect и остановку процесса.

Полный статус пунктов, автоматические проверки и известные ограничения ведутся в `docs/REPAIR_PROGRESS.md`; описание формата приказов находится в `docs/ORDER_CONTRACT.md`. Runtime smoke и продолжительный античит-прогон нельзя считать пройденными по одному offline selftest.
