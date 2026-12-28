extern alias TrAlias;

using System.Text;
using Terraria;
using Terraria.ID;
using TrAlias::TrProtocol.NetPackets;
using TShockAPI;
using TShockAPI.DB;
using static FakePlayer.DummyWork;
using static FakePlayer.Plugin;
using static FakePlayer.Utils;

namespace FakePlayer;

internal class MyCmd
{
    #region Примечание
    public static string cmd => "fake";
    public static string prem => $"{cmd}.use";
    public static bool IsAdmin(TSPlayer plr) => plr.HasPermission($"{cmd}.admin");
    private static bool RequireAdmin(TSPlayer plr)
    {
        if (IsAdmin(plr)) return true;
        SendMess(plr, "Эта команда требует разрешение fake.admin.");
        return false;
    }

    public static bool InGame(TSPlayer plr)
    {
        if (!plr.RealPlayer)
        {
            plr.SendMessage($"qingjinruyouxihouzaishiyong{PluginName}de{cmd}zhiling", 240, 250, 150);
            return false;
        }
        return true;
    }
    #endregion

    #region Примечание
    private static void Help(TSPlayer plr)
    {
        var sb = new StringBuilder();
        if (!plr.RealPlayer)
            sb.AppendLine($"\n《{PluginName}》");
        else
            sb.AppendLine($"\n{ItemIcon(ItemID.NebulaPickup3)}[c/AD89D5:jia][c/D68ACA:ren][c/DF909A:cha][c/E5A894:jian]{ItemIcon(ItemID.NebulaPickup2)} {ItemIcon(ItemID.FragmentVortex)}[c/F2F2C7:kaifa] [c/BFDFEA:by] [c/00FFFF:shaosiming、yuxue] {ItemIcon(ItemID.FragmentStardust)}");

        sb.AppendLine($"/{cmd} add [suoyin/all] --chuangjianzhonglian(re)");
        sb.AppendLine($"/{cmd} del [suoyin/all] --yichujiaren(rm)");
        sb.AppendLine($"/{cmd} me [suoyin/all] --gensuiziji(fm)");
        sb.AppendLine($"/{cmd} list --jiarenliebiao(ls)");
        sb.AppendLine($"/{cmd} item [suoyin] --chaxunbeibao(i)");
        sb.AppendLine($"/{cmd} set [suoyin] --xiugaibeibao(s)");
        sb.AppendLine($"/{cmd} save --jiangzijibaocunjuese(sv)");
        sb.AppendLine($"/{cmd} load --jiangjueseshegeijiaren(ap)");
        sb.AppendLine($"/{cmd} role --liechusuoyoujuese(rl)");
        if (IsAdmin(plr))
            sb.AppendLine($"/{cmd} reset --zhongzhisuoyoujiarenshujuhejuesemuban");

        SendMess(plr, sb.ToString());
    }
    #endregion

    #region Примечание
    internal static void MainCmd(CommandArgs args)
    {
        var plr = args.Player;
        if (args.Parameters.Count == 0)
        {
            Help(plr);
            return;
        }

        switch (args.Parameters[0].ToLower())
        {
            case "re": case "add": AddFake(args); break;
            case "rm": case "del": Remove(args); break;
            case "ls": case "list": ListFake(args); break;
            case "fm": case "me": Follow(args); break;
            case "i": case "item": ShowInv(args); break;
            case "s": case "set": SetItem(args); break;
            case "sv": case "save": SaveRole(args); break;
            case "ap": case "load": LoadRole(args); break;
            case "rl": case "role": ListRoles(args); break;
            case "rs": case "reset": ResetData(args); break;
            // Тестовые/отладочные подкоманды: чат от имени фейка и статус фейков.
            case "chat": case "say":
                if (args.Parameters.Count >= 3 && int.TryParse(args.Parameters[1], out int ci) &&
                    ci >= 0 && ci < Fakes.Length && Fakes[ci] != null)
                {
                    string text = string.Join(" ", args.Parameters.Skip(2));
                    Fakes[ci]!.ChatText(text);
                    BotBridge.SubmitSyntheticChat(Fakes[ci]!.TSPlayer, text);
                }
                else SendMess(plr, $"yongfa: /{cmd} chat [suoyin] [wenben]");
                break;
            case "st": case "status":
                for (int i = 0; i < Fakes.Length; i++)
                {
                    var d = Fakes[i];
                    if (d == null) continue;
                    var tp = d.TSPlayer?.TPlayer;
                    Plugin.Log($"status slot={i} name='{d.TSPlayer?.Name}' active={d.Active} playing={d.IsPlaying} hold={d.HoldPosition} follow='{d.Follow?.Name}' pos={(tp != null ? $"({tp.position.X:0},{tp.position.Y:0})" : "?")} jumpFrames={d.JumpFrames}");
                }
                break;
            default: Help(plr); break;
        }
    }
    #endregion

