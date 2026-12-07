using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KalinaPrintStudio
{
    /// <summary>
    /// Turns paper makers' profile file names into the paper's real name, e.g.
    /// "cifa_p900_ragphot310_m_bk.icc" → "Canson Rag Photographique 310",
    /// "HFA_SC-P900_MK_PRBrightWhite.icc" → "Hahnemühle Photo Rag Bright White",
    /// "RR Arc Pol Luster EpP900.icc" → "Red River Arctic Polar Luster".
    /// Returns null when it doesn't recognise the file, and the generic naming takes over.
    /// </summary>
    public static class PaperNames
    {
        const RegexOptions I = RegexOptions.IgnoreCase;

        public static string? Clean(string file, string? description)
        {
            var b = System.IO.Path.GetFileNameWithoutExtension(file);
            return Canson(b) ?? Hahnemuehle(b) ?? Moab(b) ?? RedRiver(b, description);
        }

        /// <summary>What tells two profiles for the same paper apart (black ink or media type), for the list.</summary>
        public static string Variant(string file)
        {
            var b = System.IO.Path.GetFileNameWithoutExtension(file);
            var m = Regex.Match(b, @"(?:^|[ _])(MK|PK)(?:$|[ _])|\d(MK|PK)$", I);
            if (m.Success)
            {
                var v = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToUpperInvariant();
                return v == "MK" ? "Matte Black" : "Photo Black";
            }
            var code = Regex.Match(b, @"\b([A-Z]{2,4})$");
            if (code.Success && MoabMedia.TryGetValue(code.Groups[1].Value, out var media)) return media;
            return b;
        }

        // ---- Canson Infinity: cifa_<printer>_<paper><weight>_<p|m>_bk ----
        static readonly Dictionary<string, string> CansonPapers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["aqua"] = "Aquarelle Rag",
            ["acanvasm"] = "Artist Canvas WR Matte",
            ["baryta"] = "Baryta Photographique",
            ["baryta2"] = "Baryta Photographique II",
            ["edition"] = "Edition Etching Rag",
            ["mt"] = "Mi-Teintes",
            ["montval"] = "Montval Aquarelle",
            ["torchon"] = "Montval Torchon",
            ["mcanvas"] = "Museum Canvas WR Matte",
            ["hgloss"] = "Photo HighGloss Premium RC",
            ["phdcanvas"] = "PhotoArt HD Canvas",
            ["gloss"] = "PhotoGloss Premium RC",
            ["lustre"] = "PhotoLustre Premium RC",
            ["satin"] = "PhotoSatin Premium RC",
            ["platine"] = "Platine Fibre Rag",
            ["pmk"] = "PrintMaKing Rag",
            ["ragphot"] = "Rag Photographique",
            ["ragphotd"] = "Rag Photographique Duo",
            ["velin"] = "Velin Museum Rag",
            ["bfk"] = "PrintMaKing Rag",
        };

        static string? Canson(string b)
        {
            var m = Regex.Match(b, @"^cifa_[^_]+_(?<code>[a-z]+)(?<ver>\d)?_?(?<w>\d{3})?(?:_[pm]_bk)?$", I);
            if (!m.Success) return null;
            var code = m.Groups["code"].Value + m.Groups["ver"].Value;
            if (!CansonPapers.TryGetValue(code, out var name) && !CansonPapers.TryGetValue(m.Groups["code"].Value, out name)) return null;
            var w = m.Groups["w"].Value;
            return "Canson " + name + (w.Length > 0 ? " " + w : "");
        }

        // ---- Hahnemühle: HFA[Photo]_Eps<printer>_<MK|PK>_<Paper> ----
        static readonly Dictionary<string, string> HfaPapers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ADuerer"] = "Albrecht Dürer",
            ["GermEtching"] = "German Etching",
            ["MusEtching"] = "Museum Etching",
            ["WTurner"] = "William Turner",
            ["PhotoRag"] = "Photo Rag",
            ["PRBookAlbum"] = "Photo Rag Book & Album",
            ["PRBrightWhite"] = "Photo Rag Bright White",
            ["PRDuo"] = "Photo Rag Duo",
            ["PRSatin"] = "Photo Rag Satin",
            ["PRUltraSmooth"] = "Photo Rag Ultra Smooth",
            ["PRBaryta"] = "Photo Rag Baryta",
            ["PRPearl"] = "Photo Rag Pearl",
            ["PRMetallic"] = "Photo Rag Metallic",
            ["FABaryta"] = "FineArt Baryta",
            ["FABarytaSatin"] = "FineArt Baryta Satin",
            ["FAPearl"] = "FineArt Pearl",
            ["BarytaFB"] = "Baryta FB",
            ["SugarCane"] = "Sugar Cane",
            ["RicePaper"] = "Rice Paper",
        };

        static string? Hahnemuehle(string b)
        {
            var m = Regex.Match(b, @"^HFA(?:Photo)?_[^_]+_(?:MK|PK)_(?<p>.+)$", I);
            if (!m.Success) return null;
            var p = m.Groups["p"].Value;
            if (p.StartsWith("Hahnemuehle", StringComparison.OrdinalIgnoreCase)) p = p.Substring("Hahnemuehle".Length);
            var name = HfaPapers.TryGetValue(p, out var known) ? known : Words(p);
            return "Hahnemühle " + name;
        }

        // ---- Moab: "MOAB <Paper> [Epson] <printer> [media code]" ----
        static readonly Dictionary<string, string> MoabMedia = new(StringComparer.Ordinal)
        {
            ["EM"] = "Enhanced Matte", ["EEM"] = "Epson Enhanced Matte", ["WRW"] = "Watercolor Radiant White",
            ["PGP"] = "Premium Glossy", ["PPPG"] = "Premium Photo Glossy", ["EPL"] = "Premium Luster",
            ["PPSG"] = "Premium Semigloss", ["VFA"] = "Velvet Fine Art", ["UPPM"] = "Ultra Premium Presentation Matte",
        };

        /// <summary>
        /// The Epson media type a Moab profile was made with, read from the code at the end of its file name
        /// (e.g. "MOAB Entrada Natural ... WRW" = Watercolor Paper Radiant White). Null if there is no code.
        /// Drivers that use Epson's older paper names are matched by shared words when the driver is read.
        /// </summary>
        public static string? MoabMediaSetting(string file)
        {
            var b = System.IO.Path.GetFileNameWithoutExtension(file);
            if (!b.StartsWith("MOAB ", StringComparison.OrdinalIgnoreCase)) return null;
            var m = Regex.Match(b, @"\s([A-Z]{2,4})$");
            if (!m.Success) return null;
            return m.Groups[1].Value switch
            {
                "WRW" => "Watercolor Paper Radiant White",
                "EM" or "EEM" or "UPPM" => "Ultra Premium Presentation Matte",
                "PGP" or "PPPG" => "Premium Photo Paper Glossy",
                "EPL" => "Ultra Premium Photo Paper Luster",
                "PPSG" => "Premium Photo Paper Semigloss",
                "VFA" => "Velvet Fine Art Paper",
                _ => null,
            };
        }

        static string? Moab(string b)
        {
            if (!b.StartsWith("MOAB ", StringComparison.OrdinalIgnoreCase)) return null;
            var p = b.Substring(5);
            p = Regex.Replace(p, @"\s+[A-Z]{2,4}$", m => MoabMedia.ContainsKey(m.Value.Trim()) ? "" : m.Value);
            p = StripPrinter(p);
            return "Moab " + p;
        }

        // ---- Red River: "RR <Paper> Ep<printer> [MK|PK]" ----
        static readonly (string from, string to)[] RrWords =
        {
            ("Arc Pol", "Arctic Polar"), ("AuroraFineArt", "Aurora Fine Art"), ("Aurora FA", "Aurora Fine Art"),
            ("NAT", "Natural"), ("WHT", "White"), ("PaloDuro SG", "Palo Duro SoftGloss Rag"),
            ("PaloDuroSat", "Palo Duro Satin"), ("PaloDuro", "Palo Duro"), ("PolPearlMetallic", "Polar Pearl Metallic"),
            ("Prem Matt", "Premium Matte"), ("DUO", "Duo"), ("UPGloss", "UltraPro Gloss"), ("UPSatin", "UltraPro Satin"),
            ("SanGab Fiber", "San Gabriel SemiGloss Fiber"), ("GreenPix", "GreenPix"),
        };

        static string? RedRiver(string b, string? description)
        {
            string src;
            if (b.StartsWith("RR ", StringComparison.OrdinalIgnoreCase)) src = b;
            else if ((description ?? "").StartsWith("RR ", StringComparison.OrdinalIgnoreCase)) src = description!;
            else return null;
            var p = Regex.Replace(src.Substring(3), @"\.ic[cm]$", "", I);
            p = Regex.Replace(p, @"\bBest ?Phot(o)?\b", "", I);
            p = Regex.Replace(p, @"\b(MK|PK)\b", "", I);
            p = Regex.Replace(p, @"(\d{4})(MK|PK)\b", "$1", I);
            p = StripPrinter(p);
            foreach (var (from, to) in RrWords) p = Regex.Replace(p, @"\b" + Regex.Escape(from) + @"\b", to);
            return "Red River " + Squash(p);
        }

        /// <summary>Removes printer names and model numbers, e.g. "Epson", "EpP900", "SC-P900", "P900".</summary>
        static string StripPrinter(string s)
        {
            s = Regex.Replace(s, @"\b(Epson|Eps|Ep)\s?(SC-?)?([RP]?\d{3,5})\b", "", I);
            s = Regex.Replace(s, @"\b(Epson|SC-?[PR]\d{3,5}|[RP]\d{3,5}|\d{4})\b", m =>
                Regex.IsMatch(m.Value, @"^\d{4}$") && !Regex.IsMatch(m.Value, @"^(2400|2880|3800|3880|1900|2000|3000)$") ? m.Value : "", I);
            return Squash(s);
        }

        static string Squash(string s) => Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '_', '-');

        /// <summary>"PhotoMattFibreDuo" → "Photo Matt Fibre Duo", "SilkBaryta310" → "Silk Baryta 310".</summary>
        static string Words(string s)
        {
            s = Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])|(?<=[A-Za-z])(?=\d)|(?<=\d)(?=[A-Za-z])", " ");
            return Squash(s.Replace('_', ' '));
        }
    }
}
