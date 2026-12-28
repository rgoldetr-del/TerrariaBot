# Клиент Terraria 1.4.6.2: находки для Client Adapter

Дата проверки: 2026-12-29.
Проверялся установленный клиент:

`C:\Program Files (x86)\Steam\steamapps\common\Terraria`

Игра не запускалась; анализ сделан по файлам и декомпиляции `ilspycmd` / `Mono.Cecil`.

## 1. Что найдено в каталоге игры

| Файл | Версия | Размер | SHA-256 | Назначение |
|---|---:|---:|---|---|
| `Terraria.exe` | 1.4.6.2 | 26 686 976 | `B328576BADF48C4247D2C841DBCE2C69F768D5E85491D21F72FC36C2D2D3BB01` | клиент, managed .NET Framework |
| `TerrariaServer.exe` | 1.4.6.2 | 26 108 928 | `B4D8CE65502314690994686845E3F204B1AAF4DC34609848C989BACF0D5E5368` | сервер, лежит рядом |
| `TerrariaBot\server\tshock-6.2.1\bin\OTAPI.dll` | **1.4.5.8** | 28 637 184 | `C7FF9B092B296C86E1EA91B9BA8426E9F4955B4FA62DB7EA7FCFAE2EE3D1D511` | старая серверная OTAPI, **не совпадает по версии с игрой** |
| `TerrariaBot\vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\OTAPI.dll` | **1.4.6.2** | 28 762 112 | `D878CE0A0808E623D8786E454326C19E44563D8990BC818ADB0E60D92C932E92` | OTAPI подходящей версии, но это серверная сборка |

В каталоге игры обнаружен обычный ванильный клиент:

- **нет** `tModLoader`, `BepInEx`, `OTAPI.dll`, `MonoMod.*`, `0Harmony.dll` и других загрузчиков/хуков;
- в ссылках сборки `Terraria.exe` только стандартные зависимости игры (`mscorlib`, XNA/FNA-обёртки, `Steamworks.NET`, `Newtonsoft.Json`, `ReLogic`, `OpenNAT` и т.п.);
- **нет** `OTAPI.HookEvents` и обёрток `mfwh_*`, которые использовались в прошлом анализе серверной OTAPI.

Вывод: прошлый разбор поведения `Player.Update`, `TriggersSet.CopyInto`, `PlayerInput.UpdateInput` применим к реальному клиенту, но **хуки и точки внедрения из серверной OTAPI в этом клиенте недоступны**. Их надо заменить на события самого клиента (`Main.OnTickForInternalCodeOnly`) или на detour/IL-патч.

## 2. Runtime и ограничения для адаптера

Параметры `Terraria.exe`:

- Assembly: `Terraria, Version=1.4.6.2, Culture=neutral, PublicKeyToken=null`;
- CLR: `.NET Framework 4.x`, `ImageRuntimeVersion = v4.0.30319`;
- PE: `Machine = 0x014C` (x86), `PE32`, `Characteristics = 0x0122`;
- метаданные модуля: `ILOnly, Required32Bit`;
- сборка **не подписана strong name** (`PublicKeyToken=null`), Authenticode-подпись отсутствует (`NotSigned`);
- код managed, без обфускации: типы, методы и тела читаются `ilspycmd`/Cecil;
- точка входа: `Terraria.WindowsLaunch.Main(string[] args)` (private static, `[STAThread]`);
- запуск: `WindowsLaunch.Main` → `Program.LaunchGame(args)` → `Program.RunGame()` → `new Main().Run()`; событие `Main.OnEngineLoad` и т.д.

Что это значит практически:

1. **Существующий `TerrariaBot/client/BotClient` (net9.0) и серверный плагин (net9.0) нельзя загрузить в процесс Terraria.** CLR игры — .NET Framework 4.x, а не .NET 9. Для клиентского адаптера нужен отдельный проект под `net472`/`net48` (и сборка `x86`, либо AnyCPU, рассчитанная на 32-битный процесс).
2. Любой native-загрузчик/инжектор тоже должен быть **x86**.
3. Так как сборка IL-only, без strong name и без подписи, технически возможен как runtime-detour (Harmony/MonoMod), так и статический IL-патч копии `Terraria.exe` через Mono.Cecil. Но оба варианта требуют проверки на реальном запуске.

