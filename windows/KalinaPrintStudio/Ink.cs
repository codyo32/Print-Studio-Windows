using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace KalinaPrintStudio
{
    // Ink levels, read straight from a network printer over IPP (the same thing the Mac app does with ipptool).
    // The printer reports the name, color and level of every cartridge itself, so any IPP printer works
    // without a model table. PrinterModels below only adds model-specific extras (which black a paper uses,
    // nicer swatch colors). USB-only printers don't answer IPP; their Epson driver keeps the
    // status channel to itself.

    public sealed class InkReading
    {
        public List<string> Names = new();
        public List<string> Colors = new();   // "#RRGGBB" as the printer reports it, may be empty
        public List<int> Levels = new();       // percent; negative = unknown
        public string State = "unknown";
        public string Reasons = "";
        public string Model = "";
        public string Address = "";
        public bool HasLevels => Levels.Any(l => l >= 0);
    }

    public sealed class InkSnapshot
    {
        public DateTime Date { get; set; }
        public string Printer { get; set; } = "";
        public List<string> Names { get; set; } = new();
        public List<int> Levels { get; set; } = new();
        public string Source { get; set; } = "ipp";
        public string? Raw { get; set; }
    }

    /// <summary>
    /// Per-model extras. To add a printer, add an entry here: a name fragment that matches the Windows printer
    /// name, and which ink each black is. Everything else (ink names, colors, levels) comes from the printer.
    /// </summary>
    public sealed class PrinterModel
    {
        public string Match = "";                 // case-insensitive fragment of the Windows printer name or IPP model
        public string Title = "";                 // shown at the top of the Printer tab
        public bool SwapsBlacks;                  // shares one channel between Matte and Photo Black (purges on switch)
        public string MatteBlack = "matte black"; // fragment of the IPP marker name for each black
        public string PhotoBlack = "photo black";
    }

    public static class PrinterModels
    {
        public static readonly List<PrinterModel> All = new()
        {
            new PrinterModel { Match = "P900", Title = "EPSON SC-P900", SwapsBlacks = true },
            new PrinterModel { Match = "P700", Title = "EPSON SC-P700", SwapsBlacks = true },
        };

        public static PrinterModel? For(string printerOrModel) =>
            All.FirstOrDefault(m => printerOrModel.IndexOf(m.Match, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Matte papers print with Matte Black, glossy and luster ones with Photo Black.</summary>
        public static string BlackFor(string mediaHint)
        {
            var m = mediaHint.ToLowerInvariant();
            string[] matte = { "matte", "watercolor", "velvet", "fine art", "cold press", "hot press", "canvas", "archival", "ultrasmooth", "textured" };
            return matte.Any(m.Contains) ? "Matte Black" : "Photo Black";
        }
    }

    public static class InkColors
    {
        /// <summary>Swatch for the dark UI. Uses the printer's color but lifts the two blacks and violet so they show.</summary>
        public static System.Windows.Media.Color Display(string name, string reported)
        {
            var n = name.ToLowerInvariant();
            (byte r, byte g, byte b) c =
                n.Contains("matte black") ? ((byte)107, (byte)112, (byte)120) :
                n.Contains("photo black") || n == "black" || n.StartsWith("black") ? ((byte)33, (byte)33, (byte)36) :
                n.Contains("light light black") || n.Contains("light gray") || n.Contains("light grey") ? ((byte)199, (byte)199, (byte)199) :
                n.Contains("gray") || n.Contains("grey") || n.Contains("light black") ? ((byte)153, (byte)153, (byte)153) :
                n.Contains("violet") ? ((byte)82, (byte)87, (byte)217) :
                n.Contains("light cyan") ? ((byte)143, (byte)217, (byte)247) :
                n.Contains("cyan") ? ((byte)0, (byte)173, (byte)240) :
                n.Contains("light magenta") ? ((byte)247, (byte)173, (byte)204) :
                n.Contains("magenta") ? ((byte)237, (byte)0, (byte)140) :
                n.Contains("yellow") ? ((byte)255, (byte)242, (byte)0) :
                n.Contains("orange") ? ((byte)255, (byte)140, (byte)0) :
                n.Contains("red") ? ((byte)230, (byte)40, (byte)40) :
                n.Contains("green") ? ((byte)0, (byte)170, (byte)90) :
                n.Contains("blue") ? ((byte)40, (byte)90, (byte)230) :
                ParseHex(reported) ?? ((byte)140, (byte)140, (byte)140);
            return System.Windows.Media.Color.FromRgb(c.r, c.g, c.b);
        }

        static (byte, byte, byte)? ParseHex(string s)
        {
            s = s.Trim().TrimStart('#');
            if (s.Length != 6) return null;
            try { return (Convert.ToByte(s[..2], 16), Convert.ToByte(s.Substring(2, 2), 16), Convert.ToByte(s.Substring(4, 2), 16)); }
            catch { return null; }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // IPP Get-Printer-Attributes, by hand (RFC 8010): no extra packages.
    // ---------------------------------------------------------------------------------------------
    public static class Ipp
    {
        static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(4) };
        static readonly string[] Paths = { "/ipp/print", "/ipp/printer", "/ipp", "/" };

        public static InkReading? Read(string address)
        {
            var (host, port, path) = Split(address);
            if (host == "") return null;
            foreach (var p in path != null ? new[] { path } : Paths)
            {
                try
                {
                    var r = Ask(host, port, p);
                    if (r != null) { r.Address = $"{host}:{port}{p}"; return r; }
                }
                catch { }
            }
            return null;
        }

        /// <summary>"192.168.1.20", "epson.local:631", "ipp://host/ipp/print", "http://host:631/ipp/print".</summary>
        static (string host, int port, string? path) Split(string address)
        {
            var a = address.Trim();
            if (a == "") return ("", 631, null);
            if (!a.Contains("://")) a = "ipp://" + a;
            a = a.Replace("ipps://", "http://").Replace("ipp://", "http://");
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u)) return ("", 631, null);
            int port = u.IsDefaultPort ? 631 : u.Port;
            string? path = u.AbsolutePath.Length > 1 ? u.AbsolutePath : null;
            return (u.Host, port, path);
        }

        static InkReading? Ask(string host, int port, string path)
        {
            var uri = $"ipp://{host}:{port}{path}";
            var body = Request(uri, "printer-state", "printer-state-reasons", "printer-make-and-model",
                               "marker-names", "marker-colors", "marker-levels", "marker-types");
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/ipp");
            using var resp = http.PostAsync($"http://{host}:{port}{path}", content).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode) return null;
            var data = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return Parse(data);
        }

        static byte[] Request(string printerUri, params string[] wanted)
        {
            var ms = new MemoryStream();
            void B(int v) => ms.WriteByte((byte)v);
            void S(int v) { B(v >> 8); B(v & 0xFF); }
            void Attr(int tag, string name, string value)
            {
                var n = Encoding.UTF8.GetBytes(name); var v = Encoding.UTF8.GetBytes(value);
                B(tag); S(n.Length); ms.Write(n); S(v.Length); ms.Write(v);
            }
            S(0x0101); S(0x000B); B(0); B(0); B(0); B(1);      // IPP/1.1, Get-Printer-Attributes, request-id 1
            B(0x01);                                         // operation-attributes-tag
            Attr(0x47, "attributes-charset", "utf-8");
            Attr(0x48, "attributes-natural-language", "en");
            Attr(0x45, "printer-uri", printerUri);
            for (int i = 0; i < wanted.Length; i++) Attr(0x44, i == 0 ? "requested-attributes" : "", wanted[i]);
            B(0x03);                                         // end-of-attributes
            return ms.ToArray();
        }

        static readonly string[] States = { "", "", "", "idle", "printing", "stopped" };

        public static InkReading? Parse(byte[] d)
        {
            if (d.Length < 9) return null;
            int status = (d[2] << 8) | d[3];
            if (status >= 0x0400) return null;               // client or server error
            var attrs = new Dictionary<string, List<object>>();
            string current = "";
            int i = 8;
            while (i < d.Length)
            {
                int tag = d[i++];
                if (tag == 0x03) break;
                if (tag <= 0x0F) continue;                   // group delimiter
                if (i + 2 > d.Length) break;
                int nl = (d[i] << 8) | d[i + 1]; i += 2;
                if (i + nl + 2 > d.Length) break;
                string name = Encoding.UTF8.GetString(d, i, nl); i += nl;
                int vl = (d[i] << 8) | d[i + 1]; i += 2;
                if (i + vl > d.Length) break;
                object value;
                if ((tag == 0x21 || tag == 0x23) && vl == 4) value = (d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
                else value = Encoding.UTF8.GetString(d, i, vl);
                i += vl;
                if (nl > 0) { current = name; attrs[current] = new List<object>(); }
                if (current != "") attrs[current].Add(value);
            }

            var r = new InkReading();
            if (attrs.TryGetValue("printer-state", out var st) && st.Count > 0 && st[0] is int s && s >= 3 && s <= 5) r.State = States[s];
            if (attrs.TryGetValue("printer-state-reasons", out var rs)) r.Reasons = string.Join(",", rs.Select(x => x.ToString()));
            if (attrs.TryGetValue("printer-make-and-model", out var mm) && mm.Count > 0) r.Model = mm[0].ToString() ?? "";
            var names = attrs.GetValueOrDefault("marker-names") ?? new();
            var colors = attrs.GetValueOrDefault("marker-colors") ?? new();
            var levels = attrs.GetValueOrDefault("marker-levels") ?? new();
            var types = attrs.GetValueOrDefault("marker-types") ?? new();
            for (int k = 0; k < levels.Count; k++)
            {
                // Skip maintenance boxes and the like; keep ink, toner and anything unlabeled.
                var type = (k < types.Count ? types[k].ToString() ?? "" : "").ToLowerInvariant();
                var nm = k < names.Count ? names[k].ToString() ?? "" : $"Ink {k + 1}";
                var low = nm.ToLowerInvariant();
                if (type.StartsWith("waste") || low.Contains("maintenance") || low.Contains("waste")) continue;
                if (type.Length > 0 && !type.Contains("ink") && !type.Contains("toner")) continue;
                nm = CleanName(nm);
                r.Names.Add(nm);
                r.Colors.Add(k < colors.Count ? colors[k].ToString() ?? "" : "");
                r.Levels.Add(levels[k] is int lv ? lv : -1);
            }
            if (r.State == "unknown" && r.Reasons == "" && r.Levels.Count == 0) return null;
            return r;
        }

        static string CleanName(string n)
        {
            n = n.Trim();
            foreach (var suffix in new[] { " ink cartridge", " ink", " cartridge" })
                if (n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) n = n[..^suffix.Length];
            if (n.Length > 0 && char.IsLower(n[0])) n = char.ToUpper(n[0]) + n[1..];
            return n;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Finding the printer's network address.
    // ---------------------------------------------------------------------------------------------
    public static class PrinterAddress
    {
        /// <summary>The address Windows already uses for the queue, if its port is a TCP/IP or IPP port.</summary>
        public static string? FromPort(string printer)
        {
            var port = Spooler.PortName(printer);
            if (string.IsNullOrEmpty(port)) return null;
            if (port.StartsWith("http", StringComparison.OrdinalIgnoreCase) || port.StartsWith("ipp", StringComparison.OrdinalIgnoreCase))
                return port;
            if (IPAddress.TryParse(port, out _)) return port;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports\" + port);
                var host = key?.GetValue("HostName") as string;
                if (string.IsNullOrWhiteSpace(host)) host = key?.GetValue("IPAddress") as string;
                if (!string.IsNullOrWhiteSpace(host)) return host;
            }
            catch { }
            // Epson's own port monitor (EpsonNet Print) and similar name the port after the address.
            var m = System.Text.RegularExpressions.Regex.Match(port, @"\b(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})\b");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// Looks for IPP printers on the local network with multicast DNS (Bonjour), which network Epsons
        /// announce. Returns the best match for the printer name, e.g. "192.168.1.20:631/ipp/print".
        /// </summary>
        public static string? Discover(string printer, int millis = 2500)
        {
            var found = Mdns.Browse("_ipp._tcp.local", millis);
            if (found.Count == 0) return null;
            var tokens = printer.Split(new[] { ' ', '-', '_', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                                .Where(t => t.Length >= 3 && t.Any(char.IsDigit)).ToList();
            Mdns.Service? best =
                found.FirstOrDefault(s => tokens.Any(t => (s.Name + " " + s.Model).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0))
                ?? found.FirstOrDefault(s => (s.Name + " " + s.Model).IndexOf("EPSON", StringComparison.OrdinalIgnoreCase) >= 0);
            if (best == null) return null;
            return $"{best.Address}:{best.Port}/{best.Path.TrimStart('/')}";
        }
    }

    /// <summary>Just enough multicast DNS to find IPP printers: one PTR query, read the replies.</summary>
    public static class Mdns
    {
        public sealed class Service
        {
            public string Name = "", Host = "", Address = "", Path = "ipp/print", Model = "";
            public int Port = 631;
        }

        public static List<Service> Browse(string type, int millis)
        {
            var services = new Dictionary<string, Service>(StringComparer.OrdinalIgnoreCase);
            var hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                var q = Query(type);
                var dest = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
                udp.Send(q, q.Length, dest);
                var until = DateTime.UtcNow.AddMilliseconds(millis);
                bool resent = false;
                while (DateTime.UtcNow < until)
                {
                    if (!resent && DateTime.UtcNow > until.AddMilliseconds(-millis / 2)) { udp.Send(q, q.Length, dest); resent = true; }
                    udp.Client.ReceiveTimeout = 300;
                    try
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        var data = udp.Receive(ref from);
                        Read(data, from, type, services, hosts);
                    }
                    catch (SocketException) { }
                }
            }
            catch { }
            foreach (var s in services.Values)
                if (s.Address == "" && hosts.TryGetValue(s.Host, out var ip)) s.Address = ip;
            return services.Values.Where(s => s.Address != "").ToList();
        }

        static byte[] Query(string name)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });   // id 0, flags 0, 1 question
            foreach (var label in name.Split('.'))
            {
                var b = Encoding.ASCII.GetBytes(label);
                ms.WriteByte((byte)b.Length); ms.Write(b);
            }
            ms.WriteByte(0);
            ms.Write(new byte[] { 0, 12, 0x80, 1 });                       // PTR, class IN with unicast-response bit
            return ms.ToArray();
        }

        static void Read(byte[] d, IPEndPoint from, string type, Dictionary<string, Service> services, Dictionary<string, string> hosts)
        {
            if (d.Length < 12) return;
            int qd = (d[4] << 8) | d[5];
            int total = ((d[6] << 8) | d[7]) + ((d[8] << 8) | d[9]) + ((d[10] << 8) | d[11]);
            int i = 12;
            for (int k = 0; k < qd; k++) { Name(d, ref i); i += 4; }
            for (int k = 0; k < total && i < d.Length; k++)
            {
                string owner = Name(d, ref i);
                if (i + 10 > d.Length) return;
                int rtype = (d[i] << 8) | d[i + 1];
                int rdlen = (d[i + 8] << 8) | d[i + 9];
                i += 10;
                int start = i;
                if (start + rdlen > d.Length) return;
                switch (rtype)
                {
                    case 12: // PTR
                        if (owner.Equals(type, StringComparison.OrdinalIgnoreCase))
                        {
                            int j = start; var inst = Name(d, ref j);
                            if (!services.ContainsKey(inst)) services[inst] = new Service { Name = inst.Split('.')[0] };
                        }
                        break;
                    case 33: // SRV
                        {
                            var s = Get(services, owner);
                            s.Port = (d[start + 4] << 8) | d[start + 5];
                            int j = start + 6; s.Host = Name(d, ref j);
                            if (s.Address == "") s.Address = from.Address.ToString();
                        }
                        break;
                    case 16: // TXT
                        {
                            var s = Get(services, owner);
                            int j = start;
                            while (j < start + rdlen)
                            {
                                int len = d[j++];
                                var kv = Encoding.UTF8.GetString(d, j, Math.Min(len, start + rdlen - j));
                                j += len;
                                if (kv.StartsWith("rp=", StringComparison.OrdinalIgnoreCase)) s.Path = kv[3..];
                                else if (kv.StartsWith("ty=", StringComparison.OrdinalIgnoreCase)) s.Model = kv[3..];
                            }
                        }
                        break;
                    case 1: // A
                        if (rdlen == 4) hosts[owner] = new IPAddress(new[] { d[start], d[start + 1], d[start + 2], d[start + 3] }).ToString();
                        break;
                }
                i = start + rdlen;
            }
        }

        static Service Get(Dictionary<string, Service> services, string inst)
        {
            if (!services.TryGetValue(inst, out var s)) services[inst] = s = new Service { Name = inst.Split('.')[0] };
            return s;
        }

        static string Name(byte[] d, ref int i)
        {
            var parts = new List<string>();
            int pos = i; bool jumped = false; int guard = 0;
            while (pos < d.Length && guard++ < 64)
            {
                int len = d[pos];
                if (len == 0) { pos++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= d.Length) break;
                    int ptr = ((len & 0x3F) << 8) | d[pos + 1];
                    if (!jumped) i = pos + 2;
                    jumped = true; pos = ptr; continue;
                }
                pos++;
                if (pos + len > d.Length) break;
                parts.Add(Encoding.UTF8.GetString(d, pos, len));
                pos += len;
            }
            if (!jumped) i = pos;
            return string.Join(".", parts);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Stored levels and the per-cartridge numbers on the Printer tab.
    // ---------------------------------------------------------------------------------------------
    public sealed class ChannelStat
    {
        public string Name { get; set; } = "";
        public System.Windows.Media.Color Color;
        public int? Level;
        public DateTime? Since;
        public double UsedPoints;
        public int Prints;
        public double SqIn;
        public double? SheetsLeft;

        public string LevelText => Level.HasValue ? $"{Level}%" : "n/a";
        public double Fraction => Math.Clamp((Level ?? 0) / 100.0, 0, 1);
        public System.Windows.Media.Brush Brush => new System.Windows.Media.SolidColorBrush(Color);
        public string Detail
        {
            get
            {
                if (Level == null) return "";
                if (Prints > 0)
                {
                    var t = (Prints == 1 ? "1 print" : $"{Prints} prints") + ", " + (UsedPoints >= 1 ? $"{(int)UsedPoints}% used" : "under 1% used");
                    if (SheetsLeft.HasValue) t += $", about {Math.Round(SheetsLeft.Value)} 13×19 left";
                    return t;
                }
                return Since.HasValue ? $"tracking since {Since:MMM d, yyyy}" : "";
            }
        }
    }

    public static class InkStore
    {
        static string FilePath => Path.Combine(AppPaths.DataFolder, "ink.json");
        static readonly JsonSerializerOptions opts = new() { WriteIndented = true };

        public static List<InkSnapshot> Load()
        {
            try { return JsonSerializer.Deserialize<List<InkSnapshot>>(File.ReadAllText(FilePath)) ?? new(); }
            catch { return new(); }
        }

        public static void Save(List<InkSnapshot> list)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataFolder);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(list, opts));
                File.Move(tmp, FilePath, true);
            }
            catch { }
        }

        const double SqInPer13x19 = 13 * 19;

        static bool Uses(string ink, PrintRecord r)
        {
            var n = ink.ToLowerInvariant();
            if (n.Contains("matte black")) return r.BlackInk == "Matte Black";
            if (n.Contains("photo black")) return r.BlackInk == "Photo Black";
            return true;
        }

        public static List<ChannelStat> Channels(InkReading? live, List<InkSnapshot> snaps, IEnumerable<PrintRecord> records, string printer)
        {
            var mine = snaps.Where(s => s.Printer == printer).OrderBy(s => s.Date).ToList();
            var names = live?.Names.Count > 0 ? live.Names : mine.LastOrDefault()?.Names ?? new List<string>();
            var result = new List<ChannelStat>();
            for (int c = 0; c < names.Count; c++)
            {
                var name = names[c];
                var reported = live != null && c < live.Colors.Count ? live.Colors[c] : "";
                var stat = new ChannelStat { Name = name, Color = InkColors.Display(name, reported) };
                // Every snapshot that has a level for this cartridge, matched by name.
                var series = mine.Select(s => (s.Date, lv: s.Names.IndexOf(name) is int ix && ix >= 0 && ix < s.Levels.Count ? s.Levels[ix] : -1))
                                 .Where(x => x.lv >= 0).ToList();
                if (series.Count == 0) { result.Add(stat); continue; }
                // A jump up of more than 10 points means a fresh cartridge went in.
                int startIdx = 0;
                for (int k = 1; k < series.Count; k++) if (series[k].lv > series[k - 1].lv + 10) startIdx = k;
                var start = series[startIdx]; var last = series[^1];
                stat.Level = last.lv; stat.Since = start.Date;
                stat.UsedPoints = start.lv - last.lv;
                var recs = records.Where(r => r.Printer == printer && r.Date > start.Date && r.Date <= last.Date && Uses(name, r)).ToList();
                stat.Prints = recs.Sum(r => Math.Max(1, r.Copies));
                stat.SqIn = recs.Sum(r => r.AreaSqIn * Math.Max(1, r.Copies));
                if (stat.UsedPoints >= 2 && stat.SqIn > 0)
                    stat.SheetsLeft = last.lv / (stat.UsedPoints / stat.SqIn) / SqInPer13x19;
                result.Add(stat);
            }
            return result;
        }
    }
}
