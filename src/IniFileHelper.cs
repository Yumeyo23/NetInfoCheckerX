using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NetInfoCheckerX
{
    /// <summary>
    /// Reads and writes INI files as ordinary UTF-8 text. Existing UTF-16 and
    /// system-ANSI files are decoded and migrated to UTF-8 with a BOM on first use.
    /// </summary>
    internal static class IniFileHelper
    {
        private static readonly object SyncRoot = new object();
        private static readonly Encoding Utf8WithBom = new UTF8Encoding(true);
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static int GetPrivateProfileString(
            string section,
            string key,
            string defaultValue,
            StringBuilder buffer,
            int size,
            string filePath)
        {
            string value = defaultValue ?? string.Empty;

            try
            {
                lock (SyncRoot)
                    value = ReadDocument(filePath).GetValue(section, key, value);
            }
            catch
            {
                value = defaultValue ?? string.Empty;
            }

            if (buffer == null || size <= 0)
                return 0;

            int maxLength = Math.Max(0, size - 1);
            if (value.Length > maxLength)
                value = value.Substring(0, maxLength);

            buffer.Clear();
            buffer.Append(value);
            return value.Length;
        }

        internal static Func<string, string, string, string> ReadSnapshot(string filePath, int maxLength)
        {
            try
            {
                IniDocument document;
                lock (SyncRoot)
                    document = ReadDocument(filePath);
                return CreateSnapshot(document, maxLength);
            }
            catch { return (section, key, fallback) => fallback; }
        }

        internal static Func<string, string, string, string> ReadTextSnapshot(string text, int maxLength) =>
            CreateSnapshot(IniDocument.Parse(text), maxLength);

        private static Func<string, string, string, string> CreateSnapshot(IniDocument document, int maxLength) =>
            (section, key, fallback) =>
            {
                string value = document.GetValue(section, key, fallback);
                return value.Length <= maxLength ? value : value.Substring(0, maxLength);
            };

        private static IniDocument ReadDocument(string filePath)
        {
            string text = ReadText(filePath, out bool needsMigration);
            IniDocument document = IniDocument.Parse(text);
            if (needsMigration && File.Exists(filePath))
            {
                try { File.WriteAllText(filePath, text, Utf8WithBom); }
                catch { }
            }
            return document;
        }

        internal static bool WriteValues(string section, string filePath, IEnumerable<KeyValuePair<string, string>> values)
        {
            try
            {
                lock (SyncRoot)
                {
                    var document = IniDocument.Parse(ReadText(filePath, out _));
                    foreach (var item in values)
                    {
                        if (item.Value == null)
                            document.DeleteValue(section, item.Key);
                        else
                            document.SetValue(section, item.Key, SanitizeValue(item.Value));
                    }
                    SaveDocument(filePath, document);
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool DeleteSectionAndWriteValue(
            string sectionToDelete,
            string sectionToWrite,
            string key,
            string value,
            string filePath)
        {
            if (string.IsNullOrEmpty(sectionToDelete) || string.IsNullOrEmpty(sectionToWrite) || string.IsNullOrEmpty(key))
                return false;

            try
            {
                lock (SyncRoot)
                {
                    IniDocument document = IniDocument.Parse(ReadText(filePath, out _));
                    document.DeleteSection(sectionToDelete);
                    document.SetValue(sectionToWrite, key, SanitizeValue(value ?? string.Empty));
                    SaveDocument(filePath, document);
                }
                return true;
            }
            catch { return false; }
        }

        private static void SaveDocument(string filePath, IniDocument document)
        {
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(filePath, document.ToString(), Utf8WithBom);
        }

        public static int WritePrivateProfileString(
            string section,
            string key,
            string value,
            string filePath)
        {
            try
            {
                lock (SyncRoot)
                {
                    // 删除不存在的设置不应创建 INI 文件或目录。
                    if ((key == null || value == null) && !File.Exists(filePath))
                        return 1;

                    bool ignored;
                    IniDocument document = IniDocument.Parse(ReadText(filePath, out ignored));

                    if (key == null)
                        document.DeleteSection(section);
                    else if (value == null)
                        document.DeleteValue(section, key);
                    else
                        document.SetValue(section, key, SanitizeValue(value));

                    SaveDocument(filePath, document);
                }

                return 1;
            }
            catch
            {
                // Match the old Win32 calls: callers can treat zero as a failed write.
                return 0;
            }
        }

        internal static bool EnsureValueExists(string section, string key, string defaultValue, string filePath)
        {
            try
            {
                lock (SyncRoot)
                {
                    bool ignored;
                    IniDocument document = IniDocument.Parse(ReadText(filePath, out ignored));
                    // 空值也是用户已有配置；仅在键缺失时补齐，不重复添加节。
                    if (document.GetValue(section, key, null) != null) return true;
                    document.SetValue(section, key, SanitizeValue(defaultValue));
                    SaveDocument(filePath, document);
                    return true;
                }
            }
            catch { return false; }
        }

        private static string ReadText(string filePath, out bool needsMigration)
        {
            needsMigration = false;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return string.Empty;

            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
            {
                needsMigration = true;
                return string.Empty;
            }

            if (HasPrefix(bytes, 0xEF, 0xBB, 0xBF))
                return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);

            needsMigration = true;

            if (HasPrefix(bytes, 0xFF, 0xFE))
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

            if (HasPrefix(bytes, 0xFE, 0xFF))
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

            if (LooksLikeUtf16(bytes, littleEndian: true))
                return Encoding.Unicode.GetString(bytes);

            if (LooksLikeUtf16(bytes, littleEndian: false))
                return Encoding.BigEndianUnicode.GetString(bytes);

            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Default.GetString(bytes);
            }
        }

        private static bool HasPrefix(byte[] bytes, params byte[] prefix)
        {
            if (bytes.Length < prefix.Length)
                return false;

            for (int i = 0; i < prefix.Length; i++)
            {
                if (bytes[i] != prefix[i])
                    return false;
            }

            return true;
        }

        private static bool LooksLikeUtf16(byte[] bytes, bool littleEndian)
        {
            int pairs = Math.Min(bytes.Length / 2, 256);
            if (pairs < 2)
                return false;

            int expectedZeroBytes = 0;
            int otherZeroBytes = 0;
            for (int i = 0; i < pairs; i++)
            {
                byte first = bytes[i * 2];
                byte second = bytes[i * 2 + 1];
                byte expected = littleEndian ? second : first;
                byte other = littleEndian ? first : second;

                if (expected == 0) expectedZeroBytes++;
                if (other == 0) otherZeroBytes++;
            }

            return expectedZeroBytes >= Math.Max(2, pairs / 3)
                && expectedZeroBytes > otherZeroBytes * 2;
        }

        private static string SanitizeValue(string value)
        {
            return value.Replace("\r", string.Empty).Replace("\n", string.Empty);
        }

        private sealed class IniDocument
        {
            private readonly List<string> _lines;

            private IniDocument(List<string> lines)
            {
                _lines = lines;
            }

            public static IniDocument Parse(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return new IniDocument(new List<string>());

                string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
                return new IniDocument(new List<string>(normalized.Split('\n')));
            }

            public string GetValue(string section, string key, string defaultValue)
            {
                if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
                    return defaultValue;

                int start;
                int end;
                if (!FindSection(section, out start, out end))
                    return defaultValue;

                for (int i = start + 1; i < end; i++)
                {
                    string foundKey;
                    string foundValue;
                    if (TryParseKeyValue(_lines[i], out foundKey, out foundValue)
                        && string.Equals(foundKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return foundValue;
                    }
                }

                return defaultValue;
            }

            public void SetValue(string section, string key, string value)
            {
                if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
                    return;

                int start;
                int end;
                if (FindSection(section, out start, out end))
                {
                    for (int i = start + 1; i < end; i++)
                    {
                        string foundKey;
                        string ignored;
                        if (TryParseKeyValue(_lines[i], out foundKey, out ignored)
                            && string.Equals(foundKey, key, StringComparison.OrdinalIgnoreCase))
                        {
                            int equalsIndex = _lines[i].IndexOf('=');
                            _lines[i] = _lines[i].Substring(0, equalsIndex + 1) + value;
                            return;
                        }
                    }

                    int insertIndex = end;
                    while (insertIndex > start + 1 && string.IsNullOrWhiteSpace(_lines[insertIndex - 1]))
                        insertIndex--;
                    _lines.Insert(insertIndex, key + "=" + value);
                    return;
                }

                if (_lines.Count > 0 && !string.IsNullOrWhiteSpace(_lines[_lines.Count - 1]))
                    _lines.Add(string.Empty);

                _lines.Add("[" + section + "]");
                _lines.Add(key + "=" + value);
            }

            public void DeleteValue(string section, string key)
            {
                if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
                    return;

                int start;
                int end;
                if (!FindSection(section, out start, out end))
                    return;

                for (int i = end - 1; i > start; i--)
                {
                    string foundKey;
                    string ignored;
                    if (TryParseKeyValue(_lines[i], out foundKey, out ignored)
                        && string.Equals(foundKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        _lines.RemoveAt(i);
                    }
                }
            }

            public void DeleteSection(string section)
            {
                if (string.IsNullOrEmpty(section))
                    return;

                int start;
                int end;
                if (FindSection(section, out start, out end))
                    _lines.RemoveRange(start, end - start);
            }

            public override string ToString()
            {
                return string.Join(Environment.NewLine, _lines);
            }

            private bool FindSection(string section, out int start, out int end)
            {
                start = -1;
                end = _lines.Count;

                for (int i = 0; i < _lines.Count; i++)
                {
                    string foundSection;
                    if (!TryParseSection(_lines[i], out foundSection))
                        continue;

                    if (start >= 0)
                    {
                        end = i;
                        return true;
                    }

                    if (string.Equals(foundSection, section, StringComparison.OrdinalIgnoreCase))
                        start = i;
                }

                return start >= 0;
            }

            private static bool TryParseSection(string line, out string section)
            {
                section = null;
                if (line == null)
                    return false;

                string trimmed = line.Trim();
                if (trimmed.Length < 2 || trimmed[0] != '[' || trimmed[trimmed.Length - 1] != ']')
                    return false;

                section = trimmed.Substring(1, trimmed.Length - 2).Trim();
                return section.Length > 0;
            }

            private static bool TryParseKeyValue(string line, out string key, out string value)
            {
                key = null;
                value = null;
                if (string.IsNullOrWhiteSpace(line))
                    return false;

                string trimmedStart = line.TrimStart();
                if (trimmedStart.StartsWith(";", StringComparison.Ordinal)
                    || trimmedStart.StartsWith("#", StringComparison.Ordinal))
                {
                    return false;
                }

                int equalsIndex = line.IndexOf('=');
                if (equalsIndex < 0)
                    return false;

                key = line.Substring(0, equalsIndex).Trim();
                value = line.Substring(equalsIndex + 1).Trim();
                return key.Length > 0;
            }
        }
    }
}

using System;
using System.Net;
using System.Net.Sockets;

namespace NetInfoCheckerX
{
    public static class IanaReservedIP
    {
        private struct IPv4Range
        {
            public uint Network;
            public int PrefixLength;
            public string NameCN;
            public string CIDR;
        }

        private static readonly IPv4Range[] IPv4SpecialRanges = new IPv4Range[]
        {
            new IPv4Range { Network = 0xFFFFFFFF, PrefixLength = 32, NameCN = "受限广播地址", CIDR = "255.255.255.255/32" },
            new IPv4Range { Network = 0xC00002AA, PrefixLength = 32, NameCN = "NAT64/DNS64发现", CIDR = "192.0.0.170/32" },
            new IPv4Range { Network = 0xC00002AB, PrefixLength = 32, NameCN = "NAT64/DNS64发现", CIDR = "192.0.0.171/32" },
            new IPv4Range { Network = 0xC0000008, PrefixLength = 32, NameCN = "IPv4虚拟地址", CIDR = "192.0.0.8/32" },
            new IPv4Range { Network = 0xC0000009, PrefixLength = 32, NameCN = "PCP任播", CIDR = "192.0.0.9/32" },
            new IPv4Range { Network = 0xC000000A, PrefixLength = 32, NameCN = "TURN任播", CIDR = "192.0.0.10/32" },
            new IPv4Range { Network = 0xC0000000, PrefixLength = 29, NameCN = "IPv4服务连续性前缀", CIDR = "192.0.0.0/29" },
            new IPv4Range { Network = 0xC0000000, PrefixLength = 24, NameCN = "IETF协议分配", CIDR = "192.0.0.0/24" },
            new IPv4Range { Network = 0xC0000200, PrefixLength = 24, NameCN = "文档/测试地址 (TEST-NET-1)", CIDR = "192.0.2.0/24" },
            new IPv4Range { Network = 0xC01FC400, PrefixLength = 24, NameCN = "AS112任播", CIDR = "192.31.196.0/24" },
            new IPv4Range { Network = 0xC034C100, PrefixLength = 24, NameCN = "AMT任播", CIDR = "192.52.193.0/24" },

            new IPv4Range { Network = 0xC0A80000, PrefixLength = 16, NameCN = "内网地址", CIDR = "192.168.0.0/16" },
            new IPv4Range { Network = 0xC0AF3000, PrefixLength = 24, NameCN = "AS112直接委托", CIDR = "192.175.48.0/24" },
            new IPv4Range { Network = 0xC6120000, PrefixLength = 15, NameCN = "基准测试", CIDR = "198.18.0.0/15" },
            new IPv4Range { Network = 0xC6336400, PrefixLength = 24, NameCN = "文档/测试地址 (TEST-NET-2)", CIDR = "198.51.100.0/24" },
            new IPv4Range { Network = 0xCB007100, PrefixLength = 24, NameCN = "文档/测试地址 (TEST-NET-3)", CIDR = "203.0.113.0/24" },
            new IPv4Range { Network = 0xAC100000, PrefixLength = 12, NameCN = "内网地址", CIDR = "172.16.0.0/12" },
            new IPv4Range { Network = 0xA9FE0000, PrefixLength = 16, NameCN = "链路本地地址", CIDR = "169.254.0.0/16" },
            new IPv4Range { Network = 0x7F000000, PrefixLength = 8, NameCN = "回环地址", CIDR = "127.0.0.0/8" },
            new IPv4Range { Network = 0x64400000, PrefixLength = 10, NameCN = "运营商级NAT (CGNAT)", CIDR = "100.64.0.0/10" },
            new IPv4Range { Network = 0x0A000000, PrefixLength = 8, NameCN = "内网地址", CIDR = "10.0.0.0/8" },
            new IPv4Range { Network = 0xE0000000, PrefixLength = 4, NameCN = "多播/组播地址", CIDR = "224.0.0.0/4" },
            new IPv4Range { Network = 0xF0000000, PrefixLength = 4, NameCN = "保留地址", CIDR = "240.0.0.0/4" },
            new IPv4Range { Network = 0x00000000, PrefixLength = 8, NameCN = "本网络", CIDR = "0.0.0.0/8" },
        };

        public static string Check(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return null;

            if (!IPAddress.TryParse(ip, out IPAddress ipAddr)) return null;
            return CheckAddress(ipAddr);
        }

        internal static string CheckAddress(IPAddress ipAddr)
        {
            if (ipAddr.AddressFamily == AddressFamily.InterNetwork)
            {
                uint ipUint = IpToUInt(ipAddr);
                foreach (var range in IPv4SpecialRanges)
                {
                    if (IsInRange(ipUint, range.Network, range.PrefixLength))
                    {
                        return $"{range.NameCN} ({range.CIDR})";
                    }
                }
            }
            else if (ipAddr.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return CheckIPv6(ipAddr);
            }

            return null;
        }

        internal static bool IsLocal(IPAddress address)
        {
            if (IPAddress.IsLoopback(address)) return true;
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;

            byte[] bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                return (bytes[0] & 0xfe) == 0xfc;

            return bytes[0] == 10 ||
                (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                (bytes[0] == 192 && bytes[1] == 168) ||
                (bytes[0] == 169 && bytes[1] == 254);
        }

        private static string CheckIPv6(IPAddress ipAddr)
        {
            byte[] bytes = ipAddr.GetAddressBytes();

            if (IPAddress.IsLoopback(ipAddr))
                return "本机回环 (::1/128)";

            bool allZero = true;
            for (int i = 0; i < 16; i++) { if (bytes[i] != 0) { allZero = false; break; } }
            if (allZero) return "未指定地址 (::/128)";

            if (ipAddr.IsIPv6LinkLocal)
                return "链路本地地址 (fe80::/10)";

            if ((bytes[0] & 0xfe) == 0xfc)
                return "唯一本地地址 (fc00::/7)";

            if (ipAddr.IsIPv6Multicast)
                return "组播地址 (ff00::/8)";

            if (bytes[0] == 0x20 && bytes[1] == 0x02)
                return "6to4隧道地址 (2002::/16)";

            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
                return "Teredo隧道地址 (2001::/32)";

            if (bytes[0] == 0x64 && bytes[1] == 0xff && bytes[2] == 0x9b && bytes[3] == 0x00)
                return "NAT64前缀 (64:ff9b::/96)";

            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8)
                return "文档/测试地址 (2001:db8::/32)";

            if (bytes[0] == 0x01 && bytes[1] == 0x00)
                return "丢弃地址 (100::/64)";

            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x00 && bytes[3] == 0x00
                && bytes[4] == 0x00 && bytes[5] == 0x00 && bytes[6] == 0x00 && bytes[7] == 0x00
                && bytes[8] == 0x00 && bytes[9] == 0x00 && bytes[10] == 0x00 && bytes[11] == 0xff
                && bytes[12] == 0xff)
                return "IPv4映射地址 (::ffff:0:0/96)";

            return null;
        }

        private static uint IpToUInt(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            if (BitConverter.IsLittleEndian) Array.Reverse(b);
            return BitConverter.ToUInt32(b, 0);
        }

        private static bool IsInRange(uint ip, uint network, int prefixLength)
        {
            if (prefixLength == 0) return true;
            if (prefixLength == 32) return ip == network;
            uint mask = 0xFFFFFFFFu << (32 - prefixLength);
            return (ip & mask) == (network & mask);
        }
    }
}