    #region Примечание
    private static void AddFake(CommandArgs args)
    {
        var plr = args.Player;
        if (!RequireAdmin(plr)) return;

        // Примечание.
        if (args.Parameters.Count == 1)
        {
            if (!CreateOne())
            {
                SendMess(plr, "Не удалось создать бота. Проверьте свободные слоты и BotClient.");
                return;
            }
            SendMess(plr, "yichuangjianyigexinjiaren");

            SendMess(plr, "\n《ruguofaxianjiarenbudong》");
            SendMess(plr, "1.xiugaijiarenmima:/user password “mingzi” 123456");
            SendMess(plr, "2.querenwenjianneidemimayizhi，yiquebaoqizhengchangdenglu：");
            SendMess(plr, "denglumimaweizhi：tshock/jiarenchajian/jiaren/**.json");
            return;
        }

        // Примечание.
        if (args.Parameters.Count == 2 && args.Parameters[1].ToLower() == "all")
        {
            // Примечание.
            for (int i = 0; i < Fakes.Length; i++)
            {
                var existing = Fakes[i];
                if (existing != null)
                {
                    BotCmd.StopBodyFor(existing.TSPlayer?.Name ?? "");
                    existing.Close();
                }
                Fakes[i] = null;
            }
            foreach (string pendingName in HybridBodies.Names.ToArray())
            {
                HybridBodies.Remove(pendingName);
                BotCmd.StopBodyFor(pendingName);
            }

            // Примечание.
            var fakes = DummyInfo.LoadAll();
            int success = 0;
            foreach (var info in fakes)
            {
                // Примечание.
                if (TShock.Players.Any(p => p?.Name == info.Name))
                {
                    SendMess(plr, $"{info.Name} yizaixian，tiaoguochuangjian");
                    continue; // Примечание.
                }

                if (AddDummy(info))
                    success++;
            }
            SendMess(plr, $"chenggongchuangjian {success} / {fakes.Count} gejiaren");
            return;
        }

        // Примечание.
        if (args.Parameters.Count == 2 && int.TryParse(args.Parameters[1], out var index))
        {
            if (index < 0 || index >= Fakes.Length)
            {
                SendMess(plr, "jiarenbucunzai");
                return;
            }

            var fake = Fakes[index];
            if (fake == null || fake.Active)
            {
                SendMess(plr, "jiarenbucunzaihuoyijingjihuo");
                return;
            }

            fake.GameLoop("127.0.0.1", Netplay.ListenPort, TShock.Config.Settings.ServerPassword);
            SendMess(plr, $"yizhonglianjiaren #{index}");
            return;
        }

        // Примечание.
        if (args.Parameters.Count == 2)
        {
            string name = args.Parameters[1];

            // Примечание.
            if (TShock.Players.Any(p => p != null && p.Name == name) ||
                Fakes.Any(f => f?.TSPlayer?.Name == name && f.Active))
            {
                SendMess(plr, $"{name} yizaixian");
                return;
            }

            // Примечание.
            var info = DummyInfo.Load(name);
            if (info == null)
            {
                SendMess(plr, $"weizhaodaomingwei [{name}] dejiarenpeizhiwenjian");
                return;
            }

            if (!AddDummy(info))
            {
                SendMess(plr, $"Не удалось запустить бота '{name}'. Проверьте BotClient и свободные слоты.");
                return;
            }
            SendMess(plr, $"{name} zhengzailianjie...");
            return;
        }

        SendMess(plr, $"chuangjiandange: /{cmd} add \n" +
                      $"chuangjianquanbu: /{cmd} add all \n" +
                      $"zhidingzhonglian: /{cmd} re [suoyin] \n" +
                      $"zhidingdenglu: /{cmd} add [mingzi]");
    }
    #endregion

