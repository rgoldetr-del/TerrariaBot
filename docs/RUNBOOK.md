# TerrariaBot — RUNBOOK

Бот для Terraria 1.4.6.2 (протокол 329) на TShock 6.2.2.0 / Terraria API 2.1.
Плагин — форк [FakePlayer](https://github.com/) (C#, net9.0, TShock API 2.1).
Лицензия: **GPLv3** (см. `plugin/TerrariaBot/LICENSE`).

## Происхождение зависимостей

- `plugin/TerrariaBot/lib/TrProtocol.dll` — собран из `vendor/TrProtocol-src` (исходники в `vendor`, в репозиторий не входят).
- `plugin/TerrariaBot/lib/FixShock.dll` — вспомогательная библиотека, нужна для сборки плагина.
- Обе DLL лежат в репозитории намеренно: правило `*.dll` в `.gitignore` перекрыто исключением
  `!plugin/TerrariaBot/lib/*.dll`, чтобы сборка из свежего клона была возможна.

## Пути

| Что | Путь |
|---|---|
| Корень проекта | `C:\Users\Пользователь\Desktop\дипсик\TerrariaBot` |
| Плагин | `plugin\TerrariaBot` |
| Проект сборки | `plugin\TerrariaBot\TerrariaBot.csproj` |
| Собранный плагин | `plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll` |
| Сервер (WD) | `vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0` |
| Исполняемый файл сервера | `<WD>\TShock.Server.exe` |
| Плагины сервера | `<WD>\ServerPlugins\` |
| Мир для теста | `<WD>\worlds\TerrariaBotTest.wld` |
| Конфиг плагина | `<WD>\tshock\TerrariaBot\配置文件.json` |
| Роли ботов | `<WD>\tshock\TerrariaBot\角色模板` |

## Сборка

```powershell
dotnet build plugin\TerrariaBot\TerrariaBot.csproj -c Release
```

Ожидается 0 ошибок. Два старых предупреждения (`CS8625` в `PxUtil.cs`, `CS8604` в `DummyPlayer.cs`)
не относятся к изменениям и не трогаются.

## Деплой

```powershell
$wd = "vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0"
Copy-Item "plugin\TerrariaBot\bin\Release\net9.0\TerrariaBot.dll" "$wd\ServerPlugins\TerrariaBot.dll" -Force
```

## Запуск сервера

Из папки WD:

```powershell
.\TShock.Server.exe -world worlds\TerrariaBotTest.wld -port 7777 -maxplayers 8 -forceupdate
```

Если мир был ранее закрыт аварийно, при старте в логе будет:
`TShock was improperly shut down. Please use the exit command in the future to prevent this.`

## Ручная процедура теста

1. Запустить сервер (см. выше).
2. Дождаться в логе строк `Auto-start call finished` и `[Bot 00001] StartPlaying`.
3. В консоли сервера: `f status`.
4. В консоли сервера: `f add` → дождаться `[Bot 00002] StartPlaying`.
5. В консоли сервера: `f chat 1 бот где ты?` (индекс с нуля: `1` = Bot 00002 говорит).
6. Ожидать в логе:
   - `[TerrariaBot] chat [Bot 00002] -> '...'`
   - `[TerrariaBot] action [llm] ... -> STATUS` или `[TerrariaBot] action [fallback] ... -> STATUS`
   - ответ бота в чат: `Я на (x, y), HP 100/100.`
7. Остановить сервер командой `exit` **обязательно** — иначе мир помечается как improperly shut down.

> Примечание: `TShock.Server.exe` в этом окружении не читает команды из stdin-пайпа
> (поэтому `scripts\bot-smoke.py` не годится как критерий приёмки).
> Для автоматизированной проверки можно временно включить локальный TShock REST
> (`Settings.RestApiEnabled`) и отправлять `/f ...` через `/v3/server/rawcmd?token=...&cmd=...`,
> после теста вернуть конфиг и права групп как было.

## Маркеры лога

- `[TerrariaBot] chat [<имя>] -> '<текст>'` — чат-сообщение принято мостом.
- `[TerrariaBot] action [llm] '<текст>' from <имя> -> <FN> '<arg>'` — действие получено от LLM.
- `[TerrariaBot] action [fallback] '<текст>' from <имя> -> <FN> '<arg>'` — LLM недоступна, сработал детерминированный разбор.
- `[TerrariaBot] LLM unavailable (...); using fallback` — причина перехода на fallback.
- `[TerrariaBot] chat rejected: not in whitelist` / `chat rejected: cooldown` — отказ по правилам безопасности.

## Известные косметические проблемы

- `Failed to load native lib: msvcr100.dll` / `msvcp100.dll` (Error Code 126) — отсутствуют библиотеки
  VC++ 2010; на работу сервера и плагина не влияет.
- Кракозябры в китайской справке плагина (сообщения `/f`, UsageNotes) — проблема кодировки консоли,
  на логику не влияет.
- Обязательный `exit` перед остановкой сервера — иначе мир помечается как improperly shut down.
