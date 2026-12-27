# SmartTV Live

SmartTV Live lets you watch live streams on [SmartTV](https://thunderstore.io/c/voices-of-the-void/p/Moddy/SmartTV/) by Moddy / modestimpala. It is an unofficial add-on and Moddy didn't work on it.

It works with YouTube live streams, live Twitch channels and past Twitch streams (`twitch.tv/videos/...`). Normal videos still play the way they always did.

## How to use it

1. Look at a SmartTV, open it and choose Media.
2. Paste the link of a stream and add it, for example `https://www.youtube.com/@LofiGirl/live` or `https://www.twitch.tv/somechannel`.
3. SmartTV says `Getting info...` and the stream starts after 5 to 15 seconds.

If you pause a stream, it continues from where you paused it. Add the link again if you want to go back to live.

## Files it adds to your game folder

SmartTV looks for yt-dlp in `VotV/Binaries/Win64/yt-dlp`, so the mod copies four programs into that folder the first time you start the game. This takes a few seconds and needs about 320 MB:

- `yt-dlp.exe` is SmartTV Live itself. The source code is in the `source` folder of the mod.
- `yt-dlp-real.exe` is the normal yt-dlp, which downloads the stream. If SmartTV has already downloaded a yt-dlp, the mod keeps that one. SmartTV updates it when you load a save.
- `ffmpeg.exe` converts the stream. The player in the game can't open live streams (HLS), so they are turned into a normal 720p video at 30 fps while you watch. This uses some CPU.
- `deno.exe` is needed by yt-dlp for YouTube.

Only your own PC can open the converted stream. The download stops about 20 seconds after you stop watching a live stream, and all of these programs close together with the game.

Your mod manager can't remove this folder when you uninstall the mod, so you have to delete `VotV/Binaries/Win64/yt-dlp` yourself. SmartTV downloads its own yt-dlp again afterwards.

## If it doesn't work

If videos play but a stream doesn't, look in `VotV/Binaries/Win64/yt-dlp/relay`. There is a `.log` file for each stream. Streams that are private, for members only, age restricted or blocked in your country don't work.

If nothing plays, open the log viewer in SmartTV. If there are yt-dlp errors in it, delete the `yt-dlp` folder and start the game again. The mod will set it up again.

If the TV shows up as `error` or isn't in the shop, look in `FusionFix-report.txt` in the FusionFix folder of your profile.

I haven't tested the mod on Linux.

## Requirements

Your mod manager installs these for you:

- [SmartTV](https://thunderstore.io/c/voices-of-the-void/p/Moddy/SmartTV/)
- [FusionFix](https://thunderstore.io/c/voices-of-the-void/p/forder/FusionFix/) 1.0.0 or newer
- [unreal_shimloader](https://thunderstore.io/c/voices-of-the-void/p/Thunderstore/unreal_shimloader/)

## Credits

SmartTV is made by Moddy / modestimpala. This package also has yt-dlp, FFmpeg and Deno in it, and their licenses are in `THIRD_PARTY_NOTICES.md` and the `licenses` folder.
