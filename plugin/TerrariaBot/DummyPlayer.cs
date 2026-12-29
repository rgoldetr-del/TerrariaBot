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
using Vector2 = Microsoft.Xna.Framework.Vector2;
using Point = Microsoft.Xna.Framework.Point;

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
    public string CurRelease = Config.Version;

    // Примечание.
    public bool IsPlaying { get; private set; }
    // Примечание.
    public bool Active { get; private set; }

    // Примечание.
    public TSPlayer TSPlayer => TShock.Players[this.PlayerSlot];
    // Примечание.
    public TSPlayer? Follow { get; set; }

    public byte Team;                     // Примечание.

    public Vector2 RoamPos { get; set; } = Vector2.Zero;  // Примечание.
    public DateTime NextRoamTime { get; set; } = DateTime.MinValue; // Примечание.

    public long DodgeCD = 0;           // Примечание.

    public Vector2 StuckPos;            // Примечание.

    public int UseTime { get; set; }      // Примечание.
    public Dictionary<int, int> ProjCycleIdx { get; set; }     // Примечание.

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

    // === Pathfinding (шаг 5) ===
    public List<Point>? CurrentPath { get; set; }
    public int PathIndex { get; set; }
    public long PathStartedTick { get; set; }
    public Point PathTargetPoint { get; set; } = new Point(-1, -1);

    // EXPLORE): GoalDriver ===
    public string? GoalKind { get; set; }
    public string? GoalArg { get; set; }
    public int GoalOriginX { get; set; }
    public int GoalOriginY { get; set; }
    public int GoalCount { get; set; }
    public bool GoalHadTarget { get; set; }
    public int GoalTargetX { get; set; } = -1;
    public int GoalTargetY { get; set; } = -1;
    public long GoalNextSearchTick { get; set; }
    public long GoalLastPlanTick { get; set; }
    public int GoalDirX { get; set; }
    public int GoalDirY { get; set; }
    public int GoalBudget { get; set; }
    // Анти-застревание автономной цели (задача 2): сколько раз подряд бот был blocked на пути.
    public int GoalStuckCount { get; set; }
    public int GoalStuckEvents { get; set; }
    public string LastMoveMode { get; set; } = "";
    public Dictionary<Point, int> GoalTileNoPathFailures { get; } = new();
    public Dictionary<Point, long> GoalTileBlacklistUntil { get; } = new();
    public Dictionary<Point, long> GoalTileNoPathLogUntil { get; } = new();
    public long GoalIdleUntil { get; set; }

    // === Mining target metadata; the genuine client uses its own pickaxe ===
    public int DigX { get; set; } = -1;
    public int DigY { get; set; } = -1;
    public float DigRemaining { get; set; }
    public int DigTotal { get; set; }
    public int DigPower { get; set; }
    public int DigToolSlot { get; set; } = -1;
    public bool DigWood { get; set; }
    public long DigLastTick { get; set; }
    public int DigLastDoneX { get; set; } = -1;
    public int DigLastDoneY { get; set; } = -1;
    public long DigLastDoneTick { get; set; } = -1000;
    public int DigSwingCD { get; set; }

    // === Build metadata only; server-side placement/movement is disabled ===
    public string? BuildKind { get; set; }
    public int BuildStage { get; set; }
    public int BuildTries { get; set; }
    public int BuildCount { get; set; }
    public int BuildGroundY { get; set; }
    public int BuildDir { get; set; } = 1;
    public int BuildTargetX { get; set; } = -1;
    public int BuildTargetY { get; set; } = -1;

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
        PlayerInfo = playerInfo ?? throw new ArgumentNullException(nameof(playerInfo));
        Team = team;
        StuckPos = Vector2.Zero;
        RoamPos = Vector2.Zero;
        NextRoamTime = DateTime.MinValue;
        ProjCycleIdx = new Dictionary<int, int>();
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

            TSPlayer.SendData(PacketTypes.PlayerSlot, "", PlayerSlot, equipment.ItemSlot);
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
            Plugin.Log($"[combat] server HP for {Name}: {previousLife}->{life}/{lifeMax}");

        TSPlayer.SendData(PacketTypes.PlayerHp, "", PlayerSlot);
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
        if (UseTime > 0) return "combat";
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
