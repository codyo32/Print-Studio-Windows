# Kalina Print Studio for Windows

> **Beta: not ready for everyday use yet.** It builds, installs and sends jobs to the Windows print queue with the
> right driver settings, but it hasn't printed on a real printer yet. Ink levels have only been tried against a
> simulated printer. The media types for Canson, Hahnemühle and Red River papers are still the app's best guess.

A Windows port of [Kalina Print Studio](https://github.com/kalinaworld/Print-Studio) by **kalinaworld**,
made with the author's permission. The ideas, the controls, the color math (`Sources/CLcms2/p900shim.c`,
used here unchanged) and the look are all theirs. This folder wraps them in a native Windows app.

It replaces Photoshop's print dialog for Epson photo printers. It's built for the SC-P900 first and works with any
printer that has a Windows driver.

## Start here: your printer, then your papers

Everything the app does depends on two things, in this order:

1. **Your printer.** Install its driver from the maker (Epson's own driver, not the one Windows adds by itself),
   then pick the printer in the app. The driver supplies the media types, such as Baryta or Watercolor Paper
   Radiant White, that the app selects for each paper. See [step 3](#3-printer-driver-and-media-type).
2. **Your papers.** Download each paper maker's ICC profile **for that exact printer** and put it in the profiles
   folder. A profile made for another printer gives wrong colors. The app also uses the profile's name to pick the
   media type (Moab names even include the maker's setting). See [step 2](#2-add-your-paper-profiles).

Then pick a paper in the app and print. The media type, quality and color settings follow the paper.

**Setup, once:** [install the app](#1-install) → [add your paper profiles](#2-add-your-paper-profiles) →
[install your printer driver](#3-printer-driver-and-media-type). Then [print from Photoshop](#printing-from-photoshop).

**Using another printer, or papers the app doesn't know?** Open this repository in
[Claude Code](https://claude.com/claude-code) and ask, for example: *"I have a Canon PRO-1000 with its driver
installed and Hahnemühle Photo Rag profiles. Set Kalina Print Studio up so the media type is right for each paper."*

---

## 1. Install

You need the .NET 8 SDK and Zig, which builds the color library. In PowerShell, from the repository folder:

    winget install Microsoft.DotNet.SDK.8
    winget install zig.zig
    powershell -ExecutionPolicy Bypass -File windows\install.ps1 -Open

The installer:

- builds the app and installs it to `%LOCALAPPDATA%\Programs\Kalina Print Studio`
- adds **Kalina Print Studio** to the Start menu
- creates the profiles folder
- adds the Photoshop script to **File > Scripts** in every installed Photoshop. Photoshop only loads scripts from
  its own folder in Program Files, so **Windows asks once for administrator approval; click Yes**.

Run it again to update the app, or after upgrading to a new year's Photoshop.

## 2. Add your paper profiles

The paper list is built from ICC profiles. The app doesn't include any: each paper maker publishes them free for
its own papers, one set per printer model, and they aren't ours to redistribute. Download the set for **your
printer**. It takes about five minutes.

| Brand | Download page | What to pick |
|---|---|---|
| Moab | [moabpaper.com/icc-profiles-downloads](https://www.moabpaper.com/icc-profiles-downloads) | Epson → your printer: one zip with every Moab paper |
| Red River | [redrivercatalog.com/profiles](https://www.redrivercatalog.com/profiles/) | Your printer: one small zip per paper |
| Hahnemühle | [hahnemuehle.com download center](https://www.hahnemuehle.com/en/digital-papers/icc-profile/download-center.html) | Printer → paper group. Older printers are under **Archive** |
| Canson Infinity | [canson-infinity.com/en/icc-profiles](https://www.canson-infinity.com/en/icc-profiles) | Epson → your printer → tick the papers → Download |

Unzip them and put the `.icc` / `.icm` files in the profiles folder. To open it, paste this into the File Explorer
address bar, or use **Paper > Edit… > Open profiles folder** in the app:

    %APPDATA%\KalinaPrintStudio\Profiles

Subfolders are fine:

    Profiles\
      Epson SC-P900\
        Moab\        (Moab's P900 profiles) …
        Red River\   (Red River's P900 profiles) …
        Hahnemuhle\  (Hahnemühle's P900 profiles) …
        Canson\      cifa_p900_ragphot310_m_bk.icc …

Press **Rescan** in the Edit… window, or restart the app. Profiles already installed in Windows show up too.
Moab, Red River, Hahnemühle and Canson papers are grouped by brand, and each shows the maker's recommended
Epson media type. Hide the ones you don't use in **Edit…**.

Keep the PDF that comes with each download. It lists the media type to choose for each paper.

## 3. Printer driver and media type

**Install your printer's own driver from the maker first** (for the SC-P900:
[Epson's P900 support page](https://epson.com/Support/Printers/Single-Function-Inkjet-Printers/SureColor-Series/Epson-SureColor-P900/s/SPT_C11CH37201),
Drivers). The app prints through that driver and reads its media types from it. The plain Windows driver has no
fine-art media types.

### Automatic: the media type follows the paper

With a driver that lists its media types to Windows, as current Epson drivers do (SC-P900, P700 and others), you don't
have to set anything up. When you pick a paper, the app builds the driver settings for you:

- **Media type:** the one the paper maker publishes for the SC-P900, e.g. Velvet Fine Art Paper for Canson Rag
  Photographique and Hahnemühle Photo Rag, Baryta for Hahnemühle FineArt Baryta, Ultra Premium Photo Paper Luster
  for Red River Palo Duro. Moab papers use the setting in Moab's profile file name. Epson papers get the media type
  with the same name. Where the maker publishes nothing, the app makes a best guess and says so under the paper.
- **High Quality**
- **Borderless** when the layout is Full bleed
- **Windows color management off**

Under the paper, **Driver settings** shows what it picked, e.g. *automatic · Baryta · High Quality*.

To use something else (another media type, Max Quality, a different paper feed), press **Driver settings…**. The
Epson window opens with the automatic choice already filled in. Change what you like and press OK. The app keeps your
choice for that paper and printer, and your choice always wins over the automatic one. Full bleed has its own saved
setup.

In the Epson window, check that **Color Management** is **Off (No Color Adjustment)**. The app has already converted
the colors, and the driver would otherwise convert them a second time.

### If your printer doesn't switch media automatically

Some drivers, often older ones, don't list their media types to Windows. Driver settings then
says *not set yet*. Set each paper once by hand:

1. Pick the paper and press **Driver settings…**
2. Choose the media type shown under the paper (*Printer media: …*) and your quality.
3. Set Color Management to Off (No Color Adjustment).

The app remembers it for that paper and printer, and won't send a real print until it's set.

**With Claude Code:** install your printer's driver, open this repository in Claude Code and ask something like
*"I've installed the driver for my Canon PRO-1000. Make Kalina Print Studio pick the right media type for each of my
papers automatically."* Claude can read the media types your driver offers, match them to your papers, and change
the media list in [`Papers.cs`](KalinaPrintStudio/Papers.cs) (`MediaHint`) and
[`AutoDriver.cs`](KalinaPrintStudio/AutoDriver.cs) if your driver names them differently.

---

## Printing from Photoshop

With a photo open, choose **File > Scripts > SendToPrintStudio**. The app opens with the photo loaded. If it's
already open, the photo goes into the same window.

- **One key:** in **Edit > Keyboard Shortcuts…**, set Shortcuts For to *Application Menus*. Open **File > Scripts**,
  click **SendToPrintStudio** and press a shortcut, for example Ctrl+Alt+P.
- It works whatever the document was opened from (PSD, TIFF, JPEG…). The script saves a flattened TIFF copy at the
  same bit depth with the profile embedded. Your document isn't changed.
- **Not in the menu?** Run the installer again and approve the prompt, or use **File > Scripts > Browse…** and pick
  `%LOCALAPPDATA%\Programs\Kalina Print Studio\SendToPrintStudio.jsx`.

**Without Photoshop:** drag a TIFF, JPEG, PNG or PSD onto the window, or press Ctrl+O. A PSD has to be RGB or
Grayscale at 8 or 16 bits, saved with *Maximize Compatibility* on (Photoshop's default), because the app prints the
flattened image stored inside the file.

## Ink levels and print stats

The **Printer** tab shows:

- the printer status and queue
- a level for each cartridge, how much of it has gone and on how many prints, and roughly how many 13×19 sheets are left
- print counts by paper, sheet size and black ink, plus your recent prints

Like the Mac app, it reads ink levels **straight from the printer over the network** (IPP), not from Epson's software.
It checks every minute while the tab is open and a minute after each print, and never while a job is printing.

- **Network printers (Wi-Fi or Ethernet), such as the SC-P900:** work automatically. If the app can't find the
  printer, type its IP address (on the printer: Settings > Network Settings) into **Printer address** and press
  **Check ink**.
- **USB-only printers:** show no levels. The Epson driver keeps the USB status channel for
  Epson Status Monitor, and other apps have no supported way to read it.

### Adding your printer

Any network printer that speaks IPP (nearly every recent Epson, Canon and HP photo printer) shows its own inks,
with names and colors reported by the printer. There's nothing to add. The model list in
[`KalinaPrintStudio/Ink.cs`](KalinaPrintStudio/Ink.cs) (`PrinterModels.All`) only adds two things: a title for the
Printer tab, and whether the printer swaps Matte and Photo Black.

```csharp
new PrinterModel { Match = "P900", Title = "EPSON SC-P900", SwapsBlacks = true },
```

`Match` is any piece of the Windows printer name. Run the installer again afterwards.

**With Claude Code:** open this repository in Claude Code and ask something like *"Add my Canon PRO-1000 to
Kalina Print Studio's printer list and check that ink levels read."*

---

## Same as the Mac app

- Paper (by ICC profile), sheet size (4 × 6, 8.5 × 11, 13 × 19, 17 × 22), orientation
- Fit / Full bleed / Custom (drag the corners to resize) / Half sheet, borders, crop marks, inches or cm
- Rendering intent, black point compensation, gamut warning with intent advice, Auto-fit
- Soft proof with paper white, and the magenta "can't print" overlay
- Brightness, contrast and saturation, with the same curves
- Preview PDF: exactly what would print, without using ink or paper
- The log, the Control Room and Safelight themes, the same colors and monospaced type

## Different on Windows

- **Media type comes from the Windows driver**: picked automatically per paper, or saved per paper, described in [step 3](#3-printer-driver-and-media-type).
- **Screen color** is converted to the monitor profile set in Windows Color Management, as macOS ColorSync does.
- **Opens PSD files** directly.
- **Not ported yet:** multi-page PDF printing, the print history folder with reprint, and typing in ink levels by hand.

## Where things are

| What | Where |
|---|---|
| App | `%LOCALAPPDATA%\Programs\Kalina Print Studio` |
| Paper profiles | `%APPDATA%\KalinaPrintStudio\Profiles` |
| Settings, saved driver setups, print history | `%APPDATA%\KalinaPrintStudio\settings.json` |
| Ink level history | `%APPDATA%\KalinaPrintStudio\ink.json` |
| Photos sent from Photoshop (cleared after a day) | `%APPDATA%\P900Print\Inbox` |

## Source

- `windows/KalinaPrintStudio`: the app (C#, WPF, .NET 8)
- `windows/native`: `p900win.c` (sRGB, display profile and profile name helpers) and the build script for `p900color.dll`
- `windows/Photoshop/SendToPrintStudio.jsx`: the Photoshop script
- `windows/install.ps1`: build and install
- `Sources/CLcms2`: Little CMS (MIT) and the original `p900shim.c`, shared with the Mac app