## 3. Реальный цикл обновления и ввода

Номера строк ниже — из временной декомпиляции `Terraria.exe` 1.4.6.2 через `ilspycmd` (это не исходники Re-Logic и не номера строк в `CLIENT_API.md`).

### 3.1 `Main.DoUpdate`

- `Main.DoUpdate(ref GameTime gameTime)` — строка **17097**, `protected`, не `virtual`.
- Внутри:
  - около строки **17427**: `DoUpdate_HandleInput()`;
  - затем `DoUpdate_HandleChat()`, `DoUpdate_Enter_ToggleChat()`, обработка меню;
  - если `gameMenu` и `netMode != 2` — ранний `return` (**17435–17442**);
  - если `!CanUpdateGameplay` — ранний `return` (**17447–17451**);
  - `if (CanPauseGame()) { DoUpdate_WhilePaused(); gamePaused = true; return; }` — **17463–17469**;
  - `if (Main.OnTickForInternalCodeOnly != null) Main.OnTickForInternalCodeOnly();` — **17471–17474**;
  - далее погода/камера/фон и в конце:
  - `if (ShouldUpdateEntities() && WorldUpdateStepper.ShouldUpdateWorld()) DoUpdateInWorld();` — **17547–17550**;
  - `if (Main.OnTickForThirdPartySoftwareOnly != null) ...` — **17556–17559**.

Важно: `OnTickForInternalCodeOnly` вызывается **после** обработки ввода и проверки паузы, но **до** `DoUpdateInWorld()`.

### 3.2 `DoUpdate_HandleInput` и `PlayerInput.UpdateInput`

- `Main.DoUpdate_HandleInput()` — строка **18647**, `private`;
  - первым делом вызывает `PlayerInput.UpdateInput()` (строка **18649**),
  - затем zoom/UI-навигация/`Keyboard.GetState()`.

- `PlayerInput.UpdateInput()` — строка **873**, `public static`:
  - `Triggers.Reset()` — старые `Current` переносятся в `Old`, `Current` обнуляется;
  - `MouseInput()`, `KeyboardInput()`, `GamePadInput()` заполняют `Triggers.Current`;
  - `Triggers.Update()` считает `JustPressed`/`JustReleased`;
  - `UpdateMainMouse()` копирует `PlayerInput.MouseX/Y` в `Main.mouseX/Y`;
  - `Main.mouseLeft = Triggers.Current.MouseLeft; Main.mouseRight = Triggers.Current.MouseRight;`.

Следствие: **любые значения `PlayerInput.Triggers.Current`, выставленные до `UpdateInput()`, будут затёрты.** Также `JustPressed`/`JustReleased` считаются до нашего вмешательства, если вмешиваться после `UpdateInput()`.

### 3.3 Ветка паузы

- `CanPauseGame()` — строка **17584**, `private static`.
- Пауза возможна только при `netMode == 0` (одиночная игра) и только если:
  - открыт `ingameOptionsWindow`, либо
  - `InGameUI` в состоянии `ManageControlsMenu`/`AchievementsMenu`, либо
  - при `autoPause` открыт инвентарь / активен знак (`LocalPlayer.sign >= 0`) / открыт `InGameUI`.
- При паузе вызывается `DoUpdate_WhilePaused()` — строка **17601**, после чего `DoUpdate` делает `return`.
- `DoUpdate_WhilePaused()` напрямую читает:
  - `PlayerInput.Triggers.Current.Inventory` (**17609**),
  - `PlayerInput.Triggers.Current.OpenCreativePowersMenu` (**17610**),
  - и пересчитывает `Player.tileTargetX/Y` из `Main.mouseX/Y`.
- `Player.Update` и `OnTickForInternalCodeOnly` в это время **не выполняются**.

В мультиплеере (`netMode == 1`) эта ветка не срабатывает, но в одиночной игре адаптер должен либо не допускать открытого инвентаря/UI, либо считать такое состояние `blocked` и не пытаться управлять движением.

### 3.4 `DoUpdateInWorld` → `Player.Update`

- `Main.DoUpdateInWorld()` — строка **18000**, `private`;
- `Main.DoUpdateInWorld_Inner()` — строка **18018**, `private`; вызывает `UpdateWorld_Players()` на строке **18030**.
- `Main.UpdateWorld_Players()` — строка **18098**, `private`; в цикле по 255 игрокам вызывает `player[i].Update(i)`.

