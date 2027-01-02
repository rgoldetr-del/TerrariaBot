# ENGINE ORACLE — накопительный отчёт

Дата начала: 2027-01-02  
Основная ветка: `main`  
Спецификация: `ENGINE_ORACLE_PLAN.md` (переданный пользователем план O1–O8).

## Общий статус

- [x] Аудит текущей архитектуры и CI на исходном HEAD `e2859c0`.
- [ ] O1 — изолированная песочница, протокол и отдельный headless oracle-процесс.
- [ ] O2 — полный клон состояния игрока и round-trip.
- [ ] O3 — детерминизм и fidelity-ворота.
- [ ] O4 — планировщик только по подтверждённым роллаутам.
- [ ] O5 — кэш роллаутов.
- [ ] O6 — исполнение по эталонной трассе.
- [ ] O7 — тесты и документация.
- [ ] O8 — оптимизация макро-параметров после приёмки человеком.

Ветка `main` используется напрямую. Обычная инициализация плагина пока не переключена в OracleMode; живой клиент и production-движение не менялись.

## O1 — песочница и oracle-процесс

### Выполнено
- Добавлены отдельные версии контрактов Engine Oracle (`hello/loadArena/setState/rollout/ping/status/shutdown`), length-prefixed JSON framing, асинхронный Named Pipe-клиент и тестовый проект без Terraria-зависимостей.
- Добавлены аддитивные настройки `OracleMode=false`, `OraclePipeName`, `OracleWorldName`.
- В `OracleMode` плагин пропускает обычную инициализацию ботов и регистрирует только dedicated-server GameUpdate host. Host проверяет `netMode=2`, точное имя мира и отсутствие активных игроков; отключает autosave и обслуживает hello/ping/status.
- Реализованы `loadArena`, `setState` и пошаговый `rollout`: снимок `NavigationMap` переносится в настоящие тайлы выделенного мира, стартовый игрок каждый раз создаётся заново, а движение выполняет только оригинальный `Player.Update(slot)`.
- Rollout делает ровно один engine update на каждый `GameUpdate` oracle-сервера; в трассу входят позиция, скорость, grounded, lavaWet и управляющие клавиши. Для физического шага используется отдельный seeded `UnifiedRandom`, основной RNG oracle-сервера восстанавливается после каждого шага.
- Неизвестные тайлы и активные сущности в области снимка отвергаются; исходные тайлы сохраняются и восстанавливаются при замене карты/выгрузке плагина.

### Выполнено (общая песочница)

- Вынесен общий движковый слой в `plugin/TerrariaBot/EngineSandbox.cs`.
- `MobilityTestRunner` использует `EngineSandbox.StepScenario`; единичный вызов оригинального `Terraria.Player.Update(slot)` находится в общем слое.
- Перенесены создание голого игрока, сброс состояния/арены, безопасный поиск арены, снимок и восстановление тайлов, настройка геометрии фикстур и reflection-помощники тайлов.
- Добавлен CI-гейт, проверяющий делегирование из runner, реальный вызов `Player.Update` внутри sandbox и отсутствие списка аналитических физических символов в sandbox.
- Обновлены оба набора структурных проверок, чтобы искать harness в общей паре файлов runner+sandbox.

### Коммиты

- `2eefeb6` — `O1: Extract shared genuine engine sandbox`.
- `b3f5981` — `O1: Correct sandbox architecture guard`.
- `913e3f0` — `O1: Align sandbox reflection guard`.
- `182bc20` — `O1: Update CI checks for shared engine sandbox`.

### Гейты

**PASS — GitHub Actions** Workflow `build-and-smoke`, run [53311638133](https://github.com/rgoldetr-del/TerrariaBot/actions/runs/53311638133): `client-adapter` — 24/24 шагов успешно; `client-and-python` — 16/16 шагов успешно, включая новые Engine Oracle contract tests. Также run [53310788232](https://github.com/rgoldetr-del/TerrariaBot/actions/runs/53310788232) подтвердил общую песочницу до добавления pipe-контрактов.

Подтверждено workflow: PowerShell 5.1 parsing/BOM, архитектурные проверки, сборки ClientAdapter/ClientLauncher/harness, API-probe, SteeringTests и Python smoke/compile. Сборка плагина выполняется условно только при наличии внешних DLL TShock/Terraria; на GitHub runner целевые DLL отсутствуют, поэтому успешный workflow **не доказывает компиляцию TerrariaBot.dll**.

### Исправление сборочного проекта

- Удалён явный `Compile Include` для `EngineOracleHost.cs`: SDK-проект уже автоматически включает `.cs` из папки плагина. Явное повторное включение приводило бы к `NETSDK1022` при наличии целевых DLL и фактическом запуске сборки плагина.

### Runtime и блокеры

- **BLOCKED: требуется локальный прогон.** В доступном для этой работы окружении отсутствуют `.NET SDK`, PowerShell и бинарники TShock/Terraria 1.4.6.2; локальный clone репозитория недоступен из-за DNS. Живой сервер не запускался и не затрагивался.
- Pipe host и guards реализованы; фактическое подключение отдельного процесса и проверка hello/status в настоящем TShock 1.4.6.2 пока **BLOCKED: требуется локальный прогон**.
- Добавлена операция benchmark: 10 000+ вызовов настоящего `Player.Update` в выделенном процессе, прогрев, батчевые замеры и медиана времени на вызов. Benchmark не выдаёт прогноз движения и не участвует в принятии решения о достижимости.
- Фактический pipe-прогон handshake/loadArena/setState/rollout/benchmark на TShock 1.4.6.2 пока **BLOCKED: требуется локальный прогон**.
- Runtime PASS пока нет. Исторические mobility JSON-прогоны относятся к прежнему runner, не являются проверкой Oracle и не засчитываются как oracle evidence.

## Накопительный чек-лист человека

1. После завершения O1: собрать плагин против локальных `TShockAPI.dll` и `TerrariaServer.dll` версии Terraria 1.4.6.2; создать отдельный мир `TerrariaBotOracle.wld`; запустить только отдельный loopback dedicated-процесс с `OracleMode=true`. Команда запуска будет уточнена в `docs/ENGINE_ORACLE.md` после готовности запускающего скрипта.
2. Сохранить JSON/трассу первого pipe-роллаута и benchmark медианной стоимости `Player.Update` на 10 000+ тиках.
3. Прогнать полный MobilityTestRunner на локальной сборке TShock 1.4.6.2 и сохранить JSON.
4. Проверить oracle-vs-headless-runner fidelity на 900 тиках: позиция ≤1 px, скорость ≤0.05 px/тик.
5. Проверить live route fidelity вручную: расхождение ≤1 px на макро-сегмент.
6. Измерить холодный сегмент планирования, тёплый кэш, длинный проход 1000+ тайлов, replans/100 тайлов, recoveries/час и контакты с lava.
7. Не включать `OraclePlannerEnabled=true` до зелёного человеческого чек-листа и отдельного коммита после приёмки.
