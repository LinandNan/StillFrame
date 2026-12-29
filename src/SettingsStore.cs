using Microsoft.Win32;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StillFrame
{
    public sealed class Preferences
    {
        public int Minutes { get; set; }
        public bool WatchUU { get; set; }
        public bool Fill { get; set; }
        public bool KeepOn { get; set; }
        public string Picture { get; set; }
        public string Name { get; set; }
        public Preferences()
        {
            Minutes = 5; WatchUU = true; Fill = true;
            Picture = ""; Name = "";
        }
        public Preferences Copy() { return (Preferences)MemberwiseClone(); }
    }

    internal static class Pictures
    {
        public static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }
        public static BitmapSource Default()
        {
            using (Stream file = Resource("lake.png")) return Decode(file);
        }
        public static byte[] Read(string file)
        {
            using (FileStream stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > 64 * 1024 * 1024 || stream.Length < 12)
                    throw new InvalidDataException("请选择一张不超过 64 MB 的有效图片。");
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes((int)stream.Length);
            }
        }
        public static BitmapSource Decode(Stream stream)
        {
            try
            {
                BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.None);
                BitmapFrame frame = decoder.Frames[0];
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w < 1 || h < 1 || (long)w * h > 120000000 || Math.Max(w,h) > 65535)
                    throw new InvalidDataException("图片尺寸过大，请选择 1.2 亿像素以内的图片。");
                int orientation = 1;
                try
                {
                    BitmapMetadata meta = frame.Metadata as BitmapMetadata;
                    if (meta != null)
                    {
                        object value = meta.GetQuery("/app1/ifd/{ushort=274}") ?? meta.GetQuery("/ifd/{ushort=274}");
                        if (value != null) orientation = Convert.ToInt32(value);
                    }
                }
                catch (Exception) { }
                stream.Position = 0;
                var picture = new BitmapImage();
                picture.BeginInit();
                picture.CacheOption = BitmapCacheOption.OnLoad;
                picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                picture.StreamSource = stream;
                if (w >= h && w > 5120) picture.DecodePixelWidth = 5120;
                if (h > w && h > 5120) picture.DecodePixelHeight = 5120;
                picture.EndInit();
                picture.Freeze();
                if (orientation <= 1 || orientation > 8) return picture;
                var t = new TransformGroup();
                if (orientation == 2 || orientation == 5 || orientation == 7)
                    t.Children.Add(new ScaleTransform(-1, 1));
                if (orientation == 4) t.Children.Add(new ScaleTransform(1, -1));
                if (orientation == 3) t.Children.Add(new RotateTransform(180));
                if (orientation == 5 || orientation == 8) t.Children.Add(new RotateTransform(270));
                if (orientation == 6 || orientation == 7) t.Children.Add(new RotateTransform(90));
                var oriented = new TransformedBitmap(picture, t);
                oriented.Freeze();
                return oriented;
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidDataException("无法读取图片，请尝试 JPG、PNG、BMP、GIF 或 TIFF 文件。", ex);
            }
        }
    }

    internal sealed class SettingsStore
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existing, string destination, uint flags);
        private readonly string directory, config;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 8192 };
        public Preferences Values { get; private set; }
        public BitmapSource Picture { get; private set; }
        public string Notice { get; private set; }

        public SettingsStore(string dir)
        {
            directory = dir; config = Path.Combine(dir, "settings.json");
            Values = new Preferences();
            if (File.Exists(config))
                try
                {
                    if (new FileInfo(config).Length > 8192) throw new InvalidDataException();
                    var copy = serializer.Deserialize<Preferences>(File.ReadAllText(config, Encoding.UTF8));
                    if (copy == null || copy.Minutes < 1 || copy.Minutes > 120) throw new InvalidDataException();
                    Values = copy;
                }
                catch (Exception) { Notice = "设置文件不可用，已采用默认设置。"; }
            if (!String.IsNullOrEmpty(Values.Picture))
            {
                try
                {
                    string file = CachePath(Values.Picture);
                    using (var stream = new MemoryStream(Pictures.Read(file))) Picture = Pictures.Decode(stream);
                }
                catch (Exception)
                {
                    Notice = "上次的图片无法读取，已改用内置风景图。";
                    Values.Picture = ""; Values.Name = "";
                }
            }
            if (Picture == null) Picture = Pictures.Default();
        }
        public string Label
        {
            get { return String.IsNullOrEmpty(Values.Picture) ? "月下松岛" : Values.Name; }
        }
        public static string DefaultFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StillFrame"); }
        }
        private string CachePath(string key)
        {
            Guid guid;
            if (!Guid.TryParseExact(key,"N",out guid)) throw new InvalidDataException();
            return Path.Combine(directory, "photo-" + guid.ToString("N") + ".img");
        }
        public void Commit(Preferences next)
        {
            if (next.Minutes < 1 || next.Minutes > 120) throw new ArgumentOutOfRangeException("minutes");
            Directory.CreateDirectory(directory);
            string pending = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(pending, serializer.Serialize(next), new UTF8Encoding(false));
                // Both files live in the same per-user directory. An atomic rename
                // doesn't need the extra ACL merging rights required by ReplaceFile.
                const uint replaceExisting = 1, writeThrough = 8;
                if (!MoveFileEx(pending, config, replaceExisting | writeThrough))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                Values = next;
                Notice = null;
            }
            finally
            {
                try { if (File.Exists(pending)) File.Delete(pending); } catch (IOException) { }
            }
        }

        public void Select(string source)
        {
            Preferences copy = Values.Copy();
            string old = Values.Picture;
            BitmapSource decoded;
            if (source == null)
            {
                decoded = Pictures.Default();
                copy.Picture = ""; copy.Name = "";
            }
            else
            {
                byte[] bytes = Pictures.Read(source);
                using (var stream = new MemoryStream(bytes)) decoded = Pictures.Decode(stream);
                copy.Name = Path.GetFileName(source);
                copy.Picture = Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(directory);
                try { File.WriteAllBytes(CachePath(copy.Picture), bytes); }
                catch { CleanImage(copy.Picture); throw; }
            }
            try { Commit(copy); }
            catch
            {
                CleanImage(copy.Picture);
                throw;
            }
            Picture = decoded;
            CleanImage(old);
        }
        private void CleanImage(string key)
        {
            if (!String.IsNullOrEmpty(key))
                try { File.Delete(CachePath(key)); } catch (Exception) { }
        }
    }

    internal static class LoginStart
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "StillFrame";
        public static string Command
        {
            get { return "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray"; }
        }
        public static bool Enabled
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key,false))
                        return k != null && String.Equals(k.GetValue(Name) as string, Command,
                            StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception) { return false; }
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (value) k.SetValue(Name, Command, RegistryValueKind.String);
                    else k.DeleteValue(Name, false);
                }
            }
        }
    }
}