- `Player.Update(int i)` — строка **24545**, `public`, не `virtual`.

Ключевой блок локального ввода — строки **24959–24965**:

```csharp
if (i == Main.myPlayer && !isControlledByFilm)
{
    ResetControls();
    if (!Main.drawingPlayerChat && !Main.editSign && !Main.editChest && !Main.blockInput)
    {
        PlayerInput.Triggers.Current.CopyInto(this);
        LocalInputCache = new PlayerInputSyncCache(this);
        // ...
    }
}
```

То есть:

- `ResetControls()` (строка **29287**, `private`) обнуляет `controlUp/Down/Left/Right/Jump/UseItem/UseTile/Throw/Inv/Hook/Torch/Smart/Mount/QuickHeal/QuickMana/CreativeMenu/Dash/ArmorSetAbility` и map-флаги;
- затем `CopyInto(this)` переносит триггеры в `Player.control*`;
- если `drawingPlayerChat`, `editSign`, `editChest` или `Main.blockInput` истинны, `CopyInto` **не вызывается вообще** и все `control*` остаются сброшенными.

После `CopyInto` внутри `Player.Update` есть дополнительные перетирания:

- при `Main.mapFullscreen` управление движением/использованием обнуляется после панорамирования карты (строки ~24966+);
- при `spectating >= 0` вызывается `HandleSpectatingControls()` и обнуляются `controlUp/Left/Down/Right/Jump`;
- при `isOperatingAnotherEntity` обнуляются направления и прыжок.

Также в `Player.Update`:

- `tileTargetX/Y` считаются из `Main.mouseX/Y + Main.screenPosition` — строки **25586–25590**;
- при `gravDir == -1f` Y считается как `screenPosition.Y + screenHeight - mouseY`;
- затем `tileTargetX/Y` жёстко клампятся в `5 .. max-5` — строки **25592–25607**;
- вызов `ItemCheckWrapped(i)` — строка **28498**;
- `Player.ItemCheckWrapped(int i)` — строка **32040**, `private`; вызывает `ItemCheck()`;
- `Player.ItemCheck()` — строка **42928**, `public`; в начале, если `whoAmI == Main.myPlayer` и `PlayerInput.ShouldFastUseItem`, принудительно выставляет `controlUseItem = true` (строки **42941–42947**).

## 4. `TriggersSet.CopyInto` и условия блокировки

`TriggersSet.CopyInto(Player p)` — строка **782** в `TriggersSet.cs`.

Основное:

- `Up/Down/Left/Right/Jump` → `control*`;
- `Grapple` → `controlHook`;
- `SmartSelect` → `controlTorch` (если `!p.mouseInterface`);
- `SmartCursor` → `controlSmart`;
- `QuickMount` → `controlMount`;
- `QuickHeal/QuickMana/QuickBuff` → соответствующие действия;
- `Inventory` → `controlInv`;
- `Throw` → `controlThrow`;
- `MouseLeft` → `controlUseItem`, но **только если `!Main.blockMouse && !p.mouseInterface`**;
- `MouseRight` → `controlUseTile`, но **только если `!p.mouseInterface && !Main.blockMouse && !ShouldLockTileUsage() && !PlayerInput.InBuildingMode`**;
- если `p.delayUseItem`, то `controlUseItem` принудительно сбрасывается в `false`;
- если `PlayerInput.InBuildingMode && MouseRight`, выставляется `controlInv = true`.

Важные практические ограничения:

- `Main.blockInput` / чат / редактор таблички / сундука — `CopyInto` не выполняется;
- `Main.blockMouse`, `Player.mouseInterface`, `delayUseItem` — ЛКМ не приведёт к `controlUseItem`;
- `PlayerInput.InBuildingMode`, `ShouldLockTileUsage`, `mouseInterface`, `blockMouse` — ПКМ не приведёт к `controlUseTile`;
- `PlayerInput.ShouldFastUseItem` может принудительно включить `controlUseItem` в `ItemCheck` независимо от наших триггеров;
- синтетические нажатия, выставленные после `Triggers.Update()`, **не попадут в `JustPressed`/`JustReleased`**. Код, который читает `PlayerInput.Triggers.JustPressed` (радиальные меню, часть UI/хоткеев), их не увидит. Для управления игроком нужно использовать `Triggers.Current` и `Player.control*`/`release*`.

