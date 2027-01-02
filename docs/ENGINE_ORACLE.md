# Engine Oracle — архитектура и аудит состояния

**Статус: прототип O1; O2/O3 не приняты.** Этот документ описывает реализованный каркас, а не подтверждённую точность прогноза. До прохождения O3 планировщик продолжает использовать текущий путь.

## 1. Границы процессов

- Обычный TerrariaBot остаётся в клиентском процессе Terraria.exe и посылает настоящие игровые клавиши через ClientAdapter.
- Engine Oracle запускается только в отдельном headless TShock Dedicated Server с `OracleMode=true`, отдельным каталогом данных и копией одноразового мира `TerrariaBotOracle.wld`.
- В OracleMode обычная инициализация ботов/команд/HTTP-моста пропускается. Хост проверяет `Main.netMode == 2`, точное имя мира и отсутствие активных игроков; отключает autosave.
- Oracle не получает ссылку на живого Player и не управляет им. Он возвращает только прогноз по клону в собственном процессе. В production-коде нет права применять его координаты/скорости к живому игроку.

## 2. Протокол

Файлы: `shared/EngineOracleContracts.cs`, `shared/EngineOraclePipeClient.cs`.

Протокол Engine Oracle имеет собственную версию (`EngineOracleProtocol.Version = 1`) и не переиспользует/не меняет публичную версию протокола ClientAdapter. Кадр Named Pipe: четырёхбайтовая little-endian длина, затем JSON-конверт `protocolVersion/requestId/operation/success/error/payload`. Максимальный кадр — 32 MiB.

Операции:
- `hello`: версия Oracle-протокола, тип режима, имя мира, версия и MVID игровой сборки;
- `loadArena`: загрузка снимка геометрии;
- `setState`: задание стартового состояния будущего клона;
- `rollout`: последовательность span-вводов и максимальный бюджет тиков;
- `ping`, `status`;
- `benchmark`: изолированный микробенчмарк вызовов оригинального `Player.Update`;
- `shutdown` намеренно отклоняется: отключение выделенного сервера выполняется локально оператором.

На стороне сервера поток Named Pipe только читает кадры и кладёт их в очередь. Доступ к `Main`, `Player` и `Main.tile` выполняется из игрового update hook.

## 3. Песочница

`plugin/TerrariaBot/EngineSandbox.cs` — общий движковый код для MobilityTestRunner и Oracle:
- создание голого экземпляра настоящего `Terraria.Player`;
- установка входных клавиш;
- вызов только оригинального `Player.Update(slot)`;
- определение grounded и чтение фактической телеметрии;
- снимок/восстановление настоящих тайлов одноразового мира.

`NavigationMap.ToEngineOracleArenaDto()` сериализует фактические известные клетки карты. Oracle проверяет границы, размеры, порядок координат, тип тайла, неизвестные клетки и активные сущности в арене. Снимок переносится в реальные `Main.tile[x,y]` выделенного мира; это не mock-карта и не собственная реализация Collision.

Один rollout сейчас делает максимум один вызов оригинального `Player.Update(slot)` на каждый `GameUpdate` отдельного сервера. Для каждого кадра возвращаются координаты, скорость, grounded до/после, lavaWet и применённые клавиши. Создаётся свежий Player-клон, после завершения ссылка в `Main.player[slot]` восстанавливается. Случайный поток на время шага заменяется seeded `UnifiedRandom`, затем `Main.rand` возвращается серверу. Это начальная стратегия детерминизма; O3 должна проверить, хватает ли её для точного повтора.

## 4. Текущий DTO игрока и пробелы аудита

Файлы: `EngineOraclePlayerStateDto`, `client/ClientAdapter/Protocol.cs`, `client/ClientAdapter/GameRefs.cs`, `client/ClientAdapter/WorldObserver.cs`.

| Поля | Состояние |
|---|---|
| X/Y, VX/VY, width/height | Есть в Oracle DTO и ClientAdapter telemetry |
| direction, gravDir | Есть в Oracle DTO и ClientAdapter telemetry |
| life/maxLife, mana/maxMana | Есть в Oracle DTO и ClientAdapter telemetry |
| gravity, runAcceleration, runSlowdown, maxRunSpeed, accRunSpeed | Есть в Oracle DTO; значения экспортирует ClientAdapter |
| jumpSpeed, jumpHeight, jumpCounter, releaseJump, onWrongGround, sliding | Есть в Oracle DTO и ClientAdapter telemetry |
| wet, honeyWet, lavaWet | Есть в Oracle DTO и ClientAdapter telemetry |
| controlLeft/Right/Up/Down/Jump | Передаются как input spans rollout, а не как постоянное стартовое состояние |
| mount/grapple/rope/pulley/wing/rocket/dash/fall и иные состояния | Не признаны полными и не клонируются как единый профиль; нужен фактический IL-аудит |