    #region Примечание
    private static void ListFake(CommandArgs args)
    {
        if (Fakes.Length == 0)
        {
            SendMess(args.Player, $"meiyouzhaodaohuoyuedejiaren");
            SendMess(args.Player, $"chuangjiandange: /{cmd} add \n" +
                                  $"chuangjianquanbu: /{cmd} add all \n" +
                                  $"zhidingzhonglian: /{cmd} re [suoyin] \n" +
                                  $"zhidingdenglu: /{cmd} add [mingzi]");
            return;
        }

        for (var i = 0; i < Fakes.Length; i++)
        {
            var dp = Fakes[i];
            if (dp?.TSPlayer != null && dp.TSPlayer.Active)
                SendMess(args.Player, $"[{i}].{dp.TSPlayer.Name} suoyin:{dp.PlayerSlot} zhuangtai:{dp.GetStatus()}");
        }
    }
    #endregion

    #region Примечание
    private static void Remove(CommandArgs args)
    {
        if (!RequireAdmin(args.Player)) return;
        if (args.Parameters.Count < 2)
        {
            SendMess(args.Player, $"yongfa: /{cmd} del suoyin\n" +
                                  $"huozhe: /{cmd} del all");
            return;
        }
        string param = args.Parameters[1].ToLower();

        if (param == "all")
        {
            // Примечание.
            var count = 0;
            for (int i = 0; i < Fakes.Length; i++)
            {
                if (Fakes[i] != null)
                {
                    var existing = Fakes[i]!;
                    BotCmd.StopBodyFor(existing.TSPlayer?.Name ?? "");
                    existing.Close();
                    Fakes[i] = null;
                    count++;
                }
            }
            foreach (string pendingName in HybridBodies.Names.ToArray())
            {
                HybridBodies.Remove(pendingName);
                BotCmd.StopBodyFor(pendingName);
                count++;
            }
            SendMess(args.Player, $"yiyichu{count}gejiaren");
            return;
        }

        if (!int.TryParse(param, out var index))
        {
            SendMess(args.Player, "qingshuruzhengquedexuhaohuo 'all'!");
            return;
        }
        if (index < 0 || index >= Fakes.Length)
        {
            SendMess(args.Player, "jiarenbucunzai!");
            return;
        }

        var fake = Fakes[index];
        if (fake == null || !fake.Active || !fake.IsPlaying)
        {
            SendMess(args.Player, "jiarenweijihuohuoweijinruyouxi!");
            return;
        }

        BotCmd.StopBodyFor(fake.TSPlayer?.Name ?? "");
        fake.Close();
        Fakes[index] = null;
        SendMess(args.Player, "jiarenyichuchenggong!");
    }
    #endregion

