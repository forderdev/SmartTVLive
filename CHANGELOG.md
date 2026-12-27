# Changelog

## 0.4.0

I rewrote the mod.

- Live streams work even if you don't have ffmpeg on your PC. yt-dlp couldn't find the ffmpeg that comes with the mod before, so streams only worked for people who had installed their own.
- The mod uses FusionFix 1.0.0 and doesn't start Fusion anymore.
- Past Twitch streams don't jump back to the beginning on their own anymore.
- SmartTV waits longer for streams that are slow to start, and its log shows what is happening.
- The download stops when nobody is watching, and all programs close with the game.
- Long streams don't fill up your disk anymore. Streams also don't leave files in your temp folder or the game folder.
- Your IP address isn't written to the log files anymore.
- yt-dlp is updated to 2026.12.12. If SmartTV has downloaded a newer one, the mod keeps it.
- A small Lua script copies the files now. The old installer program is gone.

## 0.3.0

- Fixed `yt-dlp EXE Path Invalid` and videos that stayed pending forever. yt-dlp, ffmpeg and deno are copied into the real game folder now.
- Started Fusion with the right folders.

## 0.1.0

First release.
