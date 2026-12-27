// TerrariaBot: клиентские действия с миром и предметами (P2).
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using TrProtocol;
using TrProtocol.Models;
using TrProtocol.NetPackets;

namespace TerrariaBot.Client;

internal sealed class WorldActions
{
    private readonly Func<object, bool> _send;
    private readonly Func<byte> _playerSlot;
    private long _lastMineTick;
    private long _lastPlaceTick;
    private long _mineUntilTick;
    public bool IsUsingItem { get; private set; }

    public WorldActions(Func<object, bool> send, Func<byte> playerSlot)
    {
        _send = send;
        _playerSlot = playerSlot;
    }

    public void Mine(Point tile, byte pickPower, int useAnimationTicks = 15)
    {
        long now = Environment.TickCount64;
        int intervalMs = Math.Max(1, (int)(useAnimationTicks * 1000.0 / 60.0));
        if (now - _lastMineTick < intervalMs) return;
        _lastMineTick = now;
        _mineUntilTick = now + intervalMs;
        IsUsingItem = true;
        _send(new SyncTilePicking
        {
            PlayerSlot = _playerSlot(),
            Position = new Point16((short)tile.X, (short)tile.Y),
            Damage = pickPower,
        });
    }

    public void Tick(long now)
    {
        if (IsUsingItem && now >= _mineUntilTick) IsUsingItem = false;
    }

    public void PlaceTile(Point tile, short tileType, byte style)
    {
        long now = Environment.TickCount64;
        if (now - _lastPlaceTick < 100) return;
        _lastPlaceTick = now;
        _send(new TileChange
        {
            ChangeType = TileEditAction.PlaceTile,
            Position = new Point16((short)tile.X, (short)tile.Y),
            TileType = tileType,
            Style = style,
        });
    }

    public void OpenChest(Point tile)
    {
        _send(new RequestChestOpen
        {
            Position = new Point16((short)tile.X, (short)tile.Y),
        });
        _send(new SyncPlayerChest
        {
            Chest = -1,
            Position = new Point16((short)tile.X, (short)tile.Y),
            Name = "",
        });
    }

    public void Pickup(Vector2 bodyPosition, Vector2 itemPosition, short itemSlot, short itemType, short stack, byte prefix)
    {
        Vector2 position = bodyPosition;
        float reach = 7f * 16f;
        if (Vector2.Distance(bodyPosition, itemPosition) > reach) return;
        _send(new SyncItemDespawn { ItemSlot = itemSlot });
        _send(new SyncItem
        {
            ItemSlot = itemSlot,
            Ownership = NewItemOwnership.ReserveForLocalPlayer,
            Position = position,
            Velocity = new Vector2(),
            Stack = stack,
            Prefix = prefix,
            ItemType = itemType,
        });
    }

    public void DropItem(Vector2 position, short itemType, short stack, byte prefix)
    {
        _send(new SyncItem
        {
            ItemSlot = 400,
            Ownership = NewItemOwnership.GrabDelayForLocalPlayer,
            Position = position,
            Velocity = new Vector2(),
            Stack = stack,
            Prefix = prefix,
            ItemType = itemType,
        });
    }
}
