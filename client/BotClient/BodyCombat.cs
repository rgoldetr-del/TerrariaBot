using Microsoft.Xna.Framework;
using Terraria.DataStructures;
using TrProtocol.NetPackets;

namespace TerrariaBot.Client;

internal readonly record struct NpcCombatant(
    short Slot, short Type, byte Generation, Vector2 Position, int Life, int Damage, float StrengthMultiplier, int Width, int Height)
{
    public bool Overlaps(float x, float y, int width, int height)
        => x < Position.X + Width && x + width > Position.X &&
           y < Position.Y + Height && y + height > Position.Y;
}

internal readonly record struct NpcContactHit(byte NpcSlot, short NpcType, short Damage, int HitDirection);

internal sealed class BodyCombat
{
    /// <summary>
    /// Finds the strongest live hostile NPC whose server-provided hitbox overlaps the
    /// headless player's AABB. HitDirection is -1 (knockback left) or +1 (right).
    /// </summary>
    internal static bool TryFindNpcContactHit(
        Vector2 playerPosition, int playerWidth, int playerHeight,
        IEnumerable<NpcCombatant> npcs, out NpcContactHit hit)
    {
        hit = default;
        if (playerWidth <= 0 || playerHeight <= 0) return false;

        float playerCenterX = playerPosition.X + playerWidth / 2f;
        float playerRight = playerPosition.X + playerWidth;
        float playerBottom = playerPosition.Y + playerHeight;
        int bestDamage = 0;
        float bestDistance = float.MaxValue;
        bool found = false;

        foreach (NpcCombatant npc in npcs)
        {
            if (npc.Slot is < 0 or > byte.MaxValue || npc.Life <= 0 ||
                npc.Damage <= 0 || npc.Width <= 0 || npc.Height <= 0 ||
                !float.IsFinite(npc.Position.X) || !float.IsFinite(npc.Position.Y))
                continue;

            float npcRight = npc.Position.X + npc.Width;
            float npcBottom = npc.Position.Y + npc.Height;
            if (playerPosition.X >= npcRight || playerRight <= npc.Position.X ||
                playerPosition.Y >= npcBottom || playerBottom <= npc.Position.Y)
                continue;

            float npcCenterX = npc.Position.X + npc.Width / 2f;
            float dx = playerCenterX - npcCenterX;
            float dy = playerPosition.Y + playerHeight / 2f -
                       (npc.Position.Y + npc.Height / 2f);
            float distance = dx * dx + dy * dy;
            if (npc.Damage < bestDamage ||
                (npc.Damage == bestDamage && distance >= bestDistance))
                continue;

            bestDamage = npc.Damage;
            bestDistance = distance;
            found = true;
            hit = new NpcContactHit(
                (byte)npc.Slot,
                npc.Type,
                (short)Math.Clamp(npc.Damage, 1, short.MaxValue),
                dx >= 0f ? 1 : -1);
        }

        return found;
    }

    /// <summary>
    /// Builds Terraria's normal client-to-server contact-damage packet. The server
    /// applies defense, endurance, immunity frames and the authoritative HP change.
    /// HitDirection is encoded on the wire as direction + 1.
    /// </summary>
    internal static PlayerHurtV2 CreateNpcContactPacket(byte playerSlot, NpcContactHit hit)
    {
        return new PlayerHurtV2
        {
            OtherPlayerSlot = playerSlot,
            Reason = new PlayerDeathReason { _sourceNPCIndex = hit.NpcSlot },
            Damage = hit.Damage,
            HitDirection = (byte)(hit.HitDirection + 1),
            Bits1 = default,
            CoolDown = -1,
        };
    }
    /// <summary>
    /// Reads NPC life from SyncNPC. Bit1[7] means full HP and omits the HP fields,
    /// so the previous life (or a positive alive sentinel) must be preserved.
    /// </summary>
    internal static bool TryReadNpcLife(SyncNPC npc, int previousLife, out int life)
    {
        if (npc.Bit1[7])
        {
            life = Math.Max(1, previousLife);
            return true;
        }

        life = npc.HP > 0 ? npc.HP :
            npc.ShortHP > 0 ? npc.ShortHP :
            Math.Max(0, (int)npc.PrettyShortHP);
        return life > 0;
    }

    // The server owns HP and death. BotClient reports contact through PlayerHurtV2;
    // only server-synchronized PlayerHealth / PlayerDeathV2 update this model.
    public int StatLife { get; private set; } = 100;
    public int StatLifeMax { get; private set; } = 100;
    public bool Dead { get; private set; }

    public void MarkDead(long nowMs = 0)
    {
        Dead = true;
        StatLife = 0;
    }

    public void MarkRespawned()
    {
        Dead = false;
    }

    public void UpdateHealth(int life, int lifeMax)
    {
        if (lifeMax > 0) StatLifeMax = Math.Clamp(lifeMax, 1, short.MaxValue);
        StatLife = Math.Clamp(life, 0, StatLifeMax);
        if (StatLife > 0) Dead = false;
    }
}

internal static class NpcCombatCatalog
{
    private static readonly HashSet<short> FriendlyOrTownNpcTypes =
    [
        17, 18, 19, 20, 22, 38, 54, 107, 108, 124, 142, 160, 178, 207, 208,
        209, 227, 228, 353, 369, 550, 588, 633, 663, 683,
    ];

    private static readonly Dictionary<short, (int Damage, int Width, int Height)> CombatStats = new()
    {
        [1] = (8, 32, 24), [2] = (18, 32, 28), [3] = (14, 18, 40),
        [4] = (15, 110, 110), [5] = (12, 26, 24), [6] = (20, 40, 40),
        [7] = (20, 22, 22), [8] = (20, 80, 36), [9] = (20, 18, 18),
        [10] = (20, 32, 32), [11] = (20, 32, 32), [12] = (20, 32, 32),
        [13] = (20, 32, 32), [14] = (20, 32, 32), [16] = (12, 32, 24),
    };

    public static bool IsFriendlyOrTownNpc(short type) => FriendlyOrTownNpcTypes.Contains(type);

    public static bool TryGetCombatStats(short type, out int damage, out int width, out int height)
    {
        damage = 0;
        width = 32;
        height = 32;
        if (IsFriendlyOrTownNpc(type) || !CombatStats.TryGetValue(type, out var stats)) return false;
        (damage, width, height) = stats;
        return damage > 0;
    }
}
