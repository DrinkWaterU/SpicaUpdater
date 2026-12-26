using System;
using System.Collections.Generic;
using System.Linq;

namespace SpicaUpdater
{
    class Install
    {
        public ModEntry Entry;
        public string Target; // mods 裡的檔名
        public string From;   // null 表示要下載；否則是把這個關掉的檔打開
    }

    class PackChange
    {
        public ModEntry Download; // null 表示檔案已經是對的
        public string Name;
        public bool Append, Unapply;
    }

    class Plan
    {
        public readonly List<Install> Installs = new List<Install>();
        public readonly List<string> ToBackup = new List<string>(); // 完整路徑
        public readonly List<ModEntry> ManualMissing = new List<ModEntry>();
        public PackChange Pack;
        // 第一次決定的勾選，Engine 存起來
        public readonly Dictionary<string, bool> NewChoices = new Dictionary<string, bool>();
        public readonly List<string> Removed = new List<string>();
        public bool Empty { get { return Installs.Count == 0 && ToBackup.Count == 0 && ManualMissing.Count == 0 && Pack == null; } }
    }

    static class Planner
    {
        public static Plan Make(Manifest m, List<InstalledMod> mods, PackState pack, State s)
        {
            var plan = new Plan();
            var backup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<InstalledMod> move = x => { if (backup.Add(x.Path)) plan.ToBackup.Add(x.Path); };

            foreach (var rule in m.Remove)
            {
                if (!rule.Force && s.RemovedOnce.Contains(rule.Id)) continue;
                // 關掉的本來就不會載入，不用動
                var found = mods.Where(x => !x.Disabled && x.Id == rule.Id).ToList();
                if (found.Count == 0) continue;
                found.ForEach(move);
                plan.Removed.Add(rule.Id);
            }

            var wanted = new HashSet<string>();
            Action<ModEntry> require = e =>
            {
                if (!wanted.Add(e.Id)) return;
                // 占著清單檔名的壞檔留著遊戲就開不了；別的名字的壞檔不是我們的，不碰
                mods.Where(x => x.Id == null && x.Size >= 0 && string.Equals(x.Name, e.File, StringComparison.OrdinalIgnoreCase)
                    && !x.Matches(e) && JarInfo.Broken(x.Path)).ToList().ForEach(move);
                var copies = Copies(e, mods).Where(x => !backup.Contains(x.Path)).ToList();
                var on = copies.Where(x => !x.Disabled).ToList();
                var keep = on.OrderByDescending(x => string.Equals(x.Name, e.File, StringComparison.OrdinalIgnoreCase)).FirstOrDefault(x => x.Matches(e));
                if (e.Manual)
                {
                    // 只看有沒有，版本不同也不動
                    if (keep != null) copies.Where(x => x != keep).ToList().ForEach(move);
                    else if (on.Count == 0 && copies.Count > 0)
                        plan.Installs.Add(new Install { Entry = e, From = (copies.FirstOrDefault(x => x.Matches(e)) ?? copies[0]).Path });
                    else if (on.Count == 0 && s.ManualSkipped != m.Version) plan.ManualMissing.Add(e);
                    return;
                }
                if (keep == null)
                {
                    keep = copies.FirstOrDefault(x => x.Disabled && x.Matches(e));
                    plan.Installs.Add(new Install { Entry = e, From = keep == null ? null : keep.Path });
                }
                copies.Where(x => x != keep).ToList().ForEach(move);
            };

            foreach (var e in m.Mods) require(e);
            foreach (var o in m.Options)
            {
                if (!IsChosen(o, mods, s, plan.NewChoices)) continue;
                require(o.Main);
                o.Needs.ForEach(require);
            }
            // 放在最後：別的項目還要用的主檔不能移
            foreach (var o in m.Options.Where(o => s.PendingUncheck.Contains(o.Key) && !wanted.Contains(o.Main.Id)))
            {
                bool chosen;
                if (s.Choices.TryGetValue(o.Key, out chosen) && !chosen)
                    Copies(o.Main, mods).Where(x => !x.Disabled).ToList().ForEach(move);
            }

            NameTargets(plan, mods, backup);
            PlanPack(plan, m, pack, s, backup);
            return plan;
        }

        // 同代號，或內容一模一樣（清單代號寫錯時才不會每次都重裝一份）
        static IEnumerable<InstalledMod> Copies(ModEntry e, List<InstalledMod> mods)
        {
            return mods.Where(x => x.Id == e.Id || x.Matches(e));
        }

        // 這個選裝項目現在算不算有勾。「進階」頁也用它
        public static bool IsChosen(ModOption o, List<InstalledMod> mods, State s, Dictionary<string, bool> remember = null)
        {
            var copies = Copies(o.Main, mods).ToList();
            bool off = copies.Count > 0 && copies.All(x => x.Disabled);
            bool chosen;
            if (!s.Choices.TryGetValue(o.Key, out chosen))
            {
                chosen = copies.Count > 0 || o.Recommended;
                // 在啟動器關掉的不替他記，打開後就照常
                if (!off && remember != null) remember[o.Key] = chosen;
            }
            return chosen && (!off || s.PendingCheck.Contains(o.Key));
        }

        static void NameTargets(Plan plan, List<InstalledMod> mods, HashSet<string> backup)
        {
            var taken = new HashSet<string>(mods.Where(x => !backup.Contains(x.Path)).Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var i in plan.Installs)
            {
                var name = i.Entry.File;
                if (i.From != null)
                {
                    name = System.IO.Path.GetFileName(i.From);
                    name = name.Substring(0, name.Length - ModScan.DisabledSuffix.Length);
                }
                i.Target = FreeName(name, taken.Contains);
                taken.Add(i.Target);
            }
        }

        // 檔名被別的東西占住就改用 -spica
        public static string FreeName(string wanted, Func<string, bool> taken)
        {
            if (!taken(wanted)) return wanted;
            var stem = System.IO.Path.GetFileNameWithoutExtension(wanted);
            var ext = System.IO.Path.GetExtension(wanted);
            for (int n = 1; ; n++)
            {
                var name = stem + "-spica" + (n == 1 ? "" : n.ToString()) + ext;
                if (!taken(name)) return name;
            }
        }

        static void PlanPack(Plan plan, Manifest m, PackState pack, State s, HashSet<string> backup)
        {
            bool chosen;
            if (!s.Choices.TryGetValue(State.PackKey, out chosen)) { chosen = pack.Files.Count > 0; if (m.Pack != null) plan.NewChoices[State.PackKey] = chosen; }
            if (chosen && m.Pack != null)
            {
                var current = pack.Files.FirstOrDefault(f => string.Equals(f.Name, m.Pack.File, StringComparison.OrdinalIgnoreCase) && f.Matches(m.Pack));
                plan.ToBackup.AddRange(pack.Files.Where(f => f != current).Select(f => f.Path));
                var change = new PackChange
                {
                    Name = m.Pack.File,
                    Download = current == null ? m.Pack : null,
                    // 裝了沒套用的不幫他套用；剛勾選的才套用
                    Append = s.PendingCheck.Contains(State.PackKey) && pack.Applied.Count == 0
                };
                if (change.Download != null || change.Append || pack.Applied.Any(n => n != m.Pack.File)) plan.Pack = change;
            }
            else if (!chosen && s.PendingUncheck.Contains(State.PackKey))
            {
                plan.ToBackup.AddRange(pack.Files.Select(f => f.Path));
                if (pack.Applied.Count > 0) plan.Pack = new PackChange { Unapply = true };
            }
        }
    }
}
