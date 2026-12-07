using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KalinaPrintStudio
{
    public enum AppTab { Print, Printer, Log }
    public enum ThemeChoice { Room, Safelight, Auto }
    public enum SendState { Idle, Sending, Sent }

    /// <summary>What the gamut check found for one photo on one paper, measured with Relative Colorimetric.</summary>
    public sealed class GamutReport
    {
        public string PaperName = "";
        public double OutFraction, MeanShift;
        public bool PerceptualDiffers;
        public GamutReport(string paper, P900GamutStats s)
        {
            PaperName = paper;
            double total = Math.Max(s.total, 1);
            OutFraction = s.outCount / total;
            MeanShift = Math.Max(s.meanDeltaE, 0);
            PerceptualDiffers = s.perceptualShift >= 1.0;
        }
    }

    public static class GamutAdvice
    {
        public sealed record Tip(string Text, Intent? Suggest);

        public static Tip? For(GamutReport r, Intent current)
        {
            double pct = r.OutFraction * 100;
            string pctText = pct < 10 ? $"{pct:0.0}%" : $"{pct:0}%";
            int shift = (int)Math.Round(r.MeanShift);
            bool heavy = pct >= 2.0 || (pct >= 0.5 && r.MeanShift >= 9);
            bool light = pct < 0.5;
            switch (current)
            {
                case Intent.Relative:
                    if (!heavy) return null;
                    if (r.PerceptualDiffers)
                        return new Tip($"About {pctText} of this photo is outside what {r.PaperName} can print. Relative clips those colors to the nearest printable color (average shift {shift}), which can flatten detail in saturated areas. Perceptual squeezes everything in instead. Compare both with Preview PDF.", Intent.Perceptual);
                    return new Tip($"About {pctText} of this photo is outside what {r.PaperName} can print, but this paper's Perceptual table renders those colors the same as Relative, so switching won't help. If saturated areas look flat, ease their saturation in Photoshop.", null);
                case Intent.Perceptual:
                    if (!light) return null;
                    return new Tip($"Almost everything here fits {r.PaperName} ({pctText} is outside). Perceptual shifts all the colors slightly to make room it doesn't need. Relative keeps them exact.", Intent.Relative);
                case Intent.Saturation:
                    var target = heavy && r.PerceptualDiffers ? Intent.Perceptual : Intent.Relative;
                    return new Tip($"Saturation boosts colors and is meant for graphics. For a photograph, use {Labels.Of(target)}.", target);
                default:
                    return new Tip("Absolute Colorimetric is for proofing. It prints a little ink in the highlights to imitate another paper's white. For a finished print, Relative is the usual choice.", Intent.Relative);
            }
        }
    }

    public sealed class PrintRecord
    {
        public DateTime Date { get; set; }
        public string File { get; set; } = "";
        public string Paper { get; set; } = "";
        public string Sheet { get; set; } = "";
        public string Size { get; set; } = "";
        public int Copies { get; set; }
        public string Printer { get; set; } = "";
        public double AreaSqIn { get; set; }          // printed image area per copy
        public string BlackInk { get; set; } = "";    // "Matte Black" or "Photo Black", from the paper's media type
        public string Media { get; set; } = "";
    }

    /// <summary>Saved settings, as JSON in %APPDATA%\KalinaPrintStudio\settings.json.</summary>
    public sealed class Settings
    {
        public string PaperID { get; set; } = "";
        public string Mode { get; set; } = "Fit";
        public string Intent { get; set; } = "Relative";
        public string HAlign { get; set; } = "Center";
        public string VAlign { get; set; } = "Middle";
        public string Half { get; set; } = "Top";
        public bool CropMarks { get; set; }
        public double Border { get; set; }
        public bool UseCM { get; set; }
        public string Theme { get; set; } = "Room";
        public bool BlackPoint { get; set; } = true;
        public string Printer { get; set; } = "";
        public Dictionary<string, PaperOverride> Overrides { get; set; } = new();
        public List<PrintRecord> History { get; set; } = new();
        /// <summary>Network address per printer for reading ink levels, when it can't be found automatically.</summary>
        public Dictionary<string, string> InkAddress { get; set; } = new();

        static string FilePath => Path.Combine(AppPaths.DataFolder, "settings.json");

        public static Settings Load()
        {
            try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { return new Settings(); }
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }

    public sealed class AppState : INotifyPropertyChanged
    {
        public static AppState Shared { get; } = new AppState();

        public event PropertyChangedEventHandler? PropertyChanged;
        void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        bool Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(n);
            return true;
        }

        readonly Settings settings = Settings.Load();
        readonly Dispatcher ui = Application.Current.Dispatcher;
        bool loadingSettings;

        // ---- Tabs and theme ----
        AppTab tab = AppTab.Print;
        public AppTab Tab { get => tab; set { if (Set(ref tab, value)) { Raise(nameof(IsPrintTab)); Raise(nameof(IsPrinterTab)); Raise(nameof(IsLogTab)); if (value == AppTab.Printer) { RefreshPrinter(); RefreshInk(); } } } }
        public bool IsPrintTab { get => tab == AppTab.Print; set { if (value) Tab = AppTab.Print; } }
        public bool IsPrinterTab { get => tab == AppTab.Printer; set { if (value) Tab = AppTab.Printer; } }
        public bool IsLogTab => tab == AppTab.Log;

        ThemeChoice theme = ThemeChoice.Room;
        public ThemeChoice Theme { get => theme; set { if (Set(ref theme, value)) { settings.Theme = value.ToString(); Save(); ThemeChanged?.Invoke(); } } }
        public event Action? ThemeChanged;
        public bool IsSafelight => theme == ThemeChoice.Safelight || (theme == ThemeChoice.Auto && (DateTime.Now.Hour >= 18 || DateTime.Now.Hour < 6));

        // ---- Image ----
        string? imagePath;
        public string? ImagePath { get => imagePath; private set { if (Set(ref imagePath, value)) { Raise(nameof(HasImage)); Raise(nameof(ImageTitle)); Raise(nameof(CanPrint)); } } }
        public bool HasImage => imagePath != null;
        public string ImageTitle => imagePath == null ? "No image" : DisplayName(imagePath) + Path.GetExtension(imagePath);
        int pixelW, pixelH;
        public int PixelW => pixelW;
        public int PixelH => pixelH;
        double sourceDPI = 300;
        public double SourceDPI => sourceDPI;
        string sourceProfileName = "";
        public string ImageDetails => imagePath == null ? "" : $"{pixelW} × {pixelH} px · {(int)sourceDPI} ppi · {sourceProfileName}";
        DateTime? dateTaken;
        public string DateTakenText => dateTaken?.ToString("MMM d, yyyy") ?? "No date";
        public bool HasDateTaken => dateTaken != null;

        /// <summary>The preview in the photo's own profile, 16-bit, at most 1800 px.</summary>
        Rgba16? preview;
        Rgba16? adjustedPreview;
        Tone adjustedFor;

        BitmapSource? screenImage, softProofImage, gamutMask;
        public BitmapSource? ScreenImage { get => screenImage; private set => Set(ref screenImage, value); }
        public BitmapSource? SoftProofImage { get => softProofImage; private set { if (Set(ref softProofImage, value)) Raise(nameof(ProofLegend)); } }
        public BitmapSource? GamutMask { get => gamutMask; private set { if (Set(ref gamutMask, value)) Raise(nameof(GamutLegend)); } }
        public BitmapSource? ShownImage => softProof && softProofImage != null ? softProofImage : screenImage;

        // ---- Papers ----
        public ObservableCollection<PaperPreset> Papers { get; } = new();
        public ObservableCollection<PaperPreset> VisiblePapers { get; } = new();
        string paperID = "";
        public string PaperID
        {
            get => paperID;
            set
            {
                if (value == null) return;
                if (Set(ref paperID, value))
                {
                    settings.PaperID = value; Save();
                    Raise(nameof(SelectedPaper)); Raise(nameof(PaperHint)); Raise(nameof(DriverSummary)); Raise(nameof(CanPrint));
                    ScheduleGamutRefresh();
                }
            }
        }
        public PaperPreset? SelectedPaper => Papers.FirstOrDefault(p => p.Id == paperID);

        // ---- Layout ----
        string sheetID = "letter";
        public string SheetID { get => sheetID; set { if (Set(ref sheetID, value)) LayoutChanged(); } }
        public SheetSize SelectedSheet => SheetSize.Find(sheetID);
        PaperOrientation orientation = PaperOrientation.Auto;
        public PaperOrientation Orientation { get => orientation; set { if (Set(ref orientation, value)) LayoutChanged(); } }
        LayoutMode mode = LayoutMode.Fit;
        public LayoutMode Mode
        {
            get => mode;
            set
            {
                if (Set(ref mode, value))
                {
                    settings.Mode = value.ToString(); Save();
                    foreach (var n in new[] { nameof(IsBleed), nameof(IsCustom), nameof(IsHalf), nameof(ShowAlign), nameof(ShowBorder), nameof(CropMarksEnabled), nameof(ShowCropNote), nameof(DriverSummary) }) Raise(n);
                    LayoutChanged();
                }
            }
        }
        public bool IsBleed => mode == LayoutMode.Bleed;
        public bool IsCustom => mode == LayoutMode.Custom;
        public bool IsHalf => mode == LayoutMode.Half;
        public bool ShowAlign => mode == LayoutMode.Fit || mode == LayoutMode.Custom;
        public bool ShowBorder => mode != LayoutMode.Bleed;
        public bool CropMarksEnabled => mode != LayoutMode.Bleed;

        double border;
        public double Border
        {
            get => border;
            set
            {
                var c = Math.Min(Math.Max(value, 0), LayoutEngine.MaxBorderInches);
                if (Set(ref border, c)) { settings.Border = c; Save(); Raise(nameof(BorderInUnits)); Raise(nameof(CropNote)); LayoutChanged(); }
            }
        }
        public double BorderInUnits { get => border * UnitFactor; set => Border = Math.Max(0, value) / UnitFactor; }
        public double BorderMax => LayoutEngine.MaxBorderInches * UnitFactor;

        double customScale = 1;
        public double CustomScale { get => customScale; set { if (value > 0 && Set(ref customScale, value)) { Raise(nameof(ScalePercent)); Raise(nameof(PrintWidth)); Raise(nameof(PrintHeight)); LayoutChanged(); } } }
        public double ScalePercent { get => Math.Round(customScale * 100, 2); set { if (value > 0) CustomScale = value / 100; } }
        public double PrintWidth
        {
            get => Math.Round(pixelW / Math.Max(sourceDPI, 1) * customScale * UnitFactor, 2);
            set { if (value > 0 && pixelW > 0) CustomScale = value / UnitFactor * sourceDPI / pixelW; }
        }
        public double PrintHeight
        {
            get => Math.Round(pixelH / Math.Max(sourceDPI, 1) * customScale * UnitFactor, 2);
            set { if (value > 0 && pixelH > 0) CustomScale = value / UnitFactor * sourceDPI / pixelH; }
        }

        HAlign hAlign = HAlign.Center;
        public HAlign HAlign { get => hAlign; set { if (Set(ref hAlign, value)) { settings.HAlign = value.ToString(); Save(); LayoutChanged(); } } }
        VAlign vAlign = VAlign.Middle;
        public VAlign VAlign { get => vAlign; set { if (Set(ref vAlign, value)) { settings.VAlign = value.ToString(); Save(); LayoutChanged(); } } }
        HalfPosition halfPosition = HalfPosition.Top;
        public HalfPosition HalfPosition { get => halfPosition; set { if (Set(ref halfPosition, value)) { settings.Half = value.ToString(); Save(); LayoutChanged(); } } }
        bool cropMarks;
        public bool CropMarks { get => cropMarks; set { if (Set(ref cropMarks, value)) { settings.CropMarks = value; Save(); Raise(nameof(ShowCropNote)); Raise(nameof(HalfNote)); LayoutChanged(); } } }
        public bool ShowCropNote => cropMarks && mode != LayoutMode.Bleed;
        public string CropNote => border > 0 ? "Marks sit at the outer edge of the border, so you trim there."
                                             : "Add a border above and the marks will sit at its outer edge.";
        bool useCM;
        public bool UseCM
        {
            get => useCM;
            set
            {
                if (Set(ref useCM, value))
                {
                    settings.UseCM = value; Save();
                    foreach (var n in new[] { nameof(UnitName), nameof(BorderInUnits), nameof(BorderMax), nameof(PrintWidth), nameof(PrintHeight), nameof(HalfNote), nameof(Summary) }) Raise(n);
                }
            }
        }
        public string UnitName => useCM ? "cm" : "in";
        public double UnitFactor => useCM ? 2.54 : 1;

        public string HalfNote
        {
            get
            {
                double inches = cropMarks ? LayoutEngine.HalfGapWithMarks(SelectedSheet.MarkScale) / 72 : LayoutEngine.HalfGap / 72;
                var gap = useCM ? $"{inches * 2.54:0.0} cm" : $"{inches:0.##} in";
                return $"Leaves the other half free for a second print of the same size, at least {gap} away.";
            }
        }

        public LayoutResult? Layout => pixelW > 0 && pixelH > 0
            ? LayoutEngine.Compute(SelectedSheet, mode, orientation, pixelW, pixelH, sourceDPI, border, customScale, hAlign, vAlign, halfPosition, cropMarks)
            : null;

        public event Action? LayoutUpdated;
        void LayoutChanged()
        {
            Raise(nameof(Layout)); Raise(nameof(Summary)); Raise(nameof(HalfNote));
            LayoutUpdated?.Invoke();
        }

        // ---- Color ----
        Intent intent = Intent.Relative;
        public Intent Intent { get => intent; set { if (Set(ref intent, value)) { settings.Intent = value.ToString(); Save(); Raise(nameof(GamutTip)); Raise(nameof(HasGamutTip)); ScheduleGamutRefresh(); } } }
        public Intent[] Intents { get; } = { Intent.Relative, Intent.Perceptual, Intent.Saturation, Intent.Absolute };
        bool blackPoint = true;
        public bool BlackPoint { get => blackPoint; set { if (Set(ref blackPoint, value)) { settings.BlackPoint = value; Save(); ScheduleGamutRefresh(); } } }

        bool showGamut;
        public bool ShowGamut { get => showGamut; set { if (Set(ref showGamut, value)) { if (!value) { GamutMask = null; gamutOverlayFraction = null; } Raise(nameof(GamutLegend)); Raise(nameof(ShowWhereVisible)); ScheduleGamutRefresh(); } } }
        bool softProof;
        public bool SoftProof { get => softProof; set { if (Set(ref softProof, value)) { if (!value) SoftProofImage = null; Raise(nameof(ProofLegend)); Raise(nameof(ShownImage)); ScheduleGamutRefresh(); } } }
        bool simulatePaper;
        public bool SimulatePaper { get => simulatePaper; set { if (Set(ref simulatePaper, value)) ScheduleGamutRefresh(); } }

        double brightness, contrast, saturation;
        public double Brightness { get => brightness; set { if (Set(ref brightness, Math.Round(Math.Clamp(value, Tone.Min, Tone.Max)))) ToneChanged(); } }
        public double Contrast { get => contrast; set { if (Set(ref contrast, Math.Round(Math.Clamp(value, Tone.Min, Tone.Max)))) ToneChanged(); } }
        public double Saturation { get => saturation; set { if (Set(ref saturation, Math.Round(Math.Clamp(value, Tone.Min, Tone.Max)))) ToneChanged(); } }
        public Tone Tone => new Tone { Brightness = brightness, Contrast = contrast, Saturation = saturation };
        public bool ToneIsNeutral => Tone.IsNeutral;
        void ToneChanged()
        {
            Raise(nameof(ToneIsNeutral));
            UpdateScreenImage();
            ScheduleGamutRefresh();
        }

        GamutReport? gamutReport;
        double? gamutOverlayFraction;
        public GamutAdvice.Tip? GamutTip => gamutReport == null ? null : GamutAdvice.For(gamutReport, intent);
        public bool HasGamutTip => GamutTip != null;
        public bool ShowWhereVisible => !showGamut;
        public bool AutoFitVisible => gamutReport != null && gamutReport.OutFraction >= 0.02;
        bool fitting;
        public bool Fitting { get => fitting; private set { if (Set(ref fitting, value)) Raise(nameof(AutoFitLabel)); } }
        public string AutoFitLabel => fitting ? "Fitting…" : "Auto-fit";
        string? fitNote;
        public string? FitNote { get => fitNote; private set { Set(ref fitNote, value); Raise(nameof(HasFitNote)); } }
        public bool HasFitNote => fitNote != null;

        public string? ProofLegend
        {
            get
            {
                if (!softProof || imagePath == null) return null;
                if (softProofImage == null) return "Rendering soft proof…";
                var t = $"Soft proof: {SelectedPaper?.Name ?? "this paper"}, {Labels.Of(intent)}";
                if (blackPoint) t += ", black point compensation";
                if (simulatePaper) t += ", paper white and black simulated";
                return t;
            }
        }

        public string? GamutLegend
        {
            get
            {
                if (!showGamut || imagePath == null) return null;
                var paper = SelectedPaper?.Name ?? "this paper";
                if (gamutOverlayFraction is not double f || gamutMask == null) return "Checking gamut…";
                if (f <= 0) return $"Nothing in this photo falls outside what {paper} can print ({Labels.Of(intent)}).";
                double pct = f * 100;
                return $"Magenta: outside what {paper} can print with {Labels.Of(intent)}, {(pct < 10 ? pct.ToString("0.0") : pct.ToString("0"))}% of this photo.";
            }
        }

        // ---- Printer and job ----
        public ObservableCollection<string> Printers { get; } = new();
        string printer = "";
        public string Printer { get => printer; set { if (value != null && Set(ref printer, value)) { settings.Printer = value; Save(); Raise(nameof(PaperHint)); Raise(nameof(DriverSummary)); Raise(nameof(PrinterTitle)); RefreshPrinter(); OnPrinterChangedInk(); } } }
        public string PrinterTitle => string.IsNullOrEmpty(printer) ? "No printer" : PrinterModels.For(printer)?.Title ?? printer.ToUpperInvariant();

        int copies = 1;
        public int Copies { get => copies; set { if (Set(ref copies, Math.Clamp(value, 1, 20))) { Raise(nameof(PrintButtonTitle)); Raise(nameof(CopiesText)); } } }
        public string CopiesText => $"Copies: {copies}";

        bool isBusy;
        public bool IsBusy { get => isBusy; private set { if (Set(ref isBusy, value)) Raise(nameof(CanPrint)); } }
        SendState sendState;
        public SendState SendState { get => sendState; private set { if (Set(ref sendState, value)) { Raise(nameof(PrintButtonTitle)); Raise(nameof(IsSending)); } } }
        public bool IsSending => sendState == SendState.Sending;
        public string PrintButtonTitle => sendState switch
        {
            SendState.Sending => "Sending…",
            SendState.Sent => "✓  Sent to printer",
            _ => copies > 1 ? $"Print {copies} copies" : "Print"
        };
        public bool CanPrint => SelectedPaper != null && !isBusy && imagePath != null;

        public string PaperHint
        {
            get
            {
                var p = SelectedPaper;
                if (p == null) return "";
                var (media, fromMaker) = PaperCatalog.MediaFor(p.Id, p.Name);
                return $"Printer media: {media} · {(fromMaker ? "paper maker's setting" : "best guess, maker publishes none")}";
            }
        }

        byte[]? DriverFor(PaperPreset p, bool borderless)
        {
            if (!settings.Overrides.TryGetValue(p.Id, out var o)) return null;
            var d = borderless ? o.DriverBorderless : o.Driver;
            return d.TryGetValue(printer, out var b64) ? Convert.FromBase64String(b64) : null;
        }

        /// <summary>Settings you saved for this paper, or else ones built automatically with its recommended media type.</summary>
        (byte[]? dm, AutoDriver.Result? auto) EffectiveDriver(PaperPreset p, bool borderless)
        {
            var saved = DriverFor(p, borderless);
            if (saved != null) return (saved, null);
            var auto = AutoDriver.Build(printer, PaperCatalog.MediaHint(p.Id, p.Name), borderless,
                                        p.Brand == "Epson" ? p.Name : null);
            return (auto?.DevMode, auto);
        }

        public string DriverSummary
        {
            get
            {
                var p = SelectedPaper;
                if (p == null || string.IsNullOrEmpty(printer)) return "";
                bool bl = mode == LayoutMode.Bleed;
                var (dm, auto) = EffectiveDriver(p, bl);
                string which = bl ? " (borderless)" : "";
                if (dm == null) return $"Driver settings for this paper{which}: not set yet. Press Driver settings… once.";
                if (auto != null) return $"Driver settings{which}: automatic · {auto.Media}{(auto.Quality.Length > 0 ? " · " + auto.Quality : "")} · color management off. Press Driver settings… to change them.";
                return $"Driver settings for this paper{which}: your saved settings · Windows color management off.";
            }
        }

        // ---- Log ----
        string logText = "";
        public string LogText { get => logText; private set { Set(ref logText, value); Raise(nameof(LastLogLine)); } }
        public string? LastLogLine => logText.Split('\n').LastOrDefault(l => l.Length > 0);
        public ObservableCollection<string> Activity { get; } = new();

        public void LogLine(string s)
        {
            if (!ui.CheckAccess()) { ui.Invoke(() => LogLine(s)); return; }
            var lines = logText.Length == 0 ? new List<string>() : logText.Split('\n').ToList();
            lines.AddRange(s.Split('\n'));
            if (lines.Count > 40) lines = lines.Skip(lines.Count - 40).ToList();
            LogText = string.Join("\n", lines);
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            foreach (var part in s.Split('\n')) if (part.Length > 0) Activity.Add($"{stamp}  {part}");
            while (Activity.Count > 500) Activity.RemoveAt(0);
            Raise(nameof(ActivityCount));
        }
        public string ActivityCount => $"{Activity.Count} lines";

        // ---- Printer tab ----
        string printerStatus = "unknown";
        public string PrinterStatus { get => printerStatus; private set => Set(ref printerStatus, value); }
        int queueJobs;
        public int QueueJobs { get => queueJobs; private set { if (Set(ref queueJobs, value)) { Raise(nameof(QueueText)); Raise(nameof(HasQueue)); Raise(nameof(ShowStatusPill)); } } }
        public string QueueText => queueJobs == 1 ? "1 job in queue" : $"{queueJobs} jobs in queue";
        public bool HasQueue => queueJobs > 0;
        bool printing;
        public bool ShowStatusPill => printing || queueJobs > 0 || printerStatus == "offline";
        public string StatusPillText => printing ? "Printing" : printerStatus == "offline" ? "Offline" : queueJobs > 0 ? "Waiting" : "";
        public ObservableCollection<PrintRecord> History { get; } = new();

        public void RefreshPrinter()
        {
            var p = printer;
            Task.Run(() =>
            {
                var s = string.IsNullOrEmpty(p) ? new Spooler.Status() : Spooler.GetStatus(p);
                ui.BeginInvoke(() =>
                {
                    printing = s.Printing;
                    PrinterStatus = s.Found ? s.Text : "not found";
                    QueueJobs = s.Jobs;
                    Raise(nameof(ShowStatusPill)); Raise(nameof(StatusPillText));
                });
            });
        }


        // ---- Ink and print stats (Printer tab) ----
        List<InkSnapshot> inkSnaps = InkStore.Load();
        InkReading? inkReading;
        bool inkBusy;
        string? inkAddressCache;
        DispatcherTimer inkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };

        public ObservableCollection<ChannelStat> InkChannels { get; } = new();
        string inkNote = "";
        public string InkNote { get => inkNote; private set => Set(ref inkNote, value); }
        public bool HasInkLevels => InkChannels.Any(c => c.Level.HasValue);
        public bool NoInkLevels => !HasInkLevels;
        string inkUpdated = "";
        public string InkUpdated { get => inkUpdated; private set => Set(ref inkUpdated, value); }
        bool inkChecking;
        public bool InkChecking { get => inkChecking; private set => Set(ref inkChecking, value); }

        /// <summary>The address typed in for this printer (blank = find it automatically).</summary>
        public string InkAddressText
        {
            get => !string.IsNullOrEmpty(printer) && settings.InkAddress.TryGetValue(printer, out var a) ? a : "";
            set
            {
                if (string.IsNullOrEmpty(printer)) return;
                var v = (value ?? "").Trim();
                if (v == "") settings.InkAddress.Remove(printer); else settings.InkAddress[printer] = v;
                Save(); inkAddressCache = null; Raise();
            }
        }

        void OnPrinterChangedInk()
        {
            inkReading = null; inkAddressCache = null;
            Raise(nameof(InkAddressText));
            RefreshStats();
            RefreshInk();
        }

        /// <summary>
        /// Reads ink levels from the printer over the network. Never while a job is queued or printing:
        /// a second conversation with the printer then is a suspect for it dropping offline (same rule as the Mac app).
        /// </summary>
        public void RefreshInk(bool retryWhenBusy = false, bool search = false)
        {
            var p = printer;
            if (string.IsNullOrEmpty(p) || inkBusy) return;
            inkBusy = true; InkChecking = true;
            var typed = InkAddressText;
            var cached = inkAddressCache;
            Task.Run(() =>
            {
                string note; InkReading? r = null; string? used = null;
                if (Spooler.GetStatus(p).Jobs > 0)
                {
                    note = "Ink check paused while a job is printing.";
                }
                else
                {
                    var tries = new List<string>();
                    if (typed != "") tries.Add(typed);
                    else
                    {
                        if (cached != null) tries.Add(cached);
                        var fromPort = PrinterAddress.FromPort(p);
                        if (fromPort != null && !tries.Contains(fromPort)) tries.Add(fromPort);
                    }
                    foreach (var a in tries) { r = Ipp.Read(a); if (r != null) { used = a; break; } }
                    if (r == null && typed == "")
                    {
                        var found = PrinterAddress.Discover(p, search ? 4000 : 2500);
                        if (found != null) { r = Ipp.Read(found); if (r != null) used = found; }
                    }
                    note = r == null
                        ? (typed != "" ? $"No answer from {typed}. Check the address and that the printer is on." :
                           "Couldn't reach the printer on the network. Ink levels need a networked printer (Wi-Fi or Ethernet); USB printers keep them to the Epson driver.")
                        : r.HasLevels ? $"Levels read from the printer at {r.Address}." : "The printer answered but isn't reporting levels right now.";
                }
                ui.BeginInvoke(() =>
                {
                    inkBusy = false; InkChecking = false;
                    if (p != printer) return;
                    InkNote = note;
                    if (used != null) inkAddressCache = used;
                    if (r != null)
                    {
                        inkReading = r;
                        if (r.HasLevels)
                        {
                            var last = inkSnaps.LastOrDefault(x => x.Printer == p);
                            if (last == null || !last.Levels.SequenceEqual(r.Levels) || !last.Names.SequenceEqual(r.Names))
                            {
                                inkSnaps.Add(new InkSnapshot { Date = DateTime.Now, Printer = p, Names = r.Names.ToList(), Levels = r.Levels.ToList(), Source = "ipp", Raw = r.Reasons });
                                InkStore.Save(inkSnaps);
                            }
                        }
                    }
                    else if (retryWhenBusy && note.StartsWith("Ink check paused"))
                    {
                        var again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
                        again.Tick += (_, _) => { again.Stop(); RefreshInk(retryWhenBusy: true); };
                        again.Start();
                    }
                    RefreshStats();
                });
            });
        }

        // Print counts
        public int TotalPrints => MyRecords.Sum(r => Math.Max(1, r.Copies));
        public int PrintsLast30Days => MyRecords.Where(r => r.Date >= DateTime.Now.AddDays(-30)).Sum(r => Math.Max(1, r.Copies));
        public string PaperUsed => $"{MyRecords.Sum(r => r.AreaSqIn * Math.Max(1, r.Copies)) / 144:0.0} sq ft";
        public int BlackSwitches
        {
            get
            {
                var list = MyRecords.Where(r => r.BlackInk != "").OrderBy(r => r.Date).ToList();
                int n = 0;
                for (int k = 1; k < list.Count; k++) if (list[k].BlackInk != list[k - 1].BlackInk) n++;
                return n;
            }
        }
        public bool ShowsBlackSwitches => PrinterModels.For(printer)?.SwapsBlacks == true;
        public bool BlackSwitchTip => ShowsBlackSwitches && BlackSwitches > 0;
        public List<KeyValuePair<string, int>> ByPaper => Count(r => r.Paper).Take(8).ToList();
        public List<KeyValuePair<string, int>> BySheet => Count(r => r.Sheet).ToList();
        public List<KeyValuePair<string, int>> ByBlack => Count(r => r.BlackInk == "" ? "Unknown" : r.BlackInk).ToList();

        IEnumerable<PrintRecord> MyRecords => settings.History.Where(r => r.Printer == printer);

        IEnumerable<KeyValuePair<string, int>> Count(Func<PrintRecord, string> key) =>
            MyRecords.GroupBy(key).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(r => Math.Max(1, r.Copies))))
                     .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key);

        public void RefreshStats()
        {
            InkChannels.Clear();
            foreach (var c in InkStore.Channels(inkReading, inkSnaps, settings.History, printer)) InkChannels.Add(c);
            var last = inkSnaps.LastOrDefault(x => x.Printer == printer);
            InkUpdated = last == null ? "No levels recorded yet." : $"Updated {last.Date:MMM d, yyyy h:mm tt}";
            foreach (var n in new[] { nameof(HasInkLevels), nameof(NoInkLevels), nameof(TotalPrints), nameof(PrintsLast30Days), nameof(PaperUsed),
                                      nameof(BlackSwitches), nameof(ShowsBlackSwitches), nameof(BlackSwitchTip), nameof(ByPaper), nameof(BySheet), nameof(ByBlack) })
                Raise(n);
        }

        // ---- Setup ----
        DispatcherTimer statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        DispatcherTimer themeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };

        AppState()
        {
            loadingSettings = true;
            var s = settings;
            if (Enum.TryParse<LayoutMode>(s.Mode, out var m)) mode = m;
            if (Enum.TryParse<Intent>(s.Intent, out var i)) intent = i;
            if (Enum.TryParse<HAlign>(s.HAlign, out var ha)) hAlign = ha;
            if (Enum.TryParse<VAlign>(s.VAlign, out var va)) vAlign = va;
            if (Enum.TryParse<HalfPosition>(s.Half, out var hp)) halfPosition = hp;
            if (Enum.TryParse<ThemeChoice>(s.Theme, out var t)) theme = t;
            cropMarks = s.CropMarks;
            border = Math.Clamp(s.Border, 0, LayoutEngine.MaxBorderInches);
            useCM = s.UseCM;
            blackPoint = s.BlackPoint;
            paperID = s.PaperID;
            foreach (var r in s.History.OrderByDescending(r => r.Date).Take(50)) History.Add(r);

            foreach (var p in Spooler.Printers()) Printers.Add(p);
            printer = Spooler.Resolve(s.Printer) ?? "";
            RebuildPapers();
            loadingSettings = false;

            statusTimer.Tick += (_, _) => RefreshPrinter();
            statusTimer.Start();
            themeTimer.Tick += (_, _) => ThemeChanged?.Invoke();
            themeTimer.Start();
            RefreshPrinter();
            RefreshStats();
            inkTimer.Tick += (_, _) => { if (tab == AppTab.Printer) RefreshInk(); };
            inkTimer.Start();
            ui.BeginInvoke(DispatcherPriority.ApplicationIdle, () => RefreshInk());
        }

        void Save() { if (!loadingSettings) settings.Save(); }

        public void RebuildPapers()
        {
            var list = PaperCatalog.Build(settings.Overrides);
            Papers.Clear(); VisiblePapers.Clear();
            foreach (var p in list) { Papers.Add(p); if (!p.Hidden) VisiblePapers.Add(p); }
            if (!VisiblePapers.Any(p => p.Id == paperID))
            {
                var preferred = VisiblePapers.FirstOrDefault(p => p.Id == "cifa_p900_ragphot310_m_bk.icc");
                paperID = (preferred ?? VisiblePapers.FirstOrDefault())?.Id ?? "";
            }
            Raise(nameof(PaperID)); Raise(nameof(SelectedPaper)); Raise(nameof(PaperHint)); Raise(nameof(DriverSummary)); Raise(nameof(CanPrint)); Raise(nameof(HasPapers));
        }
        public bool HasPapers => Papers.Count > 0;

        PaperOverride OverrideFor(string id)
        {
            if (!settings.Overrides.TryGetValue(id, out var o)) settings.Overrides[id] = o = new PaperOverride();
            return o;
        }

        public void SetHidden(string id, bool hidden)
        {
            OverrideFor(id).Hidden = hidden;
            Save();
            var keep = paperID;
            RebuildPapers();
            if (VisiblePapers.Any(p => p.Id == keep)) PaperID = keep;
        }

        /// <summary>Ticks or unticks many papers at once (one save, one rescan).</summary>
        public void SetHiddenMany(IEnumerable<string> ids, bool hidden)
        {
            foreach (var id in ids) OverrideFor(id).Hidden = hidden;
            Save();
            var keep = paperID;
            RebuildPapers();
            if (VisiblePapers.Any(p => p.Id == keep)) PaperID = keep;
        }

        /// <summary>Opens the Epson driver window for the selected paper and saves what you choose there.</summary>
        public void EditDriverSettings(IntPtr owner)
        {
            var p = SelectedPaper;
            if (p == null) return;
            if (string.IsNullOrEmpty(printer)) { LogLine("No printer found. Add the Epson printer in Windows Settings > Printers & scanners first."); return; }
            bool bl = mode == LayoutMode.Bleed;
            var start = EffectiveDriver(p, bl).dm;
            var dm = Spooler.EditDriverSettings(owner, printer, start);
            if (dm == null) return;
            var o = OverrideFor(p.Id);
            (bl ? o.DriverBorderless : o.Driver)[printer] = Convert.ToBase64String(dm);
            Save();
            Raise(nameof(DriverSummary));
            LogLine($"Saved driver settings for {p.Name}{(bl ? " (borderless)" : "")} on {printer}.");
        }

        // ---- Summary ----
        public string Summary
        {
            get
            {
                var l = Layout;
                if (l == null) return "Open or drop an image to begin.";
                double w = l.Rect.W / 72, h = l.Rect.H / 72;
                double ppi = pixelW / Math.Max(w, 0.01);
                var s = $"Prints {w * UnitFactor:0.00} × {h * UnitFactor:0.00} {UnitName}";
                if (l.Trim.W > l.Rect.W + 0.01)
                    s += $", {l.Trim.W / 72 * UnitFactor:0.00} × {l.Trim.H / 72 * UnitFactor:0.00} {UnitName} with border";
                s += $", {ppi:0} ppi";
                if (ppi < 180) s += ", low resolution";
                if (l.Bleed) s += ", edges trimmed to fill the sheet";
                if (mode == LayoutMode.Half) s += ", other half left free";
                if (mode == LayoutMode.Custom)
                {
                    double pw = (l.PageW - 2 * l.Margin) / 72, ph = (l.PageH - 2 * l.Margin) / 72;
                    if (w > pw + 0.01 || h > ph + 0.01) s += ", larger than the printable area";
                }
                return s;
            }
        }

        public static string DisplayName(string path)
        {
            var b = Path.GetFileNameWithoutExtension(path);
            var m = System.Text.RegularExpressions.Regex.Match(b, "^ps-[0-9]+-");
            if (m.Success && b.Length > m.Length) return b.Substring(m.Length);
            return b;
        }

        // ---- Loading ----
        int loadSeq;
        public void Load(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".tif" or ".tiff" or ".jpg" or ".jpeg" or ".png" or ".psd" or ".psb"))
            {
                LogLine($"Can't open {Path.GetFileName(path)}: use a TIFF, JPEG, PNG or PSD.");
                return;
            }
            int seq = ++loadSeq;
            LogLine($"Loading {Path.GetFileName(path)}…");
            Task.Run(() =>
            {
                try
                {
                    var info = ImageLoader.ReadInfo(path);
                    var prev = ImageLoader.DecodePreview(path, info.PixelW, info.PixelH, 1800);
                    ui.BeginInvoke(() =>
                    {
                        if (seq != loadSeq) return;
                        ImagePath = path;
                        pixelW = info.PixelW; pixelH = info.PixelH;
                        sourceDPI = info.DPI;
                        sourceProfileName = info.Icc == null ? "no profile" : info.ProfileName;
                        dateTaken = info.Taken;
                        customScale = 1;
                        brightness = contrast = saturation = 0;
                        preview = prev;
                        adjustedPreview = null;
                        SoftProofImage = null; GamutMask = null; gamutOverlayFraction = null; FitNote = null;
                        UpdateScreenImage();
                        RaiseAll();
                        LayoutUpdated?.Invoke();
                        var msg = $"Loaded {Path.GetFileName(path)}: {info.PixelW} × {info.PixelH} px, {(int)info.DPI} ppi, {sourceProfileName}.";
                        if (info.Orientation > 1) msg += "\nNote: the file has an EXIF rotation flag, which is not applied when printing.";
                        LogLine(msg);
                        ScheduleGamutRefresh();
                    });
                }
                catch (Exception e)
                {
                    LogLine($"Could not open {Path.GetFileName(path)}: {e.Message}");
                }
            });
        }

        public void NewPrint()
        {
            loadSeq++;
            ImagePath = null;
            preview = adjustedPreview = null;
            pixelW = pixelH = 0; sourceDPI = 300; sourceProfileName = ""; dateTaken = null;
            mode = LayoutMode.Fit; orientation = PaperOrientation.Auto; customScale = 1;
            brightness = contrast = saturation = 0; copies = 1;
            ScreenImage = null; SoftProofImage = null; GamutMask = null; gamutReport = null; FitNote = null;
            LogText = "";
            RaiseAll();
            LayoutUpdated?.Invoke();
        }

        Rgba16? DisplayPreview()
        {
            if (preview == null) return null;
            var t = Tone;
            if (t.IsNeutral) return preview;
            if (adjustedPreview != null && adjustedFor.Equals(t)) return adjustedPreview;
            adjustedPreview = Tone.Adjusted(preview, t);
            adjustedFor = t;
            return adjustedPreview;
        }

        int screenGen;
        void UpdateScreenImage()
        {
            var p = preview;
            if (p == null) { ScreenImage = null; Raise(nameof(ShownImage)); return; }
            var t = Tone;
            int gen = ++screenGen;
            Task.Run(() =>
            {
                var adj = Tone.Adjusted(p, t);
                BitmapSource? bmp = null;
                try { bmp = ColorOps.ToScreen(adj); } catch (Exception e) { LogLine("Preview: " + e.Message); }
                ui.BeginInvoke(() =>
                {
                    if (gen != screenGen || preview != p) return;
                    adjustedPreview = adj; adjustedFor = t;
                    ScreenImage = bmp;
                    Raise(nameof(ShownImage));
                    LayoutUpdated?.Invoke();
                });
            });
        }

        // ---- Gamut check ----
        DispatcherTimer? gamutTimer;
        int gamutGen;

        /// <summary>Waits for the controls to settle, then re-checks the photo against the paper.</summary>
        public void ScheduleGamutRefresh()
        {
            gamutTimer?.Stop();
            gamutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            gamutTimer.Tick += (_, _) => { gamutTimer!.Stop(); RunGamutRefresh(); };
            gamutTimer.Start();
        }

        void RunGamutRefresh()
        {
            int gen = ++gamutGen;
            var img = preview == null ? null : Tone.Adjusted(preview, Tone);
            var paper = SelectedPaper;
            if (img == null || paper == null)
            {
                gamutReport = null; GamutMask = null; gamutOverlayFraction = null; SoftProofImage = null;
                Raise(nameof(GamutTip)); Raise(nameof(HasGamutTip)); Raise(nameof(AutoFitVisible));
                return;
            }
            var chosen = intent; bool bpc = blackPoint, wantMask = showGamut, wantProof = softProof, sim = simulatePaper;
            Task.Run(() =>
            {
                GamutReport? report = null; BitmapSource? mask = null, proof = null; double? fraction = null; string? failure = null;
                try
                {
                    if (wantProof) proof = ColorOps.ToScreen(ColorOps.SoftProof(img, paper.Path, chosen, bpc, sim, 1600));
                    var r = ColorOps.GamutScan(img, paper.Path, Intent.Relative, bpc, false, 900);
                    report = new GamutReport(paper.Name, r.stats);
                    if (wantMask)
                    {
                        var m = ColorOps.GamutScan(img, paper.Path, chosen, bpc, true, 1400);
                        mask = ColorOps.MaskToBitmap(m.mask!, m.w, m.h);
                        fraction = m.stats.outCount / Math.Max((double)m.stats.total, 1);
                    }
                }
                catch (Exception e) { failure = e.Message; }
                ui.BeginInvoke(() =>
                {
                    if (gen != gamutGen) return;
                    gamutReport = report;
                    gamutOverlayFraction = fraction;
                    GamutMask = mask;
                    SoftProofImage = proof;
                    Raise(nameof(GamutTip)); Raise(nameof(HasGamutTip)); Raise(nameof(AutoFitVisible));
                    Raise(nameof(GamutLegend)); Raise(nameof(ProofLegend)); Raise(nameof(ShownImage));
                    LayoutUpdated?.Invoke();
                    if (failure != null && (wantMask || wantProof)) LogLine("Color preview: " + failure);
                });
            });
        }

        public void UseSuggestedIntent() { if (GamutTip?.Suggest is Intent i) Intent = i; }

        /// <summary>Finds the gentlest Saturation that brings the photo (almost) inside what the paper can print.</summary>
        public void FitColorsToPaper()
        {
            var b = preview; var paper = SelectedPaper;
            if (b == null || paper == null || fitting) return;
            bool bpc = blackPoint; var t0 = Tone;
            Fitting = true; FitNote = null;
            Task.Run(() =>
            {
                double? Fraction(double sat)
                {
                    var t = t0; t.Saturation = sat;
                    try
                    {
                        var r = ColorOps.GamutScan(Tone.Adjusted(b, t), paper.Path, Intent.Relative, bpc, false, 500);
                        return r.stats.outCount / Math.Max((double)r.stats.total, 1);
                    }
                    catch { return null; }
                }
                const double target = 0.05, floorSat = -35;
                string Pct(double f) => f < 0.1 ? $"{f * 100:0.0}%" : $"{f * 100:0}%";
                string note; double result = t0.Saturation;
                if (Fraction(t0.Saturation) is double start)
                {
                    if (start <= target) note = $"Already fits: only {Pct(start)} is outside what this paper can print.";
                    else if (Fraction(floorSat) is double atFloor && atFloor > target)
                    {
                        result = floorSat;
                        note = $"Saturation {(int)floorSat} only gets this down from {Pct(start)} to {Pct(atFloor)}, so I stopped there to keep the color alive. This photo is just more colorful than this paper. Easing the greens or yellows in Photoshop will do better than a global change.";
                    }
                    else
                    {
                        double lo = floorSat, hi = t0.Saturation;
                        for (int k = 0; k < 6; k++)
                        {
                            double mid = (lo + hi) / 2;
                            if (Fraction(mid) is double f && f <= target) lo = mid; else hi = mid;
                        }
                        result = Math.Floor(lo);
                        double after = Fraction(result) ?? target;
                        note = $"Saturation set to {(int)result}: outside the paper's range went from {Pct(start)} to {Pct(after)}. Check the soft proof and add a little contrast if it feels flat.";
                    }
                }
                else note = "Could not check this photo against the paper.";
                ui.BeginInvoke(() =>
                {
                    Fitting = false;
                    if (preview != b) return;
                    Saturation = result;
                    FitNote = note;
                });
            });
        }

        // ---- Printing ----
        DateTime allowQueueUntil = DateTime.MinValue;

        public void StartPrint(bool dryRun)
        {
            var path = imagePath; var paper = SelectedPaper; var lay = Layout;
            if (isBusy || path == null || paper == null || lay == null) return;
            byte[]? dm = null;
            if (!dryRun)
            {
                var found = Spooler.Resolve(printer);
                if (found == null)
                {
                    LogLine("No Epson printer found. Add it in Windows Settings > Printers & scanners with the Epson driver, then try again.");
                    return;
                }
                if (found != printer) { LogLine($"Printer \"{printer}\" was not found, using \"{found}\" instead."); Printer = found; }
                dm = EffectiveDriver(paper, lay.Bleed).dm;
                if (dm == null)
                {
                    LogLine($"Set up the driver for {paper.Name} first: press Driver settings…, pick the media type ({PaperCatalog.MediaHint(paper.Id, paper.Name)}), your quality, {(lay.Bleed ? "Borderless, " : "")}and set Color Management to Off (No Color Adjustment). The app remembers it for this paper.");
                    return;
                }
            }
            var job = new PrintJob
            {
                ImagePath = path, PixelW = pixelW, PixelH = pixelH, Layout = lay, Sheet = SelectedSheet, Paper = paper,
                Intent = intent, BlackPoint = blackPoint, Printer = printer, DevMode = dm, Copies = copies, Tone = Tone,
                Title = DisplayName(path)
            };
            var p = printer; var allowed = allowQueueUntil;
            IsBusy = true;
            if (!dryRun) SendState = SendState.Sending;
            LogLine(dryRun ? "Rendering PDF…" : "Preparing print…");
            var t = new Thread(() =>
            {
                if (!dryRun)
                {
                    var (kind, msg, jobs) = Spooler.Preflight(p);
                    if (kind == Spooler.PreflightKind.Offline)
                    {
                        ui.BeginInvoke(() => { IsBusy = false; SendState = SendState.Idle; LogLine(msg); });
                        return;
                    }
                    if (kind == Spooler.PreflightKind.Queued && DateTime.Now >= allowed)
                    {
                        ui.BeginInvoke(() =>
                        {
                            IsBusy = false; SendState = SendState.Idle; allowQueueUntil = DateTime.Now.AddSeconds(20);
                            LogLine($"{jobs} job{(jobs == 1 ? " is" : "s are")} already in the print queue, so nothing new was sent. Press Print again within 20 seconds to send this one anyway, or use Cancel all jobs.");
                        });
                        return;
                    }
                }
                try
                {
                    var result = job.Run(dryRun);
                    ui.BeginInvoke(() =>
                    {
                        IsBusy = false;
                        LogLine(result);
                        if (!dryRun) { MarkSent(); Record(job); RefreshPrinter(); }
                    });
                }
                catch (Exception e)
                {
                    ui.BeginInvoke(() => { IsBusy = false; SendState = SendState.Idle; LogLine("Error: " + e.Message); });
                }
            });
            t.SetApartmentState(ApartmentState.STA);   // WPF imaging and printing want STA
            t.IsBackground = true;
            t.Start();
        }

        void Record(PrintJob job)
        {
            var r = new PrintRecord
            {
                Date = DateTime.Now, File = Path.GetFileName(job.ImagePath), Paper = job.Paper.Name, Sheet = job.Sheet.Label,
                Size = $"{job.Layout.Rect.W / 72:0.00} × {job.Layout.Rect.H / 72:0.00} in", Copies = job.Copies, Printer = job.Printer,
                AreaSqIn = job.Layout.Rect.W * job.Layout.Rect.H / 5184.0,
            };
            r.Media = PaperCatalog.MediaHint(job.Paper.Id, job.Paper.Name);
            r.BlackInk = PrinterModels.BlackFor(r.Media);
            settings.History.Add(r);
            if (settings.History.Count > 500) settings.History.RemoveAt(0);
            Save();
            History.Insert(0, r);
            RefreshStats();
            // Check the ink again once the job has had time to print.
            var after = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            after.Tick += (_, _) => { after.Stop(); RefreshInk(retryWhenBusy: true); };
            after.Start();
        }

        void MarkSent()
        {
            SendState = SendState.Sent;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            timer.Tick += (_, _) => { timer.Stop(); if (sendState == SendState.Sent) SendState = SendState.Idle; };
            timer.Start();
        }

        public void CancelAllJobs()
        {
            var p = printer;
            Task.Run(() =>
            {
                int n = Spooler.CancelAll(p);
                LogLine(n == 0 ? "Print queue was already empty." : $"Cancelled {n} print job{(n == 1 ? "" : "s")}.");
                ui.BeginInvoke(RefreshPrinter);
            });
        }

        public void ResetTone() { Brightness = 0; Contrast = 0; Saturation = 0; }
    }
}
