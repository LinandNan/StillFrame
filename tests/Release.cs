using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace StillFrame
{
    internal static partial class Checks
    {
        private delegate bool EnumCallback(IntPtr window,IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback,IntPtr data);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int max);
        static IntPtr FindWindowIn(int pid,bool cover)
        {
            IntPtr result = IntPtr.Zero;
            EnumWindows(delegate(IntPtr window,IntPtr data)
            {
                int owner;
                GetWindowThreadProcessId(window,out owner);
                if (owner != pid || !IsWindowVisible(window)) return true;
                var name = new StringBuilder(120);
                GetWindowText(window,name,name.Capacity);
                if (cover ? name.ToString().StartsWith("静屏 ·") : name.ToString() == "静屏")
                {
                    result = window; return false;
                }
                return true;
            },IntPtr.Zero);
            return result;
        }
        static Process StartTestApp(string desktop, string task)
        {
            string exe = Path.GetFullPath("静屏.exe");
            var si = new Startup { cb = Marshal.SizeOf(typeof(Startup)), lpDesktop = desktop };
            Child child;
            if (!CreateProcess(exe,new StringBuilder("\""+exe+"\" "+task),IntPtr.Zero,IntPtr.Zero,
                false,0,IntPtr.Zero,null,ref si,out child))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var p = Process.GetProcessById(child.Pid);
                IntPtr handle = p.Handle;
                return p;
            }
            finally { CloseHandle(child.Thread); CloseHandle(child.Process); }
        }
        static void SendVerb(string desktop,string verb)
        {
            using (var p = StartTestApp(desktop,verb))
                Assert(p.WaitForExit(5000) && p.ExitCode == 0,"single instance " + verb);
        }
        static void WaitFor(Func<bool> predicate,string reason)
        {
            long until = Native.Now + 6000;
            while (!predicate() && Native.Now < until) Thread.Sleep(50);
            Assert(predicate(),reason);
        }
        static void Release(string desktop)
        {
            Mutex other;
            if (Mutex.TryOpenExisting(Program.Prefix+"instance",out other))
            {
                other.Dispose();
                throw new InvalidOperationException("Application already running. Test skipped.");
            }
            using (var p = StartTestApp(desktop,"--tray"))
            {
                try
                {
                    WaitFor(delegate
                    {
                        EventWaitHandle open;
                        if (!EventWaitHandle.TryOpenExisting(Program.Prefix+"open",out open)) return false;
                        open.Dispose(); return true;
                    },"release started");
                    Thread.Sleep(1750);
                    Assert(FindWindowIn(p.Id,false)==IntPtr.Zero && !p.HasExited,"quiet startup");
                    Footprint(p,"tray start");
                    SendVerb(desktop,"");
                    WaitFor(delegate { return FindWindowIn(p.Id,false) != IntPtr.Zero; },"opened settings");
                    SendVerb(desktop,"");
                    Footprint(p,"open UI");
                    var ui = FindWindowIn(p.Id,false);
                    Assert(ui != IntPtr.Zero,"same process after reopen");
                    PostMessage(ui,0x10,IntPtr.Zero,IntPtr.Zero);
                    WaitFor(delegate { return FindWindowIn(p.Id,false)==IntPtr.Zero; },"X hides settings");
                    Assert(!p.HasExited,"resident after X");
                    Footprint(p,"hidden UI");
                    SendVerb(desktop,"--show");
                    WaitFor(delegate { return FindWindowIn(p.Id,true)!=IntPtr.Zero; },"manual cover");
                    SendVerb(desktop,"--show");
                    Thread.Sleep(500);
                    var cover = FindWindowIn(p.Id,true);
                    Assert(cover!=IntPtr.Zero,"show is idempotent");
                    Footprint(p,"image visible");
                    PostMessage(cover,0x0100,(IntPtr)27,IntPtr.Zero);
                    WaitFor(delegate { return FindWindowIn(p.Id,true)==IntPtr.Zero; },"escape from EXE");
                    Footprint(p,"image hidden");
                    p.Refresh();
                    var cpu = p.TotalProcessorTime;
                    var start = DateTime.UtcNow;
                    Thread.Sleep(12000);
                    p.Refresh();
                    Console.WriteLine("Idle percentage of one core {0:N2}%, working set {1:N0} MiB",
                        (p.TotalProcessorTime-cpu).TotalMilliseconds*100/(DateTime.UtcNow-start).TotalMilliseconds,
                        p.WorkingSet64/1048576.0);
                    Footprint(p,"settled");
                    SendVerb(desktop,"--exit");
                    Assert(p.WaitForExit(5000) && p.ExitCode==0,"clean process exit");
                    Assert(!Mutex.TryOpenExisting(Program.Prefix+"instance",out other),"released singleton");
                    Console.WriteLine("Release smoke passed {0} checks.",assertions);
                }
                finally
                {
                    if (!p.HasExited)
                    {
                        try { SendVerb(desktop,"--exit"); } catch (Exception) { }
                        if (!p.WaitForExit(3500)) p.Kill();
                    }
                }
            }
        }
        private static void Footprint(Process p,string phase)
        {
            p.Refresh();
            Console.WriteLine("{0,-16} {1:N0} MiB private, {2:N0} MiB working set, {3} handles",
                phase,p.PrivateMemorySize64/1048576.0,p.WorkingSet64/1048576.0,p.HandleCount);
        }
    }
}
