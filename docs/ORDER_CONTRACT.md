# Контракт приказов Brain → BotClient

Текущая версия контракта: **1**. Общие C# DTO и версия определены в `shared/BrainContracts.cs` и подключены через linked compile item к `client/BotClient` и `plugin/TerrariaBot`. HTTP-мост привязан к loopback `127.0.0.1`; BotClient должен подключаться к тому же локальному экземпляру плагина, что и Terraria.

## Ответ `GET /order?name=<bot>`

| Поле | Тип | Значение |
|---|---|---|
| `contractVersion` | integer | Версия контракта; текущая версия — 1 |
| `seq` | integer | Монотонный номер приказа; один и тот же приказ сохраняет seq при продлении TTL |
| `kind` | string | Тип действия |
| `x`, `y` | integer | Цель в координатах тайлов |
| `arg` | string | Аргументы вида действия |
| `hasTtl` | boolean | Есть ли срок жизни |
| `ttlTicks` | integer | Оставшееся время в серверных тиках (60 тиков/с) |

Неизвестный тип приказа не считается успешным: BotClient завершает его с terminal state `failed`.

## Поддерживаемые типы

| kind | Формат arg | Исполнение | Завершение |
|---|---|---|---|
| `goto` | свободный текст/пусто | A* к `x,y` | `done` по достижении |
| `explore` | текущая стадия/контекст | A* к `x,y` | `done` по достижении |
| `mine` | `trade|pickPower|animation|hotbarSlot` | Подход и копка | цель исчезла или failure/TTL |
| `gather` | тот же формат, что `mine` | Подход и копка подходящим инструментом | цель исчезла или failure/TTL |
| `fight`, `attack` | `npcSlot,npcType,weaponSlot,weaponDamage,knockback,useAnimation,crit,defense,npcDamage,npcWidth,npcHeight` | Проверка типа NPC в слоте; weapon/defense и размеры/damage целевого NPC передаются сервером | цель исчезла, устарела или failure/TTL |
| `build` | числовой tile type | Размещение тайла из инвентаря тела | подтверждённое изменение карты |
| `chest` | пусто/контекст | Запрос открытия сундука | запрос отправлен; серверная проверка содержимого остаётся runtime-проверкой |
| `item` | `pickup` | Клиентский подбор видимого дропа | предмет обнаружен и запрос отправлен; в HybridMode планировщик использует атомарный server-side pickup |
| `rest` | `night`, `retreat`, `afk` | Удержание управления в безопасном состоянии | новый приказ или TTL; лечение в HybridMode применяется сервером напрямую |
| `say` | текст | Отложенная отправка сообщения | сообщение передано в чат |
| `idle`, `stop` | пусто | Очистка движения и текущего действия | немедленно `done` |

`craft workbench` в HybridMode не передаётся как клиентский приказ: NeedsDriver вызывает серверный CraftHandler, который размещает верстак через WorldGen и Builder. Неизвестный клиентский `craft` завершается как `failed`, а не имитирует успех.

## Телеметрия `POST /telemetry`

BotClient посылает JSON с полями:

- `contractVersion`: версия протокола (1);
- `name`: имя тела;
- `seq`: номер активного приказа;
- `state`: `moving`, `acting`, `arrived`, `done`, `failed` или `expired`;
- `action`: человекочитаемый подтип действия;
- `done`: terminal flag;
- `posTile`: текущая позиция `[x,y]`.

BrainHttp принимает телеметрию только для текущего seq данного бота. При HTTP-ошибке BotClient не обновляет локальный cache отправленного payload и повторяет POST на следующем timer tick. Терминальные состояния `failed` и `expired` также передаются с `done=true`, чтобы мозг мог выдать новый seq.

## Срок жизни

TTL измеряется в серверных тиках. При повторной выдаче той же логической цели BrainHttp сохраняет seq и обновляет deadline. Когда deadline наступил, BrainHttp считает приказ завершённым для планировщика; клиент также проверяет локальный deadline и сообщает `expired`, если успел получить приказ.

## Tile metadata

Перед началом обработки приказов BotClient получает `GET /tilemeta`. Ответ содержит `contractVersion=1` и серверные таблицы `solid`, `solidTop`, `rope` и `closedDoors` с общим полем `count`. Клиент проверяет длину каждого массива и атомарно заменяет fallback-таблицы значениями работающего Terraria/TShock API. Это важно для модифицированной сборки: таблицы тайлов не должны угадываться по ванильным ID.
