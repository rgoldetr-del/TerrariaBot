using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using TShockAPI;
using static FakePlayer.Plugin;

namespace FakePlayer;

/// Примечание.
/// Console/REST-safe управление ботом: без проверок RealPlayer.
/// Примечание.
/// Примечание.
internal static class BtCmd
{
    public static string cmd => "bt";
    public const string PermUse = "fake.use";
    public const string PermAdmin = "fake.admin";

    private static readonly Dictionary<string, int> BossAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kingslime"] = NPCID.KingSlime,
        ["king slime"] = NPCID.KingSlime,
        ["king"] = NPCID.KingSlime,
        ["ks"] = NPCID.KingSlime,
        ["eye"] = NPCID.EyeofCthulhu,
        ["eye of cthulhu"] = NPCID.EyeofCthulhu,
        ["eoc"] = NPCID.EyeofCthulhu,
        ["brain"] = NPCID.BrainofCthulhu,
        ["brain of cthulhu"] = NPCID.BrainofCthulhu,
        ["boc"] = NPCID.BrainofCthulhu,
        ["eater"] = NPCID.EaterofWorldsHead,
        ["eater of worlds"] = NPCID.EaterofWorldsHead,
        ["eow"] = NPCID.EaterofWorldsHead,
        ["queen bee"] = NPCID.QueenBee,
        ["qb"] = NPCID.QueenBee,
        ["skeletron"] = NPCID.SkeletronHead,
        ["twins"] = NPCID.Retinazer,
        ["destroyer"] = NPCID.TheDestroyer,
        ["wof"] = NPCID.WallofFlesh,
        ["wall of flesh"] = NPCID.WallofFlesh,
        ["golem"] = NPCID.Golem,
        ["plantera"] = NPCID.Plantera,
        ["duke"] = NPCID.DukeFishron,
        ["fishron"] = NPCID.DukeFishron,
        ["duke fishron"] = NPCID.DukeFishron,
        ["lunatic"] = 439,
        ["lunatic cultist"] = 439,
        ["cultist"] = 439,
        ["empress"] = NPCID.HallowBoss,
        ["empress of light"] = NPCID.HallowBoss,
        ["eol"] = NPCID.HallowBoss,
        ["queen slime"] = NPCID.QueenSlimeBoss,
        ["qs"] = NPCID.QueenSlimeBoss,
        ["moon"] = NPCID.MoonLordCore,
        ["moon lord"] = NPCID.MoonLordCore,
        ["ml"] = NPCID.MoonLordCore,
        ["deerclops"] = NPCID.Deerclops,
        ["betsy"] = 551,
        ["mourning wood"] = NPCID.MourningWood,
        ["pumpking"] = NPCID.Pumpking,
        ["everscream"] = NPCID.Everscream,
        ["santa"] = NPCID.SantaNK1,
        ["santa-nk1"] = NPCID.SantaNK1,
        ["ice queen"] = NPCID.IceQueen,
        ["martian saucer"] = NPCID.MartianSaucer,
    };

    private static void Reply(CommandArgs args, string text)
    {
        args.Player?.SendMessage($"[bt] {text}", 180, 220, 255);
    }

    internal static void MainCmd(CommandArgs args)
    {
        if (args.Parameters.Count == 0)
        {
            Reply(args, "usage: bt ask <message> | bt say <message> | bt equip <index> <role> | bt boss <name|id> | bt hold <index> <on|off> | bt status <index> | bt act <fn> [arg]");
            return;
        }

        string sub = args.Parameters[0].ToLowerInvariant();
        var plr = args.Player;
        bool isConsole = plr == null || plr is TSServerPlayer;
        bool allowed = sub switch
        {
            "boss" or "act" or "plan" or "proactive" => isConsole || plr!.HasPermission(PermAdmin),
            "equip" or "hold" or "status" or "wiki" or "ask" or "say" => isConsole || plr!.HasPermission(PermUse),
            _ => true,
        };
        if (!allowed)
        {
            string need = sub is "boss" or "act" or "plan" or "proactive" ? PermAdmin : PermUse;
            Reply(args, $"недостаточно прав: нужен {need}");
            Plugin.Log($"[bt] denied sub='{sub}' player='{plr?.Name ?? "?"}' need={need}");
            return;
        }

        switch (sub)
        {
            case "ask":
                Ask(args);
                break;
            case "say":
                Say(args);
                break;
            case "equip":
                Equip(args);
                break;
            case "boss":
                Boss(args);
                break;
            case "hold":
                Hold(args);
                break;
            case "status":
                Status(args);
                break;
            case "act":
                Act(args);
                break;
            case "plan":
                Plan(args);
                break;
            case "wiki":
                Wiki(args);
                break;
            case "proactive":
            {
                string res = BotBridge.ForceProactiveForTest();
                Plugin.Log($"[bt] proactive -> {res}");
                Reply(args, $"proactive {res}");
                break;
            }
            default:
                Reply(args, "usage: bt ask <message> | bt say <message> | bt equip <index> <role> | bt boss <name|id> | bt hold <index> <on|off> | bt status <index> | bt act <fn> [arg]");
                break;
            case "goto":
            {
                if (args.Parameters.Count < 4 || !int.TryParse(args.Parameters[1], out int gi) ||
                    !int.TryParse(args.Parameters[2], out int gx) || !int.TryParse(args.Parameters[3], out int gy) ||
                    gi < 0 || gi >= Fakes.Length || Fakes[gi] == null) { Reply(args, "usage: bt goto <index> <x> <y>"); break; }
                BrainHttp.SetOrder(Fakes[gi]!.TSPlayer.Name, "goto", gx, gy);
                Reply(args, $"order goto ({gx},{gy}) -> {Fakes[gi]!.TSPlayer.Name}"); break;
            }
            case "idle":
            {
                if (args.Parameters.Count < 2 || !int.TryParse(args.Parameters[1], out int ii) || ii < 0 || ii >= Fakes.Length || Fakes[ii] == null) { Reply(args, "usage: bt idle <index>"); break; }
                BrainHttp.SetOrder(Fakes[ii]!.TSPlayer.Name, "idle", 0, 0);
                Reply(args, $"order idle -> {Fakes[ii]!.TSPlayer.Name}"); break;
            }
            case "goto-name":
            {
                if (args.Parameters.Count < 4 ||
                    !int.TryParse(args.Parameters[2], out int nx) ||
                    !int.TryParse(args.Parameters[3], out int ny))
                {
                    Reply(args, "usage: bt goto-name <name> <x> <y>");
                    break;
                }
                string name = args.Parameters[1];
                BrainHttp.SetOrder(name, "goto", nx, ny);
                Reply(args, $"order goto ({nx},{ny}) -> {name}");
                break;
            }
            case "idle-name":
            {
                if (args.Parameters.Count < 2)
                {
                    Reply(args, "usage: bt idle-name <name>");
                    break;
                }
                string name = args.Parameters[1];
                BrainHttp.SetOrder(name, "idle", 0, 0);
                Reply(args, $"order idle -> {name}");
                break;
            }
        }
    }

    private static void Ask(CommandArgs args)
    {
        string text = string.Join(" ", args.Parameters.Skip(1)).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            Reply(args, "usage: bt ask <message>");
            return;
        }
        if (text.Length > 180)
        {
            Reply(args, "message too long (max 180 characters)");
            return;
        }

        bool hasActiveBot = Fakes.Any(fake =>
            fake != null && fake.Active && fake.IsPlaying && fake.TSPlayer?.Active == true);
        if (!hasActiveBot)
        {
            Reply(args, "no active bot yet; wait until the genuine Terraria client logs in");
            return;
        }

        var speaker = TShock.Players.FirstOrDefault(player =>
            player != null && player.Active && player.RealPlayer && player.TPlayer != null);
        if (speaker == null)
        {
            Reply(args, "no active real player; connect a normal Terraria client first");
            return;
        }

        BotBridge.SubmitSyntheticChat(speaker, text);
        Reply(args, $"chat submitted as {speaker.Name}");
    }

    private static void Say(CommandArgs args)
    {
        string text = string.Join(" ", args.Parameters.Skip(1)).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            Reply(args, "usage: bt say <message>");
            return;
        }
        if (text.Length > 512)
        {
            Reply(args, "message too long (max 512 characters)");
            return;
        }

        var fake = Fakes.FirstOrDefault(f =>
            f != null && f.Active && f.IsPlaying && f.TSPlayer?.Active == true);
        if (fake?.TSPlayer == null)
        {
            Reply(args, "no active bot");
            return;
        }

        fake.ChatText(text);
        BotBridge.SubmitSyntheticChat(fake.TSPlayer, text);
        Reply(args, $"say submitted by {fake.TSPlayer.Name}");
    }

    private static void Act(CommandArgs args)
    {
        if (args.Parameters.Count < 2)
        {
            Reply(args, "usage: bt act <fn> [arg]");
            return;
        }
        string fn = args.Parameters[1].Trim().ToUpperInvariant();
        string arg = string.Join(" ", args.Parameters.Skip(2)).Trim();
        string res = BotBridge.ExecuteForTest(fn, arg);
        Reply(args, $"act {fn} '{arg}' -> {res}");
        Plugin.Log($"[bt] act fn={fn} arg='{arg}' result={res}");
    }

    private static void Plan(CommandArgs args)
    {
        string json = string.Join(" ", args.Parameters.Skip(1)).Trim();
        if (json.Length == 0)
        {
            Reply(args, "usage: bt plan <json|base64-json>");
            return;
        }
        // TShock вырезает кавычки из аргументов команды, поэтому JSON можно передать в base64.
        if (!json.StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                var b = json.Replace('-', '+').Replace('_', '/');
                b = b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=');
                var raw = Convert.FromBase64String(b);
                json = System.Text.Encoding.UTF8.GetString(raw).Trim();
            }
            catch (FormatException)
            {
                Reply(args, "plan invalid: not json/base64");
                return;
            }
        }
        var plan = PlanExecutor.Parse(json, out string err);
        if (plan == null)
        {
            Plugin.Log($"[bt] plan invalid: {err}; json='{json}'");
            Reply(args, $"plan invalid: {err}");
            return;
        }
        plan.Speaker = args.Player;
        plan.Text = "";
        plan.Source = "bt-plan";
        PlanExecutor.Enqueue(plan);
        Plugin.Log($"[bt] plan enqueued blocks={plan.Blocks.Count} goal={plan.GoalFn} arg='{plan.GoalArg}' on_fail='{plan.OnFail}'");
        Reply(args, $"plan enqueued blocks={plan.Blocks.Count} goal={plan.GoalFn} '{plan.GoalArg}'");
    }

    private static void Wiki(CommandArgs args)
    {
        string query = string.Join(" ", args.Parameters.Skip(1)).Trim();
        if (query.Length == 0)
        {
            Reply(args, "usage: bt wiki <query>");
            return;
        }
        string ctx = WikiRag.Search(query, 5);
        string top = "";
        foreach (var line in ctx.Split('\n'))
        {
            if (line.StartsWith("### ")) { top = line[4..].Trim(); break; }
        }
        Plugin.Log($"[bt] wiki query='{query}' chunks={WikiRag.ChunkCount} chars={ctx.Length} top='{top}'");
        Reply(args, $"wiki chars={ctx.Length} top='{top}'");
    }

    private static void Status(CommandArgs args)
    {
        int idx = 0;
        if (args.Parameters.Count >= 2 && !int.TryParse(args.Parameters[1], out idx))
        {
            Reply(args, "usage: bt status <index>");
            return;
        }
        if (idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
        {
            Reply(args, $"fake #{idx} not found");
            return;
        }
        var fake = Fakes[idx]!;
        var pl = fake.TSPlayer?.TPlayer;
        if (pl == null)
        {
            Reply(args, $"fake #{idx} has no player");
            return;
        }

        string item0 = "(air)";
        if (pl.inventory != null && pl.inventory.Length > 0 && !pl.inventory[0].IsAir)
            item0 = $"{pl.inventory[0].type}x{pl.inventory[0].stack}(dmg={pl.inventory[0].damage})";

        var nearest = new List<string>();
        try
        {
            var cands = new List<(float dist, NPC npc)>();
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                var n = Main.npc[i];
                if (n == null || !n.active || n.friendly || n.life <= 0) continue;
                cands.Add((n.Distance(pl.Center), n));
            }
            foreach (var (dist, n) in cands.OrderBy(x => x.dist).Take(3))
                nearest.Add($"{n.FullName}(type={n.type},hp={n.life}/{n.lifeMax},npc={n.whoAmI},dist={dist / 16f:0.0}t)");
        }
        catch { }

        string snapshot =
            $"slot={idx} name='{fake.TSPlayer?.Name}' hp={pl.statLife}/{pl.statLifeMax} dead={pl.dead} " +
            $"pos=({(int)(pl.Center.X / 16f)},{(int)(pl.Center.Y / 16f)}) tilePx=({pl.position.X:0},{pl.position.Y:0}) " +
            $"hold={fake.HoldPosition} follow='{fake.Follow?.Name}' useTime={fake.UseTime} dodgeCD={fake.DodgeCD} " +
            $"item0={item0} dealt={fake.DamageDealtTotal}/{fake.HitsDealt}hits taken={fake.DamageTakenTotal}/{fake.HitsTaken}hits " +
            $"deaths={fake.DeathCount} dodges={fake.DodgeCount} npcs=[{string.Join("; ", nearest)}]";
        Reply(args, snapshot);
        Plugin.Log($"[bt] status {snapshot}");
    }

    private static void Equip(CommandArgs args)
    {
        if (args.Parameters.Count < 3)
        {
            Reply(args, "usage: bt equip <index> <role>");
            return;
        }
        if (!int.TryParse(args.Parameters[1], out int idx) || idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
        {
            Reply(args, $"fake #{args.Parameters[1]} not found");
            Plugin.Log($"[bt] equip failed: fake #{args.Parameters[1]} not found");
            return;
        }

        var fake = Fakes[idx]!;
        if (!fake.Active || !fake.IsPlaying || fake.TSPlayer == null)
        {
            Reply(args, $"fake #{idx} is not active/playing");
            Plugin.Log($"[bt] equip failed: fake #{idx} is not active/playing");
            return;
        }

        string roleName = args.Parameters[2];
        var data = RoleMgr.Load(roleName);
        if (data == null)
        {
            Reply(args, $"role '{roleName}' not found in {RoleMgr.GetPath(roleName)}");
            Plugin.Log($"[bt] equip failed: role '{roleName}' not found");
            return;
        }

        if (fake.TSPlayer.TPlayer == null) return;

        try
        {
            MyCmd.ApplyRole(fake, data.Items);
            fake.RoleTier = data.Tier;
            fake.RoleLocked = true;
            // 6c: сохраняем RoleLocked/RoleTier в FInfo — переживает реконнект/рестарт.
            try
            {
                var fi = DummyInfo.Load(fake.TSPlayer?.Name ?? "");
                if (fi != null) { fi.RoleLocked = true; fi.RoleTier = data.Tier; DummyInfo.Save(fi); }
            }
            catch (Exception ex) { Plugin.LogError("[bt] save RoleLocked failed", ex); }
            string sword = "(none)";
            var pl = fake.TSPlayer?.TPlayer;
            if (pl == null) { Reply(args, $"fake #{idx} has no player"); return; }
            if (pl.inventory != null && pl.inventory.Length > 0 && !pl.inventory[0].IsAir)
                sword = $"{pl.inventory[0].type}x{pl.inventory[0].stack}";
            Reply(args, $"equipped role '{roleName}' on {fake.TSPlayer?.Name ?? "?"} (slot 0: {sword})");
            Plugin.Log($"[bt] equip slot={idx} name='{fake.TSPlayer?.Name ?? "?"}' role='{roleName}' tier={data.Tier} item0={sword}");
        }
        catch (Exception ex)
        {
            Reply(args, $"equip failed: {ex.Message}");
            Plugin.LogError($"[bt] equip failed on slot {idx}", ex);
        }
    }

    private static void Boss(CommandArgs args)
    {
        if (args.Parameters.Count < 2)
        {
            Reply(args, "usage: bt boss <name|id>");
            return;
        }

        string arg = string.Join(" ", args.Parameters.Skip(1)).Trim();
        int type;
        if (!int.TryParse(arg, out type))
        {
            if (!BossAliases.TryGetValue(arg, out type))
            {
                // Примечание.
                var found = TShock.Utils.GetNPCByIdOrName(arg);
                if (found == null || found.Count == 0)
                {
                    Reply(args, $"unknown boss '{arg}'");
                    Plugin.Log($"[bt] boss failed: unknown boss '{arg}'");
                    return;
                }
                type = found[0].netID;
            }
        }

        if (type <= 0 || type >= NPCID.Count)
        {
            Reply(args, $"invalid npc id {type}");
            Plugin.Log($"[bt] boss failed: invalid npc id {type}");
            return;
        }

        // Примечание.
        int tileX = Main.spawnTileX, tileY = Main.spawnTileY;
        string anchor = "worldspawn";
        for (int i = 0; i < Fakes.Length; i++)
        {
            var dp = Fakes[i];
            if (dp != null && dp.Active && dp.IsPlaying && dp.TSPlayer?.TPlayer != null)
            {
                var center = dp.TSPlayer.TPlayer.Center;
                tileX = (int)(center.X / 16f);
                tileY = (int)(center.Y / 16f);
                anchor = $"slot {i} ({dp.TSPlayer.Name})";
                break;
            }
        }

        try
        {
            int spawnTileX = tileX, spawnTileY = tileY;
            try
            {
                TShock.Utils.GetRandomClearTileWithInRange(tileX, tileY, 10, 6, out spawnTileX, out spawnTileY);
            }
            catch
            {
                spawnTileX = tileX;
                spawnTileY = tileY;
            }

            int npcIndex = NPC.NewNPC(new EntitySource_DebugCommand(), spawnTileX * 16, spawnTileY * 16, type);
            string npcName = Main.npc[npcIndex]?.FullName ?? type.ToString();
            Reply(args, $"spawned {npcName} (type={type}, npc={npcIndex}) near {anchor} at tile ({spawnTileX},{spawnTileY})");
            Plugin.Log($"[bt] boss spawn type={type} name='{npcName}' npcIndex={npcIndex} anchor={anchor} tile=({spawnTileX},{spawnTileY})");
        }
        catch (Exception ex)
        {
            Reply(args, $"boss spawn failed: {ex.Message}");
            Plugin.LogError($"[bt] boss spawn failed type={type}", ex);
        }
    }

    private static void Hold(CommandArgs args)
    {
        if (args.Parameters.Count < 3)
        {
            Reply(args, "usage: bt hold <index> <on|off>");
            return;
        }
        if (!int.TryParse(args.Parameters[1], out int idx) || idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
        {
            Reply(args, $"fake #{args.Parameters[1]} not found");
            Plugin.Log($"[bt] hold failed: fake #{args.Parameters[1]} not found");
            return;
        }
        string mode = args.Parameters[2].ToLowerInvariant();
        bool? on = mode switch
        {
            "on" or "true" or "1" or "yes" => true,
            "off" or "false" or "0" or "no" => false,
            _ => null,
        };
        if (on == null)
        {
            Reply(args, "usage: bt hold <index> <on|off>");
            return;
        }

        var fake = Fakes[idx]!;
        fake.HoldPosition = on.Value;
        Reply(args, $"hold slot={idx} name='{fake.TSPlayer?.Name}' -> {(on.Value ? "on" : "off")}");
        Plugin.Log($"[bt] hold slot={idx} name='{fake.TSPlayer?.Name}' hold={on.Value}");
    }
}
