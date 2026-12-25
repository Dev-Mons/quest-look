using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using OpenCvSharp;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("QuestLook <input.mp4> [output-directory]");
    Environment.ExitCode = 1;
    return;
}

string source = Path.GetFullPath(args[0]);
string folder = Directory.CreateDirectory(args.Length == 2 ? args[1] : "output").FullName;
string video = Path.Combine(folder, "quest-look.mp4");
string csv = Path.Combine(folder, "angles.csv");
if (new[] {video, csv}.Contains(source, StringComparer.OrdinalIgnoreCase))
    throw new ArgumentException("Choose a different output folder.");

var detector = new ArrowDetector();
var readings = new List<Reading>();
using var frame = new Mat();
double fps;
using (var capture = new VideoCapture(source, VideoCaptureAPIs.FFMPEG))
{
    if (!capture.IsOpened() || capture.FrameWidth != 1920 || capture.FrameHeight != 1008 ||
        !(capture.Fps > 0))
        throw new InvalidDataException("Expected a 1920x1008 constant-frame-rate recording.");
    fps = capture.Fps;
    while (capture.Read(frame))
        readings.Add(detector.Measure(frame));
    if (readings.Count == 0 || capture.FrameCount > readings.Count)
        throw new InvalidDataException($"Incomplete decode: {readings.Count} of {capture.FrameCount}");
}

using (var writer = new StreamWriter(csv, false, new UTF8Encoding(true)))
{
    writer.WriteLine("frame,time_sec,angle_deg,direction,dice");
    for (int i = 0; i < readings.Count; i++)
    {
        var r = readings[i];
        writer.WriteLine($"{i},{i/fps:F6},{r.Degrees},{r.Direction},{r.Match:F4}");
    }
}
Console.WriteLine($"Detected {readings.Count(r => r.Degrees.HasValue)}/{readings.Count}, " +
    $"Dice min {readings.Min(r => r.Match):F3}, mean {readings.Average(r => r.Match):F3}");

// Reopen the source so the chart can show past and future without retaining full frames.
using var board = new ReviewBoard(readings, fps);
using var replay = new VideoCapture(source, VideoCaptureAPIs.FFMPEG);
var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("FFMPEG_PATH") ?? "ffmpeg")
{
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
};
string codec = Environment.GetEnvironmentVariable("QUESTLOOK_ENCODER") ?? "libx264";
string temp = Path.Combine(folder, $"render-{Guid.NewGuid():N}.mp4");
foreach (var arg in new[] {
    "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pixel_format", "bgr24",
    "-video_size", $"{ReviewBoard.Width}x{ReviewBoard.Height}", "-framerate", fps.ToString(),
    "-i", "pipe:0", "-i", source, "-map", "0:v", "-map", "1:a:0?", "-c:a", "aac",
    "-c:v", codec, "-b:v", "10M", "-profile:v", "high", "-pix_fmt", "yuv420p",
    "-movflags", "+faststart", temp
}) start.ArgumentList.Add(arg);

using var encoder = Process.Start(start) ?? throw new IOException("Failed to start FFmpeg.");
var buffer = new byte[ReviewBoard.Width * ReviewBoard.Height * 3];
try
{
    using var input = encoder.StandardInput;
    for (int i = 0; i < readings.Count; i++)
    {
        if (!replay.Read(frame)) throw new InvalidDataException($"Missing frame {i}");
        using var image = board.Render(frame, i);
        if (i == Math.Min((int)(2.5 * fps), readings.Count - 1))
            image.Save(Path.Combine(folder, "preview.png"), ImageFormat.Png);
        var bits = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try { Marshal.Copy(bits.Scan0, buffer, 0, buffer.Length); }
        finally { image.UnlockBits(bits); }
        input.BaseStream.Write(buffer);
    }
}
finally
{
    encoder.WaitForExit();
}
if (encoder.ExitCode != 0) throw new IOException($"FFmpeg exited with {encoder.ExitCode}");
File.Move(temp, video, true);
Console.WriteLine(video);
