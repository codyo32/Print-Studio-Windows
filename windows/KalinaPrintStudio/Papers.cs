using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KalinaPrintStudio
{
    public sealed class PaperPreset
    {
        public string Id { get; set; } = "";          // profile file name
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string Brand { get; set; } = "";
        public bool Hidden { get; set; }
        public override string ToString() => Name;
    }

    /// <summary>What is remembered per paper. Driver settings are the Epson driver's own saved setup (DEVMODE).</summary>
    public sealed class PaperOverride
    {
        public bool? Hidden { get; set; }
        public string? DisplayName { get; set; }
        /// <summary>Base64 DEVMODE per printer, for bordered prints.</summary>
        public Dictionary<string, string> Driver { get; set; } = new();
        /// <summary>Base64 DEVMODE per printer, for full bleed (borderless) prints.</summary>
        public Dictionary<string, string> DriverBorderless { get; set; } = new();
    }

    /// <summary>Finds RGB printer profiles in the Windows color folder and the app's own Profiles folder.</summary>
    public static class ProfileScanner
    {
        public static string WindowsColorFolder =>
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"spool\drivers\color");

        public static string AppProfilesFolder =>
            System.IO.Path.Combine(AppPaths.DataFolder, "Profiles");

        public static IEnumerable<string> Folders => new[] { WindowsColorFolder, AppProfilesFolder };

        public static List<string> PrinterProfiles()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var folder in Folders)
            {
                if (!Directory.Exists(folder)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories); }
                catch { continue; }
                foreach (var f in files)
                {
                    var ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".icc" && ext != ".icm") continue;
                    var name = System.IO.Path.GetFileName(f);
                    if (seen.Contains(name)) continue;
                    if (IsPrinterRGB(f)) { seen.Add(name); result.Add(f); }
                }
            }
            return result;
        }

        /// <summary>True for output-class (printer) profiles with an RGB color space.</summary>
        public static bool IsPrinterRGB(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                var h = new byte[128];
                if (fs.Read(h, 0, 128) != 128) return false;
                string cls = System.Text.Encoding.ASCII.GetString(h, 12, 4);
                string space = System.Text.Encoding.ASCII.GetString(h, 16, 4);
                return cls == "prtr" && space == "RGB ";
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// Paper names and Epson driver hints. Preloaded for Moab, Red River, Hahnemühle and Canson profiles,
    /// for any printer.
    /// </summary>
    public static class PaperCatalog
    {
        public static readonly string[] Brands = { "Moab", "Red River", "Hahnemühle", "Canson", "Epson" };

        public static string BrandOf(string file, string? description)
        {
            var n = (file + " " + description).ToLowerInvariant();
            if (n.Contains("moab") || n.Contains("entrada") || n.Contains("lasal") || n.Contains("juniper") ||
                n.Contains("slickrock") || n.Contains("colorado") || n.Contains("anasazi") || n.Contains("somerset")) return "Moab";
            if (n.StartsWith("rr ") || n.StartsWith("rr_") || n.Contains("red river") || n.Contains("redriver") ||
                n.Contains("polar pearl") || n.Contains("palo duro") || n.Contains("aurora") || n.Contains("arctic polar") ||
                n.Contains("ultrapro") || n.Contains("san gabriel")) return "Red River";
            if (n.Contains("hahnem") || n.Contains("hannem") || n.Contains("hfa_") || n.Contains("photo rag") ||
                n.Contains("photorag") || n.Contains("william turner") || n.Contains("museum etching") || n.Contains("fineart baryta")) return "Hahnemühle";
            if (n.Contains("canson") || n.Contains("cifa") || n.Contains("platine") || n.Contains("rag photographique") ||
                n.Contains("ragphot") || n.Contains("baryta prestige") || n.Contains("aquarelle rag")) return "Canson";
            if (n.Contains("epson") || n.StartsWith("sc-p") || n.StartsWith("pro38")) return "Epson";
            return "";
        }

        public static string DisplayName(string file, string? description)
        {
            var b = System.IO.Path.GetFileNameWithoutExtension(file);
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Hannemuele_PhotoRag"] = "Hahnemühle Photo Rag",
            };
            if (known.TryGetValue(b, out var k)) return k;
            const string epsonPrefix = "Epson_SC-P900_700_";
            if (b.StartsWith(epsonPrefix, StringComparison.OrdinalIgnoreCase))
                return "Epson " + SplitCamel(b.Substring(epsonPrefix.Length));
            var clean = PaperNames.Clean(file, description);
            if (clean != null) return clean;

            // Profile makers usually write a readable name into the profile itself.
            var brand = BrandOf(file, description);
            var d = (description ?? "").Trim();
            if (d.Length > 3 && !d.Contains("�"))
            {
                var name = d;
                if (brand.Length > 0 && !name.StartsWith(brand, StringComparison.OrdinalIgnoreCase) &&
                    !(brand == "Hahnemühle" && name.StartsWith("Hahnemuhle", StringComparison.OrdinalIgnoreCase)))
                    name = brand + " " + name;
                return name;
            }
            var basic = b.Replace('_', ' ');
            return brand.Length > 0 && !basic.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? brand + " " + basic : basic;
        }

        public static string SplitCamel(string s)
        {
            var o = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (i > 0 && char.IsUpper(ch) && o.Length > 0 && o[^1] != ' ' && o[^1] != '-') o.Append(' ');
                o.Append(ch);
            }
            return o.ToString();
        }

        /// <summary>
        /// The Epson media type to pick in the driver for this paper. See MediaFor for where it comes from.
        /// </summary>
        public static string MediaHint(string file, string? description) => MediaFor(file, description).media;

        /// <summary>
        /// The Epson media type for this paper and whether the paper maker published it.
        /// Order: the setting in a Moab profile's file name; then the makers' published SC-P900/P700 settings
        /// (checked against Canson's ICC page, Hahnemühle's P700/P900 printer-settings sheets and Red River's
        /// P700/P900 profile page and instructions, December 2026); then a best guess by paper type.
        /// </summary>
        public static (string media, bool fromMaker) MediaFor(string file, string? description)
        {
            const string Luster = "Ultra Premium Photo Paper Luster", Glossy = "Premium Photo Paper Glossy",
                         Velvet = "Velvet Fine Art Paper", Baryta = "Baryta", PresMatte = "Ultra Premium Presentation Matte",
                         CanvasM = "Canvas Matte";

            var moab = PaperNames.MoabMediaSetting(file);
            if (moab != null) return (moab, true);

            var f = System.IO.Path.GetFileNameWithoutExtension(file);

            // Canson Infinity: cifa_<printer>_<code><weight>_<p|m>_bk
            var cm = System.Text.RegularExpressions.Regex.Match(f, @"^cifa_[^_]+_(?<code>[a-z]+?)(?<v>2)?_?\d{3}",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (cm.Success)
            {
                var code = cm.Groups["code"].Value.ToLowerInvariant() + cm.Groups["v"].Value;
                switch (code)
                {
                    case "aqua": case "edition": case "ragphot": case "ragphotd": case "pmk": case "velin": return (Velvet, true);
                    case "baryta2": case "lustre": case "satin": case "platine": return (Luster, true);
                    case "gloss": case "hgloss": return (Glossy, true);
                    case "phdcanvas": return (CanvasM, true);
                    case "baryta": return (Luster, false);                       // as Baryta Photographique II
                    case "acanvasm": case "mcanvas": return (CanvasM, false);     // as PhotoArt HD Canvas
                    case "montval": case "torchon": case "mt": return (Velvet, false); // as Canson's other mattes
                }
            }

            // Hahnemühle: every matte (MK) paper is Velvet Fine Art Paper on the P900, every glossy (PK) paper Baryta.
            if (System.Text.RegularExpressions.Regex.IsMatch(f, @"^HFA", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                bool listed = !System.Text.RegularExpressions.Regex.IsMatch(f, "Monet|Leonardo", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (System.Text.RegularExpressions.Regex.IsMatch(f, "_PK_", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return (Baryta, listed);
                if (System.Text.RegularExpressions.Regex.IsMatch(f, "_MK_", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return (Velvet, listed);
            }

            // Red River, by the paper's name.
            var rr = new string((description ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (rr.StartsWith("redriver"))
            {
                bool Is(string k) => rr.Contains(k);
                if (Is("polarmatte") || Is("premiummatte") || Is("redriverriverlinen") || Is("papercanvas")) return (PresMatte, true);
                if (Is("aurora")) return (Velvet, true);
                if (Is("arcticpolarluster") || Is("bigbend") || Is("paloduro") || Is("polarlustermetallic") ||
                    Is("ultraprosatin40")) return (Luster, true);
                if (Is("pecosgloss") || Is("ultraprogloss")) return (Glossy, true);
                if (Is("zeppelin") || Is("greenpix") || Is("linen")) return (PresMatte, false);
                if (Is("arcticpolargloss") || Is("premiumglossduo")) return (Glossy, false);
                if (Is("satin") || Is("lusterduo") || Is("pearl") || Is("sangabriel")) return (Luster, false);
            }

            var n = (file + " " + description).ToLowerInvariant().Replace("_", " ").Replace("-", " ");
            bool Has(params string[] k) => k.Any(n.Contains);

            if (Has("baryta", "platine", "fibre", "fiber", "slickrock metallic", "colorado fiber", "photo rag pearl", "photo rag satin"))
                return (Baryta, false);
            if (Has("luster", "lustre", "polar pearl", "pearl", "satin", "semigloss", "semi gloss", "silk"))
                return (Luster, false);
            if (Has("gloss"))
                return (Glossy, false);
            if (Has("canvas"))
                return (CanvasM, false);
            if (Has("watercolor", "aquarelle", "william turner", "museum etching", "cold press", "torchon"))
                return ("Watercolor Paper Radiant White", false);
            if (Has("presentation", "proof"))
                return ("Presentation Paper Matte", false);
            if (Has("entrada", "rag", "matte", "velvet", "lasal", "palo duro", "aurora", "juniper", "somerset", "cotton", "smooth", "ultrasmooth", "etching"))
                return (Velvet, false);
            return ("Fine Art Matte", false);
        }

        public static bool GuessHidden(string file)
        {
            var n = file.ToLowerInvariant();
            return n.Contains("canvas") || n.Contains("washi") || n.Contains("proofing") || n.Contains("_standard");
        }

        public static List<PaperPreset> Build(Dictionary<string, PaperOverride> overrides)
        {
            var presets = new List<PaperPreset>();
            foreach (var path in ProfileScanner.PrinterProfiles())
            {
                var file = System.IO.Path.GetFileName(path);
                overrides.TryGetValue(file, out var o);
                var desc = Native.ProfileDescription(path);
                presets.Add(new PaperPreset
                {
                    Id = file,
                    Path = path,
                    Name = o?.DisplayName ?? DisplayName(file, desc),
                    Brand = BrandOf(file, desc),
                    Hidden = o?.Hidden ?? GuessHidden(file),
                });
            }
            // Two profiles for the same paper (Matte vs Photo Black, two media types) get told apart.
            foreach (var g in presets.GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1))
                foreach (var p in g)
                    if (!(overrides.TryGetValue(p.Id, out var o) && o.DisplayName != null))
                        p.Name += " (" + PaperNames.Variant(p.Id) + ")";
            return presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
