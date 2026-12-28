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
    private bool _attackHeld;
    public bool IsUsingItem { get; private set; }
    public byte SelectedSlot { get; private set; }
    private readonly object _inventoryLock = new();
    private readonly Dictionary<byte, (short ItemType, short Stack, byte Prefix)> _inventory = new();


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
        _send(new ItemAnimation
        {
            PlayerSlot = _playerSlot(),
            Animation = (short)Math.Clamp(useAnimationTicks, 1, 300),
            Rotation = 0f,
        });
        _send(new ItemUseSound
        {
            PlayerSlot = _playerSlot(),
        });
        _send(new SyncTilePicking
        {
            PlayerSlot = _playerSlot(),
            Position = new Point16((short)tile.X, (short)tile.Y),
            Damage = pickPower,
        });
    }

    /// <summary>Hold the same use-item input a normal player sends while holding the mouse button.</summary>
    public bool SetAttackHeld(bool held)
    {
        bool changed = _attackHeld != held;
        _attackHeld = held;
        IsUsingItem = _attackHeld || Environment.TickCount64 < _mineUntilTick;
        return changed;
    }

    public void StopUsingItem()
    {
        _attackHeld = false;
        _mineUntilTick = 0;
        IsUsingItem = false;
    }

    public void Tick(long now)
    {
        IsUsingItem = _attackHeld || now < _mineUntilTick;
    }

    public void PlaceTile(Vector2 bodyPosition, Point tile, short tileType, byte style)
    {
        long now = Environment.TickCount64;
        if (now - _lastPlaceTick < 100) return;
        Vector2 tileCenter = new(tile.X * 16 + 8, tile.Y * 16 + 8);
        if (Vector2.Distance(bodyPosition, tileCenter) > 7f * 16f) return;
        lock (_inventoryLock)
        {
            byte? slot = null;
            foreach (var pair in _inventory)
            {
                if (pair.Value.ItemType != tileType || pair.Value.Stack <= 0) continue;
                slot = pair.Key;
                break;
            }
            if (slot == null) return;

            _lastPlaceTick = now;
            _send(new TileChange
            {
                ChangeType = TileEditAction.PlaceTile,
                Position = new Point16((short)tile.X, (short)tile.Y),
                TileType = tileType,
                Style = style,
            });
            var current = _inventory[slot.Value];
            short stack = (short)Math.Max(0, current.Stack - 1);
            _inventory[slot.Value] = (current.ItemType, stack, current.Prefix);
        }
    }

    public void SelectSlot(byte slot)
    {
        SelectedSlot = (byte)Math.Clamp((int)slot, 0, 9);
    }

    public void SyncInventory(byte slot, short itemType, short stack, byte prefix)
    {
        lock (_inventoryLock)
        {
            if (stack <= 0 || itemType <= 0) _inventory.Remove(slot);
            else _inventory[slot] = (itemType, stack, prefix);
        }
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
