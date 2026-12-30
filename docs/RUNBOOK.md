# TerrariaBot — RUNBOOK

TerrariaBot управляет настоящим клиентом Terraria 1.4.6.2 через TShock plugin и ClientAdapter. Плагин не эмулирует тело игрока и не отправляет собственные пакеты движения. Шаги, ускорение, прыжки, столкновения, падения, урон и отбрасывание рассчитывает Terraria.exe.

## Архитектура

~~~text
TShock plugin / NeedsDriver
       | goal/order
       v
GenuineClientManager
       | real keys over Named Pipe
       v
ClientAdapter inside Terraria.exe
       | PlayerInput.Triggers.Current
       v
Terraria game simulation
       | normal Terraria network updates
       v
TShock server
~~~

Terraria.exe — единственный исполнитель движения. ClientAdapter применяет Left/Right/Jump/UseItem внутри игрового тика и считывает x/y/vx/vy настоящего локального игрока. GenuineClientManager использует эту телеметрию для маршрута, торможения и восстановления. PathFinder — только A* по реальным тайлам Main.tile; он не двигает игрока. TShock остаётся авторитетом для мира, NPC, аккаунта и инвентаря.

Старые BotClient, TrClient, GoalDriver, PathExecutor, TileDigger и серверный Builder удалены. Fallback на самодельную физику отсутствует. UseGenuineClient и HybridMode сохраняются для совместимости старых конфигов, но принудительно устанавливаются в true.

## Сборка, проверки и установка одной командой

Перед обновлением останови настоящий игровой клиент бота. Если TShock работает, основной скрипт откроет панель управления и будет ждать, пока ты выключишь переключатель TShock. Он не завершает процесс сервера принудительно.

Из корня репозитория выполни:

~~~powershell
.\scripts\update-build-deploy.ps1
~~~

Единый сценарий:

1. Проверяет Git и обновляет `main`, затем находит DLL локальной сборки TShock.
2. Читает `GenuineClientLauncherPath` и `GenuineClientGameDirectory` из `peizhiwenjian.json`.
3. Собирает плагин против локальных `TShockAPI.dll` и `TerrariaServer.dll`.
4. Собирает и выполняет ClientAdapter, ClientLauncher, IPC и steering tests, а также статические архитектурные проверки.
5. Анализирует API/IL `OTAPI.dll` и доступной клиентской `Terraria.exe`; отчёты сохраняются в `local/tests/engine-api`.
6. Создаёт резервные копии и устанавливает `TerrariaBot.dll` и `ClientAdapter.dll`.
7. Открывает `scripts/terrariabot-control-panel.ps1` (или использует уже открытую панель). Когда скрипт попросит, включи переключатель TShock в панели. После готовности сервера он отправит `/bot mobility start`, дождётся JSON-отчёта 40 сценариев и покажет PASS/FAIL. Сервер останется запущенным под управлением панели.

Для физического прогона заранее нужен отдельный файл мира `vendor/TShock-1.4.6/TShockLauncher/bin/Release/net9.0/worlds/TerrariaBotTest.wld`. Не используй основное сохранение. В конфиге тестового сервера оставь `"AutoStart": false`. Во время прогона не должно быть подключённых игроков или активного игрового бота. Runner ищет свободную арену размером 160×73 тайла по всей карте: сначала на предпочтительной высоте около центра мира, затем сканирует горизонтальные позиции и другие высоты вверх и вниз с перекрытием областей. Участок с контейнерами, табличками, frame-important объектами, жидкостью, NPC или projectile не используется и не очищается. Перед запуском runner сохраняет все тайлы выбранного участка и восстанавливает их после прогона.

При нестандартном расположении TShock передай `-TShockRoot`; если конфиг плагина хранится вне каталога TShock, передай `-PluginConfigPath`. Например:

~~~powershell
.\scripts\update-build-deploy.ps1 -TShockRoot "D:\TShock\bin\Release\net9.0"
.\scripts\update-build-deploy.ps1 -PluginConfigPath "D:\TShock\tshock\TerrariaBot\peizhiwenjian.json"
~~~

Для пропуска только физического прогона добавь `-SkipMobilityTests`. Лимит ожидания live-тестов задаётся параметром `-MobilityTimeoutMinutes`. Для работы без Git pull добавь `-SkipGitPull`.

Не используй DLL из `obj/ref`, тестовых проектов или другой версии Terraria/TShock.