    #region Примечание
    private static void Follow(CommandArgs args)
    {
        var plr = args.Player;
        if (args.Parameters.Count < 2)
        {
            SendMess(plr, $"yongfa: /{cmd} me [suoyin|all]");
            return;
        }

        string param = args.Parameters[1].ToLower();

        // Примечание.
        if (param == "all")
        {
            List<string> names = new();
            for (int i = 0; i < Fakes.Length; i++)
            {
                var d = Fakes[i];
                if (d == null || !d.Active || !d.IsPlaying) continue;
                d.Follow = d.Follow == plr ? null : plr;
                names.Add(d.TSPlayer.Name);
            }

            SendMess(plr, names.Count <= 0 ? "meiyoukecaozuodejiaren" :
                    $"yiqiehuan {names.Count} gegensuizhuangtai:\n{string.Join(",", names)}");
            return;
        }

        // Примечание.
        if (!int.TryParse(param, out int idx) || idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
        {
            SendMess(plr, "wuxiaodejiarensuoyin");
            return;
        }

        var dummy = Fakes[idx];
        if (dummy == null || !dummy.Active || !dummy.IsPlaying)
        {
            SendMess(plr, "jiarenweijihuohuoweijinruyouxi");
            return;
        }

        dummy.Follow = dummy.Follow == plr ? null : plr;
        SendMess(plr, $"jiaren {dummy.TSPlayer.Name} xianzai{(dummy.Follow == plr ? "gensuini" : "tingzhigensui")}");
    }
    #endregion

    #region Примечание
    private static void ShowInv(CommandArgs args)
    {
        var plr = args.Player;
        if (args.Parameters.Count < 2 || !int.TryParse(args.Parameters[1], out var idx))
        {
            SendMess(plr, $"yongfa: /{cmd} i [suoyin]");
            return;
        }

        if (idx < 0 || idx >= Fakes.Length)
        {
            SendMess(plr, $"jiaren #{idx} bucunzai");
            return;
        }

        var fake = Fakes[idx];
        if (fake == null || !fake.Active || !fake.IsPlaying)
        {
            SendMess(plr, "jiarenweijinruyouxi");
            return;
        }

        var p = fake.TSPlayer.TPlayer;
        var sb = new StringBuilder();
        sb.AppendLine($"{p.name} dequanbuzhuangbei:");

        void AddRange(string title, int startSlot, int count, int maxPerLine = 8)
        {
            // Примечание.
            var items = new List<string>();
            for (int i = 0; i < count; i++)
            {
                int slot = startSlot + i;
                Item itm;
                try { itm = new PlayerItemSlotID.SlotReference(p, slot).Item; }
                catch { continue; }
                if (itm != null && !itm.IsAir && itm.stack > 0)
                {
                    items.Add($"{slot}.{ItemIcon(itm.type, itm.stack)}");
                }
            }

            // Примечание.
            if (items.Count == 0) return;

            // Примечание.
            sb.AppendLine($"\n[c/AD89D5:{title}:]");

            // Примечание.
            for (int i = 0; i < items.Count; i++)
            {
                sb.Append(items[i] + " ");
                if ((i + 1) % maxPerLine == 0) sb.AppendLine();
            }
            if (items.Count % maxPerLine != 0) sb.AppendLine();
        }

        AddRange("zhuyaobeibao", PlayerItemSlotID.Inventory0, 58, 10);
        AddRange("kuijiashipin", PlayerItemSlotID.Armor0, 20, 8);
        AddRange("gongjulanwei", PlayerItemSlotID.Misc0, 5, 5);

        var sel = p.inventory[p.selectedItem];
        if (!sel.IsAir)
            sb.Append($"\ndangqianshouchi: {ItemIcon(sel.type, sel.stack)}");

        SendMess(plr, sb.ToString());
    }
    #endregion

    #region Примечание
    public static bool CreateOne(TSPlayer? lookAt = null)
    {
        // Примечание.
        var all = DummyInfo.LoadAll();
        var Names = new HashSet<string>();
        foreach (var f in Fakes)
        {
            if (f?.TSPlayer != null && f.Active)
                Names.Add(f.TSPlayer.Name);
        }
        Names.UnionWith(HybridBodies.Names);
        FInfo? newInfo = null;
        foreach (var info in all)
        {
            if (!Names.Contains(info.Name))
            {
                newInfo = info;
                break;
            }
        }

        if (newInfo == null)
        {
            // Примечание.
            newInfo = new FInfo();
            newInfo.SetRandom(all.Count + 1);
        }

        // п.3 ТЗ: бот — копия игрока (внешность). Копируем look у игрока, вызвавшего /bot add.
        if (lookAt?.TPlayer != null)
        {
            newInfo.CopyLookFrom(lookAt.TPlayer);
            Plugin.Log($"[bot] appearance copied from '{lookAt.Name}' to '{newInfo.Name}'");
        }
        // новая регистрация: не оставляем общий DefPass из старого профиля
        try
        {
            var acc = TShock.UserAccounts.GetUserAccountByName(newInfo.Name);
            if (acc == null && (string.IsNullOrEmpty(newInfo.Password) || newInfo.Password == Config.DefPass))
                newInfo.Password = DummyInfo.GeneratePassword();
        }
        catch (Exception ex) { Plugin.LogError($"[bot] account check failed for '{newInfo.Name}'", ex); }
        DummyInfo.Save(newInfo);

        return AddDummy(newInfo);
    }

    private static bool AddDummy(FInfo f)
    {
        int slot = FindEmptySlot();
        if (slot == -1)
        {
            TShock.Log.ConsoleError("jiarenchajian: fuwuqiyimanren，wufachuangjianxinjiaren");
            return false;
        }

        var syncPlayer = new SyncPlayer
        {
            Hair = f.Hair,
            HairColor = f.HairColor,
            EyeColor = f.EyeColor,
            ShirtColor = f.ShirtColor,
            ShoeColor = f.ShoeColor,
            SkinColor = f.SkinColor,
            HairDye = f.HairDye,
            Name = f.Name,
            SkinVariant = f.SkinVariant,
            UnderShirtColor = f.UnderShirtColor,
            HideMisc = f.HideMisc,
            VoiceVariant = f.VoiceVariant,
            VoicePitchOffset = f.VoicePitchOffset,
        };

        var dp = new DummyPlayer(syncPlayer, f.UUID, f.Password, f.Team)
        {
            HoldPosition = Config.AutoStartHold,
            RoleLocked = f.RoleLocked,
            RoleTier = f.RoleLocked ? f.RoleTier : -1,
        };
        if (Config.HybridMode)
        {
            dp.UseExternalBody();
            HybridBodies.Add(dp);
            if (!BotCmd.StartBody(dp.Name))
            {
                HybridBodies.Remove(dp.Name);
                return false;
            }
            return true;
        }

        // Регистрируем обработчики до запуска сетевого цикла, чтобы не потерять
        // быстрые LoadPlayer/StartPlaying пакеты при подключении.
        dp.On<StartPlaying>(_ =>
        {
            StartingKit.Apply(dp);
        });

        dp.On<LoadPlayer>(p =>
        {
            Fakes[p.PlayerSlot] = dp;
        });

        try
        {
            dp.GameLoop("127.0.0.1", Netplay.ListenPort, TShock.Config.Settings.ServerPassword);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[fake] unable to start dummy '{dp.Name}'", ex);
            try { dp.Close(); } catch { }
            return false;
        }
    }
    #endregion

    #region Примечание
    private static void SetItem(CommandArgs args)
    {
        var plr = args.Player;
        if (!InGame(plr)) return;
        if (args.Parameters.Count < 2)
        {
            SendMess(plr, $"yongfa: /{cmd} s [suoyin] [caowei] \nhuozhe: /{cmd} s all [caowei]");
            ItemInfo(plr.TPlayer, plr.SelectedItem);
            return;
        }

        string firstParam = args.Parameters[1].ToLower();
        bool setAll = false;
        int idx = -1;
        int slot = -1;

        // Примечание.
        if (firstParam == "all")
        {
            setAll = true;
            if (args.Parameters.Count < 3 || !int.TryParse(args.Parameters[2], out slot))
            {
                SendMess(plr, $"yongfa: /{cmd} s all [caowei]");
                return;
            }
        }
        else
        {
            // Примечание.
            if (!int.TryParse(args.Parameters[1], out idx))
            {
                SendMess(plr, "wuxiaodejiarensuoyin");
                return;
            }
            if (idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
            {
                SendMess(plr, $"jiaren #{idx} bucunzai");
                return;
            }
            if (args.Parameters.Count >= 3 && !int.TryParse(args.Parameters[2], out slot))
            {
                SendMess(plr, "wuxiaodecaoweizhi");
                return;
            }
        }

        // Примечание.
        if (slot == -1)
            slot = PlayerItemSlotID.Inventory0 + plr.TPlayer.selectedItem;

        int maxBaseSlot = PlayerItemSlotID.MiscDye0 + 5; // Примечание.
        if (slot < 0 || slot >= maxBaseSlot)
        {
            SendMess(plr, $"caowei {slot} buketongbu（jinzhichizhubeibao/kuijia/ranliao/shipin/gongjulan）");
            return;
        }

        var item = plr.SelectedItem;
        if (item == null || item.IsAir)
        {
            SendMess(plr, "nishoushangmeiyouwupin");
            return;
        }

        if (setAll)
        {
            int cnt = 0;
            for (int i = 0; i < Fakes.Length; i++)
            {
                var fake = Fakes[i];
                if (fake != null && fake.Active && fake.IsPlaying)
                {
                    SetSlotItem(fake, slot, item);
                    cnt++;
                }
            }
            SendMess(plr, $"yijiangwupin {ItemIcon(item.type, item.stack)} shezhidao {cnt} gejiarencaowei {slot}");
            return;
        }
        else
        {
            var dp = Fakes[idx];
            if (dp == null || !dp.Active || !dp.IsPlaying)
            {
                SendMess(plr, "jiarenweijihuohuoweijinruyouxi");
                return;
            }
            SetSlotItem(dp, slot, item);
            SendMess(plr, $"yijiang {dp.TSPlayer.Name} decaowei [c/FA6866:{slot}] shezhiwei {ItemIcon(item.type, item.stack)}");
        }
    }
    #endregion

    #region Примечание
    private static void SaveRole(CommandArgs args)
    {
        var plr = args.Player;
        if (!InGame(plr)) return;
        if (args.Parameters.Count < 2)
        {
            SendMess(plr, $"yongfa: /{cmd} sv [jueseming]");
            SendMess(plr, $"yongfa: /{cmd} sv [jueseming] [jiejishu]");
            return;
        }
        string name = args.Parameters[1];
        var data = new FakeRole();

        // Примечание.
        int tier = -1; // Примечание.
        if (args.Parameters.Count >= 3 && int.TryParse(args.Parameters[2], out int Tier))
        {
            tier = Tier;
            data.Tier = tier;
        }

        var t = plr.TPlayer;

        void CopyToRole(Item[] src, int startSlotId)
        {
            for (int i = 0; i < src.Length; i++)
            {
                int slot = startSlotId + i;
                if (slot < data.Items.Length)
                {
                    var itm = src[i];
                    data.Items[slot] = new NetItem(itm.type, itm.stack, itm.prefix, itm.favorited);
                }
            }
        }

        // Примечание.
        CopyToRole(t.inventory, PlayerItemSlotID.Inventory0);
        CopyToRole(t.armor, PlayerItemSlotID.Armor0);
        CopyToRole(t.dye, PlayerItemSlotID.Dye0);
        CopyToRole(t.miscEquips, PlayerItemSlotID.Misc0);
        CopyToRole(t.miscDyes, PlayerItemSlotID.MiscDye0);

        // Примечание.
        if (PlayerItemSlotID.TrashItem < data.Items.Length)
            data.Items[PlayerItemSlotID.TrashItem] = new NetItem(t.trashItem.type, t.trashItem.stack, t.trashItem.prefix, t.trashItem.favorited);

        // Примечание.
        if (RoleMgr.Save(name, data))
            SendMess(plr, $"juese [{name}] yibaocun！");
        else
            SendMess(plr, "baocunshibai，qingjiancharizhi。");
    }
    #endregion

    #region Примечание
    private static void LoadRole(CommandArgs args)
    {
        var plr = args.Player;
        if (!InGame(plr)) return;
        if (args.Parameters.Count < 2)
        {
            SendMess(plr, $"shezhizhidingjiaren: /{cmd} ap jueseming suoyin");
            SendMess(plr, $"shezhisuoyoujiaren: /{cmd} ap jueseming all");
            SendMess(plr, $"jiangzijishezhiding: /{cmd} ap me suoyin");
            SendMess(plr, $"jiangzijishesuoyou: /{cmd} ap me all");
            return;
        }
        string roleName = args.Parameters[1];
        string idxStr = args.Parameters.Count >= 3 ? args.Parameters[2] : "";

        FakeRole? data;
        if (roleName.ToLower() == "me")
        {
            data = new FakeRole();
            var t = plr.TPlayer;
            void CopyToRole(Item[] src, int startSlotId)
            {
                for (int i = 0; i < src.Length; i++)
                {
                    int slot = startSlotId + i;
                    if (slot < data.Items.Length)
                    {
                        var itm = src[i];
                        data.Items[slot] = new NetItem(itm.type, itm.stack, itm.prefix, itm.favorited);
                    }
                }
            }
            CopyToRole(t.inventory, PlayerItemSlotID.Inventory0);
            CopyToRole(t.armor, PlayerItemSlotID.Armor0);
            CopyToRole(t.dye, PlayerItemSlotID.Dye0);
            CopyToRole(t.miscEquips, PlayerItemSlotID.Misc0);
            CopyToRole(t.miscDyes, PlayerItemSlotID.MiscDye0);
            if (PlayerItemSlotID.TrashItem < data.Items.Length)
                data.Items[PlayerItemSlotID.TrashItem] = new NetItem(t.trashItem.type, t.trashItem.stack, t.trashItem.prefix, t.trashItem.favorited);
        }
        else
        {
            data = RoleMgr.Load(roleName);
            if (data == null)
            {
                SendMess(plr, $"juese [{roleName}] bucunzai");
                return;
            }

            // Примечание.
            if (!CheckConds(data.Limit, plr.TPlayer))
            {
                SendMess(plr, $"juese [{roleName}] dejindu/huanjingxianzhiweimanzu，wufajiazai！");
                return;
            }
        }

        if (string.IsNullOrEmpty(idxStr))
        {
            SendMess(plr, "qingzhidingjiarensuoyinhuo 'all'");
            return;
        }

        if (idxStr.ToLower() == "all")
        {
            int cnt = 0;
            for (int i = 0; i < Fakes.Length; i++)
            {
                var fake = Fakes[i];
                if (fake != null && fake.Active && fake.IsPlaying)
                {
                    ApplyRole(fake, data.Items);
                    cnt++;
                }
            }
            SendMess(plr, $"yijiangjuese {roleName} yingyongdao {cnt} gejiaren");
        }
        else
        {
            if (!int.TryParse(idxStr, out var idx) || idx < 0 || idx >= Fakes.Length || Fakes[idx] == null)
            {
                SendMess(plr, $"jiaren #{idxStr} bucunzai");
                return;
            }
            var fake = Fakes[idx];
            if (fake == null || !fake.Active || !fake.IsPlaying)
            {
                SendMess(plr, "jiarenweijihuohuoweijinruyouxi");
                return;
            }

            ApplyRole(fake, data.Items);
            SendMess(plr, $"{fake.TSPlayer.Name} yijiazaijuese{(roleName == "me" ? "(nididangqianzhuangbei)" : $" [{roleName}]")}");
        }
    }
    #endregion

    #region Примечание
    private static void ListRoles(CommandArgs args)
    {
        var plr = args.Player;
        var names = RoleMgr.ListNames();
        if (names.Count == 0)
            SendMess(plr, "zanwujuese");
        else
            SendMess(plr, $"jueseliebiao: \n{string.Join(", ", names)}");
    }
    #endregion

    #region Примечание
    public static void ApplyRole(DummyPlayer dp, NetItem[] items)
    {
        if (items == null) return;
        // Примечание.
        int maxSlot = PlayerItemSlotID.MiscDye0 + 5; // Примечание.
        if (maxSlot > items.Length) maxSlot = items.Length;

        for (int slot = 0; slot < maxSlot; slot++)
        {
            var itm = items[slot];
            Item item = ContentSamples.ItemsByType[itm.NetId];

            // Примечание.
            if (itm.NetId <= 0 || item.sentry ||
                (item.summon && !item.noMelee && item.useStyle == 1))
            {
                dp.SendPacket(new SyncEquipment
                {
                    PlayerSlot = dp.PlayerSlot,
                    ItemSlot = (byte)slot,
                    Stack = 0,
                    Prefix = 0,
                    ItemType = 0,
                });
                continue;
            }

            dp.SendPacket(new SyncEquipment
            {
                PlayerSlot = dp.PlayerSlot,
                ItemSlot = (byte)slot,
                Stack = (short)itm.Stack,
                Prefix = (byte)itm.PrefixId,
                ItemType = (short)itm.NetId,
            });
        }

        // п.12 ТЗ: никакогоfuzhongshi — подбор предметов решается через ITEM pickup, а не блокировкой.
        dp.WeaponSlot = PickBestWeaponSlot(items);
        dp.VerifyEquipTicks = 30;
        dp.VerifyEquipRole = "role";
    }

    /// Примечание.
    /// Осознанный выбор оружия из роли: лучший по урону предмет горячей панели (слоты 0..9),
    /// исключая инструменты, стражей, посохи-призывы и хлысты-без-melee (их не носит ApplyRole).
    /// При равенстве урона — меньший слот. Если оружия нет — слот 0.
    /// Примечание.
    public static int PickBestWeaponSlot(NetItem[] items)
    {
        if (items == null) return 0;
        int bestSlot = 0, bestDmg = -1;
        int maxSlot = Math.Min(10, items.Length);
        for (int slot = 0; slot < maxSlot; slot++)
        {
            var itm = items[slot];
            if (itm.NetId <= 0) continue;
            Item item;
            try { item = ContentSamples.ItemsByType[itm.NetId]; }
            catch { continue; }
            if (item == null || item.type <= 0) continue;
            if (item.damage <= 0) continue;
            if (item.pick > 0 || item.axe > 0 || item.hammer > 0) continue; // инструменты, не оружие
            if (item.sentry) continue;
            if (item.summon && !item.noMelee && item.useStyle == 1) continue; // хлыст-призыв
            if (!(item.melee || item.ranged || item.magic || item.summon)) continue;
            if (item.damage > bestDmg)
            {
                bestDmg = item.damage;
                bestSlot = slot;
            }
        }
        return bestSlot;
    }
    #endregion

    #region Примечание
    public static void SetSlotItem(DummyPlayer dp, int slot, Item item)
    {
        // Примечание.
        if (item == null || item.IsAir || item.sentry ||
           (item.summon && !item.noMelee && item.useStyle == 1))
        {
            return;
        }

        // Примечание.
        int maxBaseSlot = PlayerItemSlotID.MiscDye0 + 5;
        if (slot < 0 || slot >= maxBaseSlot) return;

        var plr = dp.TSPlayer.TPlayer;
        if (plr != null)
        {
            try
            {
                var slotRef = new PlayerItemSlotID.SlotReference(plr, slot);
                slotRef.Item = item.Clone();
            }
            catch { /* Примечание. */ }
        }

        var pkt = new SyncEquipment
        {
            PlayerSlot = dp.PlayerSlot,
            ItemSlot = (byte)slot,
            Stack = (short)item.stack,
            Prefix = item.prefix,
            ItemType = (short)item.type
        };
        dp.SendPacket(pkt);
    }
    #endregion

    #region Примечание
    private static void ResetData(CommandArgs args)
    {
        var plr = args.Player;
        if (!IsAdmin(plr))
        {
            SendMess(plr, "nimeiyouquanxianzhixingcicaozuo！");
            return;
        }

        // Примечание.
        for (int i = 0; i < Fakes.Length; i++)
        {
            var f = Fakes[i];
            if (f != null)
            {
                BotCmd.StopBodyFor(f.TSPlayer?.Name ?? "");
                f.Close();
                Fakes[i] = null;
            }
        }

        foreach (string pendingName in HybridBodies.Names.ToArray())
        {
            HybridBodies.Remove(pendingName);
            BotCmd.StopBodyFor(pendingName);
        }

        // Примечание.
        var allAcc = TShock.UserAccounts.GetUserAccounts();
        var accs = allAcc.Where(a => a.Name.StartsWith(Config.Names)).ToList();
        foreach (var acc in accs)
            TShock.UserAccounts.RemoveUserAccount(acc);

        // Примечание.
        string dummyDir = Path.Combine(TShock.SavePath, PluginName, "jiaren");
        if (Directory.Exists(dummyDir))
            foreach (var f in Directory.GetFiles(dummyDir, "*.json")) File.Delete(f);

        // Примечание.
        string roleDir = Path.Combine(TShock.SavePath, PluginName, "juesemuban");
        if (Directory.Exists(roleDir))
            foreach (var f in Directory.GetFiles(roleDir, "*.json")) File.Delete(f);

        // Примечание.
        DummyInfo.SetDefault();

        // Примечание.
        BadSpots.Clear();
        ActiveNPCs.Clear();

        SendMess(plr, "yizhongzhisuoyoujiarenshujuhejuesemuban，bingqinglilejiarenzhanghu");
    }
    #endregion

    #region Примечание
    /// Примечание.
    /// Примечание.
    /// Примечание.
    /// Примечание.
    private static int FindEmptySlot()
    {
        for (int i = 254; i > 0; i--)
            if (Main.player[i] == null || !Main.player[i].active)
                return i;

        return -1;
    }
    #endregion

}
