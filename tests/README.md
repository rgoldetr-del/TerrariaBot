# TerrariaBot — headless test lab

Эта папка — отдельная тестовая система. Она не запускает Steam, Terraria.exe, TShock или графическое окно.

## Текущий этап: исследование настоящего игрового API

Сейчас в папке находится `EngineApiProbe`. Он открывает локальные игровые сборки как .NET metadata через Mono.Cecil. Код игры не исполняется и не изменяется.

Проверяются типы и методы:

- `Terraria.Player` — состояние игрока, движение, прыжок, экипировка и использование предметов;
- `Terraria.Collision` — штатные проверки коллизий;
- `Terraria.Main` и `Terraria.WorldGen` — глобальное состояние и мир;
- `Terraria.NPC` и `Terraria.Projectile` — AI NPC и снаряды;
- `Terraria.Item`, `ItemID`, `NPCID`;
- `PlayerInput` и `Triggers`, если они присутствуют в сборке.

В JSON-отчёте для найденных типов сохраняются поля, сигнатуры методов и ссылки на методы/поля, вызываемые из ключевых update/AI/collision-методов. Это нужно, чтобы определить точные entry points и зависимости конкретной версии игры, не предполагать API по памяти.

### Запуск

Из корня репозитория в PowerShell:

~~~powershell
.\tests\run-engine-api-probe.ps1
~~~

Скрипт автоматически ищет стандартный Steam-клиент и серверную сборку в `vendor/TShock-1.4.6`. Можно передать пути явно:

~~~powershell
.\tests\run-engine-api-probe.ps1 `
  -ClientAssemblyPath 'C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe' `
  -ServerAssemblyPath '.\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\TerrariaServer.dll'
~~~

Отчёты появятся в `local/tests/engine-api` (эта папка не коммитится). Анализатор автоматически добавляет каталог каждой сборки, его родительский каталог и соседние каталоги в поиск зависимостей (например, `ReLogic.dll`). Дополнительные каталоги можно указать через повторяющийся параметр `--search-dir`, если нестандартная сборка хранит DLL отдельно. Никакие процессы игры/сервера не создаются и игровые файлы не меняются.

Например, для ручного запуска анализатора с дополнительной папкой библиотек:

~~~powershell
dotnet run --project .\tests\EngineApiProbe\EngineApiProbe.csproj -c Release -- --client 'C:\\Games\\Terraria\\Terraria.exe' --search-dir 'C:\\Games\\Terraria\\Libraries'
~~~

PowerShell-скрипт оставлен в ASCII-кодировке текста, чтобы Windows PowerShell 5.1 не отображал сообщения как mojibake из-за UTF-8 без BOM.

В CI проверяется сборка инструмента и его автономный self-test. Self-test проверяет фильтры и сериализацию отчёта; он **не** утверждает, что физика Terraria уже исполняется без клиента.

## Что подтверждено о цикле игрока и сетевом вводе

Для Terraria 1.4.6.2 проверены IL клиентской Terraria.exe и серверной OTAPI.dll.

### Игровой tick

- В клиентской сборке Main.UpdateWorld_Players() перебирает Main.player[0..254], проверяет active и вызывает Player.Update(i).
- В серверной OTAPI-сборке тот же цикл сохранён в Main.mfwh_UpdateWorld_Players(). Внешний UpdateWorld_Players() проходит через HookEvents и при ContinueExecution == true вызывает исходный метод.
- Внутри Player.Update(i) обеих сборок присутствуют вызовы HorizontalMovement, JumpMovement, DryCollision, WetCollision, TileCollision, SlopeDownMovement, SlopingCollision и UpdateTouchingTiles.
- В серверном цикле проверка Main.netMode == 2 находится после прохода по активным игрокам: она отключает последующие локальные операции с секциями/камерой и обработку creative-god-mode локального игрока, но не оборачивает сам вызов Player.Update(i).

Это доказывает, что сервер исполняет оригинальный игровой tick игрока и вызывает базовые методы движения/коллизий для активных слотов. Но это **не означает**, что сервер независимо вычисляет все координаты перемещения.

### Входящий пакет PlayerControls

В MessageBuffer.GetData диспетчеризация пакетов использует messageType - 1 как индекс switch-таблицы. Поэтому MessageID.PlayerControls = 13 обрабатывается в slot 12.

В обработчике подтверждено следующее:

