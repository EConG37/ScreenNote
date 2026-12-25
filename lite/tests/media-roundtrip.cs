using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenNote;
using Drawing = System.Drawing;

internal static class MediaRoundtrip
{
    private static readonly Assembly AppAssembly = typeof(MainWindow).Assembly;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;

    [STAThread]
    private static int Main(string[] args)
    {
        NativeErrors.SuppressDialogs();
        var directory = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source-with-audio.mp4");
            Fixture(source, true);
            Check(Tracks(source).Contains("soun"), "Fixture contains an audio track");
            var sourceType = AppAssembly.GetType("ScreenNote.RecordSource")!;
            using var opened = (IDisposable)sourceType.GetMethod("Open", PrivateStatic)!.Invoke(null, new object[] { source })!;
            var poster = (BitmapSource)sourceType.GetProperty("Poster", PrivateInstance)!.GetValue(opened)!;
            var top = Pixel(poster, 16, 12); var bottom = Pixel(poster, 16, 84);
            Check(top[2] > top[0] + 80 && bottom[0] > bottom[2] + 80, "Video preview preserves top and bottom orientation");
            var crop = new Int32Rect(8, 8, 96, 64);
            var editor = typeof(RecordEditorWindow);
            for (var index = 0; index < 3; index++)
            {
                var output = Path.Combine(directory, "edited-" + index + ".mp4");
                editor.GetMethod("ExportVideo", PrivateStatic)!.Invoke(null, new object?[] {source, output, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(1.25), crop, 30, 1, null});
                var tracks = Tracks(output);
                Check(tracks.Contains("vide") && tracks.Contains("soun"), "Trimmed MP4 retains both video and audio, pass " + (index + 1));
                using var exported = (IDisposable)sourceType.GetMethod("Open", PrivateStatic)!.Invoke(null, new object[] { output })!;
                var size = (System.Drawing.Size)sourceType.GetProperty("Size", PrivateInstance)!.GetValue(exported)!;
                var duration = (TimeSpan)sourceType.GetProperty("Duration", PrivateInstance)!.GetValue(exported)!;
                Check(size.Width == 96 && size.Height == 64, "MP4 spatial crop is applied");
                Check(Math.Abs(duration.TotalSeconds - 1) < .1, "MP4 temporal trim keeps one second");
            }
            foreach (var speed in new[] { 2, 4, 8 })
            {
                var output = Path.Combine(directory, "edited-speed-" + speed + ".mp4");
                editor.GetMethod("ExportVideo", PrivateStatic)!.Invoke(null, new object?[]
                    {source, output, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(1.25), crop, 30, speed, null});
                Check(Tracks(output).SetEquals(new[] { "vide", "soun" }), speed + "× MP4 retains video and audio");
                using var exported = (IDisposable)sourceType.GetMethod("Open", PrivateStatic)!.Invoke(null, new object[] { output })!;
                var duration = (TimeSpan)sourceType.GetProperty("Duration", PrivateInstance)!.GetValue(exported)!;
                Check(Math.Abs(duration.TotalSeconds - 1.0 / speed) < .08, speed + "× MP4 shortens the complete clip");
            }
            var gif = Path.Combine(directory, "edited.gif");
            editor.GetMethod("ExportGif", PrivateStatic)!.Invoke(null, new object?[] {source, gif, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(1.25), crop, 15, 10L * 1024 * 1024, 1, null});
            using (var stream = File.OpenRead(gif))
            {
                var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(decoder.Frames.Count is >= 1 and <= 16, "Static recordings delta-encode into a compact one-second GIF");
                Check(decoder.Frames[0].PixelWidth == 96 && decoder.Frames[0].PixelHeight == 64, "GIF spatial crop is applied");
                Check(Math.Abs(GifCentiseconds(decoder) - 100) <= 2, "GIF timing keeps one second of playback");
            }
            foreach (var speed in new[] { 2, 4, 8 })
            {
                var output = Path.Combine(directory, "edited-speed-" + speed + ".gif");
                editor.GetMethod("ExportGif", PrivateStatic)!.Invoke(null, new object?[]
                    {source, output, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(1.25), crop, 15, 10L * 1024 * 1024, speed, null});
                using var stream = File.OpenRead(output);
                var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(decoder.Frames.Count >= 1, speed + "× GIF writes at least one frame");
                Check(Math.Abs(GifCentiseconds(decoder) - 100.0 / speed) <= 1, speed + "× GIF shortens frame delays to the expected duration");
            }
            var busy = Path.Combine(directory, "busy-noise.gif");
            NoiseGif(busy);
            var busyGif = Path.Combine(directory, "busy-tiny.gif");
            editor.GetMethod("ExportGif", PrivateStatic)!.Invoke(null, new object?[]
                {busy, busyGif, TimeSpan.Zero, TimeSpan.FromSeconds(1), new Int32Rect(0, 0, 128, 96), 15, 100_000, 1, null});
            using (var stream = File.OpenRead(busyGif))
            {
                var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(decoder.Frames.Count <= 11, "Busy GIF export lowers the frame rate to reach the target");
                Check(decoder.Frames.Count < 2 || decoder.Frames[1].PixelWidth > 64, "Busy GIF delta frames cover the full changed width");
                Check(Math.Abs(GifCentiseconds(decoder) - 100) <= 10, "Busy GIF keeps one second of playback");
            }
            Check(new FileInfo(busyGif).Length <= 100_000, "Busy GIF export meets the reduced target");
            var safeSeconds = Convert.ToInt32(editor.GetMethod("GifSafeSeconds", PrivateStatic)!.Invoke(null,
                new object[] { 10L * 1024 * 1024, 15 }));
            Check(safeSeconds == 30, "Ten MB target advises about 30 seconds");
            safeSeconds = Convert.ToInt32(editor.GetMethod("GifSafeSeconds", PrivateStatic)!.Invoke(null,
                new object[] { 20L * 1024 * 1024, 15 }));
            Check(safeSeconds == 60, "Twenty MB target advises about 60 seconds");
            var silent = Path.Combine(directory, "silent.mp4");
            Fixture(silent, false);
            var silentOutput = Path.Combine(directory, "silent-edited.mp4");
            editor.GetMethod("ExportVideo", PrivateStatic)!.Invoke(null, new object?[] {silent, silentOutput, TimeSpan.Zero, TimeSpan.FromSeconds(1), crop, 24, 1, null});
            Check(Tracks(silentOutput).SetEquals(new[] { "vide" }), "Silent recordings export without a fabricated audio track");
            var reader = sourceType.GetField("_mp4", PrivateInstance)!.GetValue(opened)!;
            foreach (var second in new[] { .9, .1, 1.5, 0.0 })
                Check(reader.GetType().GetMethod("ReadAt", PrivateInstance)!.Invoke(reader, new object[] {TimeSpan.FromSeconds(second)}) is BitmapSource, "Repeated forward/backward seeks remain usable");
            CheckUnalignedFrames(directory, sourceType, editor);
            CheckDeltaGifAccuracy(directory, sourceType, editor);
            File.WriteAllText(Path.Combine(directory, "result.txt"), "PASS: " + _checks + " media round-trip checks.");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "failure.txt"), error.ToString());
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void CheckUnalignedFrames(string directory, Type sourceType, Type editor)
    {
        const int width = 1018, height = 604;
        var source = Path.Combine(directory, "unaligned.mp4");
        Fixture(source, true, width, height);
        var open = sourceType.GetMethod("Open", PrivateStatic)!;
        var poster = sourceType.GetProperty("Poster", PrivateInstance)!;
        using (var recording = (IDisposable)open.Invoke(null, new object[] { source })!)
            CheckPattern((BitmapSource)poster.GetValue(recording)!, 0, 0, "Unaligned source decodes without shifted rows");

        foreach (var crop in new[] { new Int32Rect(0, 0, width, height), new Int32Rect(16, 12, 958, 574) })
        {
            var output = Path.Combine(directory, "unaligned-" + crop.Width + ".mp4");
            editor.GetMethod("ExportVideo", PrivateStatic)!.Invoke(null,
                new object?[] { source, output, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(1.25), crop, 30, 1, null });
            using var exported = (IDisposable)open.Invoke(null, new object[] { output })!;
            var frame = (BitmapSource)poster.GetValue(exported)!;
            Check(frame.PixelWidth == crop.Width && frame.PixelHeight == crop.Height && Tracks(output).Contains("soun"),
                "Unaligned export preserves requested dimensions and audio: " + crop.Width);
            CheckPattern(frame, crop.X, crop.Y, "Unaligned export preserves pixel positions: " + crop.Width);
        }

        static void CheckPattern(BitmapSource frame, int offsetX, int offsetY, string description)
        {
            foreach (var y in new[] { 40, 180, 270, 350, 440, 560 })
            {
                var left = Pixel(frame, width / 2 - 16 - offsetX, y - offsetY);
                var right = Pixel(frame, width / 2 + 16 - offsetX, y - offsetY);
                var channel = y < height / 2 ? 2 : 0;
                Check(left[channel] > 200 && left[2 - channel] < 45 && left[1] < 45
                    && right[1] > 200 && right[0] < 45 && right[2] < 45, description + ", row " + y);
            }
        }
    }

    private static void CheckDeltaGifAccuracy(string directory, Type sourceType, Type editor)
    {
        var exportGif = editor.GetMethod("ExportGif", PrivateStatic)!;
        var writerType = AppAssembly.GetType("ScreenNote.AnimatedGifWriter")!;
        var append = writerType.GetMethod("Append", PrivateInstance)!;

        void WriteFrames(string path, int width, int height, int count, int delayCs, Action<int, byte[]> draw)
        {
            using var stream = File.Create(path);
            var writer = (IDisposable)Activator.CreateInstance(writerType, PrivateInstance, null, new object[] { stream, width, height }, null)!;
            try
            {
                var pixels = new byte[width * height * 4];
                for (var frame = 0; frame < count; frame++)
                {
                    draw(frame, pixels);
                    var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
                    image.Freeze();
                    append.Invoke(writer, new object[] { image, delayCs, 256, 0, 0 });
                }
            }
            finally { writer.Dispose(); }
        }

        static void Fill(byte[] pixels, int width, int height, int rx, int ry, int rw, int rh, byte r, byte g, byte b)
        {
            for (var y = Math.Max(0, ry); y < Math.Min(height, ry + rh); y++)
            for (var x = Math.Max(0, rx); x < Math.Min(width, rx + rw); x++)
            {
                var index = (y * width + x) * 4;
                pixels[index] = b; pixels[index + 1] = g; pixels[index + 2] = r; pixels[index + 3] = 255;
            }
        }

        // 1. Even-dimension GIF (no resize in step 0 -> Indexed8 source): white block in center/right disappears.
        var evenSource = Path.Combine(directory, "even-modal-source.gif");
        WriteFrames(evenSource, 400, 200, 6, 10, (frame, pixels) =>
        {
            Fill(pixels, 400, 200, 0, 0, 400, 200, 30, 40, 60);
            if (frame < 2) Fill(pixels, 400, 200, 150, 40, 180, 120, 255, 255, 255);
            else Fill(pixels, 400, 200, 150, 40, 180, 120, 40, 190, 90);
        });
        var evenOutput = Path.Combine(directory, "even-modal-export.gif");
        Task.Run(() => exportGif.Invoke(null, new object?[]
            { evenSource, evenOutput, TimeSpan.Zero, TimeSpan.FromSeconds(0.6), new Int32Rect(0, 0, 400, 200), 15, 10L * 1024 * 1024, 1, null })).GetAwaiter().GetResult();
        using (var image = Drawing.Image.FromFile(evenOutput))
        {
            var count = image.GetFrameCount(Drawing.Imaging.FrameDimension.Time);
            Check(count >= 2, "Even-dimension Indexed8 GIF updates past frame 0");
            image.SelectActiveFrame(Drawing.Imaging.FrameDimension.Time, count - 1);
            using var last = new Drawing.Bitmap(image);
            var center = last.GetPixel(220, 100);
            var right = last.GetPixel(310, 100);
            Check(center.G > 150 && center.R < 80 && right.G > 150 && right.R < 80,
                "Even-dimension GIF updates center and right three-quarters without leaving a stuck white block");
        }

        // 2. Re-opening the delta-encoded GIF in RecordSource composites sub-frames to full canvas dimensions.
        var open = sourceType.GetMethod("Open", PrivateStatic)!;
        var preview = sourceType.GetMethod("PreviewGifFrame", PrivateInstance)!;
        var read = sourceType.GetMethod("Read", PrivateInstance)!;
        using (var reopened = (IDisposable)open.Invoke(null, new object[] { evenOutput })!)
        {
            var lastPreview = (BitmapSource)preview.Invoke(reopened, new object[] { TimeSpan.FromSeconds(0.5) })!;
            Check(lastPreview.PixelWidth == 400 && lastPreview.PixelHeight == 200,
                "RecordSource composites delta GIF preview frames to full canvas size");
            var bg = Pixel(lastPreview, 20, 20);
            var center = Pixel(lastPreview, 220, 100);
            Check(bg[2] < 60 && bg[0] > 40 && center[1] > 150 && center[2] < 80,
                "RecordSource delta GIF preview retains static background and updated center");
            BitmapSource? trimmedFrame = null;
            read.Invoke(reopened, new object[]
            {
                TimeSpan.FromSeconds(0.35), TimeSpan.FromSeconds(0.6),
                (Func<BitmapSource, TimeSpan, bool>)((frame, _) => { trimmedFrame = frame; return true; })
            });
            Check(trimmedFrame != null && trimmedFrame.PixelWidth == 400 && trimmedFrame.PixelHeight == 200,
                "RecordSource.Read composites delta GIF frames even when trimmed past frame 0");
            var trimmedCenter = Pixel(trimmedFrame!, 220, 100);
            Check(trimmedCenter[1] > 150 && trimmedCenter[2] < 80,
                "RecordSource.Read preserves composited center pixels after trimming");
        }

        // 3. Slow fade-out of a white center block (<= tolerance 8 per frame) while another region moves.
        var fadeSource = Path.Combine(directory, "fade-modal-source.gif");
        WriteFrames(fadeSource, 320, 200, 48, 7, (frame, pixels) =>
        {
            Fill(pixels, 320, 200, 0, 0, 320, 200, 30, 40, 60);
            Fill(pixels, 320, 200, 12 + frame, 20, 12, 12, 230, 190, 40);
            var step = Math.Min(45, frame);
            var r = (byte)(255 - step * 5);
            var g = (byte)(255 - step * 4);
            var b = (byte)(255 - step * 4);
            Fill(pixels, 320, 200, 110, 50, 100, 100, r, g, b);
        });
        var fadeOutput = Path.Combine(directory, "fade-modal-export.gif");
        Task.Run(() => exportGif.Invoke(null, new object?[]
            { fadeSource, fadeOutput, TimeSpan.Zero, TimeSpan.FromSeconds(3.3), new Int32Rect(0, 0, 320, 200), 15, 10L * 1024 * 1024, 1, null })).GetAwaiter().GetResult();
        using (var image = Drawing.Image.FromFile(fadeOutput))
        {
            image.SelectActiveFrame(Drawing.Imaging.FrameDimension.Time, image.GetFrameCount(Drawing.Imaging.FrameDimension.Time) - 1);
            using var last = new Drawing.Bitmap(image);
            var center = last.GetPixel(160, 100);
            Check(center.R < 70 && center.G < 110 && center.B < 110,
                "Tolerated delta export tracks canvas pixels so slow fades do not leave a stuck white block");
        }

        // 4. Odd-dimension GIF exported on a background thread (exercises GDI+ scaling path).
        var oddSource = Path.Combine(directory, "odd-scale-source.gif");
        WriteFrames(oddSource, 301, 201, 5, 10, (frame, pixels) =>
        {
            Fill(pixels, 301, 201, 0, 0, 301, 201, 25, 35, 55);
            Fill(pixels, 301, 201, 100 + frame * 25, 60, 60, 60, 230, 70, 50);
        });
        var oddOutput = Path.Combine(directory, "odd-scale-export.gif");
        Task.Run(() => exportGif.Invoke(null, new object?[]
            { oddSource, oddOutput, TimeSpan.Zero, TimeSpan.FromSeconds(0.5), new Int32Rect(0, 0, 301, 201), 15, 10L * 1024 * 1024, 1, null })).GetAwaiter().GetResult();
        using (var image = Drawing.Image.FromFile(oddOutput))
        {
            Check(image.Width == 300 && image.Height == 200, "Odd-dimension GIF scales cleanly to even output size");
            image.SelectActiveFrame(Drawing.Imaging.FrameDimension.Time, image.GetFrameCount(Drawing.Imaging.FrameDimension.Time) - 1);
            using var last = new Drawing.Bitmap(image);
            var moved = last.GetPixel(220, 90);
            var oldPos = last.GetPixel(110, 90);
            Check(moved.R > 180 && moved.B < 90 && oldPos.R < 60 && oldPos.B < 90,
                "Scaled background GIF export preserves updated positions cleanly");
        }
    }

    private static void Fixture(string path, bool audio, int width = 128, int height = 96)
    {
        var type = AppAssembly.GetType("ScreenNote.Mp4Writer")!;
        var writer = (IDisposable)Activator.CreateInstance(type, PrivateInstance, null, new object[] {path, width, height, 30, audio ? 48000 : 0, 24000}, null)!;
        try
        {
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(Brushes.Red, null, new Rect(0, 0, width, height / 2));
                draw.DrawRectangle(Brushes.Blue, null, new Rect(0, height / 2, width, height / 2));
                draw.DrawRectangle(Brushes.Lime, null, new Rect(width / 2, 0, width / 2, height));
            }
            var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); frame.Render(visual); frame.Freeze();
            var video = type.GetMethod("WriteVideoFrame", PrivateInstance, null, new[] {typeof(BitmapSource), typeof(long), typeof(long)}, null)!;
            var sound = type.GetMethod("WriteAudioPcm", PrivateInstance)!;
            for (var index = 0; index < 60; index++)
            {
                var time = index * TimeSpan.TicksPerSecond / 30;
                var next = (index + 1L) * TimeSpan.TicksPerSecond / 30;
                video.Invoke(writer, new object[] {frame, time, next - time});
                if (audio)
                {
                    var pcm = new byte[1600 * 4];
                    for (var sample = 0; sample < 1600; sample++)
                    {
                        var value = (short)(Math.Sin(2 * Math.PI * 440 * (index * 1600L + sample) / 48000) * 10000);
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sample * 4), value);
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sample * 4 + 2), value);
                    }
                    sound.Invoke(writer, new object[] {pcm, time, next - time});
                }
            }
            type.GetMethod("Complete", PrivateInstance)!.Invoke(writer, null);
        }
        finally { writer.Dispose(); writer.Dispose(); }
    }

    private static void NoiseGif(string path)
    {
        var random = new Random(20261114);
        var pixels = new byte[128 * 96 * 4];
        var writerType = AppAssembly.GetType("ScreenNote.AnimatedGifWriter")!;
        var stream = File.Create(path);
        var writer = Activator.CreateInstance(writerType, PrivateInstance, null, new object[] { stream, 128, 96 }, null)!;
        try
        {
            var append = writerType.GetMethod("Append", PrivateInstance)!;
            for (var frame = 0; frame < 30; frame++)
            {
                random.NextBytes(pixels);
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                var image = BitmapSource.Create(128, 96, 96, 96, PixelFormats.Bgra32, null, pixels, 128 * 4);
                image.Freeze();
                append.Invoke(writer, new object[] { image, 10, 256, 0, 0 });
            }
        }
        finally { ((IDisposable)writer).Dispose(); stream.Dispose(); }
    }

    private static int GifCentiseconds(GifBitmapDecoder decoder)
    {
        var total = 0;
        foreach (var frame in decoder.Frames)
            total += Convert.ToInt32(((BitmapMetadata)frame.Metadata).GetQuery("/grctlext/Delay"));
        return total;
    }

    private static HashSet<string> Tracks(string path)
    {
        var bytes = File.ReadAllBytes(path); var result = new HashSet<string>();
        void Walk(int start, int end)
        {
            for (var offset = start; offset + 8 <= end;)
            {
                var size = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
                if (size < 8 || offset + size > end) break;
                var kind = Encoding.ASCII.GetString(bytes, offset + 4, 4);
                if (kind == "hdlr" && size >= 20) result.Add(Encoding.ASCII.GetString(bytes, offset + 16, 4));
                if (kind is "moov" or "trak" or "mdia") Walk(offset + 8, offset + size);
                offset += size;
            }
        }
        Walk(0, bytes.Length); return result;
    }

    private static byte[] Pixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4]; new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0); return pixel;
    }
    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + ++_checks + ": " + description);
    }
}
