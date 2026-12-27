# Building SmartTV Live

This repository has everything from the Thunderstore package except the `mod/Runtime` folder. `ffmpeg.exe` alone is 192 MB, and GitHub doesn't take files over 100 MB.

1. Download SmartTV_Live from [Thunderstore](https://thunderstore.io/c/voices-of-the-void/p/forder/SmartTV_Live/) and copy its `mod/Runtime` folder to the same place here. It has yt-dlp, FFmpeg and Deno in it. `THIRD_PARTY_NOTICES.md` lists where they come from and their SHA-256 hashes.
2. Run `mod/source/build.cmd`. It builds `mod/Runtime/yt-dlp.exe` with the C# compiler that is part of Windows, so you don't need Visual Studio.
3. To make a package, put `manifest.json`, `icon.png`, the `.md` files and the `mod` folder into a zip.