1. При Main.netMode == 2 индекс игрока берётся из MessageBuffer.whoAmI, то есть из серверного контекста соединения.
2. Четыре байта декодируются в BitsByte и записываются в реальные поля Player: controlUp, controlDown, controlLeft, controlRight, controlJump, controlUseItem, controlDash, а также дополнительные состояния.
3. Затем обработчик всегда читает Vector2 позиции клиента в локальную переменную V_99.
4. Скорость читается в V_100, если установлен bit 2 второго управляющего байта. Изначально V_100 равен нулевому вектору.
5. Если Player.unacknowledgedTeleports > 0, входящие позиция и скорость заменяются текущими серверными значениями игрока.
6. После клиентской-only ветки сглаживания netMode == 1 код без дополнительной проверки расстояния/скорости в этом обработчике записывает V_99 в Entity.position и V_100 в Entity.velocity.
7. В серверной ветке после этого вызывается NetMessage.TrySendData с типом сообщения 13, адресатом -1 и исключаемым отправителем whoAmI.

Следовательно, обычная синхронизация движения в Terraria 1.4.6.2 гибридная: клиент отправляет управляющие флаги и собственную трансформацию, а сервер записывает полученные position/velocity в серверный объект игрока. Отдельно подтверждено, что сервер исполняет оригинальный Player.Update и методы движения/коллизий. По этим двум IL-фрагментам пока нельзя установить точный порядок обработки каждого входящего пакета относительно серверного tick и степень последующей коррекции координат. Поэтому называть это полностью серверной физикой с независимым расчётом позиции нельзя. В то же время один обработчик GetData не доказывает отсутствие других проверок/коррекций в остальном серверном коде.

### Исходящий пакет PlayerControls на клиенте

В клиентской Terraria.exe дополнительно проверен `NetMessage.SendData`. В ветке сериализации `MessageID.PlayerControls` подтверждено:

1. Управляющие состояния игрока упаковываются в несколько `BitsByte` и записываются в `BinaryWriter`.
2. Текущая позиция `Entity.position` сериализуется через `Terraria.Utils.WriteVector2`.
3. Перед сериализацией скорости формируется бит наличия velocity на основании сравнения `Entity.velocity` с `Vector2.Zero`.
4. Если этот бит установлен, `Entity.velocity` также сериализуется через `WriteVector2`.

Это подтверждает симметричность изученных сторон протокола: клиентский `PlayerControls` несёт управляющие флаги и позицию, а скорость передаётся условно; серверный обработчик читает эти поля и переносит их в серверный объект игрока (с оговоркой об обработке `unacknowledgedTeleports`).

`PlayerInput.UpdateInput` отдельно сбрасывает `PlayerInput.Triggers` через `TriggersPack.Reset()`. Поэтому команды адаптера должны выставляться в правильном окне игрового цикла и сохраняться до того момента, когда штатный input sampling их обработает. Сам факт вызова `UpdateInput` не доказывает, что прямое изменение словаря `KeyStatus` в произвольный момент переживёт следующий reset.

Важно: IL показывает структуру сериализации, но сам по себе не устанавливает точную частоту отправки, транспортный flush или точный порядок относительно каждого вызова `Player.Update`. Эти вопросы требуют отдельной трассировки вызовов и/или runtime-наблюдения.

### Внутренний input pipeline клиента

В клиентской сборке reverse call-site для `PlayerInput.UpdateInput()` показывает единственного прямого вызывающего: `Main.DoUpdate_HandleInput()`. В OTAPI-сборке соответствующий вызывающий метод называется `Main.mfwh_DoUpdate_HandleInput()`.

В начале `PlayerInput.UpdateInput()` выполняется:

- `SettingsForUI.UpdateCounters()`;
- получение `PlayerInput.Triggers`;
- `TriggersPack.Reset()`.

Сам по себе reset не стирает команды адаптера в том же кадре: `OnTickForInternalCodeOnly` вызывается после `DoUpdate_HandleInput` и полного `PlayerInput.UpdateInput()`. При этом окончательное применение триггеров к полям игрока происходит позже, внутри `Player.Update()`; этот мост подтверждён отдельной IL-трассировкой ниже.

Для следующего диагностического прохода probe дополнительно сохраняет записи в `Player.control*`, обращения к `TriggersSet.KeyStatus`, тела методов-мостов и вызывающие методы `TriggersSet.CopyInto`. Отдельно исследуются блокировки `CopyInto`: значение `InputMode` и `PlayerInput.CursorIsBusy`.

После нового запуска анализ можно сохранить без вывода в терминал:

~~~powershell
$root = '.\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0'

