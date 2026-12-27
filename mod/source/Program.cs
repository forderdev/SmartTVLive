// SmartTV Live - lets SmartTV play YouTube and Twitch live streams.
//
// SmartTV runs yt-dlp.exe and plays the address it prints. That works for
// normal videos, but a live stream is only offered as HLS, which the Windows
// media player inside Unreal cannot open. Some videos, like past Twitch
// streams, only exist as HLS as well. This program is installed under the
// name yt-dlp.exe, next to the real one (yt-dlp-real.exe):
//
//   * every call goes to the real yt-dlp and its answer is passed on,
//   * when the answer only holds HLS, a relay is started that offers the
//     stream as an ordinary MP4 on this computer, and the address in the
//     answer is replaced with http://127.0.0.1:<port>/live.mp4.
//
// If anything goes wrong the real answer is passed on unchanged.
//
// Build: build.cmd (uses the C# compiler that comes with Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SmartTVLive
{
    internal static class Program
    {
        internal const string RelaySwitch = "--smarttv-live-relay";
        internal static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly string RealYtDlp = Path.Combine(Folder, "yt-dlp-real.exe");
        internal static readonly string FFmpeg = Path.Combine(Folder, "ffmpeg\\ffmpeg.exe");
        private static readonly string RelayFolder = Path.Combine(Folder, "relay");

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 7 && args[0] == RelaySwitch)
                {
                    // port, page address, format, live or video, game process id, log file
                    return new Relay(int.Parse(args[1]), args[2], args[3], args[4] == "live", int.Parse(args[5]), args[6]).Run();
                }
                return Forward();
            }
            catch (Exception ex)
            {
                Log.Write("fatal: " + ex);
                Console.Error.WriteLine("[SmartTV Live] " + ex.Message);
                return 1;
            }
        }

        private static int Forward()
        {
            if (!File.Exists(RealYtDlp))
            {
                Console.Error.WriteLine("[SmartTV Live] yt-dlp-real.exe is missing. Delete the yt-dlp folder and start the game again.");
                return 1;
            }

            var start = Tools.Hidden(RealYtDlp, OwnArguments());
            start.StandardOutputEncoding = Encoding.UTF8;
            start.StandardErrorEncoding = Encoding.UTF8;
            var errors = new StringBuilder();
            string answer;
            int exitCode;
            using (var process = Process.Start(start))
            {
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (errors) errors.AppendLine(e.Data);
                };
                process.BeginErrorReadLine();
                answer = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                exitCode = process.ExitCode;
            }

            if (exitCode == 0 && answer.TrimStart().StartsWith("{") && answer.Contains("m3u8"))
            {
                try
                {
                    answer = PointToRelay(answer);
                }
                catch (Exception ex)
                {
                    Log.Write("passing the original answer on: " + ex);
                }
            }

            Pause();
            byte[] bytes = Encoding.UTF8.GetBytes(answer);
            using (var output = Console.OpenStandardOutput()) output.Write(bytes, 0, bytes.Length);
            Pause();
            Console.Error.Write(errors.ToString());
            Pause();
            return exitCode;
        }

        /// <summary>
        /// SmartTV looks at our output four times a second. It takes whatever is
        /// there as one message, and only while we are still running. An answer
        /// has to be a message of its own, and the last one needs time to be read.
        /// </summary>
        private static void Pause()
        {
            if (_talking) Thread.Sleep(600);
            _talking = Console.IsOutputRedirected;
        }

        private static bool _talking;

        /// <summary>Shows up in SmartTV's log. SmartTV gives up after 20 seconds of silence.</summary>
        private static void Say(string text)
        {
            Console.Error.WriteLine("[SmartTV Live] " + text);
            _talking = true;
        }

        /// <summary>The command line as SmartTV wrote it, without our own name in front.</summary>
        private static string OwnArguments()
        {
            string line = Environment.CommandLine;
            int end = line.StartsWith("\"") ? line.IndexOf('"', 1) : line.IndexOf(' ');
            return end < 0 ? "" : line.Substring(end + 1).TrimStart();
        }

        private static string PointToRelay(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var video = serializer.DeserializeObject(json) as Dictionary<string, object>;
            object list;
            if (video == null || !video.TryGetValue("formats", out list) || !(list is object[])) return json;

            var playlists = new List<Dictionary<string, object>>();
            foreach (object item in (object[])list)
            {
                var format = item as Dictionary<string, object>;
                if (format == null) continue;
                string picture = Text(format, "vcodec"), sound = Text(format, "acodec"), protocol = Text(format, "protocol");
                if (picture == "" || picture == "none" || sound == "" || sound == "none") continue;
                // One file with picture and sound: a normal video, nothing to do.
                if (protocol == "https" || protocol == "http") return json;
                if (protocol.StartsWith("m3u8") && picture.StartsWith("avc1") && sound.StartsWith("mp4a")) playlists.Add(format);
            }
            if (playlists.Count == 0) return json;

            Dictionary<string, object> best = playlists[0];
            foreach (var format in playlists) if (Score(format) > Score(best)) best = format;

            object isLive;
            bool live = video.TryGetValue("is_live", out isLive) && true.Equals(isLive);
            int port = StartRelay(SafeName(Text(video, "id")), Text(video, "webpage_url"), Text(best, "format_id"), live);
            if (port == 0) return json;

            // SmartTV may pick any of these, and some versions read the outer fields.
            playlists.Add(video);
            foreach (var target in playlists)
            {
                target["url"] = "http://127.0.0.1:" + port + "/live.mp4";
                target["protocol"] = "http";
                target["ext"] = "mp4";
            }
            return serializer.Serialize(video) + "\n";
        }

        /// <summary>The relay produces 720p30, so the best source is the largest one up to that.</summary>
        private static double Score(Dictionary<string, object> format)
        {
            double height = Number(format, "height"), fps = Number(format, "fps");
            bool fits = height <= 720;
            return (fits ? 1e9 : 0) + (fits ? height : -height) * 1e5 - fps * 1e3 + Number(format, "tbr");
        }

        private static int StartRelay(string id, string page, string format, bool live)
        {
            if (page == "" || !File.Exists(FFmpeg)) throw new InvalidOperationException("no page address or no ffmpeg");
            Directory.CreateDirectory(RelayFolder);
            string state = Path.Combine(RelayFolder, id + ".txt");
            string log = Path.Combine(RelayFolder, id + ".log");

            // SmartTV can ask twice in a row for one click, and both get the same
            // relay. Adding the stream again later starts over at the live edge.
            int port = ReuseOrStop(state);
            if (port != 0) return port;

            Say("Starting the stream...");
            port = FreePort();
            string self = Process.GetCurrentProcess().MainModule.FileName;
            string arguments = string.Join(" ", new[]
            {
                RelaySwitch, port.ToString(), Tools.Quote(page), Tools.Quote(format), live ? "live" : "video", Tools.GameProcessId().ToString(), Tools.Quote(log)
            });
            // Started through the shell so it does not inherit our output pipe:
            // SmartTV waits for that pipe to close before it reads the answer.
            var relay = Process.Start(new ProcessStartInfo(self, arguments)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            File.WriteAllText(state, port + " " + relay.Id + " " + relay.StartTime.Ticks);
            if (WaitUntilReady(port, relay, 25))
            {
                Log.Write(id + ": relay on port " + port + ", format " + format);
                return port;
            }
            Log.Write(id + ": the relay did not get a picture, see " + log);
            Say("The stream did not start. Details: " + log);
            Stop(relay);
            return 0;
        }

        private static int ReuseOrStop(string state)
        {
            try
            {
                string[] parts = File.ReadAllText(state).Split(' ');
                var relay = Process.GetProcessById(int.Parse(parts[1]));
                if (relay.StartTime.Ticks != long.Parse(parts[2])) return 0; // the id belongs to something else by now
                int port = int.Parse(parts[0]);
                if ((DateTime.Now - relay.StartTime).TotalSeconds < 5 && WaitUntilReady(port, relay, 20)) return port;
                Stop(relay);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is ArgumentException)) Log.Write("old relay: " + ex.Message);
            }
            return 0;
        }

        /// <summary>Ends a relay. Its yt-dlp and ffmpeg end with it, see Job.</summary>
        private static void Stop(Process relay)
        {
            try
            {
                relay.Kill();
                relay.WaitForExit(3000);
            }
            catch (InvalidOperationException) { } // already gone
        }

        private static bool WaitUntilReady(int port, Process relay, int seconds)
        {
            var lastWord = Stopwatch.StartNew();
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds && !relay.HasExited; Thread.Sleep(200))
            {
                if (lastWord.Elapsed.TotalSeconds > 5)
                {
                    Say("Waiting for the first picture...");
                    lastWord.Restart();
                }
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/ready");
                    request.Timeout = 1000;
                    request.KeepAlive = false;
                    request.Proxy = null;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode == HttpStatusCode.OK) return true;
                    }
                }
                catch (WebException) { } // 503 until there is a picture
            }
            return false;
        }

        private static int FreePort()
        {
            var used = new HashSet<int>();
            foreach (var end in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()) used.Add(end.Port);
            for (int port = 8217; port <= 8290; port++) if (!used.Contains(port)) return port;
            throw new InvalidOperationException("no free port between 8217 and 8290");
        }

        private static string Text(Dictionary<string, object> from, string key)
        {
            object value;
            return from.TryGetValue(key, out value) && value != null ? value.ToString() : "";
        }

        private static double Number(Dictionary<string, object> from, string key)
        {
            object value;
            return from.TryGetValue(key, out value) && value != null ? Convert.ToDouble(value) : 0;
        }

        private static string SafeName(string id)
        {
            var name = new StringBuilder();
            foreach (char c in id) name.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return name.Length == 0 ? "stream" : name.ToString();
        }
    }
}