## 5. Штатные события как точка внедрения

В `Terraria.Main` объявлены два публичных статических события (`Action`):

- `public static event Action OnTickForThirdPartySoftwareOnly` — строка **3264**;
- `public static event Action OnTickForInternalCodeOnly` — строка **3266**.

Они уже используются игрой:

- `Terraria.Program.RunGame()` подписывает на `OnTickForThirdPartySoftwareOnly` обработчик `GNS_Socket.Update`;
- `Terraria.Social.SocialAPI.Initialize()` подписывает обработчик на `OnTickForInternalCodeOnly` (социальный/сетевой слой);
- `OnTickForThirdPartySoftwareOnly` в `Main.DoUpdate` вызывается **дважды за тик**: в начале (строка **17146**) и в конце (строка **17556**), плюс в `Main.DedServ` (строка **6016**).

Следствия:

1. **`OnTickForInternalCodeOnly` — лучший штатный тик-хук для управления**, если код адаптера уже загружен в процесс:
   - вызывается один раз за непаузный тик;
   - после `PlayerInput.UpdateInput()` и после `DoUpdate_HandleChat()`;
   - до `ShouldUpdateEntities()/DoUpdateInWorld()`, а значит до `Player.Update`;
   - можно подписаться через `Main.OnTickForInternalCodeOnly += Adapter.OnTick;` и отписаться при выгрузке.

2. **`OnTickForThirdPartySoftwareOnly` не подходит для инъекции ввода**:
   - вызов в начале тика происходит до `UpdateInput()`, и `UpdateInput()` всё затрёт;
   - вызов в конце тика происходит уже после `Player.Update`, то есть поздно для текущего тика;
   - вызывается дважды за `DoUpdate`, к тому же ещё и в `DedServ`.
   Его можно использовать только как watchdog/тик для телеметрии с защитой от двойного срабатывания, но не как основную точку ввода.

3. `OnTickForInternalCodeOnly` **не вызывается** при `CanPauseGame()` (ветка паузы), при `gameMenu`, при `!CanUpdateGameplay`, при потере фокуса (ранний `return` в начале `DoUpdate`). Для адаптера это нормально: в таких состояниях управление всё равно недоступно, надо отдавать `ReleaseAll`/статус `blocked`.

## 6. Как загрузить адаптер в реальный клиент

В каталоге игры нет готового загрузчика, поэтому одного только события `OnTickForInternalCodeOnly` недостаточно: сначала код адаптера должен оказаться внутри процесса `Terraria.exe`.

### Варианты загрузки

| Вариант | Как работает | Плюсы | Риски/минусы |
|---|---|---|---|
| **A. Управляемый x86-лаунчер / хост .NET Framework 4.x** | Свой маленький .NET Framework EXE (x86) загружает `Terraria.exe` как сборку и вызывает `WindowsLaunch.Main`/`Program.LaunchGame`; перед запуском подписывается на событие или ставит detour | Не нужно патчить файлы игры; можно отлаживать | Нужно проверить, что игра корректно стартует не как entry assembly (Steam, пути, ресурсы, `Assembly.GetEntryAssembly()`); запуск через Steam-ярлык так не сделать без замены |
| **B. Внешний x86-инжектор + CLR hosting** | Внедрение DLL в уже запущенный `Terraria.exe` и загрузка managed-адаптера в CLR 4.x | Запуск штатный, через Steam | Сложнее в реализации (x86, CLR hosting/reflection, отладка); нужен отдельный native-загрузчик |
| **C. Статический IL-патч копии `Terraria.exe`** | Mono.Cecil добавляет вызов загрузчика адаптера в `WindowsLaunch.Main`/`Program.RunGame` | Просто технически: IL-only, без strong name и Authenticode; не нужен injector | Патчится конкретная версия 1.4.6.2; Steam-обновление затрёт/сломает; нужен бэкап и запуск именно копии/патченного exe |
| **D. tModLoader / BepInEx / OTAPI-клиент** | Использовать сторонний загрузчик модов | Готовые хуки и загрузка | В этом каталоге **не установлено**; это отдельный рантайм/клиент, потребуется отдельная настройка и проверка совместимости |

