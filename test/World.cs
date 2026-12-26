using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SpicaUpdater.Tests
{
    class Reply
    {
        public int Status = 200;
        public byte[] Body = new byte[0];
        public int Cut = -1;       // 只送這麼多就斷線
        public bool Stall, Drop;   // 送一半後不動；收到就斷
        public int Delay;
        public string Location;
    }

    // 只聽 127.0.0.1 的假伺服器，能做出斷線、卡住、轉址
    class Server : IDisposable
    {
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly ManualResetEvent closing = new ManualResetEvent(false);
        readonly Dictionary<string, Func<int, Reply>> routes = new Dictionary<string, Func<int, Reply>>();
        readonly Dictionary<string, int> hits = new Dictionary<string, int>();
        readonly int port;
        public int Requests;

        public Server()
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(Accept) { IsBackground = true }.Start();
        }

        public string Url(string path) { return "http://127.0.0.1:" + port + "/" + path; }
        public int Hits(string path) { lock (hits) return hits.ContainsKey(path) ? hits[path] : 0; }
        public void Route(string path, Func<int, Reply> reply) { lock (hits) routes["/" + path] = reply; }
        public void Serve(string path, byte[] data) { Route(path, n => new Reply { Body = data }); }

        void Accept()
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                new Thread(() => Answer(client)) { IsBackground = true }.Start();
            }
        }

        void Answer(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var head = new StringBuilder();
                    int b;
                    while (!head.ToString().EndsWith("\r\n\r\n") && (b = stream.ReadByte()) >= 0) head.Append((char)b);
                    var path = head.ToString().Split(' ')[1];
                    Reply r;
                    lock (hits)
                    {
                        var key = path.Substring(1);
                        hits[key] = (hits.ContainsKey(key) ? hits[key] : 0) + 1;
                        Requests++;
                        r = routes.ContainsKey(path) ? routes[path](hits[key]) : new Reply { Status = 404 };
                    }
                    if (r.Delay > 0 && closing.WaitOne(r.Delay)) return;
                    if (r.Drop) return;
                    var header = "HTTP/1.1 " + r.Status + " X\r\nContent-Length: " + r.Body.Length + "\r\nConnection: close\r\n"
                        + (r.Location == null ? "" : "Location: " + r.Location + "\r\n") + "\r\n";
                    var bytes = Encoding.ASCII.GetBytes(header);
                    stream.Write(bytes, 0, bytes.Length);
                    int send = r.Stall ? r.Body.Length / 2 : r.Cut >= 0 ? r.Cut : r.Body.Length;
                    stream.Write(r.Body, 0, send);
                    stream.Flush();
                    if (r.Stall) closing.WaitOne(10000);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
        }

        public void Dispose()
        {
            closing.Set();
            listener.Stop();
        }
    }

    class FakeHost : IHost
    {
        public readonly List<string> Calls = new List<string>();
        public bool Skip, Ask = true;
        public int Problems, Retries;
        public Func<bool> Retry = () => false;
        public Func<ModEntry, Func<bool>, bool> Manual = (m, arrived) => false;
        public Action<int, int, double> OnProgress;
        public Action<bool> OnWait;

        public void Begin(IList<string> notes, int files) { Calls.Add("begin " + files); }
        public void Progress(int done, int total, double part) { if (OnProgress != null) OnProgress(done, total, part); }
        public bool SkipRequested { get { return Skip; } }
        public bool AskFirst(IList<string> notes) { Calls.Add("ask"); return Ask; }
        public void WaitGameClosed(bool waiting) { Calls.Add("wait " + waiting); if (OnWait != null) OnWait(waiting); }
        public void WaitOther(bool waiting) { Calls.Add("other " + waiting); if (OnWait != null) OnWait(waiting); }
        public bool RetryNetwork() { Retries++; return Retry(); }
        public bool ManualFile(ModEntry m, Func<bool> arrived) { Calls.Add("manual " + m.Id); return Manual(m, arrived); }
        public void Problem() { Problems++; }
    }

    // 一個遊戲 + 一台假伺服器 + 一份清單
    class World : IDisposable
    {
        public readonly GamePaths Game = Sandbox.Game();
        public readonly Server Server = new Server();
        public FakeHost Host = new FakeHost();
        public readonly Settings Settings;
        public M List = new M();
        public readonly string Downloads = Sandbox.Dir();
        public Func<bool> Running = () => false;
        public Action<Engine> Tune;
        public Engine Last;

        public World()
        {
            Settings = new Settings { ManifestUrl = Server.Url("manifest.json"), DownloadsDir = Downloads };
            Server.Route("manifest.json", n => new Reply { Body = Encoding.UTF8.GetBytes(List.Json()) });
        }

        public static Http FastHttp()
        {
            return new Http { ManifestTimeout = TimeSpan.FromSeconds(3), StallTimeout = TimeSpan.FromMilliseconds(400), RetryDelay = TimeSpan.FromMilliseconds(5) };
        }

        public Http Http = FastHttp();

        public Engine Engine()
        {
            Last = new Engine(Game, Settings, Host, Http, () => Running()) { GamePoll = TimeSpan.FromMilliseconds(5) };
            if (Tune != null) Tune(Last);
            return Last;
        }

        public Outcome Run() { return Engine().Run(CancellationToken.None); }

        // 清單裡加一個可下載的模組
        public string Offer(string file, byte[] data)
        {
            Server.Serve(file, data);
            return Server.Url(file);
        }

        public void Mod(string id, string file, byte[] data) { List.Mod(id, file, data, Offer(file, data)); }
        public void Have(string name, byte[] data) { Make.Put(Game.Mods, name, data); }
        public void HavePack(string name, byte[] data) { Make.Put(Game.Packs, name, data); }
        public void Options(string text) { File.WriteAllBytes(Game.Options, Encoding.UTF8.GetBytes(text)); }
        public string OptionsText() { return Encoding.UTF8.GetString(File.ReadAllBytes(Game.Options)); }

        // 有些防毒（行為防護）會在被改的檔旁邊放「原檔名.tmp」，隨時出現又消失，不是我們的
        static bool Foreign(string path) { return path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase); }

        // 遊戲裡更新器自己的資料夾以外的所有檔案
        public string Snapshot()
        {
            return string.Join("\n", Directory.EnumerateFiles(Game.Root, "*", SearchOption.AllDirectories)
                .Where(f => !f.StartsWith(Game.Work + "\\", StringComparison.OrdinalIgnoreCase) && !Foreign(f))
                .Select(f => f.Substring(Game.Root.Length + 1) + " " + Io.Sha256(f).Substring(0, 12))
                .OrderBy(x => x, StringComparer.Ordinal));
        }

        public string Mods()
        {
            return string.Join(",", Directory.GetFiles(Game.Mods).Where(f => !Foreign(f)).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));
        }

        public string[] Backups(string under = "")
        {
            var dir = Path.Combine(Game.Work, "backup");
            if (!Directory.Exists(dir)) return new string[0];
            return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(Path.GetFileName)
                .Where(n => n != "list.json" && !Foreign(n)).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        }

        public void Dispose() { Server.Dispose(); }
    }
}
