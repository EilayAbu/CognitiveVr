using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CognitiveVR.Monitoring
{
    /// <summary>
    /// Gives this device a fixed name on the local network ("cognitivevr.local"), so
    /// the phone can use the same address on every Wi-Fi. Phones look such names up
    /// with mDNS: they ask the whole network, and the device with that name answers.
    ///
    /// Plain C# with no Unity calls; runs on its own background thread. On Android it
    /// needs a Wi-Fi multicast lock, which RunMonitor takes.
    ///
    /// If another device already answers to the name, this one stays silent, so the
    /// phone can never open the wrong headset. It tries again every few seconds.
    /// Some networks (guest, university) block these messages. Then only the address
    /// with numbers works.
    /// </summary>
    public sealed class LocalNameResponder : IDisposable
    {
        private const int MdnsPort = 5353;
        private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

        private const int TypeA = 1, TypeNsec = 47, TypeAny = 255;
        private const int ClassIn = 1, ClassAny = 255, TopBit = 0x8000;
        private const int SecondsToKeep = 120;       // how long a phone may remember the answer
        private const int SecondsToKeepLegacy = 10;

        private const int ReceiveTimeoutMs = 250;
        private const int ProbeCount = 3;
        private static readonly TimeSpan AddressCheckInterval = TimeSpan.FromSeconds(3);
        private const int RetryMs = 5000;

        private readonly string _host;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private volatile bool _running = true;
        private volatile bool _refresh;
        private volatile bool _active;
        private volatile string _problem;

        /// <summary>The full name, e.g. "cognitivevr.local".</summary>
        public string Host => _host;
        /// <summary>The name is ours and is being answered.</summary>
        public bool IsActive => _active;
        /// <summary>Why the name is off, or null.</summary>
        public string Problem => _problem;

        public LocalNameResponder(string name)
        {
            _host = name + ".local";
            new Thread(Run) { IsBackground = true, Name = "RunMonitorName" }.Start();
        }

        public static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 40 || name[0] == '-' || name[name.Length - 1] == '-') return false;
            foreach (char c in name)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-')) return false;
            return true;
        }

        /// <summary>Joins the network again, e.g. after the headset slept.</summary>
        public void Refresh() => _refresh = true;

        public void Dispose()
        {
            _running = false;
            _active = false;
            _stop.Set();
        }

        private void Run()
        {
            while (_running)
            {
                bool retryNow = false;
                try
                {
                    string ip = MonitorHttpServer.FindLocalAddress();
                    if (ip == null) _problem = "no network";
                    else retryNow = Serve(IPAddress.Parse(ip));
                }
                catch (Exception e)
                {
                    // Wi-Fi went away, or the port can't be shared on this device.
                    _problem = e.Message;
                }

                _active = false;
                if (!retryNow && _running) _stop.WaitOne(RetryMs);
            }
        }

        /// <summary>True = start again at once (new address or a refresh), false = wait first.</summary>
        private bool Serve(IPAddress address)
        {
            _refresh = false;
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                // The system's own name service uses the same port, so it has to be shared.
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, address));
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                socket.ReceiveTimeout = ReceiveTimeoutMs;

                var everyone = new IPEndPoint(Group, MdnsPort);
                var buffer = new byte[9000];

                // Ask first whether another device already has this name.
                byte[] probe = BuildQuery();
                for (int i = 0; i < ProbeCount; i++)
                {
                    socket.SendTo(probe, everyone);
                    DateTime until = DateTime.UtcNow.AddMilliseconds(ReceiveTimeoutMs);
                    while (DateTime.UtcNow < until)
                    {
                        if (!_running) return false;
                        if (Receive(socket, buffer, out int size, out _) && OtherOwner(buffer, size, address) != null)
                            return NameTaken();
                    }
                }

                _problem = null;
                _active = true;
                byte[] announcement = BuildAnswer(address, 0, null, true, false);
                socket.SendTo(announcement, everyone);
                bool announcedTwice = false;
                DateTime nextCheck = DateTime.UtcNow.AddSeconds(1);

                while (_running)
                {
                    if (_refresh) return true;

                    if (DateTime.UtcNow >= nextCheck)
                    {
                        if (!announcedTwice) socket.SendTo(announcement, everyone);
                        announcedTwice = true;
                        nextCheck = DateTime.UtcNow + AddressCheckInterval;
                        if (MonitorHttpServer.FindLocalAddress() != address.ToString()) return true;
                    }

                    if (!Receive(socket, buffer, out int size, out IPEndPoint from)) continue;

                    // Two devices that started together both think the name is free.
                    // The lower address gives it up.
                    IPAddress other = OtherOwner(buffer, size, address);
                    if (other != null)
                    {
                        if (IsLower(address, other)) return NameTaken();
                        socket.SendTo(announcement, everyone);
                        continue;
                    }

                    Answer(socket, buffer, size, from, address, everyone);
                }
                return false;
            }
        }

        private bool NameTaken()
        {
            _problem = "another device on this network uses the name " + _host;
            return false;
        }

        private static bool Receive(Socket socket, byte[] buffer, out int size, out IPEndPoint from)
        {
            EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
            size = 0;
            from = null;
            try
            {
                size = socket.ReceiveFrom(buffer, ref sender);
                from = (IPEndPoint)sender;
                return true;
            }
            catch (SocketException e) when (
                e.SocketErrorCode == SocketError.TimedOut || e.SocketErrorCode == SocketError.WouldBlock ||
                e.SocketErrorCode == SocketError.Interrupted || e.SocketErrorCode == SocketError.ConnectionReset ||
                e.SocketErrorCode == SocketError.MessageSize)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------ //
        // Messages
        // ------------------------------------------------------------------ //

        private void Answer(Socket socket, byte[] data, int size, IPEndPoint from, IPAddress address, IPEndPoint everyone)
        {
            try
            {
                if (size < 12 || (data[2] & 0x80) != 0) return; // not a question

                int id = U16(data, 0), questions = U16(data, 4), at = 12;
                bool asked = false, wantsAddress = false, direct = false;
                int questionStart = 0, questionEnd = 0;

                for (int i = 0; i < questions; i++)
                {
                    int start = at;
                    string name = ReadName(data, size, ref at);
                    int type = U16(data, at), cls = U16(data, at + 2);
                    at += 4;
                    if (at > size) return;

                    int plainClass = cls & ~TopBit;
                    if (!IsOurName(name) || plainClass != ClassIn && plainClass != ClassAny) continue;

                    if (!asked) { questionStart = start; questionEnd = at; }
                    asked = true;
                    wantsAddress |= type == TypeA || type == TypeAny;
                    direct |= (cls & TopBit) != 0;
                }
                if (!asked) return;

                // Android asks from a random port and only hears a direct answer, which
                // must repeat its question. Others listen on the shared port.
                if (from.Port != MdnsPort)
                {
                    var question = new byte[questionEnd - questionStart];
                    Buffer.BlockCopy(data, questionStart, question, 0, question.Length);
                    socket.SendTo(BuildAnswer(address, id, question, wantsAddress, true), from);
                    return;
                }

                byte[] answer = BuildAnswer(address, 0, null, wantsAddress, false);
                if (direct) socket.SendTo(answer, from);
                socket.SendTo(answer, everyone);
            }
            catch (IndexOutOfRangeException) { /* Broken message. */ }
            catch (SocketException) { /* The asker is gone. It will ask again. */ }
        }

        /// <summary>The address of another device that says it has our name, or null.</summary>
        private IPAddress OtherOwner(byte[] data, int size, IPAddress ours)
        {
            try
            {
                if (size < 12 || (data[2] & 0x80) == 0) return null; // not an answer

                int at = 12;
                for (int i = U16(data, 4); i > 0; i--)
                {
                    ReadName(data, size, ref at);
                    at += 4;
                }

                for (int i = U16(data, 6) + U16(data, 8) + U16(data, 10); i > 0; i--)
                {
                    string name = ReadName(data, size, ref at);
                    int type = U16(data, at), length = U16(data, at + 8);
                    bool leaving = U16(data, at + 4) == 0 && U16(data, at + 6) == 0;
                    at += 10;
                    if (at + length > size) return null;

                    if (type == TypeA && length == 4 && !leaving && IsOurName(name))
                    {
                        var address = new IPAddress(new[] { data[at], data[at + 1], data[at + 2], data[at + 3] });
                        if (!address.Equals(ours)) return address;
                    }
                    at += length;
                }
            }
            catch (IndexOutOfRangeException) { /* Broken message. */ }
            return null;
        }

        private bool IsOurName(string name) => string.Equals(name, _host, StringComparison.OrdinalIgnoreCase);

        private static bool IsLower(IPAddress a, IPAddress b)
        {
            byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes();
            for (int i = 0; i < x.Length; i++)
                if (x[i] != y[i]) return x[i] < y[i];
            return false;
        }

        private byte[] BuildQuery()
        {
            var m = new List<byte>();
            Add16(m, 0); Add16(m, 0);
            Add16(m, 1); Add16(m, 0); Add16(m, 0); Add16(m, 0);
            AddName(m);
            Add16(m, TypeAny); Add16(m, ClassIn);
            return m.ToArray();
        }

        /// <summary>
        /// Our address, plus a note that there is no IPv6 one, so that phones which
        /// ask for both don't wait for it.
        /// </summary>
        private byte[] BuildAnswer(IPAddress address, int id, byte[] question, bool withAddress, bool legacy)
        {
            int cls = legacy ? ClassIn : ClassIn | TopBit;
            int keep = legacy ? SecondsToKeepLegacy : SecondsToKeep;

            var m = new List<byte>();
            Add16(m, id);
            Add16(m, 0x8400); // an answer from the owner of the name
            Add16(m, question != null ? 1 : 0);
            Add16(m, withAddress || !legacy ? 1 : 0);
            Add16(m, 0);
            Add16(m, withAddress && !legacy ? 1 : 0);
            if (question != null) m.AddRange(question);

            if (withAddress)
            {
                AddName(m);
                Add16(m, TypeA); Add16(m, cls); Add16(m, 0); Add16(m, keep);
                Add16(m, 4);
                m.AddRange(address.GetAddressBytes());
            }

            if (!legacy)
            {
                AddName(m);
                Add16(m, TypeNsec); Add16(m, cls); Add16(m, 0); Add16(m, keep);
                var rest = new List<byte>();
                AddName(rest);
                rest.Add(0); rest.Add(1); rest.Add(0x40); // only an IPv4 address exists
                Add16(m, rest.Count);
                m.AddRange(rest);
            }
            return m.ToArray();
        }

        private void AddName(List<byte> m)
        {
            foreach (string label in _host.Split('.'))
            {
                m.Add((byte)label.Length);
                m.AddRange(Encoding.ASCII.GetBytes(label));
            }
            m.Add(0);
        }

        private static void Add16(List<byte> m, int value)
        {
            m.Add((byte)(value >> 8));
            m.Add((byte)value);
        }

        private static int U16(byte[] data, int at) => data[at] << 8 | data[at + 1];

        private static string ReadName(byte[] data, int size, ref int at)
        {
            var name = new StringBuilder();
            int p = at, jumps = 0;
            bool jumped = false;
            while (true)
            {
                if (p >= size) throw new IndexOutOfRangeException();
                int length = data[p];
                if (length == 0)
                {
                    if (!jumped) at = p + 1;
                    return name.ToString();
                }
                if ((length & 0xC0) == 0xC0) // the rest of the name is elsewhere in the message
                {
                    if (++jumps > 20) throw new IndexOutOfRangeException();
                    if (!jumped) at = p + 2;
                    jumped = true;
                    p = U16(data, p) & 0x3FFF;
                    continue;
                }
                if (length > 63 || p + 1 + length > size) throw new IndexOutOfRangeException();
                if (name.Length > 0) name.Append('.');
                name.Append(Encoding.UTF8.GetString(data, p + 1, length));
                p += 1 + length;
            }
        }
    }
}
