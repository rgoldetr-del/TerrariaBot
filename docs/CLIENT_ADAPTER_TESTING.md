# Client Adapter: сборка и локальные тесты

Этот документ описывает проверки, которые выполняются на Windows. Оригинальный каталог Steam не изменяется: все эксперименты с Launcher проводятся на отдельной копии Terraria.

## 1. Обновить репозиторий

В PowerShell из каталога проекта:

~~~powershell
git switch main
git pull origin main
~~~

Не запускай Launcher из установленного Steam-каталога. Для первого опыта используй копию игры.

## 2. Собрать проекты и выполнить автономный self-test

Нужен установленный .NET 9 SDK. Отдельно устанавливать .NET Framework Developer Pack обычно не требуется: проекты восстанавливают Microsoft.NETFramework.ReferenceAssemblies через NuGet.

В PowerShell:

~~~powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\test-client-adapter.ps1
~~~

Скрипт собирает три проекта:

- client/ClientAdapter — .NET Framework 4.8, x86;
- client/ClientLauncher — .NET Framework 4.8, x86;
- tools/AdapterPipeHarness — .NET 9.

После сборки он запускает протокольный self-test. Ожидаемый итог:

~~~text
Adapter protocol selftest passed (commands, nullable aim, world snapshot).
Build and protocol checks passed.
~~~

Эта проверка не запускает Terraria. Она проверяет сборку DTO, сериализацию команд, nullable-координаты прицеливания, framing Named Pipes и сериализацию начальной модели мира.

## 3. Создать отдельную копию Terraria 1.4.6.2

Сначала закрой Terraria. Открой PowerShell из корня репозитория и выполни:

~~~powershell
$steamGame = 'C:\Program Files (x86)\Steam\steamapps\common\Terraria'
$gameCopy = Join-Path (Get-Location) 'local\Terraria1462Bot'
New-Item -ItemType Directory -Force $gameCopy | Out-Null
robocopy $steamGame $gameCopy /E /COPY:DAT /R:1 /W:1
if ($LASTEXITCODE -ge 8) { throw "Robocopy failed: $LASTEXITCODE" }
~~~

local/ исключён из Git. Не копируй сохранения или учётные данные Steam в репозиторий. Если копия уже существует и в ней есть изменения, не перезаписывай её без резервной копии.

Проверь, что в копии есть Terraria.exe и соседние игровые DLL.

## 4. Подготовить конфигурацию адаптера

Создай локальную конфигурацию:

~~~powershell
New-Item -ItemType Directory -Force .\local | Out-Null
Copy-Item .\client\ClientAdapter\adapter.example.json .\local\adapter-bot.json
notepad .\local\adapter-bot.json
~~~

Проверь logPath: укажи абсолютный Windows-путь, в который текущий пользователь может записывать логи. Например:

~~~json
"logPath": "C:\\TerrariaBot\\local\\adapter.log"
~~~

Для первого запуска оставь autoJoinEnabled равным false. Это исключает автоматическое создание персонажа и автоматическое подключение. Позже можно отдельно проверить автоподключение, включив эту опцию и указав тестовое имя персонажа.

## 5. Запустить копию клиента через Launcher

Сначала убедись, что три проекта успешно собраны.

В отдельном окне PowerShell:

~~~powershell
$gameCopy = (Resolve-Path .\local\Terraria1462Bot).Path
$config = (Resolve-Path .\local\adapter-bot.json).Path
.\client\ClientLauncher\bin\Release\net48\ClientLauncher.exe --game $gameCopy --config $config
~~~

На этом этапе проверяется именно запуск копии игры через управляемый Launcher. Launcher использует отдельный процесс ClientLauncher.exe, загружает Terraria.exe как сборку и подписывает адаптер на события Terraria.

Это ещё не подтверждённая совместимость со Steamworks. Если окно игры не появляется или клиент завершается, не повторяй запуск многократно. Сохрани:

- local/adapter-bot.json.launcher.log;
- local/adapter.log, если он создался;
- текст ошибки или скриншот окна ошибки.

Не запускай одновременно две копии с одним и тем же персонажем или одним и тем же файлом сохранения.

## 6. Проверить IPC и телеметрию

Когда запущенный клиент дошёл до меню, открой второе окно PowerShell в корне репозитория и выполни:

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj --configuration Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode observe --duration-ms 15000 --log .\local\harness-observe.log
~~~

Ожидаемое поведение:

- Harness подключается к Named Pipe;
- получает Hello с версией протокола и ID сессии;
- если персонаж ещё в меню, игровых телеметрических кадров может не быть;
- после входа в мир появляются телеметрия и, при успешном чтении внутреннего API, world_snapshot.

Проверь логи:

~~~powershell
Get-Content .\local\adapter.log -Tail 80
Get-Content .\local\harness-observe.log -Tail 80
~~~

В адаптерном логе ищи hook_tick_fired, events_subscribed, ipc_state connected=True. Для мира — world_baseline_sent и количество NPC/items/projectiles/tiles.

## 7. Проверки управления в безопасном тестовом мире

Выполняй их только после того, как бот-клиент вошёл в тестовый мир. Не тестируй движение на ценных пользовательских персонажах или в опасном месте.

### Наблюдение 15 секунд

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode observe --duration-ms 15000 --log .\local\observe.log
~~~

### Движение вправо и явный ReleaseAll

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode walk --duration-ms 2500 --log .\local\walk.log
~~~

Ожидается, что персонаж немного пройдёт вправо и остановится. В сводке смотри deltaX и controlRight.

### Автоматическое истечение команды

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode ttl --log .\local\ttl.log
~~~

Команда удержания вправо имеет TTL 300 мс и не продлевается. Персонаж должен остановиться после истечения TTL.

### Одиночный импульс выбора слота 3

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode hotbar --log .\local\hotbar.log
~~~

Проверь, что выбран слот 3. Если в нём нет предмета, тестируй на временном персонаже с заполненным слотом.

### Отключение IPC без ReleaseAll

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode hold-and-drop --log .\local\disconnect.log
~~~

Harness отправляет удержание вправо, затем закрывает канал, не отправляя ReleaseAll. Адаптер должен заметить обрыв и снять управление.

### Проверка блокирующего UI

~~~powershell
dotnet run --project .\tools\AdapterPipeHarness\AdapterPipeHarness.csproj -c Release --no-build -- --pipe TerrariaBot.Adapter.Bot --mode blocked-walk --duration-ms 10000 --log .\local\blocked.log
~~~

Во время теста открой чат или инвентарь, затем закрой. В период блокировки движение не должно исполняться. После закрытия UI новая команда может снова применяться.

## 8. Какие результаты прислать

После каждого теста не присылай только «работает/не работает». Приложи:

- соответствующий local/*.log;
- local/adapter.log;
- local/adapter-bot.json.launcher.log;
- короткое описание того, что фактически происходило в игре.

Не публикуй пароли, Steam-токены или другие секреты. Если лог содержит личные пути Windows, их можно оставить — они нужны для диагностики локального запуска, но перед публикацией репозитория их не коммить.

## 9. Что пока не считается проверенным

Успешные сборка и протокольный self-test не подтверждают:

- запуск Terraria через Launcher;
- совместимость такого запуска со Steamworks;
- подключение к TShock;
- работу ввода в реальном игровом цикле;
- корректность чтения Tilemap и всех игровых объектов на 1.4.6.2.

Эти проверки выполняются на ПК с установленной Terraria. Текущий WorldObserver отправляет стартовую область вокруг игрока и последующие обнаруженные изменения; точность и полнота этих данных должны быть подтверждены runtime-тестом.
