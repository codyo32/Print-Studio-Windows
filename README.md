# Kalina Print Studio for Windows

> **Beta: not ready for everyday use yet.** It builds, installs and sends jobs to the Windows print queue with the
> right driver settings, but it hasn't printed on a real printer yet.

A focused Windows print dialog for Epson photo printers, based on the Mac app
[Kalina Print Studio](https://github.com/kalinaworld/Print-Studio) by **kalinaworld** and made with the author's
permission. The ideas, the controls, the color math and the look are all theirs.

It replaces Photoshop's print dialog with only the controls you use: paper (ICC profile and printer media type
paired), sheet size, orientation, fit in margins / full bleed / custom size, rendering intent, black point
compensation, gamut check, soft proof and copies. The app does the color conversion itself (Little CMS), the same
way Photoshop Manages Colors does, and turns the driver's color management off.

It's built for the Epson SC-P900 first and works with any printer that has a Windows driver. Profiles for Moab,
Red River, Hahnemühle and Canson papers are preloaded.

## Get started

Setup, install and printing from Photoshop: **[windows/README.md](windows/README.md)**.

In short: install your printer's driver first, then add your paper profiles, then pick a paper and print.

## The original Mac app

The Mac app's source is still here, unchanged. Its instructions are in [README-mac.md](README-mac.md), and the
original project is at [kalinaworld/Print-Studio](https://github.com/kalinaworld/Print-Studio).
