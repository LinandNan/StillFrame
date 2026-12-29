using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace StillFrame
{
    internal sealed class SettingsView
    {
        public readonly Window Window;
        private readonly SettingsStore store;
        private readonly TextBox minutes;
        private readonly ImageBrush photo;
        private readonly CheckBox watch, keep, startup;
        private readonly RadioButton fill, fit;
        private readonly Grid body;
        private readonly Popup detail;
        private readonly TextBlock explanation;
        private readonly Button retry;
        private bool updating, narrow, wasPaused;
        private bool initialLayout = true;
        private long messageUntil;
        private string lastStatus;
        public event Action Preview, Pause, Quit, Changed, Check, Hidden;
        public bool IsClosing;
        public bool DialogOpen { get; private set; }

        public T Find<T>(string name) where T : class
        {
            T result = Window.FindName(name) as T;
            if (result == null) throw new InvalidDataException("Missing UI element " + name);
            return result;
        }
        private Button Btn(string key) { return Find<Button>(key); }
        private TextBlock Label(string key) { return Find<TextBlock>(key); }

        public SettingsView(SettingsStore settings)
        {
            store = settings;
            using (var file = Pictures.Resource("Settings.xaml")) Window = (Window)XamlReader.Load(file);
            using (var file = Pictures.Resource("icon.ico"))
            {
                var decoder = new IconBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Window.Icon = decoder.Frames[0];
                Find<Image>("Brand").Source = decoder.Frames[decoder.Frames.Count - 1];
                RenderOptions.SetBitmapScalingMode(Find<Image>("Brand"),BitmapScalingMode.HighQuality);
            }
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height);
            body = Find<Grid>("Body");
            photo = Find<ImageBrush>("Photo");
            minutes = Find<TextBox>("Minutes");
            watch = Find<CheckBox>("WatchUU");
            keep = Find<CheckBox>("KeepOn");
            startup = Find<CheckBox>("AutoStart");
            fill = Find<RadioButton>("Fill"); fit = Find<RadioButton>("Fit");
            var area = Find<Border>("PhotoArea");
            area.SizeChanged += delegate
            {
                double height = Math.Round(Math.Min(310, area.ActualWidth * 9.0 / 16));
                if (height >= 100 && area.Height != height) area.Height = height;
            };
            area.MouseLeftButtonUp += delegate { if (Preview != null) Preview(); };
            area.DragOver += delegate(object sender, DragEventArgs e)
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            area.Drop += delegate(object sender, DragEventArgs e)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) ChangePhoto(files[0]);
                e.Handled = true;
            };

            Window.Closing += delegate(object sender, CancelEventArgs e)
            {
                if (IsClosing) return;
                e.Cancel = true;
                Hide();
            };
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control && Quit != null)
                {
                    e.Handled = true; Quit();
                }
                else if (e.Key == Key.Escape && !minutes.IsKeyboardFocused)
                {
                    e.Handled = true; Hide();
                }
            };
            Btn("Quit").Click += delegate { if (Quit != null) Quit(); };
            Btn("ToTray").Click += delegate { Hide(); };
            Btn("Choose").Click += Choose;
            Btn("DefaultPicture").Click += delegate { ChangePhoto(null); };
            Btn("Preview").Click += delegate { if (Preview != null) Preview(); };
            Btn("PauseButton").Click += delegate { if (Pause != null) Pause(); };
            Btn("Less").Click += delegate { SetMinutes(store.Values.Minutes - 1); };
            Btn("More").Click += delegate { SetMinutes(store.Values.Minutes + 1); };
            minutes.LostKeyboardFocus += delegate { CommitMinutes(); };
            minutes.GotKeyboardFocus += delegate { minutes.SelectAll(); };
            minutes.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    CommitMinutes(); SetMinutes(store.Values.Minutes + (e.Key == Key.Up ? 1 : -1));
                    minutes.SelectAll(); e.Handled = true;
                }
                if (e.Key == Key.Enter || e.Key == Key.Escape)
                {
                    if (e.Key == Key.Enter) CommitMinutes();
                    else minutes.Text = store.Values.Minutes.ToString();
                    Btn("ToTray").Focus();
                    e.Handled = true;
                }
            };
            watch.Click += SaveOptions; keep.Click += SaveOptions;
            fill.Click += SaveOptions; fit.Click += SaveOptions;
            startup.Click += delegate
            {
                if (updating) return;
                try { LoginStart.Enabled = startup.IsChecked == true; Saved(); }
                catch (Exception) { startup.IsChecked = LoginStart.Enabled; Error("无法修改登录启动设置，请检查 Windows 的启动项权限。"); }
            };
            body.SizeChanged += delegate { Reflow(body.ActualWidth); };
            Find<Grid>("Layout").SizeChanged += delegate(object sender,SizeChangedEventArgs e)
            {
                bool small = e.NewSize.Width < 490;
                bool compact = e.NewSize.Height < 615;
                Find<Image>("Brand").Visibility = small ? Visibility.Collapsed : Visibility.Visible;
                Find<Border>("TopBar").Padding = new Thickness(small ? 16 : 28,compact ? 10 : 18,small ? 16 : 28,compact ? 10 : 18);
                Find<Border>("BottomBar").Padding = new Thickness(small ? 16 : 28,compact ? 9 : 15,small ? 16 : 28,compact ? 9 : 15);
                body.Margin = new Thickness(small ? 16 : 29,compact ? 10 : 21,small ? 16 : 29,compact ? 10 : 22);
                if (messageUntil == 0) RestoreHint();
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "UU 连接检测", FontWeight = FontWeights.DemiBold, FontSize = 16 });
            explanation = new TextBlock { Margin = new Thickness(0,10,0,12), TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
            stack.Children.Add(explanation);
            retry = new Button { Content = "重新检测", Style = (Style)Window.FindResource(typeof(Button)) };
            retry.Click += delegate { if (Check != null) Check(); };
            stack.Children.Add(retry);
            detail = new Popup {
                PlacementTarget = Btn("UUDetails"), Placement = PlacementMode.Bottom, StaysOpen = false,
                AllowsTransparency = true, VerticalOffset = 5,
                Child = new Border {
                    Background = Brushes.White, BorderBrush = Brushes.LightSteelBlue, BorderThickness = new Thickness(1),
                    Width = 294, Padding = new Thickness(16), CornerRadius = new CornerRadius(9), Child = stack
                }
            };
            TextElementSettings(stack);
            Btn("UUDetails").Click += delegate { detail.IsOpen = !detail.IsOpen; };
            LoadSettings();
            if (!String.IsNullOrEmpty(store.Notice)) Hint(store.Notice, true);
        }
        private void TextElementSettings(StackPanel stack)
        {
            System.Windows.Documents.TextElement.SetFontFamily(stack, Window.FontFamily);
            System.Windows.Documents.TextElement.SetForeground(stack, Window.Foreground);
            System.Windows.Documents.TextElement.SetFontSize(stack, 14);
        }

        private void Reflow(double width)
        {
            if (width < 20 || !initialLayout && narrow == (width < 720)) return;
            initialLayout = false;
            narrow = width < 720;
            var options = Find<StackPanel>("Options");
            Grid.SetRow(options, narrow ? 1 : 0);
            Grid.SetColumn(options, narrow ? 0 : 2);
            options.Margin = new Thickness(0,narrow ? 28 : 0,0,0);
            body.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 41);
            body.ColumnDefinitions[2].Width = new GridLength(narrow ? 0 : 1,GridUnitType.Star);
            Find<Border>("Divider").Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }

        private void LoadSettings()
        {
            updating = true;
            try
            {
                Preferences p = store.Values;
                minutes.Text = p.Minutes.ToString();
                Btn("Less").IsEnabled = p.Minutes > 1;
                Btn("More").IsEnabled = p.Minutes < 120;
                watch.IsChecked = p.WatchUU; keep.IsChecked = p.KeepOn;
                startup.IsChecked = LoginStart.Enabled;
                fill.IsChecked = p.Fill; fit.IsChecked = !p.Fill;
                photo.ImageSource = store.Picture;
                photo.Stretch = p.Fill ? Stretch.UniformToFill : Stretch.Uniform;
                Label("FileName").Text = store.Label;
                Label("FileName").ToolTip = store.Label;
                bool custom = !String.IsNullOrEmpty(p.Picture);
                Btn("DefaultPicture").Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
                Label("Resolution").Text = (custom ? "" : "内置图片   ·   ") + store.Picture.PixelWidth + " × " + store.Picture.PixelHeight;
            }
            finally { updating = false; }
        }

        private void Choose(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog {
                Title = "选择离开时显示的图片", CheckFileExists = true, Multiselect = false,
                Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp|所有文件|*.*"
            };
            DialogOpen = true;
            try { if (dialog.ShowDialog(Window) == true) ChangePhoto(dialog.FileName); }
            catch (Exception) { Error("无法打开文件选择窗口，也可以把图片拖到预览区。"); }
            finally { DialogOpen = false; }
        }
        private void ChangePhoto(string path)
        {
            try
            {
                store.Select(path);
                LoadSettings(); Saved();
                if (Changed != null) Changed();
            }
            catch (InvalidDataException ex) { Error(ex.Message); }
            catch (Exception) { Error("图片未更换，请检查原文件和本地存储权限。"); }
        }
        private void CommitMinutes()
        {
            int value;
            if (!Int32.TryParse(minutes.Text, out value) || value < 1 || value > 120)
            {
                minutes.Text = store.Values.Minutes.ToString();
                Hint("请输入 1 到 120 之间的整数，已保留原来的空闲时间。",true);
            }
            else if (value != store.Values.Minutes) SetMinutes(value);
            else minutes.Text = value.ToString();
        }
        private void SetMinutes(int value)
        {
            Preferences p = store.Values.Copy();
            p.Minutes = Math.Max(1, Math.Min(120, value));
            Save(p);
        }
        private void SaveOptions(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            Preferences p = store.Values.Copy();
            p.Fill = fill.IsChecked == true;
            p.WatchUU = watch.IsChecked == true;
            p.KeepOn = keep.IsChecked == true;
            Save(p);
        }
        private void Save(Preferences p)
        {
            try { store.Commit(p); Saved(); }
            catch (Exception) { Error("无法保存更改，请确认本地用户文件夹可写。"); }
            LoadSettings();
            if (Changed != null) Changed();
        }
        private void Error(string text)
        {
            Hint(text, true);
            if (!Window.IsVisible) Show();
        }
        private void Saved()
        {
            Label("SaveLabel").Text = "已保存";
            Hint(null, false);
        }
        public void Hint(string text, bool error)
        {
            RestoreHint();
            if (text != null) Label("Footer").Text = text;
            if (error) Label("Footer").Foreground = Brushes.Firebrick;
            messageUntil = Native.Now + (error ? 10000 : 2300);
        }
        private void RestoreHint()
        {
            Label("Footer").Foreground = (Brush)Window.Resources["Muted"];
            Label("Footer").Text = Find<Grid>("Layout").ActualWidth < 660 ? "关窗后仍在托盘运行" :
                "关闭窗口后继续在系统托盘运行。单击托盘图标可重新打开。";
        }

        public void Refresh(Behaviour state, Status remote, long now, long idle)
        {
            bool paused = state.Paused;
            string status = !state.WatchUU ? "未启用" :
                remote == null ? "检测中" : state.Remote ? "已连接" :
                remote.State == Connection.Unknown ? "检测受限" :
                remote.Sample.Pid == 0 ? "未运行" : "未连接";
            if (status != lastStatus)
            {
                lastStatus = status;
                Label("UUState").Text = status;
                AutomationProperties.SetName(Btn("UUDetails"), "UU 远程" + status + "，查看详情");
            }
            string detailText = !state.WatchUU ? "联动已关闭，仅根据空闲时间显示。" :
                remote == null ? "正在检查本机的 UU 被控端。" : remote.Detail;
            retry.IsEnabled = state.WatchUU;
            string updated = remote != null && state.WatchUU ? "\n上次检查  " + remote.Observed.ToString("HH:mm:ss") : "";
            string history = state.LastConnected.HasValue ?
                "\n\n最近连接  " + state.LastConnected.Value.ToString("MM-dd HH:mm:ss") +
                (state.LastDisconnected.HasValue ? "\n最近断开  " + state.LastDisconnected.Value.ToString("MM-dd HH:mm:ss") : "") :
                "\n\n本次运行尚未识别到 UU 连接。";
            explanation.Text = detailText + updated + history +
                "\n\n根据 UU 虚拟屏、视频编码和传输状态判断。未识别到连接时仍按空闲时间显示图片。";
            Label("Heading").Text = paused ? "已暂停" : state.Remote ? "远程使用中" : "自动显示中";
            string summary;
            if (paused)
                summary = "还剩 " + FormatTime(state.RemainingPause(now)) + " 恢复自动显示";
            else if (state.Remote) summary = "UU 连接期间保持桌面，断开后显示图片";
            else if (idle < 0) summary = "暂时无法读取空闲时间";
            else summary = "距显示图片还有 " + FormatTime(Math.Max(0,state.IdleMs - state.IdleFor(now,idle)));
            Label("Summary").Text = summary;
            if (paused != wasPaused)
            {
                wasPaused = paused;
                Find<System.Windows.Shapes.Ellipse>("StatusMark").Fill = paused ? Brushes.DarkGoldenrod : Brushes.SeaGreen;
                Label("PauseText").Text = paused ? "恢复自动显示" : "暂停 30 分钟";
                Find<System.Windows.Shapes.Path>("PauseIcon").Data = Geometry.Parse(paused ?
                    "M1,1 L10,7 L1,13 Z" : "M1,1 L1,13 M8,1 L8,13");
            }
            if (messageUntil > 0 && Native.Now >= messageUntil)
            {
                messageUntil = 0; RestoreHint(); Label("SaveLabel").Text = "更改自动保存";
            }
        }
        private static string FormatTime(long milliseconds)
        {
            long seconds = (milliseconds + 999) / 1000;
            return (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }
        public void Show()
        {
            if (!Window.IsVisible) Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Activate();
        }
        public void Hide()
        {
            CommitMinutes();
            detail.IsOpen = false;
            Window.Hide();
            if (Hidden != null) Hidden();
        }
        public void Close()
        {
            if (IsClosing) return;
            IsClosing = true; detail.IsOpen = false;
            Window.Close();
        }
    }
}
