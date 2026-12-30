# Client Adapter: сборка и локальные тесты

Этот документ описывает проверки на Windows. Оригинальный каталог Steam не изменяется: эксперименты с Launcher проводятся на отдельной копии Terraria. Для игровых проверок используется отдельный TShock Dedicated Server и отдельный тестовый мир.

## 1. Обновить репозиторий

В PowerShell из каталога проекта:

~~~powershell
git switch main
git pull origin main
~~~

## 2. Собрать проекты и выполнить автономный self-test

Нужен установленный .NET 9 SDK. Проекты .NET Framework 4.8 восстанавливают reference assemblies через NuGet.

~~~powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\test-client-adapter.ps1
~~~

Скрипт собирает пять проектов:

- client/ClientAdapter — .NET Framework 4.8, x86;
- client/ClientLauncher — .NET Framework 4.8, x86;
- tools/AdapterPipeHarness — .NET 9, проверка протокола со стороны адаптера;
- tools/ClientRuntimePipeHarness — .NET 9, проверка IPC-клиента, который будет использовать плагин;
- tests/TerrariaBot.SteeringTests — .NET 9, чистые unit-тесты решений управления без игровых классов и без моделирования мира.

Затем выполняются три автономных self-test. Ожидаемый итог:

~~~text
Adapter protocol selftest passed (commands, config, telemetry input/movement/environment state, nullable aim, world snapshot, player status, entity AI).
Client runtime pipe selftest passed (Hello handshake, framed setInput command, session ID, aim coordinates).
TerrariaBot steering unit tests passed (11 cases; no world or physics simulation).
Build and protocol checks passed.
~~~

Второй тест поднимает локальный Named Pipe server, отправляет Hello так же, как ClientAdapter, принимает команду `setInput` от plugin-side IPC-клиента и проверяет frame header, session ID, input keys и aim coordinates. Он не запускает Terraria. Steering unit tests проверяют только преобразование уже полученных значений телеметрии/планировщика в клавиши; они не являются тестами оригинальной физики. Сборка плагина против точных DLL TShock/игры выполняется отдельно, когда эти DLL доступны локально.

## 3. Запустить отдельный TShock Dedicated Server

Для теста ввода и наблюдения за NPC/предметами/тайлами нужен сервер Terraria 1.4.6.2. Не используй одиночный мир внутри обычного клиента.

Сборка TShock находится в gitignored-каталоге vendor/ и не скачивается вместе с репозиторием. Проверь, что локально существуют серверный EXE и отдельный тестовый мир:

~~~powershell
$serverRoot = (Resolve-Path .\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0).Path
$serverExe = Join-Path $serverRoot 'TShock.Server.exe'
$world = Join-Path $serverRoot 'worlds\TerrariaBotTest.wld'

if (-not (Test-Path $serverExe)) {
    throw "Не найден $serverExe. Собери локальный TShock 1.4.6.2 по docs/RUNBOOK.md."
}
if (-not (Test-Path $world)) {
    throw "Не найден тестовый мир $world. Создай отдельный тестовый мир или скопируй тестовую пару .wld/.twld. Не используй ценный пользовательский мир."
}
~~~

Запусти сервер в отдельном окне PowerShell:

~~~powershell
Push-Location $serverRoot
.\TShock.Server.exe -world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate
~~~

Оставь это окно открытым.

### 3.1. Запустить тесты мобильности на настоящем движке

Собери плагин против DLL этого TShock 1.4.6.2 и установи его в `ServerPlugins`. В конфиге TerrariaBot выключи `AutoStart`. Тестовый сервер должен быть пустым: ни одного подключённого игрока. Runner откажется работать в другом мире или при активных слотах игроков. Runner временно очищает 64×73 тайла вокруг тестового пола и отказывается стартовать при NPC/снарядах в этой зоне; если сущность появится во время теста, прогон будет прерван.

В серверной консоли выполни:

~~~text
/bot mobility start
/bot mobility status
~~~

Команда запускает 40 сценариев на голом игровом персонаже. Каждый тестовый кадр вызывает оригинальный `Terraria.Player.Update(slot)`; движение, прыжок, падение и столкновения выполняет серверная сборка игры. Runner сам создаёт временные тайлы, но не рассчитывает физику. Остановка через `/bot mobility stop` восстанавливает сохранённое состояние тестовых тайлов и слот игрока.

