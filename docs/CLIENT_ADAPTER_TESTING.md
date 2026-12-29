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
- tools/ClientRuntimePipeHarness — .NET 9, проверка IPC-клиента, который будет использовать плагин.
- tools/GenuineClientManagerCompileHarness — .NET 9, проверка компиляции менеджера запуска настоящего клиента с изолированными заглушками API плагина/TShock. Этот проект также запускает self-test контроллера ввода: направление, короткий прыжок, удержание Jump при наборе высоты, отпускание на вершине/достижении уровня, повторный прыжок после приземления и защитный тайм-аут.

Затем выполняются два автономных self-test. Ожидаемый итог:

~~~text
Adapter protocol selftest passed (commands, nullable aim, world snapshot, player status, entity AI).
Client runtime pipe selftest passed (Hello handshake, framed setInput command, session ID, aim coordinates).
Genuine client navigation selftest passed (direction, short jumps, held climb jumps, apex release, chained jumps, A* obstacle detour and solid-wall rejection).
Build and protocol checks passed.
~~~

Второй тест поднимает локальный Named Pipe server, отправляет Hello так же, как ClientAdapter, принимает команду `setInput` от plugin-side IPC-клиента и проверяет frame header, session ID, input keys и aim coordinates. Terraria при этом не запускается. Третий проект компилирует исходник GenuineClientManager, но его заглушки не заменяют сборку всего плагина против фактических DLL TShock.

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

Оставь это окно открытым. Для штатной остановки введи в серверной консоли exit; не закрывай окно во время сохранения мира.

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

Для проверки дёрганья сначала выбери длинный ровный коридор, затем маршрут с одним поворотом. На прямом участке бот должен удерживать одно направление и не тормозить на каждом тайле; около поворота он должен сбросить скорость, повернуть и продолжить движение. Не должно быть беготни влево-вправо около каждой промежуточной точки. В логах новая строка `route planned` показывает и исходное число A* точек (`points`), и число контрольных точек после сжатия (`waypoints`); второе обычно должно быть заметно меньше на длинных прямых участках.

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


## 11. Запуск настоящего клиента из TShock-плагина

После сборки запусти workflow build-and-smoke и скачай из него артефакт TerrariaBot-ClientRuntime. Распакуй ClientLauncher.exe и ClientAdapter.dll в один каталог, например C:\TerrariaBot\ClientRuntime. Артефакт не содержит Terraria.exe или игровые ресурсы.

В конфигурации самого плагина (peizhiwenjian.json) добавь или измени поля:

~~~json
{
  "UseGenuineClient": true,
  "GenuineClientLauncherPath": "C:\\TerrariaBot\\ClientRuntime\\ClientLauncher.exe",
  "GenuineClientGameDirectory": "C:\\Users\\Public\\TerrariaBot\\Terraria1462Bot"
}
~~~

GenuineClientGameDirectory должен указывать на отдельную writable-копию своей Terraria 1.4.6.2, не на Steam-каталог. Для первого теста оставь HybridMode включённым. Серверный ServerPassword должен быть пустым: пока адаптер поддерживает TShock account /login, но не пароль самого сервера.
Убедись, что `AutoRegister=true` или TShock-аккаунт этого бота уже существует. Если `AutoRegister=false` и аккаунта нет, менеджер откажется запускать клиент. При включённой регистрации плагин использует точный сохранённый профиль `DummyInfo` для создания аккаунта; смена префикса `Names` не мешает регистрации старого профиля.

Пересобери плагин против DLL именно своего TShock, перезапусти сервер и выполни /bot add. При включённом UseGenuineClient эта команда запускает ClientLauncher.exe, а не BotClient.dll. Клиент автоматически создаёт локального персонажа при необходимости, подключается к 127.0.0.1:<ListenPort> и после входа в мир отправляет TShock /login с паролем сохранённого аккаунта. В логах ожидаются [genuine-client] started real Terraria process, [genuine-client] IPC connected и затем [body] ... мозг подключён к телу. Команда `/bot list` также показывает `ipc=connected`, `serverLogin=logged-in`, возраст последней телеметрии, число world snapshots/deltas и последний seq исполненного приказа. Значение `serverLogin=not-logged-in` означает, что клиент подключился, но TShock ещё не подтвердил вход; в таком состоянии ввод не отправляется. Проверь серверный лог о регистрации аккаунта и клиентский `adapter.log` на `autologin_command_queued` или `autologin_unavailable`. Если авторизация не завершается за 2 минуты после появления персонажа в мире, менеджер останавливает клиент. Для нормального runtime ожидается растущий `worldDeltas` и свежая `telemetry`, а не `none` или многосекундный возраст.

Первая версия менеджера намеренно ограничена одним настоящим клиентом одновременно. /bot remove <name> сначала отправляет releaseAll, затем пытается закрыть окно клиента и использует остановку дерева процессов только как запасной вариант. Конфиг с паролем удаляется после остановки клиента; adapter/launcher логи остаются для диагностики.

**Текущий исполнитель приказов:** менеджер читает BrainHttp order непосредственно на серверном игровом потоке и подаёт в ClientAdapter `setInput`. Поддерживаются `goto`/`explore`, `fight`/`attack`, `mine`/`gather` и `rest`. Позиция и враги берутся из авторитетного состояния TShock; для одиночного препятствия выдаётся короткое нажатие Jump; для цели существенно выше бот удерживает реальную клавишу Jump во время подъёма и отпускает её при достижении уровня, вершины дуги или защитного тайм-аута. Если высота требует нескольких прыжков, следующий начинается только после подтверждённого приземления. Физика, столкновения, нанесение урона и отбрасывание остаются за настоящим клиентом Terraria.

Для настоящего клиента используется серверный A* по фактическому `Main.tile`. В отличие от прежней схемы, маршрут настоящего клиента содержит только клетки с опорой под ногами: пустые клетки в воздухе больше не считаются точками, к которым нужно идти. При проверке проходимости учитывается нижняя часть 42-пиксельного тела. Прямые участки A* сжимаются в длинные сегменты, поэтому бот не останавливается и не меняет направление на каждом тайле; у поворотов сохраняются отдельные контрольные точки. Около цели контроллер учитывает текущую горизонтальную скорость и заранее отпускает направление, чтобы уменьшить перелёт и обратные рывки. Приказы добычи строят маршрут до доступной соседней клетки, а не через сам рудный тайл. Это всё ещё маршрутный планировщик, а не симулятор физики: прыжки/падения выполняет Terraria, а платформы и опасные спуски требуют локальной проверки. Если IPC-подключённый клиент не выдаёт игровую телеметрию за 3 минуты или телеметрия пропадает более чем на 15 секунд, менеджер отключает его и освобождает гибридное тело. Перед включением в обычной игре проверь на отдельном мире короткий `goto`, прыжок через один блок, бой с одним NPC и добычу одного тайла.


Для режима `UseGenuineClient` настройка `HybridMode` обязательна. Плагин автоматически включит её при нормализации конфигурации, чтобы не запустить случайно старый сетевой BotClient.
