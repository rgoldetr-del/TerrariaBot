extern alias TrAlias;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using TShockAPI;
using INetPacket = TrAlias.TrProtocol.INetPacket;
using PlayerHealth = TrAlias.TrProtocol.NetPackets.PlayerHealth;
using PlayerMana = TrAlias.TrProtocol.NetPackets.PlayerMana;
using SyncEquipment = TrAlias.TrProtocol.NetPackets.SyncEquipment;
using SyncPlayer = TrAlias.TrProtocol.NetPackets.SyncPlayer;

namespace FakePlayer;
/// Примечание.
/// Примечание.
/// Примечание.
internal class DummyPlayer
{
    // Примечание.
    public byte PlayerSlot { get; private set; }
    // External bot: the bound TShock player is connected by a genuine Terraria.exe process.
    public bool External { get; private set; }
    public string Name => PlayerInfo.Name ?? "";
    internal void UseExternalBody() => External = true;
    internal void Bind(int slot)
    {
        PlayerSlot = (byte)slot;
        Active = true;
        IsPlaying = true;
    }
    // Примечание.
    public string CurRelease = Plugin.Config.Version;

    // Примечание.
    public bool IsPlaying { get; private set; }
    // Примечание.
    public bool Active { get; private set; }

    // Примечание.
    public TSPlayer TSPlayer => TShock.Players[this.PlayerSlot];
    // Примечание.
    public TSPlayer? Follow { get; set; }

    public byte Team;                     // Примечание.

    public int RoleTier { get; set; } = -1;
    public bool RoleLocked { get; set; }  // Примечание.

    // Слот оружия на горячей панели (0..9); ClientAdapter выбирает его в настоящем клиенте.
    public int WeaponSlot { get; set; } = 0;

    // Отложенная проверка, что роль реально применилась на сервере (см. [bt] equip-verify).
    public string? VerifyEquipRole { get; set; }
    public int VerifyEquipTicks { get; set; }

    // Удержание позиции: NeedsDriver отправляет настоящему клиенту rest/release input.
    public bool HoldPosition { get; set; }

    // Простая боевая телеметрия (для bt status и логов [combat]).
    public int DamageDealtTotal { get; private set; }
    public int DamageTakenTotal { get; private set; }
    public int HitsDealt { get; private set; }
    public int HitsTaken { get; private set; }
    /// Примечание.6c: тик последнего RegisterHurt — защита от двойного счёта с PlayerHurtV2.</summary>
    public long LastHurtTick { get; set; } = -10;
    public int DeathCount { get; private set; }
    public int DodgeCount { get; set; }
    

    // жидание респауна при активном боссе (в тиках).
    public int RespawnWaitTicks { get; set; }

    // === Детерминированный планировщик потребностей (задача 5): NeedsDriver ===
    public long NeedsNextTick { get; set; }
    public bool NeedsAutoHold { get; set; }
    public long NeedsHoldUntil { get; set; }
    public string NeedsFailKey { get; set; } = "";
    public long NeedsFailUntil { get; set; }
    public string LastNeedsGoal { get; set; } = "";
    public bool NeedsPendingEvent { get; set; }
    public string NeedsPendingKind { get; set; } = "";
    public string NeedsPendingArg { get; set; } = "";
    public string NeedsPendingResult { get; set; } = "";

    internal void RegisterHurt(int dmg) { DamageTakenTotal += dmg; HitsTaken++; LastHurtTick = Plugin.Tick; }
    internal void RegisterDeath() { DeathCount++; }

    private int _lastExternalLife = -1;
    private int _lastExternalLifeMax = -1;
    private readonly SyncPlayer PlayerInfo;

    public DummyPlayer(SyncPlayer playerInfo, string uuid, string password = "", byte team = 0)
    {
        PlayerInfo = playerInfo;
        Team = team;
    }

    /// <summary>
    /// Applies server-owned inventory/status updates to the real TShock player.
    /// This method is not a network client and never sends movement or position packets.
    /// </summary>
    public void SendPacket(INetPacket packet)
    {
        if (packet is SyncEquipment equipment)
        {
            var player = TSPlayer?.TPlayer;
            if (player == null) return;

            var slot = new PlayerItemSlotID.SlotReference(player, equipment.ItemSlot);
            if (equipment.ItemType <= 0 || equipment.Stack <= 0)
            {
                slot.Item.TurnToAir();
            }
            else
            {
                var item = new Item();
                item.SetDefaults(equipment.ItemType);
                item.stack = equipment.Stack;
                item.prefix = equipment.Prefix;
                slot.Item = item;
            }

            TSPlayer?.SendData(PacketTypes.PlayerSlot, "", PlayerSlot, equipment.ItemSlot);
            return;
        }

        if (packet is PlayerHealth)
        {
            TSPlayer?.SendData(PacketTypes.PlayerHp, "", PlayerSlot);
            return;
        }

        if (packet is PlayerMana)
        {
            TSPlayer?.SendData(PacketTypes.PlayerMana, "", PlayerSlot);
            return;
        }

        Plugin.Log($"[body] {Name}: ignored non-state packet {packet.GetType().Name}; genuine Terraria client owns movement.");
    }