JSON-отчёты с MVID и SHA256 DLL, сценарием, клавишами и фактическими координатами/скоростью по каждому тику сохраняются в `TShock.SavePath/TerrariaBot/mobility-tests`. После автоматического завершения в логе появится число PASS/FAIL. Отчёт — единственное основание считать сценарии пройденными.

**Не подключай игроков во время прогона и не запускай тесты на ценном мире.** Для аварийного восстановления требуется только одноразовый `TerrariaBotTest.wld`; при остановке процесса код не сможет восстановить изменённую область.
 Для штатной остановки введи в серверной консоли exit; не закрывай окно во время сохранения мира.

Если локальной серверной сборки или тестового мира нет, не переходи к игровым тестам. Путь и сборка TShock описаны в docs/RUNBOOK.md.

## 4. Создать отдельную копию Terraria 1.4.6.2

Сначала закрой Terraria. В PowerShell из корня репозитория:

~~~powershell
$steamGame = 'C:\Program Files (x86)\Steam\steamapps\common\Terraria'
$gameCopy = Join-Path (Get-Location) 'local\Terraria1462Bot'
New-Item -ItemType Directory -Force $gameCopy | Out-Null
robocopy $steamGame $gameCopy /E /COPY:DAT /R:1 /W:1
if ($LASTEXITCODE -ge 8) { throw "Robocopy failed: $LASTEXITCODE" }
~~~

Каталог local/ исключён из Git. Не копируй в репозиторий сохранения, Steam-файлы или секреты. Если копия уже существует и содержит изменения, сначала сделай резервную копию.

Проверь, что в копии есть Terraria.exe, соседние игровые DLL и графический ресурс, который Terraria загружает при старте:

~~~powershell
$pixelShader = Join-Path $gameCopy 'Content\PixelShader.xnb'
if (-not (Test-Path $pixelShader)) {
    throw "В копии отсутствует $pixelShader. Повтори robocopy из Steam-каталога Terraria."
}
~~~

## 5. Подготовить конфигурацию адаптера

~~~powershell
New-Item -ItemType Directory -Force .\local | Out-Null
Copy-Item .\client\ClientAdapter\adapter.example.json .\local\adapter-bot.json
notepad .\local\adapter-bot.json
~~~

Укажи доступный для записи абсолютный путь в logPath, например C:\TerrariaBot\local\adapter.log.

Для автоматического TShock-входа укажи пароль аккаунта бота в `accountPassword`. После появления персонажа в мире адаптер подождёт 90 игровых тиков и отправит через штатный клиентский чат-API команду `/login`. Пустое значение отключает автологин. Пароль хранится в этом локальном JSON в открытом виде: не публикуй и не присылай файл или его содержимое.

Для первого запуска оставь autoJoinEnabled равным false и createCharacter равным false. Так адаптер не будет автоматически создавать персонажа или подключаться к серверу. Первое подключение выполни вручную через меню Multiplayer. Для бота используй отдельного персонажа.

## 6. Запустить копию клиента через Launcher

В отдельном окне PowerShell:

~~~powershell
$gameCopy = (Resolve-Path .\local\Terraria1462Bot).Path
$config = (Resolve-Path .\local\adapter-bot.json).Path
.\client\ClientLauncher\bin\Release\net48\ClientLauncher.exe --game $gameCopy --config $config
~~~

При первом запуске Launcher автоматически копирует ClientLauncher.exe и ClientAdapter.dll в local/Terraria1462Bot и повторно запускается из каталога копии. Это нужно, чтобы XNA искала Content\\PixelShader.xnb относительно каталога игры, а не каталога сборки лаунчера. Каталог Steam не изменяется.

В launcher.log должны быть runningFromGameDirectory=True и content_asset PixelShader exists=True. Далее адаптер не обращается к статическим событиям Terraria.Main сразу: он ждёт загрузки встроенной зависимости Newtonsoft.Json в ходе штатного запуска Terraria, затем подписывается на OnEngineLoad и только после него подключает события игровых тиков. Это важно, потому что сама Terraria сначала инициализирует Program.SavePath и лишь затем создаёт Terraria.Main.

