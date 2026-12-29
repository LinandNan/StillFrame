using System;
using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace StillFrame
{
    internal static partial class Checks
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr devmode,int flags,uint access,IntPtr attributes);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr obj,int index,System.Text.StringBuilder text,int size,out int required);
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct Startup
        {
            public int cb;
            public string lpReserved,lpDesktop,lpTitle;
            public int x,y,sx,sy,cols,rows,fill,flags;
            public short show,reserved;
            public IntPtr data,hStdInput,hStdOutput,hStdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Child { public IntPtr Process,Thread; public int Pid,Tid; }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateProcess(string file,System.Text.StringBuilder command,IntPtr pa,IntPtr ta,
            bool inherit,int flags,IntPtr environment,string directory,ref Startup startup,out Child info);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle,out uint code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h,int msg,IntPtr key,IntPtr param);
        static void Pump(int millis)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(millis) };
            timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        static void WindowsChecks(string mode)
        {
            // This test does not switch the input desktop. Only windows on a separate
            // non-interactive desktop created by this test receive test messages.
            string name = "StillFrameTest_" + Guid.NewGuid().ToString("N");
            IntPtr desktop = CreateDesktop(name,IntPtr.Zero,
                IntPtr.Zero,0,0x01ff,IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                var si = new Startup { cb = Marshal.SizeOf(typeof(Startup)), lpDesktop = name };
                Child child;
                if (!CreateProcess(exe,new System.Text.StringBuilder("\""+exe+"\" windowChild " + name+" "+mode),
                    IntPtr.Zero,IntPtr.Zero,true,0,IntPtr.Zero,null,ref si,out child))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(child.Thread);
                try
                {
                    uint code;
                    if (WaitForSingleObject(child.Process,125000) != 0) throw new TimeoutException("Test window timed out");
                    if (!GetExitCodeProcess(child.Process,out code) || code != 0) throw new Exception("Window checks failed");
                }
                finally { CloseHandle(child.Process); }
            }
            finally { CloseDesktop(desktop); }
        }
        static void WindowChild(string name,string mode)
        {
            int required;
            var actual = new System.Text.StringBuilder(256);
            if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,actual,512,out required) ||
                !name.StartsWith("StillFrameTest_") || actual.ToString() != name)
                throw new InvalidOperationException("Separate desktop required");
            if (mode == "release") { Release(name); return; }
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var directory = Path.GetFullPath(Path.Combine("build","windowtest-" + Guid.NewGuid().ToString("N")));
            var monitors = Native.Monitors();
            Assert(monitors.Count >= 1, "monitor enumeration");
            if (mode == "idle")
            {
                var file = new SettingsStore(directory);
                var settings = file.Values.Copy();
                settings.Minutes = 1;
                file.Commit(settings);
                using (var idleApp = new DesktopApp(application, directory, true))
                {
                    idleApp.Start("--tray");
                    long started = Native.Now;
                    Pump(58000);
                    Assert(!idleApp.Screen.Visible,"not before the minute");
                    while (!idleApp.Screen.Visible && Native.Now - started < 68000)
                        Pump(80);
                    Console.WriteLine("Real idle timer: {0} ms. System input idle: {1} ms.",Native.Now-started,Native.Idle);
                    Assert(idleApp.Screen.Visible && idleApp.State.Mode == Cover.Idle,"real idle minute");
                    Window cover = application.Windows[0];
                    var visual = cover.Content as FrameworkElement;
                    Assert(visual != null && visual.ActualWidth > 200, "overlay visual");
                    var image = new System.Windows.Media.Imaging.RenderTargetBitmap(220,130,96,96,
                        System.Windows.Media.PixelFormats.Pbgra32);
                    image.Render(visual);
                    var pixels = new byte[220*130*4];
                    image.CopyPixels(pixels,220*4,0);
                    int count = 0;
                    for (int i=0;i<pixels.Length;i+=4)
                        if (pixels[i] > 15 && pixels[i+3] == 255) count++;
                    Assert(count > 10000, "picture fills image area");
                    PostMessage(new WindowInteropHelper(cover).Handle,0x0100,(IntPtr)0x20,IntPtr.Zero);
                    Pump(1800);
                    Assert(!idleApp.Screen.Visible,"space key resets timer");
                    idleApp.Exit();
                }
                File.Delete(Path.Combine(directory,"settings.json"));
                Directory.Delete(directory);
                application.Shutdown();
                Console.WriteLine("Real time idle passed {0} checks.",assertions);
                return;
            }
            using (var host = new DesktopApp(application,directory,true))
            {
                host.Start("");
                Pump(300);
                var view = host.Settings;
                Assert(view.Window.IsVisible,"settings visible");
                Assert(view.Find<ScrollViewer>("ContentScroll").ScrollableHeight == 0 || view.Window.Height < 650,"default height");
                view.Find<Button>("More").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(host.State.IdleMs == 360000,"set idle through controls");
                view.Find<TextBox>("Minutes").Text = "50";
                view.Window.Close();
                Pump(80);
                Assert(host.State.IdleMs == 3000000 && !view.Window.IsVisible,"close hides to tray and saves");
                host.ShowSettings();
                Assert(view.Window.IsVisible,"reopen");
                view.Find<Button>("PauseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(host.State.Paused,"pause UI");
                host.TogglePause();
                host.Preview(); Pump(300);
                Assert(host.Screen.Visible && host.Screen.Count == monitors.Count,"preview on all monitors");
                int matched = 0;
                IntPtr target = IntPtr.Zero;
                foreach (Window w in application.Windows)
                {
                    if (w == view.Window || !w.IsVisible) continue;
                    target = new WindowInteropHelper(w).Handle;
                    Native.Rect rect;
                    Assert(Native.GetWindowRect(target,out rect),"overlay rect");
                    var area = System.Drawing.Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom);
                    Console.WriteLine("Overlay {0} device pixels",area);
                    if (monitors.Contains(area)) matched++;
                    Assert(w.Topmost && !w.ShowInTaskbar,"desktop visibility");
                }
                Assert(matched == monitors.Count && target != IntPtr.Zero,"exact bounds");
                PostMessage(target,0x0100,(IntPtr)27,IntPtr.Zero);
                Pump(200);
                Assert(!host.Screen.Visible,"ESC closes image");
                host.State.IdleMs = 1;
                host.State.Tick(Native.Now+5,10);
                host.State.IdleMs = 300000;
                host.Present(); Pump(200);
                Assert(host.Screen.Visible && host.State.Mode == Cover.Idle,"idle visual transition");
                var filter = new RemoteClassifier();
                var incoming = At(3700);
                incoming.Display = true;
                host.NewStatus(filter.Evaluate(incoming));
                Assert(!host.Screen.Visible && host.State.Remote,"remote wakes UI");
                long start = Native.Now;
                host.NewStatus(filter.Evaluate(At(4030)));
                Pump(75);
                Assert(host.Screen.Visible && !host.State.Remote,"disconnect displays");
                Console.WriteLine("Injected disconnect to visible window including 75 ms dispatch: {0} ms", Native.Now-start);
                foreach (Window w in application.Windows)
                    if (w != view.Window && w.IsVisible)
                        PostMessage(new WindowInteropHelper(w).Handle,0x0201,(IntPtr)1,(IntPtr)0x40004);
                Pump(200);
                Assert(!host.Screen.Visible,"mouse click wakes UI");
                for (int i = 0; i < 5; i++)
                {
                    host.Preview(); Pump(50);
                    host.Wake(); Pump(20);
                }
                Assert(application.Windows.Count == 1,"no leaked windows");
                view.Find<Button>("Quit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(!view.Window.IsVisible && application.Windows.Count == 0,"exit closes settings");
            }
            application.Shutdown();
            if (Directory.Exists(directory))
            {
                foreach (var f in Directory.GetFiles(directory)) File.Delete(f);
                Directory.Delete(directory);
            }
            Console.WriteLine("Isolated desktop passed {0} checks.",assertions);
        }
    }
}
