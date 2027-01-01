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

## Обновление, сборка и установка одной командой

Перед обновлением останови настоящий игровой клиент бота. Если TShock работает, основной скрипт откроет панель управления и будет ждать, пока ты выключишь переключатель TShock. Он не завершает процесс сервера принудительно.

Из корня репозитория выполни:

~~~powershell
.\scripts\update-build-deploy.ps1
~~~

Эта команда выполняет только deployment-процесс:

1. Проверяет корень Git-репозитория, переключается на `main` и выполняет `git pull --ff-only origin main`.
2. Находит локальные `TShockAPI.dll` и `TerrariaServer.dll` именно той сборки TShock, которую нужно использовать.
3. Читает `GenuineClientLauncherPath` и `GenuineClientGameDirectory` из `peizhiwenjian.json`.
4. Дожидается штатной остановки TShock, если сервер сейчас запущен.
5. Собирает `TerrariaBot.dll` против найденных DLL TShock и собирает `ClientAdapter.dll`.
6. Создаёт резервные копии старых DLL в `local/deploy-backups` и устанавливает новые файлы.

**Updater не запускает никакие тесты и не запускает сервер.** Он не вызывает `test-client-adapter.ps1`, не анализирует IL движка, не создаёт бота и не отправляет `/bot mobility start`. После успешной установки включи TShock в панели управления.

При нестандартном расположении TShock передай `-TShockRoot`; если конфиг плагина хранится вне каталога TShock, передай `-PluginConfigPath`:

~~~powershell
.\scripts\update-build-deploy.ps1 -TShockRoot "D:\TShock\bin\Release\net9.0"
.\scripts\update-build-deploy.ps1 -PluginConfigPath "D:\TShock\tshock\TerrariaBot\peizhiwenjian.json"
~~~

Для работы без Git pull добавь `-SkipGitPull`. Для пропуска резервного копирования добавь `-SkipBackup`.

## Проверки запускаются отдельно

Сборки и unit/IPC/steering/architecture tests ClientAdapter запускаются отдельной командой:

~~~powershell
.\scripts\test-client-adapter.ps1
~~~

Она не запускает Terraria и не создаёт бота.

Полный live-прогон 66 сценариев движения на оригинальном `Terraria.Player.Update(slot)` запускается отдельной командой:

~~~powershell
.\scripts\run-bot-mobility-tests.ps1
~~~

Для него нужен отдельный мир `TerrariaBotTest.wld`, конфигурация тестового сервера с `"AutoStart": false` и отсутствие подключённых игроков/активного бота. Скрипт использует панель управления для запуска тестового TShock и восстановления состояния тестовой арены.

Для визуального построения испытательных трасс без запуска движения:

~~~powershell
.\scripts\run-bot-mobility-tests.ps1 -PreviewMobilityFixtures
~~~

Параметр `-MobilityTimeoutMinutes` задаёт лимит ожидания live-прогона. Эти параметры относятся только к отдельному mobility runner и не принимаются `update-build-deploy.ps1`.

Не используй DLL из `obj/ref`, тестовых проектов или другой версии Terraria/TShock.

## Автономность и ручное управление

На вкладке **«Задачи бота»** есть ползунок **«Развитие»**:

- **0% — пауза:** бот не выбирает новые автономные задачи и прекращает текущую автоматическую задачу. Ручные команды и активная ручная трасса `/bot route ...` продолжают работать.
- **1–99%:** уже выданная задача исполняется с обычной частотой, но новые самостоятельные цели выбираются реже.
- **100%:** обычная автономная активность.

После перемещения ползунка нажми **«Применить»**. Значение сохраняется в конфигурации плагина и действует после перезапуска TShock. То же можно задать из TShock:

~~~text
/bot development 0
/bot development 50
/bot development 100
/bot development
~~~

Чтобы бот дошёл до точки старта ручной трассы, оставь 0%: ручной маршрут имеет приоритет, а по достижении старта бот не начнёт самостоятельно выбирать новые занятия. Для возврата автономности выставь нужный процент.

## Синхронизация клиента и сервера

Физику и собственную позицию рассчитывает настоящий `Terraria.exe`; серверная копия TShock остаётся авторитетной для NPC, тайлов, аккаунта и здоровья. Если серверная и клиентская позиции расходятся более чем на 128 пикселей непрерывно 350 мс, адаптер временно отпускает клавиши. Управление возобновляется после того, как расхождение остаётся не более 48 пикселей в течение 500 мс; маршрут при этом перестраивается от свежей позиции клиента. В логах появляются сообщения `server/client pose desync` и `server/client pose synchronized`.

При слабой сети временная задержка отображения NPC или урона всё ещё возможна. Фильтрация автономных целей теперь исключает NPC, созданных статуей, NPC без урона и типы из `BlockNpc`; это не отключает реальный урон от NPC, которых сервер действительно считает активными. Если здоровье уменьшается при отсутствии видимого врага, сохрани участок серверного лога с сообщением об изменении HP и соответствующие строки TShock/клиента: одних координат из drive-лога недостаточно, чтобы доказать источник попадания.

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