В adapter.log при успешной установке хуков должны появиться строки:
- waiting_for_game_dependency name=Newtonsoft.Json;
- game_bootstrap_dependency_loaded name=Newtonsoft.Json;
- event_hook_installed name=OnEngineLoad;
- events_subscribed internal=OnTickForInternalCodeOnly thirdParty=OnTickForThirdPartySoftwareOnly;
- event_engine_load;
- hook_tick_fired после начала игрового цикла.

Совместимость такого способа запуска со Steamworks пока не подтверждена runtime-тестом. Если клиент не появляется или завершается, не повторяй запуск многократно. Сохрани:

- local/adapter-bot.json.launcher.log;
- local/adapter.log, если он создался;
- текст ошибки или скриншот.

Не запускай две копии игры с одним и тем же файлом персонажа.

## 7. Подключить оба клиента и проверить IPC

Когда сервер работает, подключи:

1. Свой обычный Terraria-клиент из Steam к 127.0.0.1, порт 7777.
2. Отдельный клиент бота, запущенный Launcher, к тому же адресу и порту через Multiplayer.

Оба игрока должны оказаться в одном тестовом мире. Если второй клиент не запускается или не подключается, остановись и пришли launcher/server logs — это отдельная проблема, не нужно переходить к проверке движения.

Пока клиенты находятся в меню, проверь IPC из второго окна PowerShell:

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj --configuration Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode observe --duration-ms 15000 --log .\local\harness-observe.log
~~~

Ожидается:

- Harness соединяется с Named Pipe;
- получает Hello с версией протокола и ID сессии;
- после входа бота в мир получает периодическую телеметрию;
- после начальной синхронизации получает world_snapshot с NPC, предметами, снарядами, тайлами и инвентарём.

Проверь логи:

~~~powershell
Get-Content .\local\adapter.log -Tail 100
Get-Content .\local\harness-observe.log -Tail 100
~~~

В adapter.log ищи events_subscribed, hook_tick_fired, ipc_state connected=True, world_baseline_sent. Если есть world_tile_observer_disabled, приложи эту строку: значит чтение тайлов не прошло и его нужно отдельно диагностировать.


### Какие данные передаются

После входа бота в мир начальная синхронизация содержит локального персонажа, его инвентарь/экипировку/баффы, ближайших NPC, предметы на земле, снаряды и область тайлов вокруг игрока.

Для NPC и снарядов передаются позиция, скорость, тип, здоровье/урон и доступные значения ai[]/localAI[]. Для персонажа передаются здоровье, мана, направление гравитации, направление взгляда, состояние жидкости, дыхание и активные баффы.

Далее адаптер отправляет изменения объектов, тайлов, инвентаря и состояния игрока. Это локальная область наблюдения вокруг бота, а не полная выгрузка карты. При потере кадров адаптер заново отправляет базовую синхронизацию.

## 8. Проверки управления в безопасном тестовом мире

Выполняй эти тесты только после подключения бота к тестовому серверу. Выбери ровную безопасную площадку. Не тестируй на ценных предметах или в опасной зоне.

### Наблюдение 15 секунд

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode observe --duration-ms 15000 --log .\local\observe.log
~~~

Проверь, что в логе Harness есть world_snapshot, а в adapter.log — world_baseline_sent с ненулевым количеством тайлов, если чтение tilemap доступно.

### Движение вправо и явный ReleaseAll

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode walk --duration-ms 2500 --log .\local\walk.log
~~~

Персонаж должен пройти вправо и остановиться. В сводке Harness проверь deltaX, controlRight и ACK.

### Автоматическое истечение команды

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode ttl --log .\local\ttl.log
~~~

Команда движения имеет TTL 300 мс и не продлевается. Персонаж должен остановиться после её истечения.

### Одиночный импульс выбора слота 3

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode hotbar --log .\local\hotbar.log
~~~

Проверь, что выбран слот 3. Для наглядности положи во временный слот 3 предмет, отличный от текущего.

### Проверка плавности маршрута

Для проверки дёрганья сначала выбери длинный ровный коридор, затем маршрут с одним поворотом. На прямом участке бот должен удерживать одно направление и не тормозить на каждом тайле; около поворота он должен сбросить скорость, повернуть и продолжить движение. Не должно быть беготни влево-вправо около каждой промежуточной точки. При длинном прыжке сначала должен выполняться безопасный разбег, затем нажатие Jump и наблюдение реальной посадки. В логах новая строка `surface route planned` показывает количество контрольных точек (`points`), исследованных узлов графа (`expanded`) и доступных поверхностей (`surfaces`). Прямые участки сжимаются; разбег, прыжок и точка посадки остаются отдельными этапами.