В `docs/CLIENT_API.md` есть кандидаты для последующей проверки: `GoingDownWithGrapple`, `ropeCount`, `pulleyDir`, `pulley`, `pulleyFrame`, `pulleyFrameCounter`, `grappling`, `mount`, `wingTime`, `rocketTime`, `rocketTimeMax`, `rocketDelay`, `rocketDelay2`, `rocketRelease`, `dashType`, `dash`, `dashTime`, `dashDelay`, `fallStart`, `fallStart2`, а также наборы полей дополнительных прыжков. Само наличие поля в API dump **не означает**, что оно читается `Player.Update` или влияет на голое движение. Не добавлять эти поля в DTO наугад.

## 5. O2: доказательный аудит

`tests/EngineApiProbe` — метаданный анализатор, не запускающий игру. Он начинает с `Terraria.Player.Update`, строит граф вызовов методов, разрешимых внутри исследуемой сборки, собирает IL-чтения/записи полей для посещённых методов и отдельно перечисляет ссылки на методы, которые не разрешились в текущую сборку (внешние либо неразрешимые по сигнатуре). Обход ограничен 20 000 методов и глубиной 16; JSON содержит флаги полноты/достигнутой глубины. Даже полный обход в одной сборке не доказывает реализацию виртуальных вызовов из других сборок — их нужно разбирать отдельно.

### Локальные команды на точной сборке Terraria 1.4.6.2

Из корня репозитория в Windows PowerShell 5.1:

\`\`\`powershell
.\scripts\build-plugin.ps1 -TShockRoot ".\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
\`\`\`

Метаданный аудит (сервер не запускается):

\`\`\`powershell
.\tests\run-engine-api-probe.ps1 -ServerAssemblyPath ".\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\TerrariaServer.dll" -OutputDirectory ".\diagnostics\engine-api\oracle-audit"
\`\`\`

Если DLL находится в корне указанного TShock output, уберите `-ServerAssemblyPath` и дайте скрипту найти её автоматически. Если в каталоге несколько версий `TerrariaServer.dll`, передайте точный путь к 1.4.6.2. Результаты проверки должны содержать MVID и версию сборки — без них нельзя считать аудит относящимся к нужному движку.

### Как принять O2

1. В отчёте EngineApiProbe найдите `Terraria.Player::Update`; убедитесь, что граф не ограничен лимитами, проверьте внешние вызовы и все поля с access=read/reference.
2. Отдельно разберите поля `Terraria.Main`, `Terraria.Collision`, `Terraria.Mount`, tile/rope/grapple helpers и все внешние методы, достижимые из Update.
3. Для каждого читаемого поля добавьте clone/export только после установления типа, владельца, семантики и источника значения. Изменения TelemetryDto и JSON только аддитивные; после изменений поднять `Protocol.Version`.
4. Round-trip тест должен сравнить все подтверждённые кинематические/управляющие поля: оригинальная телеметрия → DTO → новый Player → 0 вызовов Update → телеметрия клона.

**O2 сейчас не принят:** локальный отчёт от конкретного `TerrariaServer.dll 1.4.6.2` ещё отсутствует. Текущий CI self-test доказывает работоспособность анализатора, но не полноту списка полей.

## 6. Ворота O3

До прохождения O3 запрещено переводить A* на оракул и удалять старую модель:
- два одинаковых rollout должны дать побитово идентичные трассы;
- oracle и headless MobilityTestRunner должны совпасть на 900 тиках: позиция ≤1 px, скорость ≤0.05 px/тик;
- сравнение с живым клиентом ≤1 px на макро-сегмент — отдельный ручной прогон.

Успешная сборка, unit-test протокола или старые Mobility JSON не заменяют эти доказательства.

## 7. Статус приёмки

- Shared sandbox и протокол: код и офлайн-тесты добавлены.
- Oracle process host и rollout: код добавлен, но точная сборка плагина против DLL TShock/Terraria и реальный dedicated-runtime ещё не проверены в текущем окружении.
- Full player clone: не завершён до получения локального IL-аудита.
- Fidelity/determinism: не проверены; O3 блокирует O4.
- Production planner flag не включён; живое движение не менялось.
