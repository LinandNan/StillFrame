using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Collections.Generic;

namespace StillFrame
{
    internal sealed class Reading
    {
        public long At;
        public int Pid;
        public bool? Display, Encoding, Cli;
        public int Udp = -1;
        public double Cpu = -1, Ops = -1;
        public bool HostEvent, EncoderContext;
        public bool NewHost;
        public bool Invalid;
        public bool Busy { get { return Cpu >= 4 || Ops >= 480; } }
        public bool Quiet { get { return Cpu >= 0 && Cpu < 3 && Ops >= 0 && Ops < 320; } }
    }

    internal sealed class Status
    {
        public Connection State;
        public string Detail;
        public Reading Sample;
        public readonly DateTime Observed = DateTime.Now;
        public Status(Connection state, string detail, Reading r)
        { State = state; Detail = detail; Sample = r; }
    }

    // Treat the host as a source of evidence, never its bare existence as a session.
    // A fresh host event can start detection but cannot keep it active indefinitely.
    internal sealed class RemoteClassifier
    {
        private bool active;
        private long lastBusy = -100000, lastLog = -100000, lastGpu = -100000;
        private long noEvidenceSince = -1;
        private int sustainedBusy;
        private bool lastDisplay;
        private bool activeWithExtraPorts;
        private string reason = "";
        public bool Active { get { return active; } }

        public void Reset()
        {
            lastBusy = lastLog = lastGpu = -100000;
            noEvidenceSince = -1;
            active = lastDisplay = activeWithExtraPorts = false;
            sustainedBusy = 0;
        }
        private Status On(Reading r, string message)
        {
            active = true;
            noEvidenceSince = -1;
            if (r.Udp >= 2) activeWithExtraPorts = true;
            reason = message;
            return new Status(Connection.Connected, reason, r);
        }
        private Status Off(Reading r, string message)
        {
            if (active) Reset();
            return new Status(Connection.Disconnected, message, r);
        }
        public Status Evaluate(Reading r)
        {
            if (r.Invalid) return new Status(Connection.Unknown, "暂时读不到 UU 状态", r);
            if (r.Pid == 0) { Reset(); return Off(r, "未找到 UU 被控端"); }
            if (r.NewHost) Reset();
            bool lostDisplay = lastDisplay && r.Display == false;
            if (r.Display.HasValue) lastDisplay = r.Display.Value;
            if (r.HostEvent) lastLog = r.At;
            if (r.Encoding == true) lastGpu = r.At;
            if (r.Busy) lastBusy = r.At;
            sustainedBusy = r.Busy ? Math.Min(sustainedBusy + 1, 12) : 0;
            if (r.Display == true) return On(r, "UU 虚拟屏正在使用");
            if (r.Encoding == true) return On(r, "UU 被控端正在编码");
            bool morePorts = r.Udp >= 2;
            bool portsDropped = activeWithExtraPorts && r.Udp >= 0 && !morePorts;
            bool recentActivity = r.At - lastLog <= 3500;
            if (!lostDisplay && !portsDropped)
            {
                // Device status can also describe an outbound session. Use it with
                // evidence on this machine's host, not as a stand-alone presence flag.
                if (r.Cli == true && (recentActivity || morePorts || r.Busy))
                    return On(r, "UU 连接与被控端活动一致");
                if (morePorts && (recentActivity && r.Busy || sustainedBusy >= 2))
                    return On(r, "UU 被控端正在传输");
                if (recentActivity && sustainedBusy >= 2)
                    return On(r, "UU 被控端有持续活动");
                // A static screen need not produce new frames. A retained encoder
                // context and the host's extra sockets can outlive a burst of frames.
                if (active && morePorts && activeWithExtraPorts && lastGpu >= 0 && r.EncoderContext)
                    return On(r, "UU 视频会话仍在连接");
                if (active && (r.Busy || (morePorts && activeWithExtraPorts &&
                    (r.At - lastBusy < 3500 || r.At - lastGpu < 3500))))
                    return On(r, "UU 会话仍在活动");
            }
            if (!active)
            {
                if (!r.Display.HasValue && r.Cpu < 0 && !r.Encoding.HasValue && !r.Cli.HasValue)
                    return new Status(Connection.Unknown, "UU 检测暂不可用", r);
                return Off(r, "UU 被控端待机");
            }
            if (lostDisplay || portsDropped)
                return Off(r, "UU 会话已结束");
            if (r.Cpu < 0 && !r.Encoding.HasValue && !r.Cli.HasValue)
                return new Status(Connection.Unknown, "正在重新检查 UU", r);
            if (noEvidenceSince < 0) noEvidenceSince = r.At;
            // One empty sample can occur on a static desktop or during codec switches.
            long wait = r.Quiet && (r.HostEvent || r.Udp == 1) ? 350 : 1100;
            if (r.At - noEvidenceSince >= wait) return Off(r, "UU 会话已结束");
            return new Status(Connection.Connected, reason, r);
        }
    }

