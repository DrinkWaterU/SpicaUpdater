using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace SpicaUpdater
{
    // 連不上、斷掉、卡住：重試有機會好
    class NetworkException : Exception
    {
        public NetworkException(string message) : base(message) { }
    }

    // 伺服器給了不該給的東西
    class ContentException : Exception
    {
        public ContentException(string message) : base(message) { }
    }

    class Http
    {
        public TimeSpan ManifestTimeout = TimeSpan.FromSeconds(5);
        public TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
        public TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
        public int Retries = 3;

        static Http()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 8;
        }

        // ManifestTimeout 是整份清單的總時間
        public string GetText(string url, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            var data = new MemoryStream();
            Transfer(url, () => ManifestTimeout - watch.Elapsed, null, ct, (buffer, n) =>
            {
                data.Write(buffer, 0, n);
                if (data.Length > 4 << 20) throw new ContentException("清單太大");
            });
            data.Position = 0;
            return new StreamReader(data, Io.Utf8, true).ReadToEnd();
        }

        // StallTimeout 是多久沒進度算斷
        public void Download(string url, long size, Stream to, Action<long> received, Func<bool> stop, CancellationToken ct)
        {
            long total = 0;
            Transfer(url, () => StallTimeout, stop, ct, (buffer, n) =>
            {
                total += n;
                if (total > size) throw new ContentException("比清單寫的大：" + url);
                to.Write(buffer, 0, n);
                received(total);
            });
            if (total < size) throw new NetworkException("沒下載完：" + url);
        }

        // 轉址自己跟，每一跳都要檢查網址
        void Transfer(string url, Func<TimeSpan> limit, Func<bool> stop, CancellationToken ct, Action<byte[], int> sink)
        {
            var uri = new Uri(url);
            if (!UrlRules.Download(uri)) throw new ContentException("網址不允許：" + url);
            for (int hop = 0; hop < 6; hop++)
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect = false;
                request.UserAgent = "SpicaUpdater";
#if TEST
                if (uri.IsLoopback) request.Proxy = null;
#endif
                bool done = false;
                try
                {
                    // 連線前段會同步卡住（查 DNS、找代理），所以整個丟到別的執行緒等
                    using (var response = Await(Task.Run(() => (HttpWebResponse)request.GetResponse()), request, limit(), stop, ct))
                    {
                        int code = (int)response.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            var location = response.Headers["Location"];
                            var next = location == null ? null : new Uri(uri, location);
                            if (!UrlRules.Redirect(next)) throw new ContentException("轉址不允許：" + location);
                            uri = next;
                            continue;
                        }
                        if (code != 200) throw new ContentException("伺服器回 " + code + "：" + uri);
                        using (var stream = response.GetResponseStream())
                        {
                            var buffer = new byte[1 << 16];
                            int n;
                            while ((n = Await(stream.ReadAsync(buffer, 0, buffer.Length), request, limit(), stop, ct)) > 0) sink(buffer, n);
                        }
                        done = true;
                        return;
                    }
                }
                finally
                {
                    if (!done) request.Abort();
                }
            }
            throw new ContentException("轉址太多次：" + url);
        }

        static T Await<T>(Task<T> task, HttpWebRequest request, TimeSpan limit, Func<bool> stop, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    if (task.Wait(50)) return task.Result;
                }
                catch (AggregateException e)
                {
                    throw Translate(e.InnerException);
                }
                if (ct.IsCancellationRequested || (stop != null && stop())) throw new OperationCanceledException();
                if (watch.Elapsed >= limit) throw new NetworkException("逾時：" + request.RequestUri);
            }
        }

        static Exception Translate(Exception e)
        {
            var web = e as WebException;
            var response = web == null ? null : web.Response as HttpWebResponse;
            if (response != null)
            {
                int code = (int)response.StatusCode;
                response.Close();
                if (code >= 400 && code < 500 && code != 408 && code != 429) return new ContentException("伺服器回 " + code);
                return new NetworkException("伺服器回 " + code);
            }
            return new NetworkException(e.Message);
        }
    }
}
