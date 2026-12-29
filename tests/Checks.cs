using System;
using System.Threading;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.IO;

namespace StillFrame
{
    internal static partial class Checks
    {
        private static int assertions;
        private static void Assert(bool ok, string label)
        {
            if (!ok) throw new Exception("Failed: " + label);
            assertions++;
        }
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args[0] == "render") Render();
                else if (args[0] == "bench") Bench();
                else if (args[0] == "probe") Probe(int.Parse(args[1]));
                else if (args[0] == "windows" || args[0] == "release" || args[0] == "idle") WindowsChecks(args[0]);
                else if (args[0] == "windowChild") WindowChild(args[1],args[2]);
                else if (args[0] == "test")
                {
                    Rules();
                    MoreRules();
                    SignalRules();
                    StorageRules();
                    Console.WriteLine("{0} checks passed.", assertions);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
        static void Measure(string label, int repeats, Action job)
        {
            job();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            using (var proc = Process.GetCurrentProcess())
            {
                var begin = proc.TotalProcessorTime;
                var before = GC.CollectionCount(0);
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < repeats; i++) job();
                proc.Refresh();
                Console.WriteLine("{0,-22} time {1,7:N3} ms, CPU {2,7:N3} ms, GC0={3}, working set {4:N0} MiB", label,
                    watch.Elapsed.TotalMilliseconds / repeats,(proc.TotalProcessorTime-begin).TotalMilliseconds/repeats,
                    GC.CollectionCount(0)-before,proc.WorkingSet64/1048576.0);
            }
        }
        static void Bench()
        {
            int pid = Native.FindProcess("GameViewerServer");
            Measure("PID",50,delegate { Native.FindProcess("GameViewerServer"); });
            Measure("cached PID",1000,delegate { Native.StillPresent(pid); });
            Measure("display",150,delegate { Native.UUDisplay(); });
            Measure("UDP",100,delegate { Native.UdpCount(pid); });
            foreach (bool measureGpu in new [] { false,true })
            {
                using (var counters = new HostCounters(pid,measureGpu))
                    Measure(measureGpu ? "PDH + GPU" : "PDH",75,delegate { counters.Sample(new Reading{At=Native.Now}); });
            }
            using (var counters = new HostCounters(pid))
                Measure("GPU only",100,delegate { counters.Sample(new Reading{At=Native.Now},false); });
            Measure("input",10000,delegate { long idle = Native.Idle; });
        }

        static void RenderImage(FrameworkElement element, string file, int width, int height)
        {
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using (var output = File.Create("build\\" + file + ".png")) encoder.Save(output);
        }
        static void Render()
        {
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var store = new SettingsStore("build\\empty");
            var view = new SettingsView(store);
            var state = new Behaviour(0);
            var root = (FrameworkElement)view.Window.Content;
            view.Refresh(state, new Status(Connection.Disconnected, "UU 被控端待机", new Reading { Pid = 1 }), 27000, 27000);
            RenderImage(root,"settings",898,627);
            state.Pause(27000,1800000);
            view.Refresh(state, null, 65000, 1000);
            RenderImage(root,"narrow",365,1090);
            RenderImage(Curtain.ImageView(store.Picture,true),"wide",1080,420);
            view.Close();
            Console.WriteLine("WPF previews rendered.");
        }
        static void Probe(int seconds)
        {
            using (var probe = new RemoteProbe())
            {
                long until = Native.Now + seconds * 1000;
                do
                {
                    long start = Native.Now;
                    Status status = probe.Poll(false);
                    Reading r = status.Sample;
                    Console.WriteLine("{0:HH:mm:ss.fff} {1} pid={2} virtual={3} encode={4} udp={5} cpu={6:N2} ops={7:N0} connEvent={8} cli={9} elapsed={10}",
                        DateTime.Now,status.State,r.Pid,r.Display,r.Encoding,r.Udp,r.Cpu,r.Ops,r.HostEvent,r.Cli,Native.Now - start);
                    Thread.Sleep(500);
                } while (Native.Now < until);
            }
        }
        static void Rules()
        {
            var state = new Behaviour(0);
            state.Tick(299999, 300000);
            Assert(state.Mode == Cover.Desktop, "threshold");
            state.Tick(300000, 300000);
            Assert(state.Mode == Cover.Idle, "idle");
            state.Observe(310000, Connection.Connected);
            Assert(state.Mode == Cover.Desktop, "connect");
            state.Tick(970000, 970000);
            Assert(state.Mode == Cover.Desktop, "remote viewer");
            state.Observe(970001, Connection.Disconnected);
            Assert(state.Mode == Cover.Disconnected, "disconnect");
            state.Return(970002);
            state.Tick(970003, 970003);
            Assert(state.Mode == Cover.Desktop, "wake grace");
        }
    }
}
