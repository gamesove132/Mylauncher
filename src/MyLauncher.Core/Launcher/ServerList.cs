using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MyLauncher.Core;

namespace MyLauncher.Launch
{
    /// <summary>servers.dat самої гри (NBT без стиснення). Чужі записи й невідомі поля не змінюються;
    /// файл, який не вдалося розібрати, не чіпаємо.</summary>
    public static class GameServerList
    {
        class Tag
        {
            public byte Type, ItemType;
            public byte[] Raw;                 // числа, рядки та масиви - байти як є
            public List<Tag> Items;
            public List<KeyValuePair<byte[], Tag>> Fields;
            public Tag Field(string name)
            {
                return Fields == null ? null : Fields.Where(f => Encoding.UTF8.GetString(f.Key) == name).Select(f => f.Value).FirstOrDefault();
            }
        }

        static byte[] Take(BinaryReader r, int n)
        {
            if (n < 0 || n > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("nbt");
            return r.ReadBytes(n);
        }

        static int BigInt(byte[] b) { return b.Aggregate(0, (acc, x) => acc << 8 | x); }

        static Tag Read(BinaryReader r, byte type, int depth)
        {
            if (depth > 32) throw new InvalidDataException("nbt: depth");
            var tag = new Tag { Type = type };
            int[] sizes = { 0, 1, 2, 4, 8, 4, 8 };
            if (type >= 1 && type <= 6) tag.Raw = Take(r, sizes[type]);
            else if (type == 7 || type == 11 || type == 12)
            {
                var head = Take(r, 4);
                long length = (long)BigInt(head) * (type == 7 ? 1 : type == 11 ? 4 : 8);
                if (length < 0 || length > int.MaxValue) throw new InvalidDataException("nbt");
                tag.Raw = head.Concat(Take(r, (int)length)).ToArray();
            }
            else if (type == 8)
            {
                var head = Take(r, 2);
                tag.Raw = head.Concat(Take(r, BigInt(head))).ToArray();
            }
            else if (type == 9)
            {
                tag.ItemType = Take(r, 1)[0];
                int count = BigInt(Take(r, 4));
                if (count < 0 || (count > 0 && tag.ItemType == 0) || count > r.BaseStream.Length) throw new InvalidDataException("nbt: list");
                tag.Items = new List<Tag>();
                for (int i = 0; i < count; i++) tag.Items.Add(Read(r, tag.ItemType, depth + 1));
            }
            else if (type == 10)
            {
                tag.Fields = new List<KeyValuePair<byte[], Tag>>();
                while (true)
                {
                    byte sub = Take(r, 1)[0];
                    if (sub == 0) break;
                    var name = Take(r, BigInt(Take(r, 2)));
                    tag.Fields.Add(new KeyValuePair<byte[], Tag>(name, Read(r, sub, depth + 1)));
                }
            }
            else throw new InvalidDataException("nbt: tag");
            return tag;
        }

        static void Big(Stream s, int value, int bytes)
        {
            for (int i = bytes - 1; i >= 0; i--) s.WriteByte((byte)(value >> (i * 8)));
        }

        static void Write(Stream s, Tag tag)
        {
            if (tag.Raw != null) s.Write(tag.Raw, 0, tag.Raw.Length);
            else if (tag.Type == 9)
            {
                s.WriteByte(tag.ItemType);
                Big(s, tag.Items.Count, 4);
                foreach (var item in tag.Items) Write(s, item);
            }
            else
            {
                foreach (var f in tag.Fields)
                {
                    s.WriteByte(f.Value.Type);
                    Big(s, f.Key.Length, 2);
                    s.Write(f.Key, 0, f.Key.Length);
                    Write(s, f.Value);
                }
                s.WriteByte(0);
            }
        }

        /// <summary>«Модифікований UTF-8» Java: NUL як C0 80, символи поза BMP парою сурогатів.</summary>
        static Tag Text(string text)
        {
            var bytes = new List<byte>();
            foreach (char c in text)
            {
                if (c > 0 && c < 0x80) bytes.Add((byte)c);
                else if (c < 0x800) { bytes.Add((byte)(0xC0 | c >> 6)); bytes.Add((byte)(0x80 | (c & 0x3F))); }
                else { bytes.Add((byte)(0xE0 | c >> 12)); bytes.Add((byte)(0x80 | (c >> 6 & 0x3F))); bytes.Add((byte)(0x80 | (c & 0x3F))); }
            }
            if (bytes.Count > 65535) throw new InvalidDataException("nbt: long string");
            return new Tag { Type = 8, Raw = new[] { (byte)(bytes.Count >> 8), (byte)bytes.Count }.Concat(bytes).ToArray() };
        }

        static string TextOf(Tag entry, string field)
        {
            var t = entry.Field(field);
            return t == null || t.Type != 8 ? "" : Encoding.UTF8.GetString(t.Raw, 2, t.Raw.Length - 2);
        }

        static Tag Load(string gameDir, out Tag list)
        {
            list = null;
            var path = Path.Combine(gameDir, "servers.dat");
            Tag root;
            if (!File.Exists(path)) root = new Tag { Type = 10, Fields = new List<KeyValuePair<byte[], Tag>>() };
            else
            {
                try
                {
                    if (new FileInfo(path).Length > 8 << 20) return null;
                    using (var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(path))))
                    {
                        if (Take(r, 1)[0] != 10) return null;
                        Take(r, BigInt(Take(r, 2)));
                        root = Read(r, 10, 0);
                    }
                }
                catch (IOException) { return null; }
                catch (InvalidDataException) { return null; }
            }
            list = root.Field("servers");
            if (list != null && (list.Type != 9 || (list.ItemType != 10 && list.ItemType != 0))) return null;
            if (list == null)
            {
                list = new Tag { Type = 9, ItemType = 10, Items = new List<Tag>() };
                root.Fields.Add(new KeyValuePair<byte[], Tag>(Encoding.ASCII.GetBytes("servers"), list));
            }
            list.ItemType = 10;
            return root;
        }

