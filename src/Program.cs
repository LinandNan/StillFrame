using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("静屏")]
[assembly: AssemblyDescription("离开时自动显示图片，支持 UU 远程联动")]
[assembly: AssemblyProduct("静屏")]
[assembly: AssemblyCopyright("© 2026 LinandNan and the StillFrame contributors")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace StillFrame
{
    internal static class Program
    {
        internal const string Prefix = @"Local\StillFrame_LN_7DF3_";
        [STAThread]
        public static int Main(string[] args)
        {
            string verb = args.Length == 0 ? "" : args[0].ToLowerInvariant();
            try
            {
                bool first;
                using (var singleton = new Mutex(true, Prefix + "instance", out first))
                {
                    if (!first)
                    {
                        if (verb == "--tray") return 0;
                        // Only the existing instance is a target for activation.
                        using (var self = Process.GetCurrentProcess())
                        {
                            foreach (var p in Process.GetProcessesByName(self.ProcessName))
                                using (p) if (p.Id != self.Id && p.SessionId == self.SessionId)
                                    Native.AllowSetForegroundWindow(p.Id);
                        }
                        string name = verb == "--exit" ? "quit" : verb == "--show" ? "show" : "open";
                        for (int i = 0; i < 25; i++)
                        {
                            EventWaitHandle target;
                            if (EventWaitHandle.TryOpenExisting(Prefix + name, out target))
                            {
                                using (target) target.Set();
                                return 0;
                            }
                            Thread.Sleep(80);
                        }
                        return 2;
                    }
                    try
                    {
                        if (verb == "--exit") return 0;
                        Forms.Application.EnableVisualStyles();
                        // This is a static photograph. Avoid keeping a Direct3D device
                        // and the discrete GPU awake after the settings window closes.
                        System.Windows.Media.RenderOptions.ProcessRenderMode =
                            System.Windows.Interop.RenderMode.SoftwareOnly;
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        using (var host = new DesktopApp(app, SettingsStore.DefaultFolder, false))
                        {
                            host.Start(verb);
                            return app.Run();
                        }
                    }
                    finally { singleton.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("静屏无法继续运行。\n" + ex.Message + "\n可关闭后重新打开应用。", "静屏",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }

    internal sealed class RemoteWorker : IDisposable
    {
        private readonly AutoResetEvent request = new AutoResetEvent(false);
        private readonly Action<Status> publish;
        private readonly Thread thread;
        private volatile bool ending, enabled;
        private int manual;
        public RemoteWorker(Action<Status> changed)
        {
            publish = changed;
            thread = new Thread(Run) { IsBackground = true, Name = "UU status" };
            thread.Start();
        }
        public void Enable(bool value)
        {
            enabled = value;
            request.Set();
        }
        public void Refresh()
        {
            Interlocked.Exchange(ref manual,1);
            request.Set();
        }
        private void Run()
        {
            while (!ending)
            {
                if (!enabled) { request.WaitOne(); continue; }
                using (var probe = new RemoteProbe())
                {
                    while (!ending && enabled)
                    {
                        Status state = probe.Poll(Interlocked.Exchange(ref manual, 0) == 1);
                        if (ending || !enabled) break;
                        publish(state);
                        int delay = state.State == Connection.Connected ? 330 :
                            state.Sample.Pid == 0 ? 2400 : state.Sample.HostEvent ? 280 : 900;
                        request.WaitOne(delay);
                    }
                }
            }
        }
        public void Dispose()
        {
            ending = true;
            request.Set();
            if (thread.Join(1500)) request.Dispose();
        }
    }

    internal sealed class DesktopApp : IDisposable
    {
        private readonly Application app;
        private readonly SettingsStore store;
        private readonly Behaviour state;
        private readonly DispatcherTimer timer, refit;
        private readonly Curtain curtain;
        private readonly RemoteWorker worker;
        private readonly EventWaitHandle open, show, quit;
        private readonly bool test;
        private Forms.NotifyIcon tray;
        private Forms.ContextMenuStrip menu;
        private Forms.ToolStripMenuItem pauseItem, statusItem;
        private Icon trayIcon;
        private SettingsView settings;
        private Status remote;
        private bool closed, ending, locked, sleeping;
        private long nextRefresh, lastSampleAt;
        private string lastTray;
        internal Behaviour State { get { return state; } }
        internal SettingsView Settings { get { return settings; } }
        internal Curtain Screen { get { return curtain; } }

        public DesktopApp(Application application, string folder, bool testing)
        {
            app = application;
            test = testing;
            string prefix = test ? Program.Prefix + "test" + Guid.NewGuid().ToString("N") : Program.Prefix;
            open = new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"open");
            show = new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"show");
            quit = new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"quit");
            store = new SettingsStore(folder);
            state = new Behaviour(Native.Now);
            curtain = new Curtain(Wake);
            timer = new DispatcherTimer(DispatcherPriority.Background,app.Dispatcher);
            timer.Interval = TimeSpan.FromMilliseconds(230);
            timer.Tick += Tick;
            refit = new DispatcherTimer(DispatcherPriority.Normal, app.Dispatcher);
            refit.Interval = TimeSpan.FromMilliseconds(300);
            refit.Tick += delegate
            {
                refit.Stop();
                try { curtain.Refit(store.Picture, store.Values, state.Mode); }
                catch (Exception) { DisplayFailed(); }
            };
            if (!test)
            {
                worker = new RemoteWorker(delegate(Status sample) { Post(delegate { NewStatus(sample); }); });
                SystemEvents.SessionSwitch += Session;
                SystemEvents.PowerModeChanged += Power;
                SystemEvents.DisplaySettingsChanged += Displays;
                app.SessionEnding += SessionEnding;
            }
            ApplySettings();
        }
        public void Start(string verb)
        {
            if (!test) CreateTray();
            if (verb == "--show") Preview();
            else if (verb != "--tray") ShowSettings();
            Refresh();
            timer.Start();
        }

        private void CreateTray()
        {
            menu = new Forms.ContextMenuStrip();
            menu.ShowImageMargin = false;
            statusItem = new Forms.ToolStripMenuItem("静屏") { Enabled = false };
            menu.Items.Add(statusItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("打开设置",null,delegate { ShowSettings(); });
            menu.Items.Add("立即显示图片",null,delegate { Post(Preview); });
            pauseItem = new Forms.ToolStripMenuItem("暂停 30 分钟",null,delegate { TogglePause(); });
            menu.Items.Add(pauseItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出静屏",null,delegate { Exit(); });
            using (var stream = Pictures.Resource("icon.ico")) trayIcon = new Icon(stream,32,32);
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "静屏", ContextMenuStrip = menu };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) ShowSettings();
            };
            tray.Visible = true;
        }
        private void ApplySettings()
        {
            state.IdleMs = store.Values.Minutes * 60000L;
            state.WatchUU = store.Values.WatchUU;
            if (!state.WatchUU) { state.Observe(Native.Now,Connection.Unknown); remote = null; }
            if (worker != null) worker.Enable(state.WatchUU && !state.Unavailable);
            Wake();
        }
        internal void ShowSettings()
        {
            if (ending) return;
            Wake();
            if (settings == null)
            {
                settings = new SettingsView(store);
                app.MainWindow = settings.Window;
                settings.Preview += Preview;
                settings.Pause += TogglePause;
                settings.Quit += Exit;
                settings.Changed += ApplySettings;
                settings.Check += delegate { if (worker != null && state.WatchUU) worker.Refresh(); };
                settings.Hidden += Wake;
            }
            settings.Show();
            Refresh();
        }

        private void Tick(object sender, EventArgs args)
        {
            if (ending) return;
            if (quit.WaitOne(0)) { Exit(); return; }
            if (open.WaitOne(0)) ShowSettings();
            if (show.WaitOne(0) && !curtain.Visible) Preview();
            long now = Native.Now;
            if (state.Remote && now - lastSampleAt > 7000) state.Observe(now, Connection.Unknown);
            if (settings == null || !settings.DialogOpen)
                state.Tick(now,Native.Idle);
            Present();
            if (now >= nextRefresh) Refresh();
        }
        internal void NewStatus(Status sample)
        {
            if (!state.WatchUU || ending || state.Unavailable) return;
            remote = sample;
            bool old = state.Remote;
            lastSampleAt = Native.Now;
            state.Observe(lastSampleAt,sample.State);
            Present();
            if (old != state.Remote || lastSampleAt >= nextRefresh) Refresh();
        }
        internal void TogglePause()
        {
            state.Pause(Native.Now,state.Paused ? 0 : 30 * 60000);
            Present(); Refresh();
        }
        internal void Preview()
        {
            state.Preview(Native.Now);
            Present();
        }
        internal void Wake()
        {
            state.Return(Native.Now);
            if (curtain.Visible) curtain.Hide();
            Refresh();
        }
        private void DisplayFailed()
        {
            Wake();
            if (tray != null) tray.ShowBalloonTip(3000,"静屏","无法显示图片，已返回桌面。请检查显示器设置。",Forms.ToolTipIcon.Warning);
        }
        internal void Present()
        {
            if (state.Mode != Cover.Desktop && !curtain.Visible)
            {
                try { curtain.Show(store.Picture,store.Values,state.Mode); }
                catch (Exception) { DisplayFailed(); }
            }
            else if (state.Mode == Cover.Desktop && curtain.Visible) curtain.Hide();
        }
        private void Refresh()
        {
            if (ending) return;
            long now = Native.Now;
            nextRefresh = now + 800;
            if (settings != null && settings.Window.IsVisible)
                settings.Refresh(state,remote,now,Native.Idle);
            string text = state.Paused ? "暂停中" : state.Remote ? "UU 远程使用中" :
                state.WatchUU && remote != null && remote.State == Connection.Unknown ? "UU 检测受限，空闲计时中" :
                "空闲 " + store.Values.Minutes + " 分钟后显示图片";
            if (tray == null || text == lastTray) return;
            lastTray = text;
            tray.Text = "静屏 · " + text;
            statusItem.Text = text;
            pauseItem.Text = state.Paused ? "恢复自动显示" : "暂停 30 分钟";
        }
        private void Post(Action callback)
        {
            if (!app.Dispatcher.HasShutdownStarted)
                app.Dispatcher.BeginInvoke(new Action(delegate { if (!ending) callback(); }));
        }
        private void UpdateAvailability()
        {
            state.SetUnavailable(Native.Now,locked || sleeping);
            remote = null;
            if (worker != null) worker.Enable(state.WatchUU && !state.Unavailable);
            Present(); Refresh();
        }
        private void Session(object sender, SessionSwitchEventArgs e)
        {
            Post(delegate
            {
                if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect)
                    locked = true;
                else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect)
                    locked = false;
                else return;
                UpdateAvailability();
            });
        }
        private void Power(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange) return;
            Post(delegate { sleeping = e.Mode == PowerModes.Suspend; UpdateAvailability(); });
        }
        private void Displays(object sender, EventArgs e)
        {
            Post(delegate
            {
                if (worker != null && state.WatchUU) worker.Enable(!state.Unavailable);
                if (curtain.Visible)
                {
                    curtain.DisplayChanging();
                    refit.Stop();
                    refit.Start();
                }
            });
        }
        private void SessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            if (settings != null) settings.IsClosing = true;
            Dispose();
        }
        internal void Exit()
        {
            if (ending) return;
            Dispose();
            if (!test) app.Shutdown();
        }
        public void Dispose()
        {
            if (closed) return;
            closed = ending = true;
            timer.Stop(); refit.Stop();
            if (!test)
            {
                SystemEvents.SessionSwitch -= Session;
                SystemEvents.PowerModeChanged -= Power;
                SystemEvents.DisplaySettingsChanged -= Displays;
                app.SessionEnding -= SessionEnding;
            }
            curtain.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            if (trayIcon != null) trayIcon.Dispose();
            if (settings != null && !settings.IsClosing) settings.Close();
            if (worker != null) worker.Dispose();
            open.Dispose(); show.Dispose(); quit.Dispose();
        }
    }
}
