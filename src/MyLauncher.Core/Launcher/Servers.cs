using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MyLauncher.Core;

namespace MyLauncher.Launch
{
    public class SavedServer
    {
        public string Name, Host, Edition = "java";
        public int Port;
    }

    public class PingResult
    {
        public string Online, Max, Version;
        public int Ms;
    }

    public static class Servers
    {
        public static ServerTarget ParseAddress(string text, string edition)
        {
            var host = (text ?? "").Trim();
            int port = edition == "bedrock" ? 19132 : 25565;
            if (host.Count(c => c == ':') == 1)
            {
                var p = host.Split(':');
                host = p[0];
                if (!int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port <= 0 || port >= 65536) throw new FormatException("port");
            }
            if (host.Length == 0 || host.Any(c => char.IsWhiteSpace(c) || "/\\|?&:\"".IndexOf(c) >= 0)) throw new FormatException("host");
            return new ServerTarget { Host = host, Port = port };
        }

        public static List<SavedServer> Load(string gameDir)
        {
            try
            {
                var list = Json.Parse(File.ReadAllText(Path.Combine(gameDir, "servers.json"), Encoding.UTF8)) as List<object>;
                return (list ?? new List<object>()).OfType<JObj>()
                    .Select(o => new SavedServer { Name = o.Str("name"), Host = o.Str("host"), Port = (int)o.Long("port"), Edition = o.Str("edition", "java") }).ToList();
            }
            catch (IOException) { return new List<SavedServer>(); }
            catch (FormatException) { return new List<SavedServer>(); }
        }

        public static void Save(string gameDir, IEnumerable<SavedServer> items)
        {
            Files.WriteText(Path.Combine(gameDir, "servers.json"),
                Json.Write(items.Select(s => JObj.Of("name", s.Name, "host", s.Host, "port", s.Port, "edition", s.Edition)).ToList()));
        }

        static void VarInt(Stream s, int n)
        {
            uint v = (uint)n;
            do { byte b = (byte)(v & 0x7F); v >>= 7; s.WriteByte((byte)(b | (v != 0 ? 0x80 : 0))); } while (v != 0);
        }

        static int ReadVarInt(Stream s)
        {
            int value = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                int b = s.ReadByte();
                if (b < 0) throw new IOException("closed");
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return value;
            }
            throw new IOException("bad varint");
        }

        public static PingResult PingJava(string host, int port, int timeoutMs = 4000)
        {
            var watch = Stopwatch.StartNew();
            using (var client = new TcpClient())
            {
                if (!client.ConnectAsync(host, port).Wait(timeoutMs)) throw new IOException("timeout");
                var stream = client.GetStream();
                stream.ReadTimeout = stream.WriteTimeout = timeoutMs;
                var name = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(host));
                var hs = new MemoryStream();
                hs.WriteByte(0);
                VarInt(hs, 767);
                VarInt(hs, name.Length);
                hs.Write(name, 0, name.Length);
                hs.WriteByte((byte)(port >> 8));
                hs.WriteByte((byte)port);
                hs.WriteByte(1);
                var packet = new MemoryStream();
                VarInt(packet, (int)hs.Length);
                hs.WriteTo(packet);
                packet.Write(new byte[] { 1, 0 }, 0, 2);
                stream.Write(packet.ToArray(), 0, (int)packet.Length);
                ReadVarInt(stream);
                ReadVarInt(stream);
                int size = ReadVarInt(stream);
                if (size < 0 || size > 1 << 20) throw new IOException("too big");
                var data = new byte[size];
                for (int read = 0; read < size; )
                {
                    int n = stream.Read(data, read, size - read);
                    if (n <= 0) throw new IOException("closed");
                    read += n;
                }
                var json = Json.ParseObject(Encoding.UTF8.GetString(data));
                var players = json.Obj("players") ?? new JObj();
                var version = json.Obj("version") ?? new JObj();
                return new PingResult { Online = players.Long("online").ToString(), Max = players.Long("max").ToString(), Version = version.Str("name"), Ms = (int)watch.ElapsedMilliseconds };
            }
        }

        public static PingResult PingBedrock(string host, int port, int timeoutMs = 4000)
        {
            var magic = new byte[] { 0x00, 0xff, 0xff, 0x00, 0xfe, 0xfe, 0xfe, 0xfe, 0xfd, 0xfd, 0xfd, 0xfd, 0x12, 0x34, 0x56, 0x78 };
            var watch = Stopwatch.StartNew();
            using (var udp = new UdpClient())
            {
                udp.Client.ReceiveTimeout = timeoutMs;
                var packet = new byte[1 + 8 + 16 + 8];
                packet[0] = 1;
                Array.Copy(magic, 0, packet, 9, 16);
                packet[packet.Length - 1] = 2;
                udp.Send(packet, packet.Length, host, port);
                var from = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref from);
                if (data.Length < 35 || data[0] != 0x1C) throw new IOException("bad reply");
                var f = Encoding.UTF8.GetString(data, 35, data.Length - 35).Split(';');
                if (f.Length < 6) throw new IOException("bad reply");
                return new PingResult { Online = f[4], Max = f[5], Version = f[3], Ms = (int)watch.ElapsedMilliseconds };
            }
        }

        public static string BedrockAddUri(string name, string host, int port, string scheme)
        {
            return scheme + "://?addExternalServer=" + Uri.EscapeDataString(name.Replace('|', ' ')) + "|" + host + ":" + port;
        }
    }
}