        static void Save(string gameDir, Tag root)
        {
            var path = Path.Combine(gameDir, "servers.dat");
            var backup = path + ".mylauncher.bak";
            if (File.Exists(path) && !File.Exists(backup)) File.Copy(path, backup);
            var s = new MemoryStream();
            s.Write(new byte[] { 10, 0, 0 }, 0, 3);
            Write(s, root);
            Files.WriteAtomic(path, s.ToArray());
        }

        static bool SameAddress(string ip, string host, int port)
        {
            ip = ip.Trim().ToLowerInvariant();
            if (ip.EndsWith(":25565")) ip = ip.Substring(0, ip.Length - 6);
            return ip == (port == 25565 ? host.Trim().ToLowerInvariant() : host.Trim().ToLowerInvariant() + ":" + port);
        }

        /// <returns>"added", "exists" або "unreadable"</returns>
        public static string Add(string gameDir, string name, string host, int port)
        {
            Tag list;
            var root = Load(gameDir, out list);
            if (root == null) return "unreadable";
            if (list.Items.Any(e => SameAddress(TextOf(e, "ip"), host, port))) return "exists";
            list.Items.Add(new Tag
            {
                Type = 10,
                Fields = new List<KeyValuePair<byte[], Tag>>
                {
                    new KeyValuePair<byte[], Tag>(Encoding.ASCII.GetBytes("ip"), Text(port == 25565 ? host : host + ":" + port)),
                    new KeyValuePair<byte[], Tag>(Encoding.ASCII.GetBytes("name"), Text(string.IsNullOrEmpty(name) ? host : name)),
                }
            });
            try { Save(gameDir, root); }
            catch (IOException) { return "unreadable"; }
            catch (UnauthorizedAccessException) { return "unreadable"; }
            return "added";
        }

        /// <summary>Прибирає запис лише коли збігаються і адреса, і назва.</summary>
        public static bool Remove(string gameDir, string name, string host, int port)
        {
            Tag list;
            var root = Load(gameDir, out list);
            if (root == null) return false;
            var expected = string.IsNullOrEmpty(name) ? host : name;
            if (list.Items.RemoveAll(e => SameAddress(TextOf(e, "ip"), host, port) && TextOf(e, "name") == expected) == 0) return false;
            try { Save(gameDir, root); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            return true;
        }

        public static List<string> Addresses(string gameDir)
        {
            Tag list;
            return Load(gameDir, out list) == null ? null : list.Items.Select(e => TextOf(e, "name") + "|" + TextOf(e, "ip")).ToList();
        }
    }
}
