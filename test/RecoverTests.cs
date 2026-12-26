using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SpicaUpdater.Tests
{
    static partial class EngineTests
    {
        // ---------- 被關掉之後還原 ----------

        static List<string> Points()
        {
            var points = new List<string>();
            using (var w = Full())
            {
                w.Tune = e => e.Fault = points.Add;
                Check.Eq(Outcome.Updated, w.Run(), "先跑一次完整的");
            }
            return points.Where(p => p != "checked").ToList();
        }

        static void Kill(World w, string at)
        {
            w.Tune = e => e.Fault = where => { if (where == at) throw new SimulatedKill(); };
            Check.Throws<SimulatedKill>(() => w.Run(), "在 " + at + " 被關掉");
            w.Tune = null;
        }

        [Test]
        static void 換檔每一步之後被關掉_recover後跟原本一樣()
        {
            var points = Points();
            Check.True(points.Contains("journal") && points.Contains("options") && points.Contains("list") && points.Count(p => p.StartsWith("half")) == 3,
                "每一步都有注入點：" + string.Join(",", points));
            foreach (var at in points)
                using (var w = Full())
                {
                    var before = w.Snapshot();
                    Kill(w, at);
                    Check.True(Engine.Recover(w.Game), "還原 " + at);
                    Check.Eq(before, w.Snapshot(), "跟原本一樣 " + at);
                    Check.True(Engine.Recover(w.Game), "再跑一次也一樣");
                    Check.Eq(before, w.Snapshot(), "重複還原 " + at);
                    Check.Eq(Outcome.Updated, w.Run(), "之後照常 " + at);
                    CheckUpdated(w);
                }
        }

        [Test]
        static void 還原到一半又被關掉_再還原一次()
        {
            foreach (var at in new[] { "half 4", "list" })
                for (int k = 0; ; k++)
                    using (var w = Full())
                    {
                        var before = w.Snapshot();
                        Kill(w, at);
                        int seen = 0;
                        bool killed = false;
                        try { Swapper.Recover(w.Game, where => { if (seen++ == k) throw new SimulatedKill(); }); }
                        catch (SimulatedKill) { killed = true; }
                        Check.True(Engine.Recover(w.Game), "第二次還原");
                        Check.Eq(before, w.Snapshot(), at + " 還原到第 " + k + " 步被關掉");
                        if (!killed) break;
                    }
        }

        [Test]
        static void 下次啟動先還原_斷網時也一樣_遊戲開著就先等()
        {
            using (var w = Full())
            {
                var before = w.Snapshot();
                Kill(w, "list");
                w.Host.Calls.Clear();
                w.Server.Route("manifest.json", n => new Reply { Drop = true });
                int polls = 0;
                w.Running = () => ++polls < 3;
                Check.Eq(Outcome.Offline, w.Run(), "斷網");
                Check.Eq(before, w.Snapshot(), "還是先還原了");
                Check.Eq("wait True,wait False", string.Join(",", w.Host.Calls), "等遊戲關掉");
                Kill2(w, before);
            }
        }

        static void Kill2(World w, string before)
        {
            w.Server.Route("manifest.json", n => new Reply { Body = Encoding.UTF8.GetBytes(w.List.Json()) });
            w.Running = () => false;
            Kill(w, "step 1");
            w.Settings.Paused = true;
            Check.Eq(Outcome.Paused, w.Run(), "暫停中");
            Check.Eq(before, w.Snapshot(), "暫停也要先還原");
        }

        [Test]
        static void 還原卡住時不往下做()
        {
            using (var w = Full())
            {
                var before = w.Snapshot();
                Kill(w, "list");
                using (new FileStream(Path.Combine(w.Game.Mods, "alpha-2.jar"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check.True(!Engine.Recover(w.Game), "還原不了要說");
                    Check.Eq(Outcome.Problem, w.Run(), "不能蓋掉 journal 往下做");
                    Check.True(File.Exists(Path.Combine(w.Game.Work, "journal.json")), "journal 留著");
                }
                Check.True(Engine.Recover(w.Game), "放開後還原完");
                Check.Eq(before, w.Snapshot(), "跟原本一樣");
            }
        }

        [Test]
        static void 還原不蓋掉玩家後來放的檔()
        {
            using (var w = Full())
            {
                Kill(w, "step 5");
                var mine = new byte[] { 1, 2, 3 };
                File.WriteAllBytes(Path.Combine(w.Game.Mods, "alpha-2.jar"), mine);
                Engine.Recover(w.Game);
                Check.Eq(Make.Sha(mine), Io.Sha256(Path.Combine(w.Game.Mods, "alpha-2.jar")), "不是我們放的就不動");
            }
        }

        // 換新版但檔名一樣：舊檔搬走、新檔放回同一個名字
        [Test]
        static void 同檔名換新版_每一步被關掉都還原得回來_也能還原上次更新()
        {
            Func<World> make = () =>
            {
                var w = new World();
                w.Have("alpha.jar", A1);
                w.Mod("alpha", "alpha.jar", A2);
                return w;
            };
            var points = new List<string>();
            using (var w = make())
            {
                var before = w.Snapshot();
                w.Tune = e => e.Fault = points.Add;
                Check.Eq(Outcome.Updated, w.Run(), "更新");
                w.Tune = null;
                Check.Eq(Make.Sha(A2), Io.Sha256(Path.Combine(w.Game.Mods, "alpha.jar")), "新版同名");
                Check.Eq(Outcome.Updated, w.Engine().RestoreLast(), "還原");
                Check.Eq(before, w.Snapshot(), "舊版回來");
            }
            foreach (var at in points.Where(p => p != "checked"))
                using (var w = make())
                {
                    var before = w.Snapshot();
                    Kill(w, at);
                    Check.True(Engine.Recover(w.Game), "還原 " + at);
                    Check.True(Engine.Recover(w.Game), "再一次");
                    Check.Eq(before, w.Snapshot(), "跟原本一樣 " + at);
                }
        }

        [Test]
        static void 被關掉後mods整個被刪掉_還是還原得了()
        {
            using (var w = Full())
            {
                Kill(w, "list");
                Directory.Delete(w.Game.Mods, true);
                Check.True(Engine.Recover(w.Game), "不會永遠卡住");
                Check.True(File.Exists(Path.Combine(w.Game.Mods, "alpha-舊版.jar")), "備份的搬回來");
            }
        }

        [Test]
        static void recover自己出錯也不丟例外()
        {
            using (var w = Full())
            {
                Kill(w, "list");
                var journal = Path.Combine(w.Game.Work, "journal.json");
                File.WriteAllText(journal, "{壞");
                using (new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check.True(!Engine.Recover(w.Game), "只回報不行");
            }
        }

        [Test]
        static void journal壞掉就擺一邊()
        {
            using (var w = Full())
            {
                Directory.CreateDirectory(w.Game.Work);
                File.WriteAllText(Path.Combine(w.Game.Work, "journal.json"), "{壞");
                Check.True(!Engine.Recover(w.Game), "回報");
                Check.True(File.Exists(Path.Combine(w.Game.Work, "journal.json.bad")), "留著給人看");
                Check.Eq(Outcome.Updated, w.Run(), "下次照常");
                File.WriteAllText(Path.Combine(w.Game.Work, "journal.json"), "{\"Steps\":[{\"From\":\"..\\\\..\\\\x\",\"To\":\"mods\\\\y\"}]}");
                Check.True(!Engine.Recover(w.Game), "跑到外面的路徑不照做");
            }
        }
    }
}