.\tests\run-engine-api-probe.ps1 `
    -ClientAssemblyPath 'C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe' `
    -ServerAssemblyPath (Join-Path $root 'bin\OTAPI.dll') `
    -AdditionalSearchDirectories @((Join-Path $root 'bin'), $root) `
    *> .\local\tests\engine-api\probe-run.txt

.\tests\inspect-engine-api.ps1 *> .\local\tests\engine-api\inspection.txt
.\tests\extract-client-input-lifecycle.ps1
~~~

Последняя команда создаёт компактный `client-input-lifecycle.txt` с полными секциями клиентского/серверного input pipeline, инициализации, игрового tick и движения. Полный `inspection.txt` остаётся локальным диагностическим файлом.

### Точный порядок input callback в клиентском tick

Новый отчёт `diagnostics/engine-api/client-input-lifecycle.txt` подтверждает порядок в клиентской `Main.DoUpdate`:

1. `Main.DoUpdate_HandleInput()` вызывается около IL `0x08b7`.
2. Внутри него первым вызывается `PlayerInput.UpdateInput()`.
3. `UpdateInput()` вызывает `TriggersPack.Reset()`, затем `MouseInput()`, `KeyboardInput()`, `GamePadInput()`, `TriggersPack.Update()`, `PostInput()`; после этого обновляет координаты мыши и `Main.mouseLeft/right`.
4. Позже, около IL `0x09a1`, вызывается `Main.OnTickForInternalCodeOnly`.
5. Ещё позже, около IL `0x0b9a`, вызывается `Main.DoUpdateInWorld()`.
6. После симуляции мира, около IL `0x0bc2`, вызывается `Main.OnTickForThirdPartySoftwareOnly`.

Значит, `OnTickForInternalCodeOnly` не попадает под последующий `TriggersPack.Reset()` в этом же tick: reset и штатный input sampling уже завершились. Предыдущая гипотеза о том, что адаптерные клавиши стираются этим reset после callback, опровергнута для обычного пути `Main.DoUpdate`.

Трассировка подтвердила штатный мост: в локальном `Player.Update()` после `ResetControls()` вызывается `PlayerInput.Triggers.Current.CopyInto(player)` (клиентский IL около `0x0bde`). Внутри `TriggersSet.CopyInto` триггеры `Up`, `Down`, `Left`, `Right`, `Jump` напрямую записываются в соответствующие `Player.control*`; например, `get_Left()` читает `KeyStatus["Left"]`. Это тот же словарь, который меняет `GameRefs.SetTrigger`.

Условия применения ещё важны: локальный `Player.Update` пропускает весь вызов `CopyInto`, если открыт чат/редактирование таблички/сундука или активен `Main.blockInput`. Внутри `CopyInto` ранняя группа управляющих клавиш пропускается, если `PlayerInput.get_CurrentInputMode() == 4` или `PlayerInput.get_CursorIsBusy()` возвращает true.

По IL `CursorIsBusy()` имеет точное условие: `ItemSlot.CircularRadialOpacity > 0 || ItemSlot.QuicksRadialOpacity > 0`. То есть движение блокируется при открытом радиальном меню предметов или радиальном quickbar. Значение `InputMode == 4` устанавливается из `GamePadInput()` при UI-состояниях (главное меню, доступная gamepad UI-навигация, диалог NPC/табличка или блокирующая fancy UI); в режиме строительства оно возвращается к `3`. Без определения enum-символа значение 4 оставляем в логах числом, не приписывая ему неподтверждённое имя.

`Player.Update` может вообще не дойти до локального сброса/копирования controls, когда персонаж управляется кинематографией (`isControlledByFilm`). Чат, редактирование таблички/сундука и `Main.blockInput` блокируют вызов `CopyInto` на уровне `Player.Update`. `mouseInterface` и `Main.blockMouse` влияют на мышиные действия внутри `CopyInto`, но не являются блокировкой основных клавиш движения.

Вывод по архитектуре: текущий `OnTickForInternalCodeOnly` — правильное временное окно. Переносить запись команд в более ранний hook или напрямую менять `Player.control*` не нужно. Блокировки штатного `CopyInto` теперь наблюдаются в runtime-телеметрии и не обходятся адаптером.