## Автоматические проверки отдельно

Чтобы запустить только сборки и unit/IPC/architecture tests без установки DLL:

~~~powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\test-client-adapter.ps1
~~~

Эти тесты не симулируют физику мира. 40 сценариев движения исполняются отдельно внутри реального TShock dedicated server через оригинальный серверный `Terraria.Player.Update(slot)`.

## Подготовка и запуск

1. Используй отдельный тестовый мир TShock (.wld/.twld), не основное сохранение.
2. Получи из GitHub Actions артефакт TerrariaBot-ClientRuntime и распакуй ClientLauncher.exe вместе с ClientAdapter.dll, например в C:\TerrariaBot\ClientRuntime.
3. Создай отдельную записываемую копию установленной Terraria 1.4.6.2. Не указывай Steam-каталог напрямую:

~~~powershell
$steamGame = 'C:\Program Files (x86)\Steam\steamapps\common\Terraria'
$gameCopy = Join-Path (Get-Location) 'local\Terraria1462Bot'
New-Item -ItemType Directory -Force $gameCopy | Out-Null
robocopy $steamGame $gameCopy /E /COPY:DAT /R:1 /W:1
if ($LASTEXITCODE -ge 8) { throw "Robocopy failed: $LASTEXITCODE" }
if (-not (Test-Path (Join-Path $gameCopy 'Content\PixelShader.xnb'))) { throw 'Game copy is incomplete.' }
~~~

В конфиге плагина peizhiwenjian.json укажи абсолютные пути:

~~~json
{
  "UseGenuineClient": true,
  "HybridMode": true,
  "GenuineClientLauncherPath": "C:\\TerrariaBot\\ClientRuntime\\ClientLauncher.exe",
  "GenuineClientGameDirectory": "C:\\Users\\Public\\TerrariaBot\\Terraria1462Bot",
  "AutoRegister": true
}
~~~

Оставь актуальные остальные поля. ServerPassword должен быть пустым: поддерживается TShock account /login, но пока не отдельный пароль игрового сервера. Если AutoRegister=false, аккаунт бота должен быть создан заранее. Пароль хранится в профиле DummyInfo; не присылай его и другие секреты.

Для запуска сервера используй `scripts/terrariabot-control-panel.ps1`: включи переключатель TShock. Панель сама запускает сервер на `TerrariaBotTest.wld`, включает локальный REST-канал для управления и штатно останавливает сервер при выключении переключателя.

Для обычной проверки настоящего игрового клиента после загрузки TShock выполни:

~~~text
/bot add
/bot list
~~~

Ожидаются ipc=connected, serverLogin=logged-in, свежая telemetry и отдельный процесс Terraria.exe из writable game copy. Пока поддерживается один настоящий клиент одновременно. Остановка:

~~~text
/bot remove <name>
~~~

Менеджер отправит ReleaseAll и закроет настоящий клиент.

## Проверка навигации

Проводить на отдельном тестовом мире:

1. Длинный ровный коридор 40–60 тайлов: бот должен удерживать одно направление, не менять его на каждом тайле.
2. Один поворот на 90 градусов: перед поворотом бот должен сбросить скорость, затем продолжить движение.
3. Один блок на полу: GOTO за ним должен вызвать короткий Jump.
4. Ступени высотой 3–5 тайлов: ожидается удержание Jump при наборе высоты, отпускание у вершины/нужного уровня и повтор только после приземления.
5. Яма или сплошная стена: при отсутствии достижимого маршрута бот должен остановиться/перепланировать, а не телепортироваться или проходить сквозь блок.
6. STOP или /bt idle-name: клиент должен отпустить все управляемые клавиши.
7. DIG/GATHER/FIGHT: проверь один блок, одну добычу и одного врага. UseItem и атака должны быть настоящими нажатиями клиента.

Команда маршрута: /bt goto-name <имя> <x> <y>, координаты задаются в тайлах. Для диагностики важны последовательные x/y/vx/vy из adapter.log, серверный лог, launcher log и /bot list.

## Границы проверки

CI подтверждает компиляцию адаптера/лаунчера, IPC, маршрутный алгоритм и отсутствие старых исходников имитации. Только локальный тест может подтвердить запуск установленной Terraria 1.4.6.2, вход на TShock, фактические движения/прыжки, сетевую синхронизацию и урон от NPC. Не используй основной мир до успешного прохождения тестов.
