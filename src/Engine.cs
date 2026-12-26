using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpicaUpdater
{
    interface IHost
    {
        void Begin(IList<string> notes, int files);
        void Progress(int done, int total, double part);
        bool SkipRequested { get; }
        bool AskFirst(IList<string> notes);
        void WaitGameClosed(bool waiting);
        void WaitOther(bool waiting);                 // 另一個更新器正在更新同一個遊戲
        bool RetryNetwork();                          // false＝先玩
        bool ManualFile(ModEntry m, Func<bool> arrived); // 開 m.Page，一直問 arrived 直到 true；false＝放棄
        void Problem();
    }

    // NeedUpdater：清單格式太新，呼叫的人用 Latest.Updater 更新自己
    enum Outcome { Nothing, Updated, Skipped, Offline, Paused, Problem, NeedUpdater }

#if TEST
    // 模擬程式被直接關掉：不做任何收拾
    class SimulatedKill : Exception { }
#endif

    // 同一個遊戲同時只讓一個行程動
    class Gate : IDisposable
    {
        readonly Mutex mutex;
        Gate(Mutex m) { mutex = m; }

        public static Gate TryEnter(GamePaths game)
        {
            var mutex = new Mutex(false, "SpicaUpdater-" + Io.Hash(game.Root.ToLowerInvariant()));
            bool got;
            try { got = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { got = true; }
            if (got) return new Gate(mutex);
            mutex.Dispose();
            return null;
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    // Run、RestoreLast 要在同一條執行緒跑完（用 Mutex）
    class Engine
    {
        readonly GamePaths game;
        readonly Settings settings;
        readonly IHost host;
        readonly Http http;
        readonly Func<bool> gameRunning;

        public TimeSpan CheckBudget = TimeSpan.FromSeconds(10); // 還沒開視窗前最多花多久
        public TimeSpan GamePoll = TimeSpan.FromSeconds(1);
        public TimeSpan OtherQuiet = TimeSpan.FromSeconds(2); // 等別的更新器多久才開視窗
        public Func<Manifest, bool> Accepts;                  // 不能確定是斯碧卡的遊戲才給
        public Manifest Latest { get; private set; }
#if TEST
        public Action<string> Fault;
#endif

        public Engine(GamePaths game, Settings settings, IHost host, Http http, Func<bool> gameRunning)
        {
            this.game = game;
            this.settings = settings;
            this.host = host;
            this.http = http;
            this.gameRunning = gameRunning;
        }

        void Point(string where)
        {
#if TEST
            if (Fault != null) Fault(where);
#endif
        }

        static bool Fatal(Exception e)
        {
#if TEST
            return e is SimulatedKill;
#else
            return false;
#endif
        }

        // 包在外面那一層叫的；別人正在換就不插手。不丟例外
        public static bool Recover(GamePaths game)
        {
            try
            {
                if (!File.Exists(Swapper.JournalPath(game))) return true;
                using (var gate = Gate.TryEnter(game))
                    return gate == null || Swapper.Recover(game, where => { });
            }
            catch (Exception e) when (!Fatal(e))
            {
                Io.Log(game, "還原不了：" + e);
                return false;
            }
        }

        public Outcome Run(CancellationToken ct) { return Guarded(() => Update(ct), ct); }

        public Outcome RestoreLast() { return Guarded(Restore, CancellationToken.None); }

        // 不管出什麼事，離開前都把模組還原成完整的狀態
        Outcome Guarded(Func<Outcome> work, CancellationToken ct)
        {
            if (!Directory.Exists(game.Root))
            {
                host.Problem();
                return Outcome.Problem;
            }
            try
            {
                using (var gate = Enter(ct))
                {
                    if (gate == null) return Outcome.Skipped;
                    try { return work(); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        Swapper.Recover(game, Point);
                        return Outcome.Skipped;
                    }
                    catch (Exception e) when (!Fatal(e))
                    {
                        Io.Log(game, "沒更新到：" + e);
                        Swapper.Recover(game, Point);
                        host.Problem();
                        return Outcome.Problem;
                    }
                }
            }
            catch (Exception e) when (!Fatal(e))
            {
                // 連還原都出錯
                Io.Log(game, "沒更新到：" + e);
                host.Problem();
                return Outcome.Problem;
            }
        }

        // 別人正在更新就等它做完：直接放行的話，遊戲會在換到一半時打開。玩家不等了回 null
        Gate Enter(CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            bool shown = false;
            try
            {
                while (true)
                {
                    var gate = Gate.TryEnter(game);
                    if (gate != null || Stop(ct)) return gate;
                    if (!shown && watch.Elapsed >= OtherQuiet)
                    {
                        shown = true;
                        host.WaitOther(true);
                    }
                    ct.WaitHandle.WaitOne(100);
                }
            }
            finally { if (shown) host.WaitOther(false); }
        }

        // 有上次沒做完的要先還原；遊戲開著就等。回傳 false 表示玩家不等了
        bool RecoverFirst(CancellationToken ct)
        {
            if (!File.Exists(Swapper.JournalPath(game))) return true;
            if (!WaitGameClosed(ct)) return false;
            if (!Swapper.Recover(game, Point)) throw new IOException("上次沒做完的還原不了");
            return true;
        }

        bool Stop(CancellationToken ct) { return host.SkipRequested || ct.IsCancellationRequested; }

        bool WaitGameClosed(CancellationToken ct)
        {
            if (!gameRunning()) return true;
            host.WaitGameClosed(true);
            try
            {
                do
                {
                    if (Stop(ct)) return false;
                    ct.WaitHandle.WaitOne(GamePoll);
                } while (gameRunning());
                return true;
            }
            finally { host.WaitGameClosed(false); }
        }

        Outcome Update(CancellationToken ct)
        {
            if (!RecoverFirst(ct)) return Outcome.Skipped;
            if (settings.Paused) return Outcome.Paused;
            var state = State.Load(game);

            Manifest m;
            HashCache cache;
            Plan plan;
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                budget.CancelAfter(CheckBudget);
                string json;
                try { json = http.GetText(settings.ManifestUrl, budget.Token); }
                catch (Exception e) when (e is NetworkException || e is ContentException || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    Io.Log(game, "抓不到清單：" + e.Message);
                    return Outcome.Offline;
                }
                Latest = m = Manifest.Parse(json);
                if (m.NeedsNewerUpdater) return Outcome.NeedUpdater;
                if (m.Version == state.SkipVersion || (Accepts != null && !Accepts(m))) return Outcome.Nothing;
                Point("checked");

                cache = HashCache.Load(game);
                cache.Cancel = budget.Token;
                try { plan = MakePlan(m, state, cache); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome.Skipped; }
                finally { cache.Save(); } // 超過時限也留著算好的，下次比較快
                cache.Cancel = ct;
            }
            foreach (var choice in plan.NewChoices) state.Choices[choice.Key] = choice.Value;

            if (plan.Empty)
            {
                Commit(state, m, plan.Removed, null);
                return Outcome.Nothing;
            }
            if (settings.AskFirst && !host.AskFirst(m.Notes)) return Outcome.Skipped;

            host.Begin(m.Notes, Downloads(plan).Count + plan.ManualMissing.Count);
            var stopped = Fetch(plan, ct);
            if (stopped != null) return stopped.Value;
            if (!WaitGameClosed(ct)) return Outcome.Skipped;
            // 下載和等待的時候玩家可能動過，重新看一次
            plan = MakePlan(m, state, cache);
            cache.Save();
            stopped = Fetch(plan, ct);
            if (stopped != null) return stopped.Value;
            if (Stop(ct)) return Outcome.Skipped;

            // 從這裡開始不再理「這次先不要」
            string folder = null;
            if (plan.Installs.Count > 0 || plan.ToBackup.Count > 0 || plan.Pack != null)
            {
                folder = NewBackupFolder();
                var journal = Steps(plan, m, folder);
                // 先記「這些是我們下載的」，多記沒有壞處
                state.OwnedSha.UnionWith(Downloads(plan).Select(e => e.Sha256));
                state.Save(game);
                Swapper.Apply(game, journal, Point);
                Commit(state, m, plan.Removed, folder);
                Io.Log(game, "更新到 " + m.Version + "：放進 " + string.Join("、", journal.Steps.Where(s => s.Sha != null).Select(s => s.To))
                    + "；移到備份 " + plan.ToBackup.Count + " 個");
            }
            bool updated = folder != null;

            // 要玩家自己下載的放最後，不擋住其他更新
            var outcome = Manual(m, plan, state, cache, ref folder, ct);
            if (folder != null) updated = true;
            Commit(state, m, plan.Removed, folder);
            if (updated) Prune(state);
            Clean();
            return updated ? Outcome.Updated : outcome;
        }

        Plan MakePlan(Manifest m, State state, HashCache cache)
        {
            return Planner.Make(m, ModScan.Scan(game.Mods, cache), PackState.Read(game, cache), state);
        }

        static List<ModEntry> Downloads(Plan plan)
        {
            var list = plan.Installs.Where(i => i.From == null).Select(i => i.Entry).ToList();
            if (plan.Pack != null && plan.Pack.Download != null) list.Add(plan.Pack.Download);
            return list;
        }

        Outcome? Fetch(Plan plan, CancellationToken ct)
        {
            var list = Downloads(plan);
            int total = list.Count + plan.ManualMissing.Count;
            for (int done = 0; done < list.Count; done++)
            {
                var entry = list[done];
                int n = done;
                double shown = -1;
                host.Progress(n, total, 0);
                var stopped = Retry(() => Downloader.Fetch(http, entry, Downloader.Dir(game), part =>
                {
                    if (part - shown < 0.01 && part < 1) return;
                    shown = part;
                    host.Progress(n, total, part);
                }, () => host.SkipRequested, ct), ct);
                if (stopped != null) return stopped;
            }
            if (list.Count > 0) host.Progress(list.Count, total, 0);
            return null;
        }

        // 回傳 null 表示做完了
        Outcome? Retry(Action get, CancellationToken ct)
        {
            for (int tries = 0; ; )
            {
                if (Stop(ct)) return Outcome.Skipped;
                try
                {
                    get();
                    return null;
                }
                catch (OperationCanceledException) { return Outcome.Skipped; }
                catch (NetworkException e)
                {
                    Io.Log(game, "下載中斷：" + e.Message);
                    if (++tries > http.Retries)
                    {
                        if (!host.RetryNetwork()) return Outcome.Offline;
                        tries = 0;
                        continue;
                    }
                }
                catch (ContentException e)
                {
                    Io.Log(game, "下載的東西不對：" + e.Message);
                    if (++tries > http.Retries) throw;
                }
                ct.WaitHandle.WaitOne(http.RetryDelay);
            }
        }

        // 名字照時間排得出新舊：同一秒的接在最大的號碼後面，清掉的舊號碼不重用
        string NewBackupFolder()
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var root = Path.Combine(game.Work, "backup");
            var used = !Directory.Exists(root) ? new int[0] : Directory.GetDirectories(root, stamp + "*")
                .Select(d => Path.GetFileName(d).Length == stamp.Length ? 1 : int.Parse(Path.GetFileName(d).Substring(stamp.Length + 1))).ToArray();
            var name = used.Length == 0 ? stamp : stamp + "-" + (used.Max() + 1).ToString("00");
            return Swapper.Relative(game, Path.Combine(root, name));
        }

        Journal Steps(Plan plan, Manifest m, string folder)
        {
            var journal = new Journal { Folder = folder, Version = m.Version, Removed = plan.Removed };
            var mods = Swapper.Relative(game, game.Mods);
            var packs = Swapper.Relative(game, game.Packs);
            var staging = Swapper.Relative(game, Downloader.Dir(game));
            foreach (var path in plan.ToBackup)
            {
                var from = Swapper.Relative(game, path);
                journal.Steps.Add(new Step { From = from, To = folder + "\\" + from });
            }
            foreach (var i in plan.Installs.Where(i => i.From != null))
                journal.Steps.Add(new Step { From = Swapper.Relative(game, i.From), To = mods + "\\" + i.Target });
            foreach (var i in plan.Installs.Where(i => i.From == null))
                journal.Steps.Add(new Step { From = staging + "\\" + i.Entry.Sha256, To = mods + "\\" + i.Target, Sha = i.Entry.Sha256 });
            if (plan.Pack != null)
            {
                if (plan.Pack.Download != null)
                    journal.Steps.Add(new Step { From = staging + "\\" + plan.Pack.Download.Sha256, To = packs + "\\" + plan.Pack.Name, Sha = plan.Pack.Download.Sha256 });
                journal.Options = OptionsFile.Edits(game.Options, plan.Pack);
            }
            return journal;
        }

        void Commit(State state, Manifest m, IEnumerable<string> removed, string folder)
        {
            state.RemovedOnce.UnionWith(removed);
            // 清單不再要移走的就忘掉，下次又列進去時要能再移一次
            state.RemovedOnce.IntersectWith(m.Remove.Select(r => r.Id));
            state.PendingCheck.Clear();
            state.PendingUncheck.Clear();
            state.LastVersion = m.Version;
            if (folder != null) state.LastBackup = Path.GetFileName(folder);
            state.Save(game);
        }

        // 一個一個問玩家自己下載的檔；放棄的話同一版不再問
        Outcome Manual(Manifest m, Plan plan, State state, HashCache cache, ref string folder, CancellationToken ct)
        {
            var dir = Downloader.Dir(game);
            var result = Outcome.Skipped;
            foreach (var e in plan.ManualMissing)
            {
                if (Stop(ct)) break;
                var entry = e;
                // 要放進 jar 的檔先抓好，網路有問題不要等玩家下載完才說
                var stopped = Retry(() => Downloader.FetchAdds(http, entry, dir, n => { }, () => host.SkipRequested, ct), ct);
                if (stopped == Outcome.Skipped) break;
                if (stopped != null)
                {
                    result = stopped.Value;
                    continue;
                }
                var sha = e.Base == null ? e.Sha256 : e.Base.Sha256;
                var size = e.Base == null ? e.Size : e.Base.Size;
                Func<bool> arrived = () => Downloader.TakeFromFolder(settings.DownloadsDir, sha, size, dir);
                if (!arrived() && !(host.ManualFile(e, arrived) && arrived()))
                {
                    if (!Stop(ct)) state.ManualSkipped = m.Version;
                    break;
                }
                if (e.Base != null) Downloader.Assemble(e, dir);
                if (!WaitGameClosed(ct)) break;
                // 等的時候玩家自己放進 mods 了就不用了
                if (!MakePlan(m, state, cache).ManualMissing.Any(x => x.Id == entry.Id)) continue;

                var name = Planner.FreeName(e.File, n => File.Exists(Path.Combine(game.Mods, n)) || Directory.Exists(Path.Combine(game.Mods, n)));
                if (folder == null) folder = NewBackupFolder();
                var journal = new Journal { Folder = folder, Version = m.Version };
                journal.Steps.Add(new Step
                {
                    From = Swapper.Relative(game, Path.Combine(dir, e.Sha256)),
                    To = Swapper.Relative(game, Path.Combine(game.Mods, name)),
                    Sha = e.Sha256
                });
                Directory.CreateDirectory(game.Mods);
                state.OwnedSha.Add(e.Sha256);
                state.Save(game);
                Swapper.Apply(game, journal, Point);
                Io.Log(game, "放進玩家下載的 " + name);
            }
            return result;
        }

        // 更新器下載過的舊檔只留最近 2 次；玩家原本的檔一直留著
        void Prune(State state)
        {
            var root = Path.Combine(game.Work, "backup");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.Ordinal).Skip(2))
            {
                if (Path.GetFileName(dir) == state.LastBackup) continue;
                try
                {
                    var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "list.json").ToList();
                    var ours = files.Where(f => state.OwnedSha.Contains(Io.Sha256(f))).ToList();
                    ours.ForEach(File.Delete);
                    if (ours.Count == files.Count) Directory.Delete(dir, true);
                }
                catch (IOException e) { Io.Log(game, "清備份：" + e.Message); }
                catch (UnauthorizedAccessException e) { Io.Log(game, "清備份：" + e.Message); }
            }
        }

        void Clean()
        {
            try
            {
                if (Directory.Exists(Downloader.Dir(game))) Directory.Delete(Downloader.Dir(game), true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        Outcome Restore()
        {
            if (!RecoverFirst(CancellationToken.None)) return Outcome.Skipped;
            var state = State.Load(game);
            if (state.LastBackup == null) return Outcome.Nothing;
            var done = Io.ReadJson<Journal>(Swapper.ListPath(game, ".spica-updater\\backup\\" + state.LastBackup));
            if (done == null) return Outcome.Nothing;
            if (!WaitGameClosed(CancellationToken.None)) return Outcome.Skipped;
            // 先記下「這版不要」：做到一半被關掉，也不會下次又裝回來
            state.SkipVersion = state.LastVersion;
            state.Save(game);
            Swapper.Apply(game, Swapper.Inverse(game, done), Point);
            state.LastBackup = null;
            state.RemovedOnce.ExceptWith(done.Removed);
            state.PendingCheck.Clear();
            state.PendingUncheck.Clear();
            state.Save(game);
            Clean();
            Io.Log(game, "還原了 " + done.Version);
            return Outcome.Updated;
        }
    }
}
