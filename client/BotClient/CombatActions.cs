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
    private readonly Dictionary<int, long> _immuneUntil = new();
    private int _projectileIdentity;

    public CombatActions(Func<object, bool> send, Func<byte> playerSlot)
    {
        _send = send;
        _playerSlot = playerSlot;
    }

    public void Strike(int npcSlot, short damage, float knockback, bool critical, Vector2 npcPosition, Vector2 bodyPosition, int useAnimationTicks = 15, byte npcGeneration = 0)
    {
        long now = Environment.TickCount64;
        if (_immuneUntil.TryGetValue(npcSlot, out long until) && now < until) return;
        int intervalMs = Math.Max(1, (int)(useAnimationTicks * 1000.0 / 60.0));
        if (now - _lastStrikeTick < intervalMs) return;
        _lastStrikeTick = now;
        _immuneUntil[npcSlot] = now + intervalMs;
        short finalDamage = critical ? (short)Math.Min(short.MaxValue, damage * 2) : damage;
        byte hitDirection = npcPosition.X < bodyPosition.X ? (byte)1 : (byte)0;
        _send(new StrikeNPC
        {
            NPCSlot = (byte)Math.Clamp(npcSlot, 0, 255),
            NPCGeneration = npcGeneration,
            Damage = finalDamage,
            Knockback = knockback,
            HitDirection = hitDirection,
            Crit = critical,
        });
    }

    public void FireProjectile(Vector2 position, Vector2 velocity, short projectileType, short damage, float knockback)
    {
        int identity = ++_projectileIdentity;
        _send(new SyncProjectile
        {
            Key = new ProjectileKey(_playerSlot(), identity, identity),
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