Если под ногами нет пола, маршрут больше не должен строиться через пустой воздух: ожидается `no walkable route`, пока не появится достижимая опора.

### Короткий прыжок и подъём на несколько блоков

Эту проверку выполняй через обычные приказы бота (не через Harness), после того как в `/bot list` видны `ipc=connected`, `serverLogin=logged-in` и свежая телеметрия.

1. На ровной площадке поставь перед ботом один блок высотой и выдай короткий `goto` за него. Бот должен нажать Jump коротко, перепрыгнуть блок и продолжить маршрут; после препятствия не должно быть бесконечных прыжков на ровном месте.
2. Построй рядом безопасную ступенчатую конструкцию высотой 3–5 блоков. Выдай `goto` на площадку сверху. При подъёме бот должен удерживать Jump в фазе набора высоты, отпустить его около нужного уровня или вершины дуги, а после приземления при необходимости начать следующий прыжок.
3. Повтори с площадкой выше и с небольшим уступом в один блок. Проверь, что маленькое препятствие вызывает короткое нажатие, а высокий подъём — удержание и последовательные прыжки.
4. Выдай новый приказ на ровную площадку той же высоты. Бот должен перестать нажимать Jump и идти без подпрыгивания.

Не ставь цель в недостижимой закрытой шахте: без платформ/верёвок/лестниц и при отсутствии свободного маршрута A* должен остановиться, а не пытаться проходить сквозь блоки. Высота прыжка и ускорение остаются физикой самой Terraria.

### Отключение IPC без ReleaseAll

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode hold-and-drop --log .\local\disconnect.log
~~~

Harness отправляет удержание вправо, затем закрывает канал без команды ReleaseAll. Адаптер должен обнаружить обрыв и отпустить управление. Убедись визуально, что персонаж остановился.

### Проверка блокирующего UI

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode blocked-walk --duration-ms 10000 --log .\local\blocked.log
~~~

Во время теста открой чат или инвентарь в окне бота. Пока UI блокирует ввод, персонаж не должен двигаться. После закрытия UI новая команда должна снова применяться.

## 9. Какие результаты прислать

Для диагностики пришли:

