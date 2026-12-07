/*
 * Windows-only helpers for Kalina Print Studio for Windows.
 * The print, gamut and soft proof math lives unchanged in ../../Sources/CLcms2/p900shim.c.
 * These add what macOS ColorSync did for free: a built-in sRGB profile and display color management.
 */
#include "lcms2.h"
#include <stdio.h>
#include <string.h>
#include <stdint.h>
#include <wchar.h>

static void set_err(char *err, size_t errLen, const char *msg)
{
    if (err && errLen > 0) snprintf(err, errLen, "%s", msg);
}

/* Writes the built-in sRGB profile into buf. Returns its length, or the needed length when buf is too small / NULL. */
uint32_t p900win_srgb_icc(void *buf, uint32_t bufLen)
{
    cmsHPROFILE h = cmsCreate_sRGBProfile();
    cmsUInt32Number need = 0;
    if (!h) return 0;
    cmsSaveProfileToMem(h, NULL, &need);
    if (buf && bufLen >= need) cmsSaveProfileToMem(h, buf, &need);
    cmsCloseProfile(h);
    return (uint32_t)need;
}

/* Reads the profile header: returns 1 for an RGB output (printer) profile. */
int p900win_is_printer_rgb(const char *path)
{
    cmsHPROFILE h = cmsOpenProfileFromFile(path, "r");
    int ok;
    if (!h) return 0;
    ok = cmsGetDeviceClass(h) == cmsSigOutputClass && cmsGetColorSpace(h) == cmsSigRgbData;
    cmsCloseProfile(h);
    return ok;
}

/* The profile's own description, in UTF-16. Returns characters written (0 if none). */
uint32_t p900win_profile_name(const char *path, wchar_t *out, uint32_t outLen)
{
    cmsHPROFILE h = cmsOpenProfileFromFile(path, "r");
    cmsUInt32Number n;
    if (!h || !out || outLen == 0) { if (h) cmsCloseProfile(h); return 0; }
    n = cmsGetProfileInfo(h, cmsInfoDescription, "en", "US", out, outLen * sizeof(wchar_t));
    cmsCloseProfile(h);
    return n ? (uint32_t)wcslen(out) : 0;
}

/*
 * Converts an image to the monitor for on-screen display.
 * src: RGBA 16-bit (srcBits 16) or RGBA 8-bit (srcBits 8) in the source profile (srcIcc, or sRGB when NULL).
 * dst: BGRA 8-bit, alpha forced to 255, ready for a WPF Bgra32 bitmap.
 * displayPath: the monitor's ICC profile, or NULL/empty to output sRGB (Windows treats unmanaged pixels as sRGB).
 */
int p900win_to_display(const void *srcIcc, uint32_t srcIccLen,
                       const char *displayPath,
                       const void *src, int srcBits, size_t srcStride,
                       uint8_t *dst, size_t dstStride,
                       uint32_t width, uint32_t height,
                       char *err, size_t errLen)
{
    cmsHPROFILE hIn = NULL, hOut = NULL;
    cmsHTRANSFORM xf = NULL;
    int rc = -1;
    uint32_t y, x;

    hIn = (srcIcc && srcIccLen) ? cmsOpenProfileFromMem(srcIcc, srcIccLen) : cmsCreate_sRGBProfile();
    if (!hIn) { set_err(err, errLen, "Could not read the image's color profile."); goto done; }
    if (displayPath && displayPath[0]) hOut = cmsOpenProfileFromFile(displayPath, "r");
    if (!hOut) hOut = cmsCreate_sRGBProfile();
    if (!hOut) { set_err(err, errLen, "Could not open the display profile."); goto done; }

    xf = cmsCreateTransform(hIn, srcBits == 16 ? TYPE_RGBA_16 : TYPE_RGBA_8,
                            hOut, TYPE_BGRA_8, INTENT_RELATIVE_COLORIMETRIC,
                            cmsFLAGS_BLACKPOINTCOMPENSATION | cmsFLAGS_COPY_ALPHA);
    if (!xf) { set_err(err, errLen, "Could not build the display transform."); goto done; }

    cmsDoTransformLineStride(xf, src, dst, width, height,
                             (cmsUInt32Number)srcStride, (cmsUInt32Number)dstStride, 0, 0);
    for (y = 0; y < height; y++) {
        uint8_t *row = dst + y * dstStride;
        for (x = 0; x < width; x++) row[x * 4 + 3] = 255;
    }
    rc = 0;
done:
    if (xf) cmsDeleteTransform(xf);
    if (hIn) cmsCloseProfile(hIn);
    if (hOut) cmsCloseProfile(hOut);
    return rc;
}
