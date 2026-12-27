// TerrariaBot: клиентские пакеты боя (P3).
// Лицензия: GNU GPLv3, см. LICENSE в корне репозитория.

using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using TrProtocol;
using TrProtocol.Models;
using TrProtocol.NetPackets;

namespace TerrariaBot.Client;

internal sealed class CombatActions
{
    private readonly Func<object, bool> _send;
    private readonly Func<byte> _playerSlot;
    private long _lastStrikeTick;

    public CombatActions(Func<object, bool> send, Func<byte> playerSlot)
    {
        _send = send;
        _playerSlot = playerSlot;
    }

    public void Strike(int npcSlot, short damage, float knockback, bool critical)
    {
        long now = Environment.TickCount64;
        if (now - _lastStrikeTick < 100) return;
        _lastStrikeTick = now;
        _send(new StrikeNPC
        {
            NPCSlot = (byte)Math.Clamp(npcSlot, 0, 255),
            NPCGeneration = 0,
            Damage = damage,
            Knockback = knockback,
            HitDirection = _playerSlot() == 0 ? (byte)1 : (byte)0,
            Crit = critical,
        });
    }

    public void FireProjectile(Vector2 position, Vector2 velocity, short projectileType, short damage, float knockback)
    {
        _send(new SyncProjectile
        {
            Key = new ProjectileKey(_playerSlot(), 0, 0),
            Position = position,
            Velocity = velocity,
            ProjType = projectileType,
            Damage = damage,
            Knockback = knockback,
            OriginalDamage = damage,
            Bit1 = new BitsByte(),
            Bit2 = new BitsByte(),
        });
    }

    public void KillProjectile(int slot, Vector2 finalPosition)
    {
        _send(new KillProjectile
        {
            Key = new ProjectileKey(_playerSlot(), slot, 0),
            FinalPosition = finalPosition,
        });
    }
}
