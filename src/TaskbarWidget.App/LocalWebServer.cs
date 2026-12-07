using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using TaskbarWidget.App.Data;

namespace TaskbarWidget.App
{
    public sealed class LocalWebServer : IDisposable
    {
        private readonly WidgetController _controller;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();

        // 浏览器独立视图的 SSE 客户端队列：状态推送时广播给所有已连接的网页
        private readonly List<BlockingCollection<string>> _eventClients = new List<BlockingCollection<string>>();
        private readonly object _eventLock = new object();

        public string Url { get; }

        public LocalWebServer(WidgetController controller)
        {
            _controller = controller;
            _controller.StatePublished += BroadcastState;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Url = "http://127.0.0.1:" + endpoint.Port + "/";
        }

        public void Start()
        {
            Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    // 关闭 Nagle：SSE 推送与普通接口都按小包即时发送
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var request = await ReadRequestAsync(stream).ConfigureAwait(false);
                    if (request == null)
                    {
                        return;
                    }

                    await RespondAsync(stream, request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("web request: " + ex.Message);
                }
            }
        }

        private static async Task<string> ReadRequestAsync(NetworkStream stream)
        {
            var buffer = new byte[8192];
            var length = 0;
            while (length < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                length += read;
                var text = Encoding.ASCII.GetString(buffer, 0, length);
                if (text.Contains("\r\n\r\n"))
                {
                    return text.Substring(0, text.IndexOf("\r\n\r\n", StringComparison.Ordinal));
                }
            }

            return null;
        }

        private async Task RespondAsync(NetworkStream stream, string request)
        {
            var line = request.Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
            var parts = line.Split(' ');
            if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteAsync(stream, 405, "text/plain", Encoding.UTF8.GetBytes("Method Not Allowed")).ConfigureAwait(false);
                return;
            }

            var path = parts[1];
            var queryIndex = path.IndexOf('?');
            var query = queryIndex >= 0 ? path.Substring(queryIndex + 1) : string.Empty;
            if (queryIndex >= 0)
            {
                path = path.Substring(0, queryIndex);
            }

