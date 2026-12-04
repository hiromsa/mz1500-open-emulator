# Third-Party Notices and Credits

This project (`mz1500-open-emulator`) is licensed under the **GNU General Public License Version 2 or later (GPL-2.0-or-later)**. See [LICENSE](LICENSE) for the full license text.

```text
Copyright (c) 2026 ほたて
```

## Referenced / Ported Implementations

### Common Source Code Project (CSP)
- Author: Toshiya Takeda
- URL: <http://takeda-toshiya.my.coocan.jp/common/index.html>
- License: GNU General Public License Version 2 or later
- Portions of `Mz1500.Core` (including i8253, i8255, Z80 PIO, Z80 SIO, SN76489AN, MB8876 FDC, D88 / QDF / CMT handling, and MZ-1500 hardware timings) reference or port logic from CSP.

### ymfm
- Author: Aaron Giles
- URL: <https://github.com/aaronsgiles/ymfm>
- License: BSD 3-Clause License
- Files under `src/Mz1500.Core/Sound/Fm/` port the YM2151 (OPM) synthesis engine from `ymfm`:

```text
BSD 3-Clause License

Copyright (c) 2021, Aaron Giles
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Dependencies (NuGet Packages)
- **Z80dotNet** (MIT License)
- **NAudio** (MIT License)
- **Avalonia** / **Avalonia.Skia** (MIT License)
- **Semi.Avalonia** (MIT License)
- **SkiaSharp** (MIT License)
- **xUnit** (Apache License 2.0 / MIT License)
