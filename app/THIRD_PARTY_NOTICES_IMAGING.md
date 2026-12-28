# Third-party components of Dsp.Imaging

Dsp.Imaging uses one NuGet package (S5.1a, decisions A1 A and A3 A, 2026-11-26). Its version is pinned by
`packages.lock.json` and restored from the local NuGet cache.

| Package | Version | Licence | Used for |
|---|---|---|---|
| BitMiracle.LibTiff.NET | 2.4.660 | BSD-3-Clause ("New BSD") | TIFF decoding (`image-load`) |

- Copyright (c) 2008-2019, Bit Miracle. Portions: LibTIFF (c) 1988-1997 Sam Leffler, (c) 1991-1997 Silicon Graphics, Inc.;
  Independent JPEG Group (C) 1991-1998 Thomas G. Lane; ComponentAce (C) 2006 (its own BSD-style terms).
- Full licence text: https://bitmiracle.github.io/libtiff.net/help/articles/license.html (the package itself has no
  licence file; its `.nuspec` points to this page).
- Conditions: keep the copyright notice and disclaimer in source and in the documentation shipped with binaries; do not
  use the Bit Miracle or ComponentAce names to promote Leaf without written permission.
- TODO before the first release that ships this package: copy the full licence text into this file.
