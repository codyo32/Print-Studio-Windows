using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Printing;
using System.Printing.Interop;
using System.Xml;

namespace KalinaPrintStudio
{
    /// <summary>
    /// Builds driver settings for a paper automatically: the paper's recommended media type, High Quality,
    /// borderless when printing full bleed, and Windows color management off. It works with any printer driver
    /// that lists its media types to Windows (current Epson drivers do, including the SC-P900 and P700).
    /// Settings you save yourself with Driver settings… always win over these.
    /// </summary>
    public static class AutoDriver
    {
        const string Psf = "http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework";
        const string Psk = "http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords";

        public sealed class Result
        {
            public byte[] DevMode = Array.Empty<byte>();
            public string Media = "";      // the driver's own name for the media type it picked
            public string Quality = "";
        }

        sealed class Option { public string Ns = "", Local = "", Display = ""; }
        sealed class Caps { public List<Option> Media = new(), Quality = new(); }

        static readonly Dictionary<string, Caps?> capsCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Result?> cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The media types this printer's driver offers, by their display names (empty if it lists none).</summary>
        public static IReadOnlyList<string> MediaTypes(string printer) =>
            CapsFor(printer)?.Media.Select(o => o.Display).ToList() ?? new List<string>();

        /// <summary>Driver settings with the recommended media for this paper, or null if the driver can't be set this way.</summary>
        /// <param name="sameName">For the printer maker's own papers: the paper name, used first if the driver has a media type of exactly that name.</param>
        public static Result? Build(string printer, string mediaHint, bool borderless, string? sameName = null)
        {
            if (string.IsNullOrEmpty(printer)) return null;
            string key = printer + "|" + mediaHint + "|" + borderless + "|" + sameName;
            if (cache.TryGetValue(key, out var hit)) return hit;
            Result? r = null;
            try { r = BuildNow(printer, mediaHint, borderless, sameName); } catch { r = null; }
            cache[key] = r;
            return r;
        }

        /// <summary>Forgets what was read from the drivers (after a driver is installed or updated).</summary>
        public static void Reset() { capsCache.Clear(); cache.Clear(); }

        static Result? BuildNow(string printer, string mediaHint, bool borderless, string? sameName)
        {
            var caps = CapsFor(printer);
            if (caps == null || caps.Media.Count == 0) return null;
            Option? media = null;
            if (sameName != null)
            {
                var sn = Norm(sameName).Replace("paper", "");
                media = caps.Media.FirstOrDefault(o => Norm(o.Display).Replace("paper", "") == sn);
            }
            media ??= Match(caps.Media, mediaHint);
            if (media == null) return null;

            // Best quality the driver accepts with this media, short of special modes like "Max Quality (Carbon Black)".
            // Drivers allow different levels per media (Epson Watercolor allows Standard or Max Quality, not High Quality),
            // so each candidate is tried and the driver's answer read back.
            var qualities = new List<Option?>();
            qualities.AddRange(caps.Quality.Where(o => Norm(o.Display) == "highquality"));
            qualities.AddRange(caps.Quality.Where(o => Norm(o.Display) == "maxquality"));
            qualities.AddRange(caps.Quality.Where(o => Norm(o.Display) == "quality"));
            qualities.Add(null);   // driver's own choice

            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(printer);
            using var conv = new PrintTicketConverter(printer, queue.ClientPrintSchemaVersion);
            foreach (var quality in qualities)
            {
                var dm = Make(queue, conv, media, quality, borderless);
                if (dm == null) continue;
                var (gotMedia, gotQuality) = ReadBack(conv, dm);
                if (gotMedia != media.Local) return null;   // driver refused the media type
                if (quality != null && gotQuality != quality.Local) continue;
                var q = caps.Quality.FirstOrDefault(o => o.Local == gotQuality);
                return new Result { DevMode = dm, Media = media.Display, Quality = q?.Display ?? "" };
            }
            return null;
        }

        static byte[]? Make(PrintQueue queue, PrintTicketConverter conv, Option media, Option? quality, bool borderless)
        {
            var ticket = new XmlDocument();
            using (var s = queue.DefaultPrintTicket.GetXmlStream()) ticket.Load(s);
            var root = ticket.DocumentElement!;

            int n = 0;
            string Prefix(string ns)
            {
                var p = root.GetPrefixOfNamespace(ns);
                if (!string.IsNullOrEmpty(p)) return p;
                p = "kps" + n++;
                root.SetAttribute("xmlns:" + p, ns);
                return p;
            }
            void SetFeature(string featureLocal, string ns, string local)
            {
                var nm = new XmlNamespaceManager(ticket.NameTable);
                nm.AddNamespace("psf", Psf);
                string fname = Prefix(Psk) + ":" + featureLocal;
                var feature = root.SelectSingleNode($"psf:Feature[@name='{fname}']", nm) as XmlElement;
                if (feature == null)
                {
                    feature = ticket.CreateElement("psf", "Feature", Psf);
                    feature.SetAttribute("name", fname);
                    root.AppendChild(feature);
                }
                var opt = feature.SelectSingleNode("psf:Option", nm) as XmlElement;
                if (opt == null)
                {
                    opt = ticket.CreateElement("psf", "Option", Psf);
                    feature.AppendChild(opt);
                }
                opt.RemoveAll();
                opt.SetAttribute("name", Prefix(ns) + ":" + local);
            }

            SetFeature("PageMediaType", media.Ns, media.Local);
            if (quality != null) SetFeature("PageOutputQuality", quality.Ns, quality.Local);
            SetFeature("PageBorderless", Psk, borderless ? "Borderless" : "None");
            SetFeature("PageColorManagement", Psk, "None");

            using var ms = new MemoryStream();
            ticket.Save(ms);
            ms.Position = 0;
            var dm = conv.ConvertPrintTicketToDevMode(new PrintTicket(ms), BaseDevModeType.PrinterDefault);
            return dm == null || dm.Length < 220 ? null : dm;
        }

