# Third-party notices

This is an unofficial add-on for SmartTV by Moddy / modestimpala. SmartTV itself
is installed as a dependency. None of its files are in this package.

## Programs in this package

### yt-dlp 2026.12.12

- File: `mod/Runtime/yt-dlp-real.exe`, the unchanged release from
  https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12
- License: Unlicense (`mod/licenses/yt-dlp-UNLICENSE.txt`). The Windows release
  also contains parts under the GNU GPL version 3 (`mod/licenses/GPL-3.0.txt`).
- SHA-256: `4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6`

### Deno 2.9.2

- File: `mod/Runtime/deno.exe`, from https://github.com/denoland/deno
- License: MIT (`mod/licenses/Deno-MIT.txt`)
- SHA-256: `a5270c2bb75a2ec12fef53185730327267d9e9fe6be6a962c5d1d5a050f93c88`

### FFmpeg N-121910-gcac5018eb9-20251127

- File: `mod/Runtime/ffmpeg/ffmpeg.exe`
- Source: https://github.com/FFmpeg/FFmpeg/tree/cac5018eb9, built with
  https://github.com/BtbN/FFmpeg-Builds
- License: GNU GPL version 3 (`mod/licenses/GPL-3.0.txt`)
- SHA-256: `44906eadd0670ae965bf59d602b072979402b5c62df29c3f555eff9629a6f517`

## SmartTV Live's own program

- File: `mod/Runtime/yt-dlp.exe`
- Source: `mod/source`. `build.cmd` there builds it with the C# compiler that is
  part of Windows.
- SHA-256 of the file in this package: `bbb717c83fc06143f303fc7256fefd8fc3675e83344a3ef1a3bc53de61173308`