- соответствующий local/*.log;
- local/adapter.log;
- local/adapter-bot.json.launcher.log;
- при проблеме с сервером — серверный лог;
- короткое описание того, что фактически происходило в игре.

Не присылай пароли, Steam-токены и другие секреты.

## 10. Что пока не считается проверенным

Успешные сборка и протокольный self-test не подтверждают:

- запуск Terraria через Launcher;
- совместимость такого запуска со Steamworks;
- одновременное подключение обычного и bot-клиента;
- вход обоих клиентов на TShock;
- факт успешной TShock-авторизации через новый автологин (его нужно проверить на локальном клиенте);
- работу управления в настоящем игровом цикле;
- фактическую полноту и точность чтения Tilemap, NPC, предметов и экипировки.

WorldObserver сейчас передаёт начальную область вокруг бота и обнаруженные изменения в этой области. Это первый слой наблюдения, а не полный дамп всего мира. Точность, нагрузку на главный игровой поток и полноту событий надо подтвердить runtime-тестом.


## 11. Единственный runtime передвижения — настоящий Terraria.exe

После сборки workflow build-and-smoke скачай артефакт TerrariaBot-ClientRuntime. Распакуй ClientLauncher.exe и ClientAdapter.dll в один каталог, например C:\TerrariaBot\ClientRuntime. Артефакт содержит только launcher/adapter, но не Terraria.exe или игровые ресурсы.

В конфигурации плагина (peizhiwenjian.json) укажи:

~~~json
{
  "UseGenuineClient": true,
  "HybridMode": true,
  "GenuineClientLauncherPath": "C:\\TerrariaBot\\ClientRuntime\\ClientLauncher.exe",
  "GenuineClientGameDirectory": "C:\\Users\\Public\\TerrariaBot\\Terraria1462Bot"
}
~~~

GenuineClientGameDirectory должен указывать на отдельную записываемую копию Terraria 1.4.6.2, а не на Steam-каталог. Серверный ServerPassword должен быть пустым: адаптер поддерживает TShock account /login, но пока не пароль самого сервера. Убедись, что AutoRegister=true или аккаунт бота уже существует.

UseGenuineClient и HybridMode теперь принудительно включены при загрузке конфигурации. Старые значения false мигрируются в true и сохраняются. Старый headless BotClient, TrClient и серверный executor движения удалены; fallback на имитацию движения отсутствует.

Пересобери плагин против DLL именно своего TShock, перезапусти сервер и выполни /bot add. Плагин запускает ClientLauncher.exe, а тот — отдельный Terraria.exe. После подключения в серверном логе ожидаются [genuine-client] started real Terraria process, [genuine-client] IPC connected и [body] ... мозг подключён к телу. В /bot list должны быть ipc=connected, serverLogin=logged-in и свежая телеметрия.

**Как устроено движение:** NeedsDriver выбирает цель на сервере, SurfaceNavigator строит граф реальных опорных поверхностей и проверенных переходов (ходьба, разбег, прыжок, падение, спуск с платформы, верёвка), а GenuineClientManager следует пространственным точкам маршрута и отправляет реальные клавиши через Named Pipe в ClientAdapter. PathFinder больше не управляет движением — он используется только как дешёвый предварительный фильтр кандидатов для исследования, сбора ресурсов и отступления; фактический маршрут всегда заново строит SurfaceNavigator. Адаптер применяет Left, Right, Up, Down, Jump и действия предметов внутри игрового тика Terraria. Координаты и скорость для управления считываются из настоящего клиента после его физического тика; серверная копия TSPlayer используется для авторитетных данных мира, NPC, инвентаря и авторизации. Плагин не задаёт координаты или скорость игрока и не отправляет PlayerControls от имени самописного клиента.

Один настоящий клиент одновременно — текущее ограничение. /bot remove <name> отправляет ReleaseAll, закрывает процесс клиента и удаляет временный конфиг с паролем. Логи адаптера и launcher остаются для диагностики.

## 12. Проверка навигации в игре

Тестируй в отдельном мире, не в основном сохранении.

1. **Ровный коридор:** выдай GOTO на расстояние 40–60 тайлов. Клиент должен удерживать одно направление без смены цели на каждом тайле.
2. **Поворот:** построй безопасный коридор с одним поворотом на 90 градусов. Бот должен затормозить перед поворотом, изменить направление и продолжить движение.
3. **Низкое препятствие:** один блок на полу. Планировщик может использовать штатный `Collision.StepUp` или отдельный прыжок — важно, чтобы персонаж прошёл без застревания и без лишнего подпрыгивания.
4. **Высокий подъём:** ступени высотой 3–5 тайлов. Бот должен удерживать Jump во время набора высоты и отпускать его около вершины/нужной высоты; повторять только после приземления.
5. **Яма:** укажи цель за пропастью. Для достижимого разрыва должен быть разбег, реальный прыжок и подтверждённая посадка; если маршрут требует недоступного прыжка или платформы, бот должен остановиться/перепланировать, а не телепортироваться.
6. **Склоны и платформы:** проверь оба направления наклонных блоков, спуск через две платформы друг над другом и верёвку с/без разрыва. Бот должен использовать реальную поверхность и не считать воздух под ногами опорой.
7. **Дальняя цель:** укажи GOTO далеко от бота. В `surface route planned` должны появляться `intermediateSegment=True`, после каждого сегмента бот должен перепланировать от фактической позиции и продолжить к исходной цели.
8. **Опасности:** широкая лава и закрытая дверь блокируют путь; actuated-блок должен считаться проходимым.
9. **STOP:** выдай STOP или /bt idle-name. Клиент должен отпустить все управляемые клавиши.

Для этих проверок важны не только серверные координаты, но и x/y/vx/vy в adapter.log и состояние /bot list. Нормальное движение подтверждается плавными координатами клиента, а не одним только статусом moving.

## 13. Что прислать при проблеме

Пришли соответствующий серверный лог, adapter.log, launcher log и скриншот препятствия/коридора. Секреты, пароли и Steam-токены не присылай. Если позиция на клиенте скачет, добавь последовательные записи телеметрии x/y/vx/vy и время каждой записи.

Сборка, IPC self-test и navigation harness подтверждают кодовые контракты, но не доказывают совместимость с установленной копией игры или качество реального движения. Финальная проверка — движение в отдельном TShock-мире под настоящим Terraria.exe.
