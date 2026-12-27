using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SmartTVLive
{
    /// <summary>
    /// Runs in the background for one stream: yt-dlp downloads it, ffmpeg turns it
    /// into the one kind of MP4 the Windows media player accepts, and StreamServer
    /// hands it out. Nothing is downloaded or encoded while nobody is watching.
    /// </summary>
    internal sealed class Relay
    {
        private const int LiveIdleSeconds = 20;     // no viewer for this long: pause
        private const int VideoIdleSeconds = 1800;  // a video would start over, so be patient
        private const int LonelyMinutes = 10;       // no viewer and no game: exit
        private const int GiveUpAfterFailures = 4;
        private const string WorkPrefix = "work-";

        private readonly string _page, _format;
        private readonly bool _live;
        private readonly int _gameId;
        private readonly StreamServer _server;
        private readonly string _work; // yt-dlp unpacks itself and its downloads here
        private readonly object _cleaning = new object();
        private volatile Job _job;

        internal Relay(int port, string page, string format, bool live, int gameId, string log)
        {
            _page = page;
            _format = format;
            _live = live;
            _gameId = gameId;
            Log.Target = log;
            try { File.Delete(log); } catch (IOException) { }
            _server = new StreamServer(port, Path.ChangeExtension(log, ".stream"), live);
            string folder = Path.GetDirectoryName(Path.GetFullPath(log));
            _work = Path.Combine(folder, WorkPrefix + Process.GetCurrentProcess().Id);
            RemoveLeftovers(folder);
        }

        internal int Run()
        {
            _server.Start();
            Log.Write("relay for " + _page + ", format " + _format + (_live ? ", live" : ", video") + ", game process " + _gameId);
            new Thread(ExitWithGame) { IsBackground = true }.Start();

            int failures = 0;
            while (failures < GiveUpAfterFailures)
            {
                var clock = Stopwatch.StartNew();
                string reason = Stream();
                _server.EndGeneration();
                Remove(_work, 4000);
                Log.Write("stopped after " + (int)clock.Elapsed.TotalSeconds + " s: " + reason);
                if (reason == StreamServer.Idle)
                {
                    _server.WaitForViewer();
                    failures = 0;
                }
                else if (reason == StreamServer.Behind)
                {
                    failures = 0;
                }
                else if (!_live && clock.Elapsed.TotalSeconds > 15)
                {
                    return 0; // the video is over
                }
                else
                {
                    failures = clock.Elapsed.TotalSeconds < 15 ? failures + 1 : 0;
                    Thread.Sleep(2000);
                }
            }
            Log.Write("giving up, the stream has probably ended");
            return 1;
        }

        /// <summary>One run of yt-dlp and ffmpeg. Returns why it ended.</summary>
        private string Stream()
        {
            // yt-dlp does the downloading, not ffmpeg: the addresses inside a live
            // playlist expire, and yt-dlp knows how to renew them.
            var download = Tools.Hidden(Program.RealYtDlp,
                "--no-update --no-playlist --no-progress --retries infinite --fragment-retries infinite --socket-timeout 20" +
                " --hls-use-mpegts --ffmpeg-location " + Tools.Quote(Program.FFmpeg) +
                " --downloader-args \"ffmpeg_i:-loglevel warning\" -f " + Tools.Quote(_format) + " -o - -- " + Tools.Quote(_page));
            var convert = Tools.Hidden(Program.FFmpeg,
                "-hide_banner -nostdin -loglevel warning -fflags +genpts+discardcorrupt -thread_queue_size 1024 -i pipe:0" +
                " -map 0:v:0 -map 0:a:0? -vf scale=-2:720,fps=30" +
                " -c:v libx264 -preset ultrafast -tune zerolatency -profile:v main -level:v 3.1 -pix_fmt yuv420p" +
                " -g 30 -keyint_min 30 -sc_threshold 0 -b:v 2500k -maxrate 3000k -bufsize 6000k" +
                " -c:a aac -b:a 128k -ar 48000 -ac 2 -af aresample=async=1:first_pts=0" +
                " -fps_mode cfr -avoid_negative_ts make_zero -max_interleave_delta 0" +
                " -f mp4 -brand mp42 -video_track_timescale 90000 -frag_duration 1000000" +
                " -movflags empty_moov+frag_keyframe+default_base_moof+omit_tfhd_offset+separate_moof -flush_packets 1 pipe:1");
            convert.RedirectStandardInput = true;

            // Left alone, yt-dlp puts pieces of the video into the folder the game
            // runs in and 30 MB of itself into %TEMP%, and has no chance to remove
            // either when it is stopped. Two streams would also mix up their pieces.
            Directory.CreateDirectory(_work);
            download.WorkingDirectory = _work;
            download.EnvironmentVariables["TEMP"] = _work;
            download.EnvironmentVariables["TMP"] = _work;

            using (var job = _job = new Job())
            using (var downloader = job.Start(download))
            using (var converter = job.Start(convert))
            {
                LogErrors(downloader, "yt-dlp: ");
                LogErrors(converter, "ffmpeg: ");
                new Thread(delegate()
                {
                    try
                    {
                        downloader.StandardOutput.BaseStream.CopyTo(converter.StandardInput.BaseStream, 64 * 1024);
                        converter.StandardInput.Close();
                    }
                    catch (IOException) { } // one of the two has ended, the other notices
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }) { IsBackground = true }.Start();

                // Reading from ffmpeg can block for as long as the source is quiet,
                // so a second thread decides when to stop.
                string reason = null;
                bool done = false;
                new Thread(delegate()
                {
                    while (!done && reason == null)
                    {
                        reason = _server.ReasonToStop(_live ? LiveIdleSeconds : VideoIdleSeconds);
                        if (reason == null) Thread.Sleep(250);
                    }
                    if (reason != null) End(converter);
                }) { IsBackground = true }.Start();

                PassOnBoxes(converter.StandardOutput.BaseStream);
                done = true;
                return reason ?? "the source ended";
            }
        }

        /// <summary>Folders of relays that were ended before they could clean up.</summary>
        private void RemoveLeftovers(string folder)
        {
            foreach (string old in Directory.GetDirectories(folder, WorkPrefix + "*"))
            {
                int id;
                if (!int.TryParse(Path.GetFileName(old).Substring(WorkPrefix.Length), out id)) continue;
                try
                {
                    if (id != Process.GetCurrentProcess().Id) using (Process.GetProcessById(id)) continue; // still in use
                }
                catch (ArgumentException) { } // no such process any more
                Remove(old, 0);
            }
        }

        /// <summary>Programs that were just ended hold on to their files for a moment, hence the patience.</summary>
        private void Remove(string folder, int patience)
        {
            lock (_cleaning)
            {
                for (var clock = Stopwatch.StartNew(); Directory.Exists(folder); Thread.Sleep(100))
                {
                    string problem;
                    try { Directory.Delete(folder, true); continue; }
                    catch (IOException ex) { problem = ex.Message; }
                    catch (UnauthorizedAccessException ex) { problem = ex.Message; }
                    if (clock.ElapsedMilliseconds < patience) continue;
                    Log.Write("could not remove " + folder + ": " + problem);
                    return;
                }
            }
        }

        private static void LogErrors(Process process, string prefix)
        {
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data) || e.Data.StartsWith("frame=") || e.Data.Contains("] Opening '")) return;
                Log.Write(prefix + e.Data);
            };
            process.BeginErrorReadLine();
        }

        private static void End(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { } // it is ending right now
        }

        /// <summary>
        /// An MP4 is a row of boxes: 4 bytes length, 4 bytes type, content. All up
        /// to the first "moof" describe the stream, the rest is picture and sound.
        /// </summary>
        private void PassOnBoxes(Stream source)
        {
            var intro = new MemoryStream();
            var head = new byte[8];
            while (Fill(source, head, 0))
            {
                long size = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
                if (size < 8 || size > 256 * 1024 * 1024) return;
                var box = new byte[size];
                Buffer.BlockCopy(head, 0, box, 0, 8);
                if (!Fill(source, box, 8)) return;

                if (intro != null && Encoding.ASCII.GetString(box, 4, 4) != "moof")
                {
                    intro.Write(box, 0, box.Length);
                    continue;
                }
                if (intro != null) _server.BeginGeneration(intro.ToArray());
                intro = null;
                _server.Append(box);
            }
        }

        private static bool Fill(Stream source, byte[] buffer, int from)
        {
            while (from < buffer.Length)
            {
                int read = source.Read(buffer, from, buffer.Length - from);
                if (read <= 0) return false;
                from += read;
            }
            return true;
        }

        private void ExitWithGame()
        {
            try
            {
                if (_gameId != 0)
                {
                    Process.GetProcessById(_gameId).WaitForExit();
                    Log.Write("the game has closed");
                    Leave();
                }
            }
            catch (ArgumentException) { Leave(); }
            // Tried out by hand, without a game to wait for.
            while (_server.SecondsWithoutViewer < LonelyMinutes * 60) Thread.Sleep(5000);
            Leave();
        }

        private void Leave()
        {
            var job = _job;
            if (job != null) job.Dispose();
            Remove(_work, 4000);
            Environment.Exit(0);
        }
    }
}