        /// <summary>The media type and quality the driver actually kept in these settings (local names).</summary>
        static (string media, string quality) ReadBack(PrintTicketConverter conv, byte[] dm)
        {
            var doc = new XmlDocument();
            using (var s = conv.ConvertDevModeToPrintTicket(dm).GetXmlStream()) doc.Load(s);
            var nm = new XmlNamespaceManager(doc.NameTable);
            nm.AddNamespace("psf", Psf);
            string media = "", quality = "";
            foreach (XmlElement f in doc.DocumentElement!.SelectNodes("psf:Feature", nm)!)
            {
                var (_, fl) = Resolve(f, f.GetAttribute("name"));
                if (f.SelectSingleNode("psf:Option", nm) is not XmlElement o) continue;
                var (_, ol) = Resolve(o, o.GetAttribute("name"));
                if (fl == "PageMediaType") media = ol;
                else if (fl == "PageOutputQuality") quality = ol;
            }
            return (media, quality);
        }

        static Caps? CapsFor(string printer)
        {
            if (capsCache.TryGetValue(printer, out var c)) return c;
            Caps? caps = null;
            try
            {
                using var server = new LocalPrintServer();
                using var queue = server.GetPrintQueue(printer);
                var doc = new XmlDocument();
                using (var s = queue.GetPrintCapabilitiesAsXml()) doc.Load(s);
                var nm = new XmlNamespaceManager(doc.NameTable);
                nm.AddNamespace("psf", Psf);
                caps = new Caps
                {
                    Media = Options(doc, nm, "PageMediaType"),
                    Quality = Options(doc, nm, "PageOutputQuality"),
                };
            }
            catch { caps = null; }
            capsCache[printer] = caps;
            return caps;
        }

        static List<Option> Options(XmlDocument doc, XmlNamespaceManager nm, string featureLocal)
        {
            var list = new List<Option>();
            foreach (XmlElement f in doc.DocumentElement!.SelectNodes("psf:Feature", nm)!)
            {
                var (fns, flocal) = Resolve(f, f.GetAttribute("name"));
                if (fns != Psk || flocal != featureLocal) continue;
                foreach (XmlElement o in f.SelectNodes("psf:Option", nm)!)
                {
                    var (ns, local) = Resolve(o, o.GetAttribute("name"));
                    if (local.Length == 0) continue;
                    var disp = (o.SelectSingleNode(".//psf:Property[contains(@name,'DisplayName')]/psf:Value", nm)?.InnerText ?? "").Trim();
                    list.Add(new Option { Ns = ns, Local = local, Display = disp.Length > 0 ? disp : PaperCatalog.SplitCamel(local) });
                }
            }
            return list;
        }

        static (string ns, string local) Resolve(XmlElement at, string qname)
        {
            int i = qname.IndexOf(':');
            if (i < 0) return ("", qname);
            return (at.GetNamespaceOfPrefix(qname.Substring(0, i)), qname.Substring(i + 1));
        }

        static string Norm(string s) =>
            new string(s.ToLowerInvariant().Replace("epson", "").Where(char.IsLetterOrDigit).ToArray());

        /// <summary>The driver's media type that matches the recommendation: exact name first, then the closest by shared words.</summary>
        static Option? Match(List<Option> media, string hint)
        {
            var h = Norm(hint);
            var exact = media.FirstOrDefault(o => Norm(o.Display) == h);
            if (exact != null) return exact;
            var contains = media.FirstOrDefault(o => Norm(o.Display).Contains(h) || (Norm(o.Display).Length > 4 && h.Contains(Norm(o.Display))));
            if (contains != null) return contains;

            static HashSet<string> Words(string s) => s.ToLowerInvariant()
                .Split(new[] { ' ', '-', '/', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2 && w != "paper" && w != "epson" && w != "photo").ToHashSet();
            var hw = Words(hint);
            var best = media.Select(o => (o, score: Words(o.Display).Intersect(hw).Count()))
                            .Where(x => x.score > 0).OrderByDescending(x => x.score).FirstOrDefault();
            return best.o;
        }
    }
}