Для первого прототипа наиболее простой путь — **A или C** (A чище, C проще в реализации). В любом случае адаптер должен быть `net472`/`net48` x86-совместимым, а не net9.0.

### Точки перехвата после загрузки

1. **Основной вариант (без detour):**
   ```csharp
   Main.OnTickForInternalCodeOnly += AdapterOnTick;
   ```
   В `AdapterOnTick` проверять состояние, заполнять `PlayerInput.Triggers.Current` и `Main.mouseX/Y`.

2. **Резервный вариант (если событие по какой-то причине неудобно/не срабатывает):**
   - Harmony/MonoMod prefix на `Terraria.Player.Update(int)` — метод **public**, вызывается для каждого игрока; внутри проверять `i == Main.myPlayer`, затем до оригинального `Update` выставлять `Triggers.Current` и `Main.mouseX/Y`;
   - либо prefix на `Terraria.Main.UpdateWorld_Players()` — метод **private**, вызывается один раз перед циклом игроков;
   - методы не `virtual`, поэтому нужен именно runtime detour или IL-патч, обычное наследование не поможет.

3. **Чего делать не стоит:**
   - выставлять `player.control*` в `DoUpdate_HandleInput` или раньше — `Player.Update` вызовет `ResetControls()` и `CopyInto()`;
   - выставлять триггеры в начале `OnTickForThirdPartySoftwareOnly` — их затрёт `UpdateInput()`;
   - рассчитывать на `player.control*` после `CopyInto` без отдельного патча внутри `Player.Update` — туда без IL-патча/detour не вклиниться;
   - рассчитывать на `JustPressed`: синтетические нажатия туда не попадают.

## 7. Алгоритм тика адаптера

В `OnTickForInternalCodeOnly` (или в prefix `Player.Update` до `ResetControls/CopyInto`) на главном потоке:

1. **Проверить доступность управления:**
   - `Main.gameMenu == false`, `Main.gamePaused == false`, `Main.netMode != 2`;
   - `Main.player[Main.myPlayer].active`, не `dead`, не `ghost`, не `CCed`, не `isControlledByFilm`;
   - нет блокирующих состояний: `Main.drawingPlayerChat`, `Main.editSign`, `Main.editChest`, `Main.blockInput`, `Main.playerInventory` (в одиночной игре может включиться autoPause), `Main.mapFullscreen`, `spectating >= 0`, `isOperatingAnotherEntity`;
   - иначе — очистить свои клавиши, вернуть `ReleaseAll`/`blocked` и не трогать ввод.

2. **Очистить только свои клавиши** в `PlayerInput.Triggers.Current.KeyStatus` (или все, если адаптер — единственный владелец ввода). Не заменять весь объект `Triggers.Current` — на него ссылаются другие системы.

3. **Пересчитать мировую цель в экранные координаты:**
   - `Main.mouseX = (int)(targetWorld.X - Main.screenPosition.X)`;
   - для обычной гравитации `Main.mouseY = (int)(targetWorld.Y - Main.screenPosition.Y)`;
   - при `gravDir == -1` помнить, что игра считает `tileTargetY = (screenPosition.Y + screenHeight - Main.mouseY) / 16`, то есть формула Y инвертирована;
   - `tileTargetX/Y` всё равно будут зажаты в `5..max-5` внутри `Player.Update` — цели у самого края мира через `tileTarget` недостижимы;
   - синхронизировать `Main.mouseLeft/Right` с `MouseLeft/Right`; желательно также обновить `PlayerInput.MouseX/Y`, но ключевые для `Player.Update` — `Main.mouseX/Y`.

4. **Выставить триггеры в `PlayerInput.Triggers.Current`:**
   - движение: `Left`, `Right`, `Up`, `Down`;
   - `Jump`;
   - ЛКМ (`MouseLeft`) — использование предмета: атака, добыча, установка блока (через `CopyInto` → `controlUseItem`);
   - ПКМ (`MouseRight`) — взаимодействие/альтернативное действие (через `CopyInto` → `controlUseTile`, с учётом блокеров из раздела 4);
   - слот: `Hotbar1..Hotbar10` — читаются напрямую в `Player.Update`; лучше подавать импульсом на один тик при смене слота, а не удерживать постоянно;
   - `QuickHeal`, `QuickMana`, `QuickBuff`, `Loadout1..3`, `Grapple`, `QuickMount`, `SmartCursor`, `SmartSelect` — по необходимости; для одноразовых действий (`QuickBuff`, `QuickHeal`, `QuickMana`, смена слота) делать импульс, а не постоянное удержание;
   - `Inventory` не использовать для обычного управления: в одиночной игре открытие инвентаря может включить паузу и остановить `Player.Update`.

