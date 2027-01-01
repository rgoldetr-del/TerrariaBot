# TerrariaBot

Бот для Terraria 1.4.6.2 / TShock. Плагин принимает решения, планирует действия и управляет **настоящим графическим клиентом Terraria.exe**. Движение и игровая физика выполняются только самой Terraria.

## Архитектура

~~~text
Чат / события мира
       |
       v
TShock plugin + NeedsDriver
       |  цель / приказ
       v
GenuineClientManager
       |  реальные клавиши через Named Pipe
       v
ClientAdapter внутри процесса Terraria.exe
       |
       v
Terraria PlayerInput -> физика / коллизии / прыжки / урон / отбрасывание
       |
       v
TShock server (авторитетный мир, NPC, инвентарь, авторизация)
~~~

- **Terraria.exe** — единственный исполнитель движения. Плагин не задаёт игроку position/velocity, не рассчитывает физику и не посылает самописные PlayerControls.
- **ClientAdapter** получает клавиши Left, Right, Jump, UseItem и применяет их в игровом тике. Телеметрия x/y/vx/vy читается из реального локального игрока.
- **GenuineClientManager** преобразует приказ бота в ввод клавиш. При планировании использует настоящую телеметрию клиента, а не запаздывающую серверную копию позиции.
- **PathFinder** — только A* по тайлам карты. Он не перемещает игрока и не подменяет физику.
- **TShock** остаётся авторитетом для NPC, тайлов, аккаунтов, инвентаря и серверного состояния.

Старые исполняющие реализации BotClient, TrClient, GoalDriver, PathExecutor, TileDigger и серверный Builder удалены. Fallback на самодельное тело или сетевую имитацию движения отсутствует. В конфигурации UseGenuineClient и HybridMode автоматически мигрируют в true.

## Сборка и установка локально

Нужен .NET 9 SDK, Git и подготовленная сборка TShock 1.4.6.2. Перед установкой штатно останови TShock. Из корня репозитория запусти одну команду:

~~~powershell
.\scripts\update-build-deploy.ps1
~~~

Скрипт переключится на `main` (если рабочие отслеживаемые файлы не изменены), выполнит `git pull --ff-only origin main`, найдёт локальные DLL TShock, прочитает `GenuineClientLauncherPath` из `peizhiwenjian.json`, соберёт плагин и ClientAdapter, сохранит резервные копии старых DLL в `local/deploy-backups` и установит обе DLL. Путь к runtime вручную вводить не нужно.

**Важно:** эта команда только обновляет исходники, собирает и устанавливает DLL. Она не запускает тесты, не создаёт бота, не отправляет `/bot mobility start` и не запускает TShock. Если сервер работает, скрипт попросит штатно выключить его через панель перед заменой DLL. После установки сервер можно снова включить в панели.

Для нестандартных каталогов доступны параметры:

~~~powershell
.\scripts\update-build-deploy.ps1 -TShockRoot "D:\TShock\bin\Release\net9.0"
.\scripts\update-build-deploy.ps1 -PluginConfigPath "D:\TShock\tshock\TerrariaBot\peizhiwenjian.json"
~~~

Подробности и ручная сборка — в docs/RUNBOOK.md и docs/CLIENT_ADAPTER_TESTING.md.

Runtime клиента скачивается как артефакт TerrariaBot-ClientRuntime из GitHub Actions. Артефакт содержит ClientLauncher.exe и ClientAdapter.dll, но не содержит Terraria.exe и игровых ресурсов. Нужна отдельная записываемая копия установленной Terraria 1.4.6.2.

## Автономность

На вкладке «Задачи бота» ползунок «Развитие» регулирует самостоятельную активность: 0% останавливает автономные задачи, не блокируя ручные команды и активную ручную трассу; 1–99% замедляет выбор новых целей; 100% включает обычный режим. Настройка сохраняется в конфигурации TShock. Аналогичная команда: `/bot development 0-100`.

## Команды

/bot add запускает настоящего клиента. Для тестирования навигации доступны приказы GOTO, EXPLORE, FIGHT, GATHER, DIG, JUMP, STOP. Пока одновременно поддерживается один настоящий клиент.

## Репозиторий

- plugin/TerrariaBot/ — TShock-плагин.
- client/ClientAdapter/ — ввод/телеметрия внутри настоящего клиента Terraria.
- client/ClientLauncher/ — запуск настоящего Terraria.exe с адаптером.
- shared/ — IPC и контракты.
- tools/ — автономные protocol/navigation harness.
- scripts/ — сборка и локальные проверки.
- docs/ — runbook и инструкция тестирования.

Лицензия: GPLv3 (см. LICENSE).