Для runtime-проверки уже существует пост-update телеметрия: `GameRefs.ReadSnapshot()` считывает `Player.controlLeft/right/jump/useItem/useTile` после `DoUpdateInWorld`, а `TelemetryDto` передаёт эти значения плагину. `GenuineClientManager` разбирает `controlLeft/right/jump` и включает их в строку диагностики навигации (`control=(L:...,R:...,J:...)`). Теперь туда же передаются значения `isControlledByFilm`, `Main.blockInput`, чата, редактирования знака/сундука, `PlayerInput._inputMode` и `CursorIsBusy`. В логах `inputBlockers` отделены от `mouseBlockers`, поскольку `mouseInterface` и `Main.blockMouse` относятся к мышиным действиям, а не к ходьбе. На интегрированном прогоне теперь сверяем три независимых уровня: `appliedKeys` (что адаптер намеревался выставить), `trigger=(L,R,J)` (что реально осталось в `Triggers.Current.KeyStatus`) и `control=(L,R,J)` (что локальный Player.Update выставил в поля игрока). Вместе с `inputBlockers`, `inputMode` и `cursorBusy` это позволяет локализовать потерю команды: до trigger dictionary, на штатном gate CopyInto или уже после передачи controls в игровую симуляцию.

### Следствие для TerrariaBot

Текущая схема ClientAdapter соответствует настоящему игровому протоколу и должна сохраняться:

- адаптер меняет PlayerInput.Triggers.Current.KeyStatus и кнопки мыши внутри настоящего Terraria.exe;
- игровой клиент сам выполняет PlayerInput, Player.Update, физику и коллизии;
- позиция и скорость для навигации читаются из локального клиентского игрока после игрового update;
- плагин не должен вручную менять Player.position/velocity и не должен самостоятельно формировать пакет PlayerControls;
- серверная копия игрока годится для серверной логики и наблюдения за миром, но может быть запаздывающим/синхронизируемым представлением клиентского состояния.

Никаких ограничений скорости или античита за пределами изученного обработчика здесь не утверждается: их нужно искать отдельно, если это понадобится для объяснения серверных коррекций.

### Headless engine tests

Серверная сборка остаётся кандидатом для headless-тестов оригинального server-world кода: Player.Update, Collision, NPC, projectile и tile API доступны внутри OTAPI. Но серверный тест не заменяет vanilla-client test движения: пакетный путь показывает, что сервер получает присланные клиентом position/velocity.

Для тестов именно клиентской физики всё ещё нужно экспериментально определить минимальную инициализацию клиентских Main, игрока, карты тайлов, RNG, контента и графических зависимостей. Никакой самодельный расчёт физики не должен выдаваться за engine test.

## Целевая архитектура

Движемся к трём изолированным слоям:

1. **Planner tests** — тесты `SurfaceNavigator` и `GenuineClientSteering`: выбор перехода, геометрическая достижимость, торможение, восстановление маршрута. Это тесты кода TerrariaBot, не движка.
2. **Vanilla engine tests** — запуск настоящего клиентского update/collision-кода Terraria в headless-контексте без окна и внешнего процесса. Персонаж, тайлы, экипировка, NPC и снаряды должны быть объектами из оригинальной сборки. Результат будет считаться достоверным только после подтверждения, что вызывается реальный игровой tick и реальные методы столкновений.
3. **Server-world tests** — отдельные сценарии для штатного серверного мира, AI NPC/боссов, снарядов, предметов и авторитетной проверки урона/смерти. Эти тесты дополняют, но не подменяют клиентскую физику игрока.

После анализа клиентской сборки следующий шаг — выбрать правильную точку входа для player update, выяснить минимальный набор статических зависимостей `Main`/контента/графики и проверить, можно ли инициализировать их в текущем процессе с отключённым рендерингом. Если нужные методы нельзя отделить от графического цикла, это будет установлено экспериментально до написания симулятора.

## План расширения

- Mobility: ходьба, разгон/торможение, прыжок, падение, платформы, верёвки, крюк, крылья.
- Combat: оружие ближнего боя, луки, магия, призыв, снаряды, кулдауны, урон и отбрасывание.
- Enemies: слизни и другие обычные NPC, летающие/дальнобойные враги, группы.
- Bosses: отдельные encounter-сценарии с фазами, атаками, ареной, экипировкой и проверкой результата.
- Equipment: перебор аксессуаров и наборов, сравнение mobility/combat характеристик.

Сценарии должны быть детерминированы: фиксированные версии игры, seed, персонаж, сложность, инвентарь, начальные координаты и RNG seed там, где это возможно. Для случайных прогонов сохранять seed каждого случая, чтобы любой FAIL можно было воспроизвести.

## Правило достоверности

Каждый тест обязан указывать источник исполняемой логики: `vanilla-client`, `vanilla-server` или `terrariabot-planner`. Тест не может иметь статус `PASS` для vanilla-физики, если он проверил только собственные формулы TerrariaBot.
