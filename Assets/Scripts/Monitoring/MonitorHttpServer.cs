using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CognitiveVR.Monitoring
{
    /// <summary>
    /// Tiny read-only web server for the researcher's phone. Plain C# with no
    /// Unity calls, because every request is answered on a background thread.
    ///
    ///   GET /                          the page (no code needed, holds no data)
    ///   GET /api/state                 live status JSON
    ///   GET /api/files                 the run files on the headset
    ///   GET /api/file?name=..&amp;from=N   bytes of one run file, from offset N
    ///
    /// Everything under /api needs the access code in an X-Code header. Because it
    /// is a header and not a cookie, another web page open on the phone can't use it.
    /// Nothing here can change the run: there are no write requests at all.
    /// </summary>
    public sealed class MonitorHttpServer : IDisposable
    {
        private const int MaxHeaderBytes = 8 * 1024;
        private const int MaxFileChunkBytes = 1024 * 1024;
        private const int SocketTimeoutMs = 5000;
        private const int MaxConnections = 16;
        private const int MaxWrongCodes = 10;
        private static readonly TimeSpan LockoutTime = TimeSpan.FromSeconds(60);

        private readonly string _code;
        private readonly byte[] _page;
        private readonly string _folder;

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private int _connections;

        private volatile string _stateJson = "{}";
        private long _lastAuthorizedTicks;

        private sealed class Attempts { public int Wrong; public DateTime LockedUntil; }
        private readonly Dictionary<string, Attempts> _attempts = new Dictionary<string, Attempts>();

        public int Port { get; private set; }
        public bool IsRunning => _running;

        /// <summary>A phone with the right code asked for something in the last few seconds.</summary>
        public bool IsPhoneConnected =>
            DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastAuthorizedTicks) < TimeSpan.FromSeconds(6).Ticks;

        public MonitorHttpServer(string code, string pageHtml, string folder)
        {
            _code = code;
            _page = new UTF8Encoding(false).GetBytes(pageHtml);
            _folder = folder;
        }

        /// <summary>The JSON served by /api/state. Replaced whole, so a reader never sees half of it.</summary>
        public void SetState(string json) => _stateJson = json;

        /// <summary>Starts on the first free port of the range. False if none could be opened.</summary>
        public bool Start(int firstPort, int portCount = 5)
        {
            if (_running) return true;

            for (int port = firstPort; port < firstPort + portCount; port++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                    _listener = listener;
                    Port = port;
                    _running = true;
                    _acceptThread = new Thread(() => AcceptLoop(listener)) { IsBackground = true, Name = "RunMonitor" };
                    _acceptThread.Start();
                    return true;
                }
                catch (SocketException)
                {
                    // Port taken: try the next one.
                }
            }
            return false;
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch (SocketException) { }
            _listener = null;
        }

        private void AcceptLoop(TcpListener listener)
        {
            while (_running && ReferenceEquals(listener, _listener))
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    // Stop() lands here. So does Android closing the socket while
                    // the headset sleeps; RunMonitor starts a new server on resume.
                    if (ReferenceEquals(listener, _listener)) _running = false;
                    return;
                }

                if (Interlocked.Increment(ref _connections) > MaxConnections)
                {
                    Interlocked.Decrement(ref _connections);
                    client.Close();
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = SocketTimeoutMs;
                    client.SendTimeout = SocketTimeoutMs;
                    string ip = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                    using (NetworkStream stream = client.GetStream())
                        Handle(stream, ip);
                }
            }
            catch (Exception)
            {
                // The phone went away mid-request. It will ask again.
            }
            finally
            {
                Interlocked.Decrement(ref _connections);
            }
        }

        private void Handle(Stream stream, string ip)
        {
            string head = ReadHead(stream);
            if (head == null) return;

            string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] request = lines[0].Split(' ');
            if (request.Length < 2 || request[0] != "GET")
            {
                Send(stream, "405 Method Not Allowed", "text/plain", Text("GET only"));
                return;
            }

            string path = request[1];
            string query = "";
            int q = path.IndexOf('?');
            if (q >= 0)
            {
                query = path.Substring(q + 1);
                path = path.Substring(0, q);
            }

            if (path == "/" || path == "/index.html")
            {
                Send(stream, "200 OK", "text/html; charset=utf-8", _page);
                return;
            }

            if (!path.StartsWith("/api/", StringComparison.Ordinal))
            {
                Send(stream, "404 Not Found", "text/plain", Text("Not found"));
                return;
            }

            string refusal = CheckCode(ip, Header(lines, "X-Code"));
            if (refusal != null)
            {
                Send(stream, refusal, "text/plain", Text(refusal));
                return;
            }
            Interlocked.Exchange(ref _lastAuthorizedTicks, DateTime.UtcNow.Ticks);

            switch (path)
            {
                case "/api/state":
                    Send(stream, "200 OK", "application/json; charset=utf-8", Text(_stateJson));
                    break;
                case "/api/files":
                    Send(stream, "200 OK", "application/json; charset=utf-8", Text(FilesJson()));
                    break;
                case "/api/file":
                    SendFile(stream, QueryValue(query, "name"), QueryValue(query, "from"));
                    break;
                default:
                    Send(stream, "404 Not Found", "text/plain", Text("Not found"));
                    break;
            }
        }

        private static string ReadHead(Stream stream)
        {
            var buffer = new byte[MaxHeaderBytes];
            int used = 0;
            while (used < buffer.Length)
            {
                int n = stream.Read(buffer, used, buffer.Length - used);
                if (n <= 0) return null;

                int from = Math.Max(0, used - 3);
                used += n;
                for (int i = from; i + 3 < used; i++)
                {
                    if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                        return Encoding.ASCII.GetString(buffer, 0, i);
                }
            }
            return null;
        }

        private static string Header(string[] lines, string name)
        {
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0 && string.Equals(lines[i].Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(colon + 1).Trim();
            }
            return "";
        }

        private static string QueryValue(string query, string name)
        {
            foreach (string pair in query.Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq) == name)
                    return Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return "";
        }

        /// <summary>Null = allowed, otherwise the HTTP status to refuse with.</summary>
        private string CheckCode(string ip, string given)
        {
            lock (_attempts)
            {
                _attempts.TryGetValue(ip, out Attempts a);
                if (a != null && DateTime.UtcNow < a.LockedUntil)
                    return "429 Too Many Requests";

                if (given == _code)
                {
                    _attempts.Remove(ip);
                    return null;
                }

                // An empty code is the page checking whether it needs one, not a guess.
                if (given.Length > 0)
                {
                    if (a == null) _attempts[ip] = a = new Attempts();
                    if (++a.Wrong >= MaxWrongCodes)
                    {
                        a.Wrong = 0;
                        a.LockedUntil = DateTime.UtcNow + LockoutTime;
                    }
                }
                return "403 Forbidden";
            }
        }

        private static bool IsRunFile(string name) =>
            name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        private string FilesJson()
        {
            var sb = new StringBuilder("[");
            var dir = new DirectoryInfo(_folder);
            if (dir.Exists)
            {
                foreach (FileInfo file in dir.GetFiles())
                {
                    if (!IsRunFile(file.Name)) continue;
                    if (sb.Length > 1) sb.Append(',');
                    sb.Append("{\"name\":");
                    MonitorJson.AppendString(sb, file.Name);
                    sb.Append(",\"size\":").Append(file.Length.ToString(CultureInfo.InvariantCulture)).Append('}');
                }
            }
            return sb.Append(']').ToString();
        }

        private void SendFile(Stream stream, string name, string fromText)
        {
            // Only a name that really is in the folder is ever opened, so a request
            // can't climb out of it with "../".
            string path = null;
            var dir = new DirectoryInfo(_folder);
            if (dir.Exists && IsRunFile(name))
            {
                foreach (FileInfo file in dir.GetFiles())
                    if (file.Name == name) path = file.FullName;
            }
            if (path == null)
            {
                Send(stream, "404 Not Found", "text/plain", Text("No such file"));
                return;
            }

            long.TryParse(fromText, NumberStyles.None, CultureInfo.InvariantCulture, out long from);

            // ReadWrite sharing: the logger still has the file open for writing.
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long size = fs.Length;
                from = Math.Min(Math.Max(0, from), size);
                var chunk = new byte[(int)Math.Min(MaxFileChunkBytes, size - from)];
                fs.Seek(from, SeekOrigin.Begin);

                int read = 0;
                while (read < chunk.Length)
                {
                    int n = fs.Read(chunk, read, chunk.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < chunk.Length) Array.Resize(ref chunk, read);

                Send(stream, "200 OK", "application/octet-stream", chunk,
                    "X-File-Size: " + size.ToString(CultureInfo.InvariantCulture) + "\r\n");
            }
        }

        private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

        private static void Send(Stream stream, string status, string type, byte[] body, string extraHeaders = "")
        {
            byte[] head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + status + "\r\n" +
                "Content-Type: " + type + "\r\n" +
                "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                extraHeaders +
                "Connection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        /// <summary>This device's address on the local network, or null with no network.</summary>
        public static string FindLocalAddress()
        {
            // Connecting a UDP socket sends nothing. It only makes the system pick
            // the network card it would use, which is the one the phone can reach.
            try
            {
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect(IPAddress.Parse("8.8.8.8"), 9);
                    IPAddress address = ((IPEndPoint)socket.LocalEndPoint).Address;
                    if (!IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any)) return address.ToString();
                }
            }
            catch (Exception) { /* No route, e.g. a hotspot without internet: look at the cards instead. */ }

            try
            {
                foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (card.OperationalStatus == OperationalStatus.Down) continue;
                    foreach (UnicastIPAddressInformation info in card.GetIPProperties().UnicastAddresses)
                    {
                        if (info.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(info.Address)) continue;
                        string text = info.Address.ToString();
                        if (!text.StartsWith("169.254.", StringComparison.Ordinal)) return text;
                    }
                }
            }
            catch (Exception) { /* Not supported on this device. */ }

            return null;
        }
    }

    internal static class MonitorJson
    {
        public static void AppendString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        public static void AppendNumber(StringBuilder sb, float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) value = -1f;
            sb.Append(value.ToString("0.##", CultureInfo.InvariantCulture));
        }
    }
}
