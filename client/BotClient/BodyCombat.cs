using Microsoft.Xna.Framework;
using TrProtocol.NetPackets;

namespace TerrariaBot.Client;

internal readonly record struct NpcCombatant(
    short Slot, short Type, byte Generation, Vector2 Position, int Life, int Damage, float StrengthMultiplier, int Width, int Height)
{
    public bool Overlaps(float x, float y, int width, int height)
        => x < Position.X + Width && x + width > Position.X &&
           y < Position.Y + Height && y + height > Position.Y;
}

internal sealed class BodyCombat
{
    /// <summary>
    /// Reads NPC life from SyncNPC. Bit1[7] means full HP and omits the HP fields,
    /// so the previous life (or a positive alive sentinel) must be preserved.
    /// This only parses NPC state; it never calculates or sends player damage.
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

    // Health and death are server-authoritative. A client may predict knockback visually,
    // but it must never manufacture PlayerHurtV2, PlayerHealth or PlayerDeathV2 packets.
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
