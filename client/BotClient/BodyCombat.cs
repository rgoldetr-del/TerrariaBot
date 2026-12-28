using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria.DataStructures;
using TrProtocol;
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
    /// Reads NPC life from SyncNPC. Bit1[7] means the NPC is at full life and
    /// the HP fields are omitted from the packet (therefore deserialize as zero).
    /// A positive sentinel is sufficient for contact-damage eligibility.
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

    private static readonly Type DeathReasonType = typeof(PlayerHurtV2).GetField(nameof(PlayerHurtV2.Reason))!.FieldType;
    private static readonly FieldInfo SourceNpcIndex = DeathReasonType.GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .FirstOrDefault(field => field.Name.EndsWith("npcindex", StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException(
            $"В TrProtocol отсутствует поле источника NPC ({DeathReasonType.AssemblyQualifiedName}; " +
            $"{string.Join(", ", DeathReasonType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(field => field.Name))})");

    private int _immuneTicks;
    private long _respawnAtMs;

    public int StatLife { get; private set; } = 100;
    public int StatLifeMax { get; private set; } = 100;
    public bool Dead { get; private set; }

    public bool TryHurt(IReadOnlyCollection<NpcCombatant> npcs, float bodyX, float bodyY, int bodyWidth, int bodyHeight, int defense,
        byte playerSlot, Action<object> send, long nowMs, out int damage, out int hitDirection, out short npcType)
    {
        damage = 0;
        hitDirection = 0;
        npcType = 0;
        if (Dead) return false;
        if (_immuneTicks > 0)
        {
            _immuneTicks--;
            return false;
        }

        foreach (var npc in npcs)
        {
            if (npc.Life <= 0 || npc.Damage <= 0 || NpcCombatCatalog.IsFriendlyOrTownNpc(npc.Type) ||
                !npc.Overlaps(bodyX, bodyY, bodyWidth, bodyHeight))
                continue;

            damage = Math.Max(1, npc.Damage - Math.Max(0, defense) / 2);
            hitDirection = npc.Position.X + npc.Width / 2f < bodyX + bodyWidth / 2f ? 1 : 0;
            npcType = npc.Type;
            _immuneTicks = 40;
            StatLife = Math.Max(0, StatLife - damage);

            // Terraria death reason stores NPC slot/index, not the NPC type ID.
            var reason = CreateNpcDeathReason(npc.Slot);
            send(new PlayerHurtV2
            {
                OtherPlayerSlot = playerSlot,
                Damage = (short)damage,
                HitDirection = (byte)hitDirection,
                // CoolDown is the hurt-immunity slot index, not a duration.
                // -1 selects Terraria's standard Player.immuneTime bucket.
                CoolDown = -1,
                Reason = reason,
            });
            send(new PlayerHealth { StatLife = (short)StatLife, StatLifeMax = (short)StatLifeMax });

            if (StatLife == 0)
            {
                Dead = true;
                _respawnAtMs = nowMs + 3000;
                send(new PlayerDeathV2
                {
                    PlayerSlot = playerSlot,
                    Damage = (short)damage,
                    HitDirection = (byte)hitDirection,
                    Reason = reason,
                });
            }
            return true;
        }
        return false;
    }

    public bool RespawnDue(long nowMs) => Dead && nowMs >= _respawnAtMs;

    public void Respawn(SpawnPlayer spawnPacket, Action<object> send)
    {
        send(spawnPacket);
        StatLife = StatLifeMax;
        _immuneTicks = 0;
        _respawnAtMs = 0;
        Dead = false;
        send(new PlayerHealth { StatLife = (short)StatLife, StatLifeMax = (short)StatLifeMax });
    }

    public void MarkDead(long nowMs)
    {
        Dead = true;
        _respawnAtMs = nowMs + 3000;
        StatLife = 0;
    }

    public void UpdateHealth(int life, int lifeMax)
    {
        if (lifeMax > 0) StatLifeMax = Math.Clamp(lifeMax, 1, short.MaxValue);
        StatLife = Math.Clamp(life, 0, StatLifeMax);
    }

    private static PlayerDeathReason CreateNpcDeathReason(short npcSlot)
    {
        object boxedReason = Activator.CreateInstance(DeathReasonType)!;
        SourceNpcIndex.SetValue(boxedReason, (int)npcSlot);
        return (PlayerDeathReason)boxedReason;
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
