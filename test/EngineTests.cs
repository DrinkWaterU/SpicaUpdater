using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SpicaUpdater.Tests
{
    // 任務 2：下載與換檔
    static partial class EngineTests
    {
        static readonly byte[] A1 = Make.Jar("alpha", "1"), A2 = Make.Jar("alpha", "2"), B = Make.Jar("beta", "1"), Gbase = Make.Jar("gamma", "1");
        static readonly byte[] Mine = Make.Jar("mymap", "1"), Citadel = Make.Jar("citadel", "1");
        static readonly byte[] Pack17 = { 17, 17 }, Pack18 = { 18, 18, 18 };
        static readonly byte[] Lang = Encoding.UTF8.GetBytes("{\"a\":\"繁中\"}");
        const string OldOptions = "version:3465\r\nresourcePacks:[\"vanilla\",\"file/SPICA-pack-v17.zip\",\"file/我的.zip\"]\r\n"
            + "incompatibleResourcePacks:[\"file/SPICA-pack-v17.zip\"]\r\nlang:zh_tw\r\n";

        static byte[] Gamma() { return PatchTests.Patch(Gbase, new string[0], "assets/g/lang/zh_tw.json", Encoding.UTF8.GetString(Lang)); }

        static void AddGamma(World w, byte[] final = null)
        {
            final = final ?? Gamma();
            var e = PatchTests.BaseEntry("gamma", "gamma.jar", final, Gbase, w.Offer("gamma-official.jar", Gbase), null, null,
                PatchTests.Add("assets/g/lang/zh_tw.json", Lang, w.Offer("zh_tw.json", Lang)));
            w.List.Mods.Add(e);
        }

        // 會用到每一種換檔步驟：移走、更新、打開、組裝、材質包、options.txt
        static World Full()
        {
            var w = new World();
            w.Have("citadel.jar", Citadel);
            w.Have("alpha-舊版.jar", A1);
            w.Have("beta.jar.disabled", B);
            w.Have("我的小地圖.jar", Mine);
            w.Have("說明.txt", Lang);
            w.HavePack("SPICA-pack-v17.zip", Pack17);
            w.HavePack("我的.zip", Mine);
            w.Options(OldOptions);
            w.Mod("alpha", "alpha-2.jar", A2);
            w.Mod("beta", "beta.jar", B);
            AddGamma(w);
            w.List.Drop("citadel", true).WithPack("SPICA-pack-v18.zip", Pack18, w.Offer("SPICA-pack-v18.zip", Pack18));
            return w;
        }

        static void CheckUpdated(World w)
        {
            Check.Eq("alpha-2.jar,beta.jar,gamma.jar,我的小地圖.jar,說明.txt", w.Mods(), "mods");
            Check.Eq(Make.Sha(Gamma()), Io.Sha256(Path.Combine(w.Game.Mods, "gamma.jar")), "組裝出來的");
            Check.True(File.Exists(Path.Combine(w.Game.Packs, "SPICA-pack-v18.zip")) && !File.Exists(Path.Combine(w.Game.Packs, "SPICA-pack-v17.zip")), "材質包");
            Check.Eq(Make.Sha(Mine), Io.Sha256(Path.Combine(w.Game.Packs, "我的.zip")), "玩家的材質包沒動");
            Check.Eq(OldOptions.Replace("v17", "v18"), w.OptionsText(), "options 只改材質包那一格");
        }

        [Test]
        static void 全部一起更新_玩家的檔不動()
        {
            using (var w = Full())
            {
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                CheckUpdated(w);
                Check.Eq("SPICA-pack-v17.zip,alpha-舊版.jar,citadel.jar", string.Join(",", w.Backups()), "備份");
                Check.Eq("begin 3", w.Host.Calls[0], "三個要下載");
                Check.Eq(w.List.Version, State.Load(w.Game).LastVersion, "記住版本");
                var staging = Path.Combine(w.Game.Work, "staging");
                Check.True(!Directory.Exists(staging) || Directory.GetFiles(staging).Length == 0, "暫存清掉");
                Check.True(!File.Exists(Path.Combine(w.Game.Work, "journal.json")), "journal 清掉");
                int before = w.Server.Requests;
                w.Host.Calls.Clear();
                Check.Eq(Outcome.Nothing, w.Run(), "第二次沒事");
                Check.Eq(before + 1, w.Server.Requests, "只抓清單");
                Check.Eq(0, w.Host.Calls.Count, "不打擾");
            }
        }

        static void Unchanged(World w, Outcome expected, string what)
        {
            var before = w.Snapshot();
            Check.Eq(expected, w.Run(), what);
            Check.Eq(before, w.Snapshot(), what + "：檔案不能變");
        }

        [Test]
        static void 斷網就放行()
        {
            using (var w = Full())
            {
                w.Server.Route("manifest.json", n => new Reply { Drop = true });
                Unchanged(w, Outcome.Offline, "斷線");
                w.Server.Route("manifest.json", n => new Reply { Status = 503 });
                Unchanged(w, Outcome.Offline, "503");
                w.Server.Route("manifest.json", n => new Reply { Status = 404 });
                Unchanged(w, Outcome.Offline, "404");
                Check.Eq(0, w.Host.Problems + w.Host.Calls.Count, "不打擾");
                w.Settings.ManifestUrl = "http://127.0.0.1:1/manifest.json";
                w.Http.ManifestTimeout = TimeSpan.FromMilliseconds(300);
                Unchanged(w, Outcome.Offline, "沒人在聽");
            }
        }

        [Test]
        static void 清單太慢就放行()
        {
            using (var w = Full())
            {
                w.Server.Route("manifest.json", n => new Reply { Delay = 5000, Body = Encoding.UTF8.GetBytes(w.List.Json()) });
                w.Http.ManifestTimeout = TimeSpan.FromMilliseconds(250);
                var watch = Stopwatch.StartNew();
                Unchanged(w, Outcome.Offline, "清單逾時");
                Check.True(watch.ElapsedMilliseconds < 2000, "沒有等伺服器");
                w.Http.ManifestTimeout = TimeSpan.FromSeconds(5);
                w.Tune = e => e.CheckBudget = TimeSpan.FromMilliseconds(250);
                Unchanged(w, Outcome.Offline, "總時限");
            }
        }

        [Test]
        static void 開視窗前的檢查超過時限就放行()
        {
            using (var w = Full())
            {
                w.Tune = e =>
                {
                    e.CheckBudget = TimeSpan.FromMilliseconds(300);
                    e.Fault = where => { if (where == "checked") Thread.Sleep(400); };
                };
                Unchanged(w, Outcome.Skipped, "時限");
                Check.Eq(0, w.Host.Calls.Count, "不開視窗");
            }
        }

        [Test]
        static void 清單壞掉或轉到不准的地方()
        {
            using (var w = Full())
            {
                w.Server.Serve("manifest.json", Encoding.UTF8.GetBytes("<html>請登入</html>"));
                Unchanged(w, Outcome.Problem, "不是清單");
                Check.Eq(1, w.Host.Problems, "告訴玩家");
                w.Server.Route("manifest.json", n => new Reply { Status = 302, Location = "https://evil.example.com/m.json" });
                Unchanged(w, Outcome.Offline, "不准的轉址");
                w.Server.Route("manifest.json", n => new Reply { Status = 302, Location = w.Server.Url("real.json") });
                w.Server.Serve("real.json", Encoding.UTF8.GetBytes(w.List.Json()));
                Check.Eq(Outcome.Updated, w.Run(), "准的轉址");
            }
        }

        [Test]
        static void 下載轉到不准的地方不換檔()
        {
            using (var w = Full())
            {
                w.Server.Route("alpha-2.jar", n => new Reply { Status = 302, Location = "http://example.com/a.jar" });
                Unchanged(w, Outcome.Problem, "轉址");
            }
        }

        [Test]
        static void 清單版本太新要先更新自己()
        {
            using (var w = Full())
            {
                w.List.Format = 2;
                Unchanged(w, Outcome.NeedUpdater, "format 2");
                Check.True(w.Last.Latest.NeedsNewerUpdater && w.Host.Problems == 0, "交給呼叫的人");
            }
        }

        [Test]
        static void 下載到一半斷掉_重試成功()
        {
            using (var w = Full())
            {
                w.Server.Route("alpha-2.jar", n => new Reply { Body = A2, Cut = n == 1 ? A2.Length / 2 : -1 });
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                CheckUpdated(w);
                Check.Eq(2, w.Server.Hits("alpha-2.jar"), "抓了兩次");
                Check.Eq(0, w.Host.Retries, "不用問");
            }
        }

        [Test]
        static void 下載卡住不動_重試成功()
        {
            using (var w = Full())
            {
                w.Server.Route("alpha-2.jar", n => new Reply { Body = A2, Stall = n == 1 });
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq(2, w.Server.Hits("alpha-2.jar"), "抓了兩次");
            }
        }

        [Test]
        static void 一直下載不到_重試三次才問_已抓好的不重抓()
        {
            using (var w = Full())
            {
                // 直接斷線的話 .NET 會自己偷偷再送一次，次數就數不準
                w.Server.Route("SPICA-pack-v18.zip", n => new Reply { Status = 503 });
                Unchanged(w, Outcome.Offline, "放棄");
                Check.Eq(4, w.Server.Hits("SPICA-pack-v18.zip"), "一次加重試三次");
                Check.Eq(1, w.Host.Retries, "只問一次");
                int alpha = w.Server.Hits("alpha-2.jar");
                w.Host.Retry = () => { w.Server.Serve("SPICA-pack-v18.zip", Pack18); return true; };
                Check.Eq(Outcome.Updated, w.Run(), "再試一次");
                CheckUpdated(w);
                Check.Eq(alpha, w.Server.Hits("alpha-2.jar"), "抓好的留著");
            }
        }

        [Test]
        static void 指紋不對就什麼都不換()
        {
            using (var w = Full())
            {
                var bad = (byte[])A2.Clone();
                bad[5] ^= 1;
                w.Server.Serve("alpha-2.jar", bad);
                Unchanged(w, Outcome.Problem, "指紋");
                Check.Eq(1, w.Host.Problems, "告訴玩家");
                w.Server.Serve("alpha-2.jar", A2.Concat(new byte[10]).ToArray());
                Unchanged(w, Outcome.Problem, "太大");
                w.Server.Serve("alpha-2.jar", A2);
                w.Server.Serve("zh_tw.json", new byte[Lang.Length]);
                Unchanged(w, Outcome.Problem, "add 指紋");
            }
        }

        [Test]
        static void 組裝結果對不上就什麼都不換()
        {
            using (var w = Full())
            {
                w.List.Mods.RemoveAt(2);
                AddGamma(w, A1.Concat(new byte[] { 7 }).ToArray());
                Unchanged(w, Outcome.Problem, "組裝");
                Check.Eq(1, w.Host.Problems, "告訴玩家");
                Check.Eq(1, w.Server.Hits("gamma-official.jar"), "不用重抓");
            }
        }

        [Test]
        static void 檔案被占用就全部還原()
        {
            using (var w = Full())
            {
                using (new FileStream(Path.Combine(w.Game.Mods, "alpha-舊版.jar"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    Unchanged(w, Outcome.Problem, "占用");
                Check.True(!File.Exists(Path.Combine(w.Game.Work, "journal.json")), "已經還原完");
                using (new FileStream(w.Game.Options, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Unchanged(w, Outcome.Problem, "options 占用");
                Check.Eq(Outcome.Updated, w.Run(), "放開後照常");
                CheckUpdated(w);
            }
        }

        [Test]
        static void 被防毒短暫占住就等一下()
        {
            using (var w = Full())
            {
                var held = new FileStream(Path.Combine(w.Game.Mods, "alpha-舊版.jar"), FileMode.Open, FileAccess.Read, FileShare.Read);
                Thread release = null;
                w.Tune = e => e.Fault = where =>
                {
                    if (where != "journal") return;
                    release = new Thread(() => { Thread.Sleep(350); held.Dispose(); });
                    release.Start();
                };
                Check.Eq(Outcome.Updated, w.Run(), "放開後接著換");
                release.Join();
                CheckUpdated(w);
            }
        }

        // 容易漏 4
        [Test]
        static void 磁碟寫入失敗就全部還原()
        {
            using (var w = Full())
            {
                Directory.CreateDirectory(w.Game.Work);
                var staging = Path.Combine(w.Game.Work, "staging");
                File.WriteAllText(staging, "占住");
                Unchanged(w, Outcome.Problem, "暫存寫不進去");
                File.Delete(staging);
                foreach (var error in new Exception[] { new IOException("磁碟滿"), new UnauthorizedAccessException("沒有權限") })
                    foreach (var at in new[] { "journal", "step 0", "half 4", "step 5", "options", "list" })
                    {
                        bool thrown = false;
                        w.Tune = e => e.Fault = where => { if (where == at) { thrown = true; throw error; } };
                        Unchanged(w, Outcome.Problem, at);
                        Check.True(thrown, "真的有走到 " + at);
                        Check.Eq(0, w.Backups().Length, "檔案都搬回來了");
                    }
                w.Tune = null;
                Check.Eq(Outcome.Updated, w.Run(), "之後照常");
                CheckUpdated(w);
            }
        }

        [Test]
        static void 退回舊版()
        {
            using (var w = new World())
            {
                w.Have("alpha-2.jar", A2);
                w.Mod("alpha", "alpha-1.jar", A1);
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq("alpha-1.jar", w.Mods(), "舊版");
            }
        }

        [Test]
        static void 改過檔名不重抓_兩份重複只留一份()
        {
            using (var w = new World())
            {
                w.Have("改過的名字.jar", A2);
                w.Mod("alpha", "alpha-2.jar", A2);
                Check.Eq(Outcome.Nothing, w.Run(), "改名");
                Check.Eq(0, w.Server.Hits("alpha-2.jar"), "不重抓");
                w.Have("alpha-1.jar", A1);
                Check.Eq(Outcome.Updated, w.Run(), "重複");
                Check.Eq("改過的名字.jar", w.Mods(), "留清單那版");
                Check.Eq("alpha-1.jar", string.Join(",", w.Backups()), "另一份在備份");
            }
        }

        [Test]
        static void 暫停和更新前先問()
        {
            using (var w = Full())
            {
                w.Settings.Paused = true;
                Unchanged(w, Outcome.Paused, "暫停");
                Check.Eq(0, w.Server.Requests, "不連網");
                w.Settings.Paused = false;
                w.Settings.AskFirst = true;
                w.Host.Ask = false;
                Unchanged(w, Outcome.Skipped, "玩家說不要");
                Check.Eq("ask", string.Join(",", w.Host.Calls), "只問");
                w.Host.Ask = true;
                Check.Eq(Outcome.Updated, w.Run(), "好");
            }
        }

        [Test]
        static void 這次先不要_下載中有效_開始換檔後不理()
        {
            using (var w = Full())
            {
                w.Host.OnProgress = (done, total, part) => w.Host.Skip = true;
                Unchanged(w, Outcome.Skipped, "下載中按");
                w.Host.Skip = false;
                w.Host.OnProgress = null;
                w.Server.Route("alpha-2.jar", n => new Reply { Body = A2, Stall = true });
                var staging = Path.Combine(w.Game.Work, "staging");
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                w.Http.StallTimeout = TimeSpan.FromSeconds(30);
                w.Host.OnProgress = (done, total, part) => { if (part > 0 && part < 1) w.Host.Skip = true; };
                var watch = Stopwatch.StartNew();
                Unchanged(w, Outcome.Skipped, "卡住時按");
                Check.True(watch.ElapsedMilliseconds < 3000, "按了就走");
                w.Host.Skip = false;
                w.Host.OnProgress = null;
                w.Server.Serve("alpha-2.jar", A2);
                w.Tune = e => e.Fault = where => { if (where == "journal") w.Host.Skip = true; };
                Check.Eq(Outcome.Updated, w.Run(), "換檔中按沒用");
                CheckUpdated(w);
            }
        }

        [Test]
        static void 外面取消就當這次不要()
        {
            using (var w = Full())
            {
                var cts = new CancellationTokenSource();
                w.Host.OnProgress = (done, total, part) => cts.Cancel();
                var before = w.Snapshot();
                Check.Eq(Outcome.Skipped, w.Engine().Run(cts.Token), "取消");
                Check.Eq(before, w.Snapshot(), "沒動");
                Check.Eq(0, w.Host.Problems, "不是問題");
            }
        }

        [Test]
        static void 遊戲開著先等_關掉後繼續()
        {
            using (var w = Full())
            {
                var before = w.Snapshot();
                int polls = 0;
                w.Running = () =>
                {
                    if (++polls == 3)
                    {
                        Check.Eq(before, w.Snapshot(), "開著時沒換");
                        w.Have("等的時候又放的.jar", A1); // 重新看過才換
                    }
                    return polls < 4;
                };
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq("begin 3,wait True,wait False", string.Join(",", w.Host.Calls), "順序");
                CheckUpdated(w);
            }
        }

        [Test]
        static void 等遊戲關掉時按先不要()
        {
            using (var w = Full())
            {
                w.Running = () => true;
                w.Host.OnWait = waiting => { if (waiting) w.Host.Skip = true; };
                Unchanged(w, Outcome.Skipped, "不等了");
            }
        }

        [Test]
        static void 同一個遊戲同時只跑一個()
        {
            using (var w = Full())
            {
                var entered = new ManualResetEvent(false);
                var release = new ManualResetEvent(false);
                w.Tune = e => e.Fault = where => { if (where == "journal") { entered.Set(); release.WaitOne(5000); } };
                var first = w.Engine();
                Outcome one = Outcome.Problem;
                var thread = new Thread(() => one = first.Run(CancellationToken.None));
                thread.Start();
                Check.True(entered.WaitOne(5000), "第一個進到換檔");
                w.Tune = null;
                w.Host.Skip = true;
                Check.Eq(Outcome.Skipped, w.Run(), "第二個不等了");
                w.Host.Skip = false;
                Check.True(Engine.Recover(w.Game), "recover 不插手");
                Check.True(File.Exists(Path.Combine(w.Game.Work, "journal.json")), "沒有被別人還原");
                // 第二個等到第一個做完才放行，遊戲才不會在換到一半時打開
                w.Host.Calls.Clear();
                w.Host.OnWait = waiting => { if (waiting) release.Set(); };
                w.Tune = e => e.OtherQuiet = TimeSpan.FromMilliseconds(50);
                Check.Eq(Outcome.Nothing, w.Run(), "等完發現已經是新的");
                Check.Eq("other True,other False", string.Join(",", w.Host.Calls.Where(c => c.StartsWith("other"))), "等的時候有畫面");
                thread.Join();
                Check.Eq(Outcome.Updated, one, "第一個做完");
                CheckUpdated(w);
            }
        }

        [Test]
        static void 遊戲不在就不建資料夾()
        {
            var host = new FakeHost();
            var game = new GamePaths(Path.Combine(Sandbox.Dir(), "不存在"));
            var engine = new Engine(game, new Settings { ManifestUrl = "http://127.0.0.1:1/m" }, host, World.FastHttp(), () => false);
            Check.Eq(Outcome.Problem, engine.Run(CancellationToken.None), "結果");
            Check.True(!Directory.Exists(game.Root), "不建");
        }

        // ---------- 手動下載 ----------

        static void ManualEntry(World w, string id, byte[] data)
        {
            w.List.Mod(id, id + ".jar", data, page: "https://www.curseforge.com/" + id);
        }

        [Test]
        static void 手動的檔出現後核對並放進去()
        {
            using (var w = new World())
            {
                ManualEntry(w, "beta", B);
                w.Mod("alpha", "alpha-2.jar", A2);
                w.Host.Manual = (m, arrived) =>
                {
                    Check.Eq("https://www.curseforge.com/beta", m.Page, "頁面");
                    Check.True(!arrived(), "還沒下載");
                    Check.True(File.Exists(Path.Combine(w.Game.Mods, "alpha-2.jar")), "別的不用等它");
                    Make.Put(w.Downloads, "別的.jar", new byte[B.Length]);
                    Check.True(!arrived(), "大小一樣內容不對");
                    Make.Put(w.Downloads, "beta (1).jar", B);
                    Check.True(arrived(), "到了");
                    return true;
                };
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq("alpha-2.jar,beta.jar", w.Mods(), "放進去");
                Check.True(File.Exists(Path.Combine(w.Downloads, "beta (1).jar")), "玩家下載的檔留著");
                Check.Eq("begin 2", w.Host.Calls[0], "兩個檔");
            }
        }

        [Test]
        static void 已經下載過就不用問()
        {
            using (var w = new World())
            {
                ManualEntry(w, "beta", B);
                Make.Put(w.Downloads, "beta.jar", B);
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.True(!w.Host.Calls.Any(c => c.StartsWith("manual")), "沒問");
                Check.Eq("beta.jar", w.Mods(), "放進去");
            }
        }

        [Test]
        static void 手動放棄_同一版不再問_下一版再問()
        {
            using (var w = new World())
            {
                ManualEntry(w, "beta", B);
                w.Mod("alpha", "alpha-2.jar", A2);
                Check.Eq(Outcome.Updated, w.Run(), "其他照更新");
                Check.Eq("alpha-2.jar", w.Mods(), "只有自動的");
                w.Host.Calls.Clear();
                Check.Eq(Outcome.Nothing, w.Run(), "不再問");
                Check.Eq(0, w.Host.Calls.Count, "安靜");
                w.List.Version = "2027-01-04.1";
                Check.Eq(Outcome.Skipped, w.Run(), "新版再問");
                Check.True(w.Host.Calls.Contains("manual beta"), "有問");
            }
        }

        [Test]
        static void 手動加組裝_抓到原版後組好再放()
        {
            using (var w = new World())
            {
                var final = Gamma();
                w.List.Mods.Add(PatchTests.BaseEntry("gamma", "gamma.jar", final, Gbase, null, "https://www.curseforge.com/gamma", null,
                    PatchTests.Add("assets/g/lang/zh_tw.json", Lang, w.Offer("zh_tw.json", Lang))));
                w.Host.Manual = (m, arrived) =>
                {
                    Check.Eq("https://www.curseforge.com/gamma", m.Page, "原版頁面");
                    Make.Put(w.Downloads, "final.jar", final);
                    Check.True(!arrived(), "要的是原版");
                    Make.Put(w.Downloads, "official.jar", Gbase);
                    return arrived();
                };
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq(Make.Sha(final), Io.Sha256(Path.Combine(w.Game.Mods, "gamma.jar")), "組好的");
                Check.Eq(Outcome.Nothing, w.Run(), "之後沒事");
            }
        }

        // ---------- options.txt 與材質包 ----------

        static World PackWorld(string options, bool haveOld = true)
        {
            var w = new World();
            if (haveOld) w.HavePack("SPICA-pack-v17.zip", Pack17);
            w.HavePack("SPICA-pack-v19-test.zip", Pack17);
            if (options != null) w.Options(options);
            w.List.WithPack("SPICA-pack-v18.zip", Pack18, w.Offer("SPICA-pack-v18.zip", Pack18));
            return w;
        }

        [Test]
        static void options_沒套用的不幫忙套用_位元組不變()
        {
            var text = "\uFEFFversion:1\nresourcePacks:[\"vanilla\",\"file/中文 包.zip\"]\nkey:值";
            using (var w = PackWorld(text))
            {
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq(text, w.OptionsText(), "一個位元組都沒動");
                Check.True(File.Exists(Path.Combine(w.Game.Packs, "SPICA-pack-v19-test.zip")), "測試包不碰");
            }
        }

        [Test]
        static void options_第一次勾選加在最後面()
        {
            var text = "version:1\r\nresourcePacks:[\"vanilla\",\"file/a.zip\"]\r\nincompatibleResourcePacks:[]\r\nkey:值\r\n";
            using (var w = PackWorld(text, false))
            {
                var s = new State();
                s.Choose(State.PackKey, true);
                s.Save(w.Game);
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq(text.Replace("\"file/a.zip\"]", "\"file/a.zip\",\"file/SPICA-pack-v18.zip\"]"), w.OptionsText(), "加在最後");
                Check.Eq(0, State.Load(w.Game).PendingCheck.Count, "套用過了");
            }
        }

        [Test]
        static void options_沒有那一行或沒有檔()
        {
            var text = "version:1\r\nkey:v";
            using (var w = PackWorld(text, false))
            {
                var s = new State();
                s.Choose(State.PackKey, true);
                s.Save(w.Game);
                var before = w.Snapshot();
                Kill(w, "list");
                Engine.Recover(w.Game);
                Check.Eq(before, w.Snapshot(), "加的那行拿得乾淨");
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq(text + "\r\nresourcePacks:[\"vanilla\",\"mod_resources\",\"file/SPICA-pack-v18.zip\"]", w.OptionsText(), "補一行");
            }
            using (var w = PackWorld(null))
            {
                Check.Eq(Outcome.Updated, w.Run(), "沒有 options");
                Check.True(!File.Exists(w.Game.Options), "不替遊戲建");
            }
        }

        [Test]
        static void options_唯讀的也改得了_改完還是唯讀()
        {
            using (var w = PackWorld(OldOptions))
            {
                File.SetAttributes(w.Game.Options, FileAttributes.ReadOnly);
                try
                {
                    Check.Eq(Outcome.Updated, w.Run(), "更新");
                    Check.Eq(OldOptions.Replace("v17", "v18"), w.OptionsText(), "只改那一格");
                    Check.True((File.GetAttributes(w.Game.Options) & FileAttributes.ReadOnly) != 0, "還是唯讀");
                    Check.Eq(Outcome.Nothing, w.Run(), "不會每次都更新");
                }
                finally { File.SetAttributes(w.Game.Options, FileAttributes.Normal); }
            }
        }

        [Test]
        static void options_兩個舊版只留一格_取消勾選拿掉()
        {
            using (var w = PackWorld("resourcePacks:[\"file/SPICA-pack-v16.zip\",\"vanilla\",\"file/SPICA-pack-v17.zip\",\"file/b.zip\"]\r\n"))
            {
                Check.Eq(Outcome.Updated, w.Run(), "結果");
                Check.Eq("resourcePacks:[\"vanilla\",\"file/SPICA-pack-v18.zip\",\"file/b.zip\"]\r\n", w.OptionsText(), "原本的位置");
                var s = State.Load(w.Game);
                s.Choose(State.PackKey, false);
                s.Save(w.Game);
                Check.Eq(Outcome.Updated, w.Run(), "取消");
                Check.Eq("resourcePacks:[\"vanilla\",\"file/b.zip\"]\r\n", w.OptionsText(), "拿掉");
                Check.True(!File.Exists(Path.Combine(w.Game.Packs, "SPICA-pack-v18.zip")), "移到備份");
            }
        }

        // ---------- 備份與還原上次更新 ----------

        [Test]
        static void 備份只清自己下載過又超過兩次的()
        {
            using (var w = new World())
            {
                w.Have("alpha-我原本的.jar", A1);
                for (int n = 2; n <= 6; n++)
                {
                    w.List = new M { Version = "v" + n };
                    w.Mod("alpha", "alpha-" + n + ".jar", Make.Jar("alpha", "" + n));
                    Check.Eq(Outcome.Updated, w.Run(), "第 " + n + " 版");
                }
                Check.Eq("alpha-4.jar,alpha-5.jar,alpha-我原本的.jar", string.Join(",", w.Backups()), "留最近兩次和玩家原本的");
            }
        }

        [Test]
        static void 還原上次更新_同一版不再裝_下一版照常()
        {
            using (var w = Full())
            {
                Check.Eq(Outcome.Nothing, w.Engine().RestoreLast(), "還沒更新過");
                var before = w.Snapshot();
                w.Run();
                var after = w.Snapshot();
                Check.Eq(Outcome.Updated, w.Engine().RestoreLast(), "還原");
                Check.Eq(before, w.Snapshot(), "跟原本一樣");
                Check.Eq(Outcome.Nothing, w.Run(), "同一版不再裝");
                Check.Eq(before, w.Snapshot(), "沒動");
                Check.Eq(Outcome.Nothing, w.Engine().RestoreLast(), "不能再往前退");
                w.List.Version = "2027-01-05.1";
                Check.Eq(Outcome.Updated, w.Run(), "下一版照常");
                Check.Eq(after, w.Snapshot(), "又是新的");
            }
        }

        // 容易漏 5
        [Test]
        static void 還原後的只移一次_下一版還是會移()
        {
            using (var w = new World())
            {
                w.Have("citadel.jar", Citadel);
                w.List.Drop("citadel");
                Check.Eq(Outcome.Updated, w.Run(), "移走");
                Check.Eq(Outcome.Updated, w.Engine().RestoreLast(), "還原");
                Check.Eq(Outcome.Nothing, w.Run(), "同一版擋住");
                Check.Eq("citadel.jar", w.Mods(), "沒被更新回去");
                w.List.Version = "2027-01-05.1";
                Check.Eq(Outcome.Updated, w.Run(), "下一版");
                w.Have("citadel.jar", Citadel);
                w.List.Version = "2027-01-06.1";
                Check.Eq(Outcome.Nothing, w.Run(), "玩家自己放回去就不再動");
            }
        }

        [Test]
        static void 還原到一半被關掉_回到更新後的樣子()
        {
            using (var w = Full())
            {
                w.Run();
                var after = w.Snapshot();
                w.Tune = e => e.Fault = where => { if (where == "step 2") throw new SimulatedKill(); };
                Check.Throws<SimulatedKill>(() => w.Engine().RestoreLast(), "被關掉");
                Check.True(Engine.Recover(w.Game), "還原");
                Check.Eq(after, w.Snapshot(), "不會停在一半");
                w.Tune = null;
                Check.Eq(Outcome.Nothing, w.Run(), "按過還原，同一版不再動");
                Check.Eq(after, w.Snapshot(), "沒動");
            }
        }

        [Test]
        static void 紀錄檔超過1MB換新()
        {
            var g = Sandbox.Game();
            Io.Log(g, new string('a', 1 << 20));
            Io.Log(g, "新的");
            var path = Path.Combine(g.Work, "updater.log");
            Check.True(new FileInfo(path).Length < 200 && File.ReadAllText(path).Contains("新的"), "換新");
        }
    }
}