            if (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
            {
                await WriteFileAsync(stream, "index.html", "text/html; charset=utf-8").ConfigureAwait(false);
                return;
            }

            if (path.Equals("/style.css", StringComparison.OrdinalIgnoreCase))
            {
                await WriteFileAsync(stream, "style.css", "text/css; charset=utf-8").ConfigureAwait(false);
                return;
            }

            if (path.Equals("/app.js", StringComparison.OrdinalIgnoreCase))
            {
                await WriteFileAsync(stream, "app.js", "application/javascript; charset=utf-8").ConfigureAwait(false);
                return;
            }

            if (path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                await WriteAsync(stream, 204, "image/x-icon", new byte[0]).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/state", StringComparison.OrdinalIgnoreCase))
            {
                var json = _controller.GetStateJson();
                await WriteAsync(stream, 200, "application/json; charset=utf-8",
                    Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/events", StringComparison.OrdinalIgnoreCase))
            {
                await StreamEventsAsync(stream).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/kline", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                var period = GetQueryValue(query, "period");
                if (!IsSafeSecid(secid))
                {
                    await WriteAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"bad secid\"}")).ConfigureAwait(false);
                    return;
                }

                List<KlinePoint> points;
                try
                {
                    points = await _controller.GetKlineForWebAsync(secid, period).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("web kline: " + ex.Message);
                    points = new List<KlinePoint>();
                }

                var payload = JsonConvert.SerializeObject(new
                {
                    secid,
                    period = string.IsNullOrEmpty(period) ? "day" : period,
                    points,
                    updatedAt = DateTime.Now
                }, JsonDefaults.Settings);
                await WriteAsync(stream, 200, "application/json; charset=utf-8",
                    Encoding.UTF8.GetBytes(payload)).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/minute", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                if (!IsSafeSecid(secid))
                {
                    await WriteAsync(stream, 400, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"error\":\"bad secid\"}")).ConfigureAwait(false);
                    return;
                }

                TrendResult trends;
                try
                {
                    trends = await _controller.GetMinuteForWebAsync(secid).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("web minute: " + ex.Message);
                    trends = new TrendResult();
                }

                var payload = JsonConvert.SerializeObject(new
                {
                    secid,
                    period = "minute",
                    prevClose = trends.PrevClose,
                    points = trends.Points,
                    updatedAt = DateTime.Now
                }, JsonDefaults.Settings);
                await WriteAsync(stream, 200, "application/json; charset=utf-8",
                    Encoding.UTF8.GetBytes(payload)).ConfigureAwait(false);
                return;
            }

            // ------------------------------------------------ 网页写操作（仅供浏览器独立视图调用）

            if (path.Equals("/api/refresh", StringComparison.OrdinalIgnoreCase))
            {
                _controller.RefreshForWeb();
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/search", StringComparison.OrdinalIgnoreCase))
            {
                var keyword = GetQueryValue(query, "query");
                if (keyword.Length > 40)
                {
                    keyword = keyword.Substring(0, 40);
                }

                var items = await _controller.SearchForWebAsync(keyword).ConfigureAwait(false);
                await WriteJsonAsync(stream, new { type = "searchResults", query = keyword, items })
                    .ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/add", StringComparison.OrdinalIgnoreCase))
            {
                var code = GetQueryValue(query, "code");
                var name = GetQueryValue(query, "name");
                var eastSecid = GetQueryValue(query, "eastSecid");
                if (!IsSafeCode(code) || name.Length > 40 ||
                    (eastSecid.Length > 0 && !IsSafeSecid(eastSecid)))
                {
                    await WriteJsonAsync(stream, new { ok = false, error = "bad params" }).ConfigureAwait(false);
                    return;
                }

                _controller.AddStockForWeb(code, GetQueryInt(query, "market"), name, eastSecid,
                    GetQueryBool(query, "isIndex"));
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/remove", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                if (!IsSafeSecid(secid))
                {
                    await WriteJsonAsync(stream, new { ok = false, error = "bad secid" }).ConfigureAwait(false);
                    return;
                }

                _controller.RemoveStockForWeb(secid);
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/move", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                var dir = GetQueryInt(query, "dir");
                if (!IsSafeSecid(secid) || (dir != -1 && dir != 1))
                {
                    await WriteJsonAsync(stream, new { ok = false, error = "bad params" }).ConfigureAwait(false);
                    return;
                }

                _controller.MoveStockForWeb(secid, dir);
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/reorder", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                var beforeSecid = GetQueryValue(query, "beforeSecid");
                if (!IsSafeSecid(secid) || (beforeSecid.Length > 0 && !IsSafeSecid(beforeSecid)))
                {
                    await WriteJsonAsync(stream, new { ok = false, error = "bad params" }).ConfigureAwait(false);
                    return;
                }

                _controller.ReorderStockForWeb(secid, beforeSecid);
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/strip", StringComparison.OrdinalIgnoreCase))
            {
                var secid = GetQueryValue(query, "secid");
                if (!IsSafeSecid(secid))
                {
                    await WriteJsonAsync(stream, new { ok = false, error = "bad secid" }).ConfigureAwait(false);
                    return;
                }

                _controller.SetStripSelectedForWeb(secid, GetQueryBool(query, "selected"));
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/strip-all", StringComparison.OrdinalIgnoreCase))
            {
                _controller.SetStripAllForWeb(GetQueryBool(query, "selected"));
                await WriteJsonAsync(stream, new { ok = true }).ConfigureAwait(false);
                return;
            }

            await WriteAsync(stream, 404, "text/plain", Encoding.UTF8.GetBytes("Not Found")).ConfigureAwait(false);
        }

        /// <summary>
        /// 以 JSON 返回一个对象（属性名转驼峰，与面板消息一致）。
        /// </summary>
        /// <param name="stream">响应流。</param>
        /// <param name="payload">要序列化的对象。</param>
        private static Task WriteJsonAsync(NetworkStream stream, object payload)
        {
            var json = JsonConvert.SerializeObject(payload, JsonDefaults.Settings);
            return WriteAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
        }

        private static async Task WriteFileAsync(NetworkStream stream, string name, string contentType)
        {
            var path = Path.Combine(EmbeddedAssets.UiDirectory, name);
            if (!File.Exists(path))
            {
                await WriteAsync(stream, 404, "text/plain", Encoding.UTF8.GetBytes("Not Found")).ConfigureAwait(false);
                return;
            }

            var bytes = File.ReadAllBytes(path);
            await WriteAsync(stream, 200, contentType, bytes).ConfigureAwait(false);
        }

        private static async Task WriteAsync(NetworkStream stream, int status, string contentType, byte[] body)
        {
            var reason = status == 200 ? "OK" : status == 204 ? "No Content" : status == 400 ? "Bad Request" : "Not Found";
            var header = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                         "Content-Type: " + contentType + "\r\n" +
                         "Content-Length: " + body.Length + "\r\n" +
                         "Cache-Control: no-store\r\n" +
                         "Connection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
            if (body.Length > 0)
            {
                await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            }
        }

        private static string GetQueryValue(string query, string name)
        {
            if (string.IsNullOrEmpty(query))
            {
                return string.Empty;
            }

            foreach (var pair in query.Split('&'))
            {
                var index = pair.IndexOf('=');
                if (index <= 0)
                {
                    continue;
                }

                if (!pair.Substring(0, index).Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return Uri.UnescapeDataString(pair.Substring(index + 1));
            }

            return string.Empty;
        }

        private static int GetQueryInt(string query, string name)
        {
            return int.TryParse(GetQueryValue(query, name), out var value) ? value : 0;
        }

        private static bool GetQueryBool(string query, string name)
        {
            var value = GetQueryValue(query, name);
            return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeSecid(string secid)
        {
            if (string.IsNullOrWhiteSpace(secid) || secid.Length > 24)
            {
                return false;
            }

            foreach (var ch in secid)
            {
                if (!char.IsLetterOrDigit(ch) && ch != '.')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 校验网页提交的证券代码：只允许字母、数字、点与短横线，长度不超过 20。
        /// </summary>
        /// <param name="code">证券代码。</param>
        /// <returns>格式安全时返回 true。</returns>
        private static bool IsSafeCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || code.Length > 20)
            {
                return false;
            }

            foreach (var ch in code)
            {
                if (!char.IsLetterOrDigit(ch) && ch != '.' && ch != '-')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 把最新的状态数据序列化后广播给所有已连接的网页（无客户端时不序列化，直接返回）。
        /// </summary>
        /// <param name="payload">与面板消息相同的状态数据对象。</param>
        private void BroadcastState(object payload)
        {
            List<BlockingCollection<string>> clients;
            lock (_eventLock)
            {
                if (_eventClients.Count == 0)
                {
                    return;
                }

                clients = new List<BlockingCollection<string>>(_eventClients);
            }

            string json;
            try
            {
                json = JsonConvert.SerializeObject(payload, JsonDefaults.Settings);
            }
            catch (Exception ex)
            {
                AppPaths.Log("web state: " + ex.Message);
                return;
            }

            foreach (var client in clients)
            {
                try
                {
                    client.TryAdd(json);
                }
                catch (Exception)
                {
                    // 客户端刚好断开时忽略
                }
            }
        }

        /// <summary>
        /// 处理 /api/events：保持连接并以 Server-Sent Events 推送状态数据，
        /// 网页收到即可重绘，无需再按固定间隔轮询 /api/state。
        /// </summary>
        /// <param name="stream">客户端连接的数据流。</param>
        private async Task StreamEventsAsync(NetworkStream stream)
        {
            var queue = new BlockingCollection<string>(new ConcurrentQueue<string>(), 16);
            lock (_eventLock)
            {
                _eventClients.Add(queue);
            }

            try
            {
                var header = "HTTP/1.1 200 OK\r\n" +
                             "Content-Type: text/event-stream; charset=utf-8\r\n" +
                             "Cache-Control: no-cache, no-store\r\n" +
                             "Connection: keep-alive\r\n" +
                             "X-Accel-Buffering: no\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(header);
                await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);

                // 注释帧：让浏览器确认连接已建立
                var hello = Encoding.UTF8.GetBytes(": connected\n\n");
                await stream.WriteAsync(hello, 0, hello.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);

                while (!_cancellation.IsCancellationRequested)
                {
                    string json;
                    var received = false;
                    try
                    {
                        received = queue.TryTake(out json, 15000, _cancellation.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (InvalidOperationException)
                    {
                        // 服务关闭时队列已完成添加
                        break;
                    }

                    // 无数据时发送心跳注释帧，保持连接并尽早发现浏览器断开
                    var frame = received ? "data: " + json + "\n\n" : ": ping\n\n";
                    var bytes = Encoding.UTF8.GetBytes(frame);
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // 浏览器关闭页面或网络中断
            }
            finally
            {
                lock (_eventLock)
                {
                    _eventClients.Remove(queue);
                }

                queue.Dispose();
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _controller.StatePublished -= BroadcastState;

            List<BlockingCollection<string>> clients;
            lock (_eventLock)
            {
                clients = new List<BlockingCollection<string>>(_eventClients);
                _eventClients.Clear();
            }

            foreach (var client in clients)
            {
                try
                {
                    client.CompleteAdding();
                }
                catch (Exception)
                {
                    // ignored
                }
            }

            try
            {
                _listener.Stop();
            }
            catch
            {
                // ignored
            }
        }
    }
}
