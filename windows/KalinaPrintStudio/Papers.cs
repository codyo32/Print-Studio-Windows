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
        /// The Epson media type to pick in the driver for this paper, from the paper makers' own recommendations.
        /// Shown as a hint; on Windows the media type itself lives in the paper's saved driver settings.
        /// </summary>
        public static string MediaHint(string file, string? description)
        {
            // The paper maker's own setting, when the profile's file name says which one it was made with.
            var maker = PaperNames.MoabMediaSetting(file);
            if (maker != null) return maker;

            var n = (file + " " + description).ToLowerInvariant().Replace("_", " ").Replace("-", " ");
            bool Has(params string[] k) => k.Any(n.Contains);

            if (Has("baryta", "platine", "fibre", "fiber", "slickrock metallic", "colorado fiber", "photo rag pearl", "photo rag satin"))
                return "Baryta";
            if (Has("luster", "lustre", "polar pearl", "pearl", "satin", "semigloss", "semi gloss", "silk"))
                return "Ultra Premium Photo Paper Luster";
            if (Has("gloss"))
                return "Premium Photo Paper Glossy";
            if (Has("canvas"))
                return "Canvas Matte";
            if (Has("watercolor", "aquarelle", "william turner", "museum etching", "cold press", "torchon"))
                return "Watercolor Paper Radiant White";
            if (Has("presentation", "proof"))
                return "Presentation Paper Matte";
            if (Has("entrada", "rag", "matte", "velvet", "lasal", "palo duro", "aurora", "juniper", "somerset", "cotton", "smooth", "ultrasmooth", "etching"))
                return "Velvet Fine Art Paper";
            return "Fine Art Matte";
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
