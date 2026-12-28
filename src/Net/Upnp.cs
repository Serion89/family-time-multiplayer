using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FamilyTimeMP
{
    /// <summary>
    /// Asks the home router, with UPnP, to open the game's TCP port while a world is hosted. Only when the host switched
    /// it on. Runs on its own thread, and its only output is <see cref="Status"/>.
    /// </summary>
    internal sealed class Upnp
    {
        /// <summary>Tests only: a pretend router on this computer, asked instead of the network.</summary>
        internal static IPEndPoint TestGateway;

        private const int LeaseSeconds = 3600, MaxReply = 65536, TimeoutMs = 3000;

        private sealed class Gateway
        {
            public IPEndPoint Address;
            public string Path, Service, LocalIp;
        }

        private readonly int _port;
        private readonly Thread _thread;
        private volatile bool _stop;

        /// <summary>A sentence for the player, empty until there is one.</summary>
        public volatile string Status = "";

        // The game's Socket class has no SendTo and no ReceiveFrom, so the search uses Windows itself.
        [DllImport("ws2_32.dll")]
        private static extern int sendto(IntPtr socket, byte[] data, int length, int flags, byte[] address, int addressLength);

        [DllImport("ws2_32.dll")]
        private static extern int recvfrom(IntPtr socket, byte[] data, int length, int flags, byte[] address, ref int addressLength);

        public Upnp(int port)
        {
            _port = port;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Name = "FamilyTimeMP upnp";
            _thread.Start();
        }

        /// <summary>Tells the thread to close the port again. Does not wait.</summary>
        public void Stop() { _stop = true; }

        /// <summary>Only when the game is closing: gives the thread a moment to close the port.</summary>
        public void Wait(int milliseconds) { _thread.Join(milliseconds); }

        private void Run()
        {
            try
            {
                Gateway gateway = Find();
                if (gateway == null)
                {
                    Status = "Router: no answer. UPnP may be switched off there.";
                    return;
                }
                if (_stop) return;
                string error = Map(gateway);
                if (error != null)
                {
                    Status = "Router: port " + _port + " could not be opened, " + error + ".";
                    return;
                }
                try
                {
                    Status = Describe(gateway);
                    while (!_stop)
                    {
                        // Half the lease, in steps small enough to stop quickly.
                        for (int i = 0; i < LeaseSeconds * 5 / 2 && !_stop; i++) Thread.Sleep(200);
                        if (!_stop) Map(gateway);
                    }
                }
                finally
                {
                    string ignored;
                    Soap(gateway, "DeletePortMapping", Argument("NewRemoteHost", "") + Argument("NewExternalPort", _port) + Argument("NewProtocol", "TCP"), out ignored);
                }
            }
            catch (Exception ex)
            {
                Log.Info("UPnP failed: " + ex.Message);
                Status = "Router: it could not be set up.";
            }
        }

        private string Describe(Gateway gateway)
        {
            string reply, address = null;
            if (Soap(gateway, "GetExternalIPAddress", "", out reply) == 200) address = Tag(reply, "NewExternalIPAddress");
            IPAddress ip;
            if (address == null || !IPAddress.TryParse(address, out ip) || ip.GetAddressBytes().Length != 4)
                return "Router: port " + _port + " is open.";
            byte[] b = ip.GetAddressBytes();
            if (IsPrivate(b, 0) || (b[0] == 100 && b[1] >= 64 && b[1] < 128))
                return "Router: port open, but your provider blocks friends outside. Use a VPN app.";
            return "Router: port " + _port + " is open. Friends outside use " + ip + ".";
        }

        private string Map(Gateway gateway)
        {
            string reply;
            int status = Soap(gateway, "AddPortMapping", Argument("NewRemoteHost", "") + Argument("NewExternalPort", _port) + Argument("NewProtocol", "TCP")
                + Argument("NewInternalPort", _port) + Argument("NewInternalClient", gateway.LocalIp) + Argument("NewEnabled", 1)
                + Argument("NewPortMappingDescription", "Family Time Multiplayer") + Argument("NewLeaseDuration", LeaseSeconds), out reply);
            if (status == 200) return null;
            string code = Tag(reply, "errorCode");
            if (code == "718") return "another device already uses it";
            if (code == "725") return "the router only allows openings that never expire";
            return "the router refused (" + (code == null ? status.ToString() : Text.Clean(code, 8)) + ")";
        }

        private static string Argument(string name, object value) { return "<" + name + ">" + value + "</" + name + ">"; }

        // ---- Finding the router ----

        private static bool IsPrivate(byte[] b, int at)
        {
            return b[at] == 10 || (b[at] == 172 && b[at + 1] >= 16 && b[at + 1] < 32) || (b[at] == 192 && b[at + 1] == 168);
        }

        private static bool MayBeRouter(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 && (IsPrivate(b, 0) || (TestGateway != null && b[0] == 127));
        }

        private Gateway Find()
        {
            IPEndPoint target = TestGateway ?? new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReceiveTimeout, 1000);
                byte[] search = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n"
                    + "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
                byte[] to = new byte[16], from = new byte[16], buffer = new byte[2048];
                to[0] = 2; // IPv4
                to[2] = (byte)(target.Port >> 8);
                to[3] = (byte)target.Port;
                Buffer.BlockCopy(target.Address.GetAddressBytes(), 0, to, 4, 4);
                int start = Environment.TickCount;
                for (int attempt = 0; attempt < 12 && !_stop && unchecked(Environment.TickCount - start) < 5000; attempt++)
                {
                    if (attempt < 2) sendto(socket.Handle, search, search.Length, 0, to, to.Length);
                    int length = from.Length;
                    int count = recvfrom(socket.Handle, buffer, buffer.Length, 0, from, ref length);
                    if (count <= 0) continue;
                    IPAddress sender = new IPAddress(new[] { from[4], from[5], from[6], from[7] });
                    if (!MayBeRouter(sender)) continue;
                    Gateway gateway = Read(sender, Encoding.ASCII.GetString(buffer, 0, count));
                    if (gateway != null) return gateway;
                }
                return null;
            }
            finally { socket.Close(); }
        }

        // The answer names a description file. It is only fetched from the machine that answered.
        private Gateway Read(IPAddress sender, string answer)
        {
            int at = answer.IndexOf("\nlocation:", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            at += "\nlocation:".Length;
            int end = answer.IndexOf('\r', at);
            IPEndPoint address;
            string path, description, local;
            if (end < 0 || !ParseUrl(answer.Substring(at, end - at).Trim(), out address, out path) || !address.Address.Equals(sender)) return null;
            if (Http(address, "GET " + path + " HTTP/1.0\r\nHost: " + address + "\r\nConnection: close\r\n\r\n", out description, out local) != 200) return null;
            string[] services = { "urn:schemas-upnp-org:service:WANIPConnection:", "urn:schemas-upnp-org:service:WANPPPConnection:" };
            for (int i = 0; i < services.Length; i++)
            {
                int found = description.IndexOf(services[i], StringComparison.Ordinal);
                if (found < 0) continue;
                int from = -1, to = description.IndexOf("</service>", found, StringComparison.Ordinal);
                for (int next = description.IndexOf("<service>", StringComparison.Ordinal); next >= 0 && next < found;
                    next = description.IndexOf("<service>", next + 1, StringComparison.Ordinal)) from = next;
                if (from < 0 || to < 0) continue;
                string service = description.Substring(from, to - from), type = Tag(service, "serviceType"), control = Tag(service, "controlURL");
                if (type == null || control == null) continue;
                if (control.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    IPEndPoint other;
                    if (!ParseUrl(control, out other, out control) || !other.Equals(address)) continue;
                }
                else if (!control.StartsWith("/")) control = "/" + control;
                if (!Plain(control) || !Plain(type)) continue;
                return new Gateway { Address = address, Path = control, Service = type, LocalIp = local };
            }
            return null;
        }

        // Nothing from the router may break out of the request it is put into.
        private static bool Plain(string text)
        {
            if (text.Length > 200) return false;
            for (int i = 0; i < text.Length; i++) if (text[i] <= ' ' || text[i] > '~' || text[i] == '"' || text[i] == '<') return false;
            return true;
        }

        private static bool ParseUrl(string url, out IPEndPoint address, out string path)
        {
            address = null;
            path = "/";
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
            string rest = url.Substring(7);
            int slash = rest.IndexOf('/');
            if (slash >= 0)
            {
                path = rest.Substring(slash);
                rest = rest.Substring(0, slash);
            }
            int colon = rest.IndexOf(':'), port = 80;
            if (colon >= 0 && (!int.TryParse(rest.Substring(colon + 1), out port) || port < 1 || port > 65535)) return false;
            IPAddress ip;
            if (!IPAddress.TryParse(colon >= 0 ? rest.Substring(0, colon) : rest, out ip) || !MayBeRouter(ip) || !Plain(path)) return false;
            address = new IPEndPoint(ip, port);
            return true;
        }

        private static string Tag(string xml, string name)
        {
            int from = xml.IndexOf("<" + name + ">", StringComparison.Ordinal);
            if (from < 0) return null;
            from += name.Length + 2;
            int to = xml.IndexOf("</" + name + ">", from, StringComparison.Ordinal);
            return to < 0 ? null : xml.Substring(from, to - from).Trim();
        }

        // ---- Talking to the router ----

        private int Soap(Gateway gateway, string action, string arguments, out string reply)
        {
            string body = "<?xml version=\"1.0\"?>\r\n<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" "
                + "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" + action + " xmlns:u=\"" + gateway.Service + "\">"
                + arguments + "</u:" + action + "></s:Body></s:Envelope>";
            string local;
            return Http(gateway.Address, "POST " + gateway.Path + " HTTP/1.0\r\nHost: " + gateway.Address + "\r\nContent-Type: text/xml; charset=\"utf-8\"\r\n"
                + "SOAPAction: \"" + gateway.Service + "#" + action + "\"\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body)
                + "\r\nConnection: close\r\n\r\n" + body, out reply, out local);
        }

        // One request, one reply. Returns the HTTP status, 0 when the answer makes no sense.
        private static int Http(IPEndPoint address, string request, out string body, out string localIp)
        {
            body = "";
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReceiveTimeout, TimeoutMs);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.SendTimeout, TimeoutMs);
                IAsyncResult attempt = socket.BeginConnect(address, null, null);
                if (!attempt.AsyncWaitHandle.WaitOne(TimeoutMs, false)) throw new SocketException();
                socket.EndConnect(attempt);
                localIp = ((IPEndPoint)socket.LocalEndPoint).Address.ToString();
                byte[] data = Encoding.UTF8.GetBytes(request);
                for (int sent = 0; sent < data.Length;) sent += socket.Send(data, sent, data.Length - sent, SocketFlags.None);
                byte[] buffer = new byte[MaxReply];
                int length = 0, start = Environment.TickCount;
                while (length < buffer.Length && unchecked(Environment.TickCount - start) < TimeoutMs)
                {
                    int count = socket.Receive(buffer, length, buffer.Length - length, SocketFlags.None);
                    if (count <= 0) break;
                    length += count;
                }
                string text = Encoding.UTF8.GetString(buffer, 0, length);
                int head = text.IndexOf("\r\n\r\n", StringComparison.Ordinal), status;
                if (head < 0 || text.Length < 12 || !text.StartsWith("HTTP/") || !int.TryParse(text.Substring(9, 3), out status)) return 0;
                body = text.Substring(head + 4);
                return status;
            }
            finally { socket.Close(); }
        }
    }
}
