using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SmartTVLive
{
    /// <summary>
    /// Offers a stream that never ends as if it were an ordinary, very large MP4.
    ///
    /// The Windows media player does not read such a file from start to end. It
    /// opens several connections, asks for byte ranges, and looks at the last few
    /// KB of the "file" before it shows anything. So the stream is written to a
    /// file that every connection can read any part of, its length is claimed to
    /// be 8 GB, and the end is made up on request.
    /// </summary>
    internal sealed class StreamServer
    {
        internal const string Idle = "nobody is watching";
        internal const string Behind = "the viewer fell behind, starting again at the live edge";

        private const long ClaimedLength = 8L * 1024 * 1024 * 1024;
        private const long MadeUpEnd = 64 * 1024;
        private const long KeepAtStart = 4L * 1024 * 1024;
        private const long KeepBehind = 256L * 1024 * 1024;
        private const long FreeStep = 64L * 1024 * 1024;
        private const long MaxBehind = 4L * 1024 * 1024;
        private const long MaxAhead = 64L * 1024 * 1024;

        private readonly object _lock = new object();
        private readonly int _port;
        private readonly string _path;
        private readonly bool _live;
        private readonly HashSet<TcpClient> _viewers = new HashSet<TcpClient>();
        private DateTime _lastViewer = DateTime.UtcNow;

        // One generation is one run of ffmpeg. Its bytes cannot be mixed with
        // those of the next, so its viewers are disconnected when it ends.
        private int _generation;
        private FileStream _file;
        private byte[] _intro;
        private long _length, _freed, _watched;
        private bool _sparse, _behind, _onlyFromStart;

        internal StreamServer(int port, string path, bool live)
        {
            _port = port;
            _path = path;
            _live = live;
        }

        internal void Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, _port);
            listener.Start();
            new Thread(delegate()
            {
                while (true)
                {
                    var client = listener.AcceptTcpClient();
                    new Thread(delegate() { Serve(client); }) { IsBackground = true }.Start();
                }
            }) { IsBackground = true }.Start();
        }

        // ---- filled by Relay --------------------------------------------------

        internal void BeginGeneration(byte[] intro)
        {
            lock (_lock)
            {
                _generation++;
                // DeleteOnClose: gone as well when the relay is killed.
                _file = new FileStream(_path + _generation, FileMode.Create, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.DeleteOnClose);
                _sparse = Tools.MakeSparse(_file);
                _intro = intro;
                _length = 0;
                _watched = 0;
                _freed = KeepAtStart;
                _behind = false;
                _lastViewer = DateTime.UtcNow;
            }
            Append(intro);
        }

        internal void Append(byte[] data)
        {
            lock (_lock)
            {
                if (_file == null) return;
                _file.Write(data, 0, data.Length);
                _file.Flush();
                _length += data.Length;
                Monitor.PulseAll(_lock);
                // An hour is more than 1 GB, so give back what has been watched.
                if (_sparse && _watched - KeepBehind - _freed > FreeStep)
                {
                    Tools.Free(_file, _freed, _watched - KeepBehind);
                    _freed = _watched - KeepBehind;
                }
                // A live stream arrives as it happens. A video would be here all
                // at once, so keep it a few minutes ahead of the viewer.
                var file = _file;
                while (!_live && _file == file && _length - _watched > MaxAhead) Monitor.Wait(_lock, 1000);
            }
        }

        internal void EndGeneration()
        {
            lock (_lock)
            {
                if (_file != null)
                {
                    _file.Dispose();
                    // The player tries to go on where it was, but the next
                    // generation starts at zero.
                    _onlyFromStart = true;
                }
                _file = null;
                _intro = null;
                _length = 0;
                foreach (var viewer in _viewers) viewer.Close();
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>Why the current run should end, or null to go on.</summary>
        internal string ReasonToStop(int idleSeconds)
        {
            lock (_lock)
            {
                if (_file == null) return null;
                if (_behind) return Behind;
                return SecondsWithoutViewer > idleSeconds ? Idle : null;
            }
        }

        internal double SecondsWithoutViewer
        {
            get { lock (_lock) return _viewers.Count > 0 ? 0 : (DateTime.UtcNow - _lastViewer).TotalSeconds; }
        }

        internal void WaitForViewer()
        {
            lock (_lock) while (_viewers.Count == 0) Monitor.Wait(_lock);
        }

        // ---- one connection ---------------------------------------------------

        private void Serve(TcpClient client)
        {
            string request = "";
            long sent = 0;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.SendTimeout = 4000; // a paused player stops reading
                    client.ReceiveTimeout = 10000;
                    var stream = client.GetStream();
                    string text = ReadRequest(stream);
                    string[] first = text.Split(new[] { ' ' }, 3);
                    if (first.Length < 3) return;
                    if (first[1] == "/ready")
                    {
                        bool ready;
                        lock (_lock) ready = _intro != null;
                        Reply(stream, ready ? "200 OK" : "503 Service Unavailable", "Content-Length: 0\r\n");
                        return;
                    }

                    long from, to;
                    bool ranged = ParseRange(Header(text, "Range"), out from, out to);
                    request = first[0] + " " + from + "-" + (to == ClaimedLength - 1 ? "" : to.ToString());
                    if (!AddViewer(client, from))
                    {
                        Reply(stream, "416 Range Not Satisfiable", "Content-Range: bytes */" + ClaimedLength + "\r\nContent-Length: 0\r\n");
                        return;
                    }
                    if (first[0] == "HEAD") ReplyMedia(stream, ranged, from, to);
                    else if (from >= ClaimedLength - MadeUpEnd) SendEnd(stream, from, to);
                    else SendStream(stream, ranged, from, to, ref sent);
                }
            }
            catch (IOException) { }              // the player hung up or is paused
            catch (SocketException) { }
            catch (ObjectDisposedException) { }  // the generation ended
            catch (InvalidOperationException) { }
            finally
            {
                lock (_lock)
                {
                    if (_viewers.Remove(client)) _lastViewer = DateTime.UtcNow;
                }
                if (request != "") Log.Write(request + ", sent " + sent / 1024 + " KB");
            }
        }

        private bool AddViewer(TcpClient client, long from)
        {
            lock (_lock)
            {
                bool middle = from > 0 && from < ClaimedLength - MadeUpEnd;
                if (_onlyFromStart && middle) return false;
                if (from == 0) _onlyFromStart = false;
                _viewers.Add(client);
                Monitor.PulseAll(_lock); // wakes a relay that is waiting for a viewer
                return true;
            }
        }

        /// <summary>Waits until the stream reaches past an offset. Call it with the lock held.</summary>
        private bool WaitForLength(long offset)
        {
            var clock = Stopwatch.StartNew();
            while (_length <= offset)
            {
                if (clock.Elapsed.TotalSeconds > 30) return false;
                Monitor.Wait(_lock, 500);
            }
            return true;
        }

        private void SendStream(NetworkStream stream, bool ranged, long from, long to, ref long sent)
        {
            int generation;
            FileStream file;
            lock (_lock)
            {
                if (!WaitForLength(from))
                {
                    Reply(stream, "503 Service Unavailable", "Content-Length: 0\r\n");
                    return;
                }
                generation = _generation;
                file = new FileStream(_path + generation, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            }
            using (file)
            {
                ReplyMedia(stream, ranged, from, to);
                var buffer = new byte[256 * 1024];
                var clock = Stopwatch.StartNew();
                bool wasLive = false;
                while (from <= to)
                {
                    long ready;
                    lock (_lock)
                    {
                        while (generation == _generation && _file != null && _length <= from) Monitor.Wait(_lock, 1000);
                        if (generation != _generation || _file == null) return;
                        ready = _length - from;
                        // Someone who was up to date and is far behind now had the
                        // video paused. Going on from there would never be live again.
                        if (ready < 512 * 1024) wasLive = true;
                        else if (_live && wasLive && ready > MaxBehind && clock.Elapsed.TotalSeconds > 6)
                        {
                            _behind = true;
                            return;
                        }
                    }
                    file.Position = from;
                    int read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, Math.Min(ready, to - from + 1)));
                    if (read <= 0) return;
                    try
                    {
                        stream.Write(buffer, 0, read);
                    }
                    catch (IOException ex)
                    {
                        // Took nothing for four seconds: paused.
                        var cause = ex.InnerException as SocketException;
                        bool paused = cause != null && cause.SocketErrorCode == SocketError.TimedOut;
                        lock (_lock) if (paused && _live && generation == _generation && wasLive && sent > 1024 * 1024) _behind = true;
                        throw;
                    }
                    from += read;
                    sent += read;
                    lock (_lock)
                    {
                        if (generation == _generation && from > _watched) _watched = from;
                        Monitor.PulseAll(_lock);
                    }
                }
            }
        }

        /// <summary>
        /// The end of the claimed 8 GB, which the player checks first: filler, the
        /// description of the stream once more, and an empty index as a last box.
        /// </summary>
        private void SendEnd(NetworkStream stream, long from, long to)
        {
            byte[] intro;
            lock (_lock) intro = WaitForLength(0) ? _intro : null;
            if (intro == null)
            {
                Reply(stream, "503 Service Unavailable", "Content-Length: 0\r\n");
                return;
            }
            var end = new byte[to - from + 1];
            byte[] index =
            {
                0, 0, 0, 24, (byte)'m', (byte)'f', (byte)'r', (byte)'a',
                0, 0, 0, 16, (byte)'m', (byte)'f', (byte)'r', (byte)'o', 0, 0, 0, 0, 0, 0, 0, 24
            };
            byte[] description = FindBox(intro, "moov") ?? new byte[0];
            if (end.Length < 8 + description.Length + index.Length) description = new byte[0];
            int filler = end.Length - description.Length - index.Length;
            if (filler >= 8)
            {
                end[0] = (byte)(filler >> 24);
                end[1] = (byte)(filler >> 16);
                end[2] = (byte)(filler >> 8);
                end[3] = (byte)filler;
                Encoding.ASCII.GetBytes("free", 0, 4, end, 4);
                Buffer.BlockCopy(description, 0, end, filler, description.Length);
                Buffer.BlockCopy(index, 0, end, filler + description.Length, index.Length);
            }
            ReplyMedia(stream, true, from, to);
            stream.Write(end, 0, end.Length);
        }

        private static byte[] FindBox(byte[] data, string type)
        {
            for (int at = 0; at + 8 <= data.Length;)
            {
                int size = data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3];
                if (size < 8 || at + size > data.Length) return null;
                if (Encoding.ASCII.GetString(data, at + 4, 4) == type)
                {
                    var box = new byte[size];
                    Buffer.BlockCopy(data, at, box, 0, size);
                    return box;
                }
                at += size;
            }
            return null;
        }

        // ---- HTTP -------------------------------------------------------------

        private static string ReadRequest(NetworkStream stream)
        {
            var buffer = new byte[16 * 1024];
            int length = 0;
            while (length < buffer.Length)
            {
                int read = stream.Read(buffer, length, buffer.Length - length);
                if (read <= 0) break;
                length += read;
                string text = Encoding.ASCII.GetString(buffer, 0, length);
                if (text.Contains("\r\n\r\n")) return text;
            }
            return "";
        }

        private static string Header(string request, string name)
        {
            foreach (string line in request.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return line.Substring(name.Length + 1).Trim();
            }
            return "";
        }

        /// <summary>"bytes=5-" or "bytes=5-9". Anything else counts as no range, as HTTP allows.</summary>
        private static bool ParseRange(string range, out long from, out long to)
        {
            from = 0;
            to = ClaimedLength - 1;
            if (!range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            string[] ends = range.Substring(6).Split('-');
            long start, end = to;
            if (ends.Length != 2 || !long.TryParse(ends[0], out start) || start < 0 || start > to) return false;
            if (ends[1] != "" && (!long.TryParse(ends[1], out end) || end < start)) return false;
            from = start;
            to = Math.Min(end, to);
            return true;
        }

        private static void ReplyMedia(NetworkStream stream, bool ranged, long from, long to)
        {
            Reply(stream, ranged ? "206 Partial Content" : "200 OK",
                "Content-Type: video/mp4\r\nAccept-Ranges: bytes\r\nContent-Length: " + (to - from + 1) + "\r\n" +
                (ranged ? "Content-Range: bytes " + from + "-" + to + "/" + ClaimedLength + "\r\n" : ""));
        }

        private static void Reply(NetworkStream stream, string status, string headers)
        {
            byte[] bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n" + headers +
                "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
