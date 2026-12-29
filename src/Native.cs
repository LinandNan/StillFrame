using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Drawing;

namespace StillFrame
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size; public uint Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr order,
            int x, int y, int w, int h, int flags);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { public int Left, Top, Right, Bottom; }
        private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data);
        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);

        public static List<Rectangle> Monitors()
        {
            var screens = new List<Rectangle>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr monitor, IntPtr dc, ref Rect r, IntPtr data)
            {
                if (r.Right > r.Left && r.Bottom > r.Top)
                    screens.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);
            return screens;
        }

        public static long Now { get { return (long)GetTickCount64(); } }
        public static long InputStamp
        {
            get
            {
                LastInput state = new LastInput { Size = 8 };
                return GetLastInputInfo(ref state) ? (long)state.Time : -1;
            }
        }
        public static long Idle
        {
            get
            {
                long stamp = InputStamp;
                if (stamp < 0) return -1;
                uint elapsed = unchecked((uint)Now - (uint)stamp);
                // A device can submit a timestamp slightly ahead of the system clock.
                return elapsed > 0xffff0000u ? 0 : elapsed;
            }
        }

        public static void KeepOn(bool enabled)
        {
            SetThreadExecutionState(enabled ? 0x80000002u : 0x80000000u);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string device, int i, ref DisplayDevice data, int flags);
        public static bool? UUDisplay()
        {
            int attached = 0;
            var d = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
            for (int i = 0; i < 128 && EnumDisplayDevices(null, i, ref d, 0); i++)
            {
                if ((d.Flags & 1) == 0) continue;
                attached++;
                if (d.Description.IndexOf("GameViewer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    d.Id.IndexOf("GameViewerIdd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    d.Description.IndexOf("UU远程", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return attached == 0 ? (bool?)null : false;
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedUdpTable(IntPtr table, ref int bytes, bool sort,
            int family, int tableClass, int reserved);
        // Only the owner PID field is examined. No remote endpoint or packet data is collected.
        public static int UdpCount(int pid)
        {
            int total = 0;
            foreach (int family in new int[] { 2, 23 })
            {
                int size = 0, rowSize = family == 2 ? 12 : 28;
                uint rc = GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, 1, 0);
                if (rc == 50 && family == 23) continue;
                if (rc != 122 || size < 4 || size > 8388608) return -1;
                size += 2048;
                IntPtr table = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedUdpTable(table, ref size, false, family, 1, 0) != 0) return -1;
                    int rows = Marshal.ReadInt32(table);
                    if (rows < 0 || rows > (size - 4) / rowSize) return -1;
                    for (int i = 0; i < rows; i++)
                        if (Marshal.ReadInt32(table, (i + 1) * rowSize) == pid) total++;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
            return total;
        }

        private static readonly int Session = Process.GetCurrentProcess().SessionId;
        public static bool StillPresent(int pid)
        {
            int session;
            if (ProcessIdToSessionId(pid, out session)) return session == Session;
            // GameViewerServer can run as SYSTEM in the user's desktop session.
            // Access denied is inconclusive; check its name on the next periodic refresh.
            return Marshal.GetLastWin32Error() == 5;
        }
        public static int FindProcess(string name)
        {
            Process[] found = Process.GetProcessesByName(name);
            try
            {
                foreach (Process item in found)
                {
                    try { if (item.SessionId == Session) return item.Id; }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (Process item in found) item.Dispose(); }
            return 0;
        }
    }

    // Native performance counters are available even when the host runs as a service
    // and cannot be opened for querying process times as the desktop user.
    internal sealed class HostCounters : IDisposable
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQuery(string source, UIntPtr data, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr data, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhGetRawCounterValue(IntPtr counter, out uint type, out Raw value);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhGetRawCounterArray(IntPtr counter, ref uint bytes, out uint count, IntPtr table);

        [StructLayout(LayoutKind.Sequential)]
        struct Raw
        {
            internal uint Status;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Time;
            internal long First, Second;
            internal uint Count;
        }

        private IntPtr query, videoQuery, id, cpu, other, encode;
        private long lastAt, lastVideoAt, lastCpu = -1, lastOther = -1, lastGpu = -1;
        private readonly int pid;
        private readonly string gpuPrefix;
        public HostCounters(int host, bool gpu = true)
        {
            pid = host;
            gpuPrefix = "pid_" + pid + "_";
            if (PdhOpenQuery(null, UIntPtr.Zero, out query) == 0)
            {
                id = Add(query,@"\Process(GameViewerServer)\ID Process");
                cpu = Add(query,@"\Process(GameViewerServer)\% Processor Time");
                other = Add(query,@"\Process(GameViewerServer)\IO Other Operations/sec");
            }
            if (gpu && PdhOpenQuery(null,UIntPtr.Zero,out videoQuery) == 0)
                encode = Add(videoQuery,@"\GPU Engine(*)\Utilization Percentage");
        }
        private static IntPtr Add(IntPtr query,string path)
        {
            IntPtr c;
            return PdhAddEnglishCounter(query, path, UIntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
        }
        private static long Read(IntPtr c)
        {
            uint type;
            Raw value;
            return c != IntPtr.Zero && PdhGetRawCounterValue(c, out type, out value) == 0 &&
                value.Status <= 1 ? value.First : -1;
        }
        private long VideoTime()
        {
            if (encode == IntPtr.Zero) return -1;
            uint bytes = 0, items;
            PdhGetRawCounterArray(encode, ref bytes, out items, IntPtr.Zero);
            if (bytes == 0 || bytes > 16777216) return -1;
            IntPtr table = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetRawCounterArray(encode, ref bytes, out items, table) != 0) return -1;
                int step = IntPtr.Size + Marshal.SizeOf(typeof(Raw));
                if (items > bytes / step) return -1;
                long sum = 0;
                for (int i = 0; i < items; i++)
                {
                    IntPtr row = IntPtr.Add(table, i * step);
                    IntPtr namePtr = Marshal.ReadIntPtr(row);
                    if (namePtr == IntPtr.Zero) continue;
                    // Do not allocate managed strings for unrelated GPU contexts.
                    int matched = 0;
                    while (matched < gpuPrefix.Length && Marshal.ReadInt16(namePtr,matched*2) == gpuPrefix[matched])
                        matched++;
                    if (matched != gpuPrefix.Length) continue;
                    string name = Marshal.PtrToStringUni(namePtr);
                    if (name.IndexOf("VideoEncode", StringComparison.OrdinalIgnoreCase) == -1) continue;
                    Raw value = (Raw)Marshal.PtrToStructure(IntPtr.Add(row, IntPtr.Size), typeof(Raw));
                    if (value.Status <= 1) sum += value.First;
                }
                return sum;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        public void Sample(Reading r,bool details = true)
        {
            if (videoQuery != IntPtr.Zero && PdhCollectQueryData(videoQuery) == 0)
            {
                long gpu = VideoTime();
                r.EncoderContext = gpu > 0;
                if (gpu >= 0 && lastGpu >= 0 && r.At - lastVideoAt < 5000)
                    r.Encoding = gpu > lastGpu;
                lastGpu = gpu;
                lastVideoAt = r.At;
            }
            if (!details || query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return;
            long current = -1, ops = -1;
            if (Read(id) == pid) { current = Read(cpu); ops = Read(other); }
            long elapsed = r.At - lastAt;
            if (elapsed > 0 && elapsed < 5000)
            {
                if (lastCpu >= 0 && current >= lastCpu)
                    r.Cpu = (current - lastCpu) / (100.0 * elapsed);
                if (lastOther >= 0 && ops >= lastOther)
                    r.Ops = 1000.0 * (ops - lastOther) / elapsed;
            }
            lastCpu = current;
            lastOther = ops;
            lastAt = r.At;
        }
        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            if (videoQuery != IntPtr.Zero) PdhCloseQuery(videoQuery);
            videoQuery = query = IntPtr.Zero;
        }
    }
}
