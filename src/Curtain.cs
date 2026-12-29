using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;
using PixelPoint = System.Drawing.Point;

namespace StillFrame
{
    internal sealed class Curtain : IDisposable
    {
        private readonly List<Window> windows = new List<Window>();
        private readonly MotionGate motion = new MotionGate();
        private readonly Action wake;
        private readonly DispatcherTimer moveTimer;
        private bool closing, pendingWake, keeping;
        private IntPtr previous;
        private HwndSource escapeTarget;
        private const int EscapeId = 0x3a54;
        private long lastInput, started, lastRefit;
        private PixelPoint lastCursor;
        private long lastMovement;
        public bool Visible { get { return windows.Count != 0; } }
        public int Count { get { return windows.Count; } }
        public Curtain(Action dismiss)
        {
            wake = dismiss;
            moveTimer = new DispatcherTimer(DispatcherPriority.Input);
            moveTimer.Interval = TimeSpan.FromMilliseconds(65);
            moveTimer.Tick += WatchPointer;
        }

        public void Show(BitmapSource picture, Preferences settings, Cover mode)
        {
            if (Visible || mode == Cover.Desktop) return;
            previous = Native.GetForegroundWindow();
            List<Rectangle> monitors = Native.Monitors();
            if (monitors.Count == 0) throw new InvalidOperationException("无法取得显示器范围。");
            int focus = 0;
            PixelPoint where;
            Native.GetCursorPos(out where);
            try
            {
                for (int i = 0; i < monitors.Count; i++)
                {
                    if (monitors[i].Contains(where)) focus = i;
                    var w = MakeWindow(picture, settings.Fill);
                    windows.Add(w);
                    w.Show();
                    Fit(w, monitors[i]);
                }
                windows[focus].Activate();
                windows[focus].Focus();
                if (!windows[focus].IsActive) BindEscape(windows[focus]);
                if (settings.KeepOn) { Native.KeepOn(true); keeping = true; }
                Arm(mode == Cover.Idle ? 0 : 600);
                // Windows can issue a DPI change after the initial SetWindowPos.
                List<Window> created = new List<Window>(windows);
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    for (int i = 0; i < created.Count; i++)
                        if (created[i].IsVisible) Fit(created[i], monitors[i]);
                }));
                moveTimer.Start();
            }
            catch { Hide(); throw; }
        }
        // Windows can refuse foreground activation after a remote session ends.
        // In that case reserve only Esc, only for this cover's lifetime.
        private void BindEscape(Window w)
        {
            HwndSource target = HwndSource.FromHwnd(new WindowInteropHelper(w).Handle);
            if (target != null && Native.RegisterHotKey(target.Handle, EscapeId, 0x4000, 0x1b))
            {
                escapeTarget = target;
                escapeTarget.AddHook(EscapeMessage);
            }
        }
        private IntPtr EscapeMessage(IntPtr window, int message, IntPtr code, IntPtr data, ref bool handled)
        {
            if (message == 0x0312 && code == new IntPtr(EscapeId))
            {
                handled = true;
                RequestWake();
            }
            return IntPtr.Zero;
        }
        private void Arm(int guard)
        {
            started = lastRefit = Native.Now;
            Native.GetCursorPos(out lastCursor);
            lastInput = Native.InputStamp;
            lastMovement = started;
            motion.Arm(started, lastCursor.X, lastCursor.Y, guard);
        }

        private Window MakeWindow(BitmapSource picture, bool fill)
        {
            var w = new Window
            {
                Background = Brushes.Black, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Cursor = Cursors.None,
                Width = 1, Height = 1, Left = -20000, Top = -20000,
                Title = "静屏 · 移动鼠标或按 Esc 返回",
                Content = ImageView(picture, fill)
            };
            w.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            { e.Handled = true; RequestWake(); };
            w.PreviewMouseDown += delegate(object sender, MouseButtonEventArgs e)
            { e.Handled = true; RequestWake(); };
            w.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            { e.Handled = true; RequestWake(); };
            w.PreviewTouchDown += delegate(object sender, TouchEventArgs e)
            { e.Handled = true; RequestWake(); };
            w.Closing += delegate(object sender, CancelEventArgs e)
            {
                if (closing) return;
                e.Cancel = true;
                RequestWake();
            };
            return w;
        }

        internal static Grid ImageView(BitmapSource picture, bool fill)
        {
            var image = new Image
            {
                Source = picture,
                Stretch = fill ? Stretch.UniformToFill : Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var box = new Grid { Background = Brushes.Black, ClipToBounds = true };
            box.Children.Add(image);
            return box;
        }
        private static void Fit(Window w, Rectangle area)
        {
            var handle = new WindowInteropHelper(w).Handle;
            Native.SetWindowPos(handle, new IntPtr(-1), area.Left, area.Top, area.Width, area.Height, 0x10);
        }

        public void DisplayChanging()
        {
            if (Visible) Arm(1200);
        }

        public void Refit(BitmapSource picture, Preferences prefs, Cover mode)
        {
            if (!Visible) return;
            List<Rectangle> monitors = Native.Monitors();
            if (monitors.Count == 0) return;
            if (monitors.Count != windows.Count)
            {
                var old = previous;
                Hide(false);
                Show(picture, prefs, mode);
                previous = old;
            }
            else
            {
                for (int i = 0; i < windows.Count; i++) Fit(windows[i], monitors[i]);
            }
            Arm(800);
        }

        private void WatchPointer(object sender, EventArgs e)
        {
            long now = Native.Now;
            PixelPoint cursor;
            if (!Native.GetCursorPos(out cursor)) return;
            if (cursor != lastCursor) lastMovement = now;
            lastCursor = cursor;
            if (motion.Moved(now, cursor.X, cursor.Y)) { RequestWake(); return; }
            // If another foreground application prevented activation, still allow wake
            // using the timestamp of an input event. No key values are read or recorded.
            long stamp = Native.InputStamp;
            if (stamp >= 0 && lastInput >= 0 && stamp != lastInput && now - started > 650 && now - lastMovement > 160 &&
                !windows.Exists(delegate(Window w) { return w.IsActive; }))
                RequestWake();
            lastInput = stamp;
            if (now - lastRefit >= 2000)
            {
                lastRefit = now;
                foreach (Window w in windows)
                    if (w.WindowState == WindowState.Minimized) { RequestWake(); break; }
            }
        }
        private void RequestWake()
        {
            if (closing || pendingWake || !Visible) return;
            pendingWake = true;
            moveTimer.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!pendingWake) return;
                pendingWake = false;
                if (Visible) wake();
            }));
        }
        public void Hide(bool restore = true)
        {
            if (closing) return;
            closing = true;
            moveTimer.Stop();
            pendingWake = false;
            bool ownedFocus = windows.Exists(delegate(Window w) { return w.IsActive; });
            try
            {
                if (escapeTarget != null)
                {
                    Native.UnregisterHotKey(escapeTarget.Handle, EscapeId);
                    escapeTarget.RemoveHook(EscapeMessage);
                    escapeTarget = null;
                }
                foreach (var w in windows)
                {
                    try { w.Close(); } catch (InvalidOperationException) { w.Hide(); }
                }
                windows.Clear();
                if (keeping) { Native.KeepOn(false); keeping = false; }
                if (restore && ownedFocus && previous != IntPtr.Zero &&
                    Native.IsWindow(previous) && !Native.IsIconic(previous))
                    Native.SetForegroundWindow(previous);
                previous = IntPtr.Zero;
            }
            finally { closing = false; }
        }
        public void Dispose() { Hide(); }
    }
}