5. **Помнить про `ItemCheck`:**
   - `controlUseItem` может быть принудительно включён при `PlayerInput.ShouldFastUseItem`;
   - `releaseUseItem`, `itemAnimation`, `reuseDelay`, `delayUseItem`, `pendingItemReuse` управляют повтором; API адаптера должен различать «удерживать» и «нажать один раз»;
   - `controlUseTile` не является основным способом установки блоков: установка/добыча идут через ЛКМ/`controlUseItem`, а ПКМ — это `controlUseTile` (взаимодействие и отдельные предметы/маунты).

6. **Обратная связь:**
   - снимать состояние игрока/мира после обновления (например, в конце тика, но не путать два вызова `OnTickForThirdPartySoftwareOnly`: в начале и в конце `DoUpdate`) либо на следующем `OnTickForInternalCodeOnly` (тогда состояние будет на один тик старее);
   - вся работа с `Main`, `Player`, `Tile`, `Item`, `Projectile` — только в главном потоке игры; сеть/мозг общается через потокобезопасную очередь кадров.

## 8. Что ещё нужно сделать перед реализацией

1. **Выбрать способ загрузки** (A/B/C/D из раздела 6) и проверить его на копии клиента 1.4.6.2.
2. **Создать отдельный проект адаптера** под `net472`/`net48`, `x86` (или AnyCPU в 32-битном процессе); не пытаться использовать `BotClient` net9.0 как in-process DLL.
3. **Проверить на живом клиенте**, что подписка на `Main.OnTickForInternalCodeOnly` срабатывает в нужный момент, а выставленные триггеры не перетираются до `Player.Update`.
4. **Доразобрать `ItemCheck`** (удержание/импульсы, `ItemCheck_StartActualUse`, `PlaceThing`, `controlUseItem` vs `controlUseTile`, `ShouldFastUseItem`) и составить точную таблицу действий.
5. **Решить вопросы архитектуры:**
   - как адаптер получает приказы от мозга и отдаёт телеметрию (отдельный контракт, не путать с серверным плагином и `BotClient`);
   - арбитраж с реальным человеком за клавиатурой/мышью (кто имеет приоритет, как делать `ReleaseAll`);
   - не допускать одновременного управления одним персонажем через адаптер, плагин и `BotClient`.
6. **Дополнить документацию:** текущий `TerrariaBot/docs/CLIENT_API.md` собран не из этого клиента 1.4.6.2 (и в нём нет `Entity`/`Tile`/`PlayerInput`/`TriggersSet`); для адаптера полезнее отдельный документ по реальному клиенту 1.4.6.2 и, при необходимости, обновлённый дамп типов.

## 9. Воспроизводимость анализа

Использованные команды (без запуска игры):

```powershell
$env:DOTNET_ROLL_FORWARD='Major'
$exe = 'C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe'
ilspycmd -t Terraria.Main $exe > Main.cs
ilspycmd -t Terraria.Player $exe > Player.cs
ilspycmd -t Terraria.GameInput.PlayerInput $exe > PlayerInput.cs
ilspycmd -t Terraria.GameInput.TriggersSet $exe > TriggersSet.cs
ilspycmd -t Terraria.GameInput.TriggersPack $exe > TriggersPack.cs
ilspycmd -t Terraria.Tile $exe > Tile.cs
ilspycmd -t Terraria.Entity $exe > Entity.cs
ilspycmd -t Terraria.Program $exe > Program.cs
ilspycmd -t Terraria.WindowsLaunch $exe > WindowsLaunch.cs
```

Декомпиляция сохранена во временный каталог:
`C:\Users\Пользователь\AppData\Local\Temp\opencode\client1462`
(и `...\otapi1462` для сверки с `vendor` OTAPI 1.4.6.2).
