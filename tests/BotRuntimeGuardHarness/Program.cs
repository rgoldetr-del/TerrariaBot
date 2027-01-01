using FakePlayer;

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

BotSpeechGuard.Reset();
Require(BotSpeechGuard.TryAccept("Bot 00001", "Привет!", 0), "First message must pass.");
Require(!BotSpeechGuard.TryAccept("Bot 00001", "  привет!  ", 10_000),
    "Same message with different case/spacing must be suppressed after 10 seconds.");
Require(!BotSpeechGuard.TryAccept("Bot 00001", "Что нового?", 1_000),
    "A different line must still respect the minimum message interval.");
Require(!BotSpeechGuard.TryAccept("Bot 00001", "Привет!", 599_999),
    "Duplicate must remain suppressed for the full duplicate window.");
Require(BotSpeechGuard.TryAccept("Bot 00001", "Я нашёл дерево.", 600_000),
    "A different message must pass after the minimum message interval.");
Require(!BotSpeechGuard.TryAccept("Bot 00001", "Привет!", 700_000),
    "Previously sent text must remain suppressed even after a different message.");
Require(BotSpeechGuard.TryAccept("Bot 00002", "Привет!", 700_001),
    "Speech suppression must be isolated per bot.");
Require(BotSpeechGuard.TryAccept(
    "Bot 00001", "Привет!", BotSpeechGuard.DuplicateSuppressionMilliseconds + 2_501),
    "Same text may be sent again after the full suppression window.");
Require(!BotSpeechGuard.TryAccept("Bot 00001", "   ", 905_001),
    "Empty messages must be rejected.");

const int playerLeft = 100;
const int playerTop = 100;
const int playerWidth = 20;
const int playerHeight = 42;
const int tileRangeX = 5;
const int tileRangeY = 3;

Require(TileReachMath.IsInTileInteractionRange(
    playerLeft, playerTop, playerWidth, playerHeight,
    targetTileX: 12, targetTileY: 11, tileRangeX, tileRangeY),
    "Tile at the bottom/right edge of the default interaction rectangle must be reachable.");
Require(!TileReachMath.IsInTileInteractionRange(
    playerLeft, playerTop, playerWidth, playerHeight,
    targetTileX: 12, targetTileY: 12, tileRangeX, tileRangeY),
    "Tile one row below the default vertical interaction rectangle must be rejected.");
Require(TileReachMath.IsInTileInteractionRange(
    playerLeft, playerTop, playerWidth, playerHeight,
    targetTileX: 12, targetTileY: 12, tileRangeX, tileRangeY, itemTileBoost: 1),
    "A real item tileBoost must extend the interaction rectangle.");
Require(!TileReachMath.IsInTileInteractionRange(
    playerLeft, playerTop, playerWidth, playerHeight,
    targetTileX: 13, targetTileY: 11, tileRangeX, tileRangeY),
    "Tile beyond the horizontal interaction rectangle must be rejected.");

TileReachMath.GetCenterRangePixels(
    playerWidth, playerHeight, tileRangeX, tileRangeY, 0,
    out float centerRangeX, out float centerRangeY);
Require(centerRangeX < 100f && centerRangeX > 90f,
    "Horizontal route tolerance must reflect five tiles plus half the hitbox.");
Require(centerRangeY < 80f && centerRangeY > 70f,
    "Vertical route tolerance must reflect three tiles, not the old 80px constant.");

Console.WriteLine("Bot runtime guards: PASS (chat dedupe + Terraria tile reach).");
