# TerrariaBot

Игровой бот для Terraria 1.4.6.2 (TShock 6.2.2 / Terraria API 2.1), оформленный как
TShock-плагин. Проект является форком **FakePlayer** и распространяется под лицензией
**GPLv3** (см. `LICENSE` и `plugin/TerrariaBot/LICENSE`).

## Архитектура

Основной режим: гибридный. Плагин принимает решения и хранит память,
а отдельный `BotClient` является реальным клиентом, выполняющим физику и пакетные
действия. По умолчанию `"HybridMode": true`; серверный игровой цикл не управляет
движением и боем тел. HTTP-мост направляет приказы через `/order`.
Откат до гибридного режима выполняется через git revert соответствующего релизного коммита.

Бот — это **детерминированный исполнитель**, а локальная LLM (Qwen 3B через llama.cpp)
выступает только **диспетчером** чата и выбора целей. LLM не обязательна для поведения
бота: при выключенной LLM бот продолжает работать за счёт детерминированного слоя.
Обычный графический `Terraria.exe` для работы бота не нужен: он подключается к серверу
через отдельный `BotClient.dll`.

```
чат игрока / события мира
        │
        ▼
  LLM-диспетчер (опционально) ──► BotAction / план (fn + arg)
        │
        ▼
  PlanExecutor / GoalDriver / NeedsDriver
        │
        ├── PathFinder + PathExecutor  (поиск пути и движение)
        ├── TileDigger / Builder       (копка и стройка)
        ├── CombatActions / WorldActions (команды телу)
        └── CraftHandler / ChestHandler / ItemHandler
        │
        ▼
  TrClient (пакеты протокола) ◄──► TShock-сервер
```

- **Детерминированный слой**: цели `GATHER`, `FIGHT`, `EXPLORE`, `GOTO`, `BUILD`,
  `DIG`, крафт и лечение выполняются кодом по состоянию мира.
- **LLM-слой**: разбирает сообщения чата и предлагает следующую цель; при ошибке или
  недоступности модели срабатывает детерминированный fallback.
- **Память и стадии**: `BotMemory` хранит дневник, доверие и запомненные места,
  `StageManager` отслеживает стадию прогресса (дерево → медь → железо → хардмод).

## Быстрый старт

Требования: .NET 9 SDK, Windows PowerShell, подготовленный каталог TShock 1.4.6
(см. `docs/RUNBOOK.md`).

Сборка плагина против локальных DLL TShock (каталог сервера не хранится в Git):

```powershell
.\scripts\build-plugin.ps1 -TShockRoot "D:\путь\к\TShock\bin\Release\net9.0"
```

При необходимости можно передать точные пути через параметры `-TShockApiDll` и
`-TerrariaServerDll`. Подробности — в [docs/RUNBOOK.md](docs/RUNBOOK.md).

Деплой — копирование `plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll` в
`ServerPlugins\` сервера TShock. Подробные пути, запуск сервера, локальная LLM,
команды `bt` и smoke-тесты описаны в [docs/RUNBOOK.md](docs/RUNBOOK.md).

## Структура

| Путь | Назначение |
|---|---|
| `plugin/TerrariaBot/` | исходники плагина (C#, net9.0) |
| `plugin/TerrariaBot/lib/` | обязательные DLL для сборки (TrProtocol, FixShock) |
| `scripts/` | вспомогательные и smoke-скрипты (`llm-smoke.py`, `bot-smoke.py`, `wiki-smoke.py`) |
| `docs/` | `RUNBOOK.md` и отчёты |

## Лицензия

GPLv3. Исходная идея и код-основа — FakePlayer; изменения распространяются на тех же
условиях. Полный текст лицензии — в файле `LICENSE`.
