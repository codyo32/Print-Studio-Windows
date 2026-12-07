using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace KalinaPrintStudio
{
    /// <summary>The two palettes from Theme.swift, exactly: Control Room and Safelight.</summary>
    public static class Theme
    {
        static readonly (string key, uint room, uint safe)[] Colors =
        {
            ("Bg",     0x0E1011, 0x150C0B),
            ("Pane",   0x0A0C0D, 0x0E0807),
            ("Panel",  0x121516, 0x1B0F0D),
            ("Tile",   0x1C2124, 0x2A1613),
            ("Line",   0x2A2F33, 0x4A2822),
            ("Accent", 0xE5483A, 0xFF5A45),
        };

        public static void Apply(bool safelight)
        {
            var res = Application.Current.Resources;
            foreach (var (key, room, safe) in Colors)
            {
                var c = FromHex(safelight ? safe : room);
                res[key + "Color"] = c;
                res[key] = Frozen(new SolidColorBrush(c));
            }
            var accent = FromHex(safelight ? 0xFF5A45u : 0xE5483Au);
            res["AccentSoft"] = Frozen(new SolidColorBrush(Color.FromArgb(0x99, accent.R, accent.G, accent.B)));
        }

        static Brush Frozen(Brush b) { b.Freeze(); return b; }
        public static Color FromHex(uint hex) => Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
    }

    /// <summary>true when the bound enum value equals the parameter; setting true selects it. For segmented pickers.</summary>
    public sealed class EnumEq : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value?.ToString() == p?.ToString();
        public object ConvertBack(object value, Type t, object p, CultureInfo c)
        {
            if (value is true)
            {
                if (t.IsEnum) return Enum.Parse(t, p.ToString()!);
                if (t == typeof(bool)) return bool.Parse(p.ToString()!);
                return p;
            }
            return Binding.DoNothing;
        }
    }

    public sealed class BoolToVis : IValueConverter
    {
        public bool Invert { get; set; }
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            bool b = value switch { bool x => x, string s => s.Length > 0, null => false, _ => true };
            if (Invert) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    public sealed class SignedInt : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            int v = (int)Math.Round(value is double d ? d : 0);
            return v.ToString("+0;-0;+0");
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    public sealed class IntentLabel : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value is Intent i ? Labels.Of(i) : "";
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Watches %APPDATA%\P900Print\Inbox for files the Photoshop script drops there (same folder the script uses on the Mac, under Windows' userData).</summary>
    public static class InboxWatcher
    {
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "P900Print", "Inbox");
        static FileSystemWatcher? watcher;
        static DateTime lastLoaded = DateTime.Now.AddSeconds(-90);   // pick up a file saved just before launch
        static int pending;

        /// <summary>Used by a second copy of the app: ask the running one to open this file, then exit.</summary>
        public static void HandOver(string path)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, $"open-{DateTime.Now.Ticks}.path"), path);
        }

        public static void Start(Action<string> onNew)
        {
            Directory.CreateDirectory(Folder);
            var ui = Application.Current.Dispatcher;
            void Check()
            {
                if (Interlocked.Exchange(ref pending, 1) == 1) return;
                var since = lastLoaded;
                Task.Run(() =>
                {
                    try
                    {
                        var files = new DirectoryInfo(Folder).GetFiles()
                            .Where(f => !f.Name.StartsWith(".") && f.Extension.ToLowerInvariant() is ".tif" or ".tiff" or ".png" or ".jpg" or ".jpeg" or ".psd" or ".psb")
                            .ToList();
                        foreach (var f in files.Where(f => DateTime.Now - f.LastWriteTime > TimeSpan.FromDays(1)))
                            try { f.Delete(); } catch { }
                        // A second launch of the app hands its file over as a small .path note.
                        var note = new DirectoryInfo(Folder).GetFiles("*.path").OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                        if (note != null)
                        {
                            string target = "";
                            try { target = File.ReadAllText(note.FullName).Trim(); note.Delete(); } catch { }
                            foreach (var extra in new DirectoryInfo(Folder).GetFiles("*.path")) try { extra.Delete(); } catch { }
                            if (File.Exists(target)) { ui.BeginInvoke(() => onNew(target)); return; }
                        }
                        var newest = files.Where(f => f.Exists && f.LastWriteTime > since).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                        if (newest == null) return;
                        // Wait until the file stops growing (Photoshop may still be writing it).
                        long last = -1; int steady = 0;
                        for (int i = 0; i < 400 && steady < 2; i++)
                        {
                            newest.Refresh();
                            long size = newest.Exists ? newest.Length : 0;
                            if (size > 0 && size == last) steady++; else steady = 0;
                            last = size;
                            Thread.Sleep(250);
                        }
                        lastLoaded = newest.LastWriteTime;
                        ui.BeginInvoke(() => onNew(newest.FullName));
                    }
                    catch { }
                    finally { Interlocked.Exchange(ref pending, 0); }
                });
            }
            watcher = new FileSystemWatcher(Folder) { EnableRaisingEvents = true };
            watcher.Created += (_, _) => Check();
            watcher.Renamed += (_, _) => Check();
            watcher.Changed += (_, _) => Check();
            Check();
        }
    }
}
