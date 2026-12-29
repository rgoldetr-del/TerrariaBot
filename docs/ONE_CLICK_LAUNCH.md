# Панель управления TerrariaBot

Ярлык Windows открывает графическую панель. Она управляет процессами и не изменяет Steam-установку Terraria.

## Один раз установить ярлык

Из PowerShell в корне проекта:

    git switch main
    git pull origin main
    Set-ExecutionPolicy -Scope Process Bypass
    .\scripts\install-terrariabot-shortcut.ps1

На рабочем столе появится ярлык **TerrariaBot - Control Panel**. Старый ярлык **TerrariaBot - Launch** можно удалить вручную.

## Переключатели

- **TShock** — запускает локальный сервер на `127.0.0.1:7777` с миром `TerrariaBotTest.wld`. Логи сервера отображаются внизу окна; команды панели отправляются непосредственно в консольный ввод TShock.
- **Игровой бот** — после первого игрового тика и полной загрузки плагина отправляет штатную команду `bot add`. Плагин создаёт fake-player и автоматически запускает для него `BotClient`. Выключение отправляет `bot remove <имя>`.
- **Локальная LLM** — запускает `llama-server.exe` с Qwen 2.5 3B на порту 8080. При свободной VRAM от 2500 MiB используется CUDA offload; иначе включается CPU-режим. Готовность проверяется запросом `/health`. При выключенной LLM плагин использует свой детерминированный fallback.
- **Окно клиента Terraria** — запускает отдельную копию клиента из `local\Terraria1462Bot`. По умолчанию окно 1280×720, размер можно изменить в панели. Перед запуском временно меняются только параметры окна в `%USERPROFILE%\Documents\My Games\Terraria\config.json`; исходный файл восстанавливается после завершения клиента. Steam-копия игры не модифицируется.

Если панель была закрыта или перезапущена, она пытается подхватить TShock по точному пути exe и параметрам этого проекта, а LLM — по exe и пути модели. Подхваченный TShock можно остановить переключателем; поскольку старый канал консоли уже недоступен, перед принудительной остановкой появится предупреждение о риске потери последних несохранённых изменений мира. Неизвестные процессы панель не завершает.

## Команда боту

Поле «Тестовая команда боту через чат» отправляет `bt ask <текст>` через консоль TShock от имени первого подключённого обычного игрока. Игрок должен быть в мире; так команда проходит через тот же whitelist, cooldown и чат/LLM bridge, что и обычная реплика, при этом бот не произносит собственную команду вслух. Примеры:

    бот добудь дерево
    бот копай вниз
    бот прыгни

Для полного runtime теста естественного чата дополнительно подключи обычного клиента к тому же серверу и отправляй команды от реального игрока.

## Остановка и логи

Переключатели можно выключать отдельно или нажать **Остановить всё**. При закрытии панели она предлагает удалить бота, закрыть клиент и LLM, а TShock завершить командой `exit`. Если сервер не завершился штатно, панель останется открытой, чтобы не прерывать сохранение мира.

Логи сохраняются во временной папке Windows. Журнал панели записывает отдельный ID сессии и события закрытия окна:

- `%TEMP%\TerrariaBot-control-panel.log`
- `%TEMP%\TerrariaBot-control-server.log`
- `%TEMP%\TerrariaBot-control-llm.log`
- `local\adapter-bot.json.launcher.log` (legacy ClientLauncher / ClientAdapter)

## Подготовка файлов

До запуска должны быть собраны и развёрнуты серверный плагин и BotClient:

    dotnet build client\BotClient\BotClient.csproj -c Release
    .\scripts\build-plugin.ps1 -TShockRoot "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
    .\scripts\test-client-adapter.ps1

Плагин должен лежать в `vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\ServerPlugins\TerrariaBot.dll`, BotClient — в `client\BotClient\bin\Release\net9.0\BotClient.dll`. Для окна клиента также нужны `local\Terraria1462Bot\Terraria.exe`, `local\adapter-bot.json` и собранный `client\ClientLauncher\bin\Release\net48\ClientLauncher.exe`.

Каталоги `vendor/` и `local/` локальные, в Git не входят.