    /// <summary>Synchronizes server-authoritative health to the connected real client.</summary>
    internal void SyncExternalHealth()
    {
        if (!External) return;
        var player = TSPlayer?.TPlayer;
        if (player == null) return;

        int life = Math.Clamp(player.statLife, 0, short.MaxValue);
        int lifeMax = Math.Clamp(player.statLifeMax, 1, short.MaxValue);
        if (life == _lastExternalLife && lifeMax == _lastExternalLifeMax) return;

        int previousLife = _lastExternalLife;
        _lastExternalLife = life;
        _lastExternalLifeMax = lifeMax;
        if (previousLife >= 0 && life < previousLife)
        {
            string candidates = DescribeNearbyDamageCandidates(player);
            Plugin.Log(
                $"[combat] server HP for {Name}: {previousLife}->{life}/{lifeMax} " +
                $"damageObserved={previousLife - life} nearbyServerCandidates=[{candidates}]");
        }

        TSPlayer?.SendData(PacketTypes.PlayerHp, "", PlayerSlot);
    }

    // This is context, not proof of attribution: it records what the authoritative
    // server had active when HP fell, so a missing client-side sprite can be
    // distinguished from an NPC/projectile that the server still considered live.
    private static string DescribeNearbyDamageCandidates(Player player)
    {
        var candidates = new List<(float Distance, string Description)>();

        if (Main.npc != null)
        {
            for (int i = 0; i < Main.npc.Length; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active || npc.life <= 0 ||
                    npc.friendly || npc.townNPC || npc.damage <= 0)
                    continue;

                float dx = npc.Center.X - player.Center.X;
                float dy = npc.Center.Y - player.Center.Y;
                float distance = MathF.Sqrt(dx * dx + dy * dy) / 16f;
                if (!float.IsFinite(distance) || distance > 120f)
                    continue;

                string name;
                try { name = npc.FullName ?? ""; }
                catch { name = $"type-{npc.type}"; }

                candidates.Add((distance,
                    $"npc#{i}:type={npc.type},name='{name}',dist={distance:0.0},hp={npc.life},damage={npc.damage},statue={npc.SpawnedFromStatue}"));
            }
        }

        if (Main.projectile != null)
        {
            for (int i = 0; i < Main.projectile.Length; i++)
            {
                Projectile projectile = Main.projectile[i];
                if (projectile == null || !projectile.active ||
                    !projectile.hostile || projectile.damage <= 0)
                    continue;

                float dx = projectile.Center.X - player.Center.X;
                float dy = projectile.Center.Y - player.Center.Y;
                float distance = MathF.Sqrt(dx * dx + dy * dy) / 16f;
                if (!float.IsFinite(distance) || distance > 120f)
                    continue;

                candidates.Add((distance,
                    $"projectile#{i}:type={projectile.type},owner={projectile.owner},dist={distance:0.0},damage={projectile.damage}"));
            }
        }

        string[] nearest = candidates
            .OrderBy(candidate => candidate.Distance)
            .Take(5)
            .Select(candidate => candidate.Description)
            .ToArray();
        return nearest.Length == 0 ? "none" : string.Join("; ", nearest);
    }

    public void Close()
    {
        IsPlaying = false;
        Active = false;
        External = false;
        HoldPosition = false;
        Follow = null;
    }

    public void ChatText(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.StartsWith("/", StringComparison.Ordinal))
            return;
        BrainHttp.Say(Name, message);
    }

    public string GetStatus()
    {
        if (!Active) return "offline";
        if (Follow != null) return "following";
        return "idle";
    }

    internal string WeaponDesc()
    {
        var plr = TSPlayer?.TPlayer;
        if (plr?.inventory == null || plr.inventory.Length == 0) return "(no-player)";
        int slot = Math.Clamp(WeaponSlot, 0, plr.inventory.Length - 1);
        var it = plr.inventory[slot];
        if (it == null || it.IsAir) return $"slot={slot}(air)";
        return $"slot={slot} item={it.type}x{it.stack}(dmg={it.damage})";
    }
}
