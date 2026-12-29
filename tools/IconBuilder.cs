using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Collections.Generic;

internal static class IconBuilder
{
    static byte[] Render(int size)
    {
        using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(image))
        using (var path = new GraphicsPath())
        using (var bg = new LinearGradientBrush(new Point(0, 0), new Point(80, 100),
               Color.FromArgb(46, 78, 140), Color.FromArgb(11, 25, 56)))
        using (var light = new SolidBrush(Color.FromArgb(255, 221, 161)))
        using (var pen = new Pen(Color.FromArgb(202, 224, 255), 5.5f))
        using (var stream = new MemoryStream())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 100f, size / 100f);
            path.AddArc(2, 2, 43, 43, 180, 90);
            path.AddArc(55, 2, 43, 43, 270, 90);
            path.AddArc(55, 55, 43, 43, 0, 90);
            path.AddArc(2, 55, 43, 43, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);
            path.Reset();
            path.AddBezier(47, 17, 13, 25, 26, 73, 57, 62);
            path.AddBezier(57, 62, 66, 59, 72, 51, 72, 43);
            path.AddBezier(72, 43, 53, 55, 33, 36, 47, 17);
            g.FillPath(light, path);
            pen.StartCap = pen.EndCap = LineCap.Round;
            g.DrawLine(pen, 25, 75, 75, 75);
            if (size >= 24) g.FillEllipse(Brushes.White, 62, 20, 7, 7);
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }
    static void Main()
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var images = new List<byte[]>();
        using (var writer = new BinaryWriter(File.Create(@"build\StillFrame.ico")))
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            foreach (int size in sizes)
            {
                var data = Render(size);
                images.Add(data);
                writer.Write((byte)size);
                writer.Write((byte)size);
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(data.Length);
                writer.Write(offset);
                offset += data.Length;
            }
            foreach (var data in images) writer.Write(data);
        }
    }
}