    internal static class UuCommand
    {
        private const string Arguments = "device status --json";
        internal static bool? Parse(string json)
        {
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 65536 };
                var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !Object.Equals(root["success"], true)) return null;
                var data = root["data"] as Dictionary<string, object>;
                if (data == null || !(data["hasActiveConnections"] is bool)) return null;
                return (bool)data["hasActiveConnections"];
            }
            catch (Exception) { return null; }
        }

        // Only call the vendor tool in its standard Program Files installation.
        // It creates its own log on every invocation, so it is not a polling clock.
        public static bool? Query(string directory)
        {
            string cli = Path.Combine(directory, @"bin\uuyc-cli.exe");
            if (!File.Exists(cli)) return null;
            try
            {
                var info = new ProcessStartInfo(cli, Arguments) {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(cli), CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var child = Process.Start(info))
                {
                    var output = child.StandardOutput.ReadToEndAsync();
                    child.BeginErrorReadLine();
                    if (!child.WaitForExit(1800))
                    {
                        try { child.Kill(); } catch (Exception) { }
                        return null;
                    }
                    return child.ExitCode == 0 && output.Wait(200) ? Parse(output.Result) : null;
                }
            }
            catch (Exception) { return null; }
        }
    }

    internal sealed class RemoteProbe : IDisposable
    {
        private readonly RemoteClassifier filter = new RemoteClassifier();
        private HostCounters counters;
        private int pid;
        private long checkPid, nextCli, cliExpires, sampleUntil;
        private bool? cli;
        private string logFile;
        private long size = -1;
        private long findLog;
        private readonly string root;
        private bool wantCheck;
        private volatile bool checking;
        private readonly object gate = new object();
        private bool? pending;
        private bool returned;
        private int cliHost;

        public RemoteProbe()
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Netease\GameViewer");
            if (!Directory.Exists(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Netease\GameViewer");
        }

        private bool LogChanged(long now)
        {
            try
            {
                if (logFile == null && now >= findLog)
                {
                    findLog = now + 15000;
                    string folder = Path.Combine(root, @"log\server\log");
                    if (Directory.Exists(folder))
                    {
                        string[] paths = Directory.GetFiles(folder, "connection_log_controlled_*_" + pid + ".slog");
                        if (paths.Length != 0) logFile = paths[0];
                    }
                }
                if (logFile == null) return false;
                // Fetch metadata for the open file itself. A cached directory listing
                // can be hours behind on Windows. The contents are never read.
                var f = new FileInfo(logFile);
                if (!f.Exists) { logFile = null; size = -1; return false; }
                long current = f.Length;
                bool changed = (size >= 0 && size != current) ||
                    (size < 0 && Math.Abs((DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds) < 4);
                size = current;
                return changed;
            }
            catch (Exception) { return false; }
        }

        private void RequestCheck(long now)
        {
            if (checking || pid == 0 || now < nextCli) return;
            wantCheck = false;
            int current = pid;
            nextCli = now + 20000;
            checking = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool? answer = UuCommand.Query(root);
                lock (gate)
                {
                    cliHost = current;
                    pending = answer;
                    returned = true;
                    checking = false;
                }
            });
        }

        public Status Poll(bool explicitCheck)
        {
            var r = new Reading { At = Native.Now };
            try
            {
                if (r.At >= checkPid || explicitCheck || (pid != 0 && !Native.StillPresent(pid)))
                {
                    int found = Native.FindProcess("GameViewerServer");
                    if (pid != found)
                    {
                        if (counters != null) counters.Dispose();
                        counters = null;
                        pid = found;
                        size = -1; logFile = null; findLog = 0;
                        nextCli = 0; cli = null; wantCheck = true;
                        r.NewHost = true;
                        if (pid != 0)
                        {
                            try { counters = new HostCounters(pid); } catch (Exception) { }
                        }
                    }
                    checkPid = r.At + (pid == 0 ? 2300 : 30000);
                }
                r.Pid = pid;
                if (pid != 0)
                {
                    r.Display = Native.UUDisplay();
                    r.Udp = Native.UdpCount(pid);
                    r.HostEvent = LogChanged(r.At);
                    if (r.HostEvent || r.NewHost || explicitCheck) sampleUntil = r.At + 5000;
                    bool details = filter.Active || r.Udp >= 2 || r.Udp < 0 || r.At < sampleUntil;
                    if (counters != null)
                        try { counters.Sample(r,details); } catch (Exception) { }
                    lock (gate)
                    {
                        if (returned && cliHost == pid)
                        {
                            cli = pending; returned = false;
                            cliExpires = r.At + (cli == true ? 4500 : 20000);
                        }
                    }
                    if (r.At >= cliExpires) cli = null;
                    if ((r.HostEvent && !filter.Active) || explicitCheck) wantCheck = true;
                    if (explicitCheck) nextCli = 0;
                    if (wantCheck && (explicitCheck || (!filter.Active && r.Display != true && r.Encoding != true)))
                        RequestCheck(r.At);
                    r.Cli = cli;
                }
                return filter.Evaluate(r);
            }
            catch (Exception)
            {
                r.Invalid = true;
                return filter.Evaluate(r);
            }
        }
        public void Dispose()
        {
            if (counters != null) counters.Dispose();
            counters = null;
        }
    }
}
