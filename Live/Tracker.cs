using OpenCvSharp;

namespace QuestLook.Live;

record Detection(Reading Reading, Rect Bounds);

sealed class Tracker
{
    readonly ArrowDetector detector = new(centerOnMass: true);

    // Each isolated gold component supplies its own scale and centroid. No
    // direction from a previous frame is used when the indicator disappears.
    public Detection? Find(Mat bgra)
    {
        using var bgr = new Mat();
        using var hsv = new Mat();
        using var mask = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(9, 90, 132), new Scalar(38, 255, 255), mask);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centers);
        Detection? best = null;
        for (int id = 1; id < count; id++)
        {
            int area = stats.At<int>(id, 4);
            if (area is < 80 or > 6500) continue;
            var box = new Rect(stats.At<int>(id, 0), stats.At<int>(id, 1),
                               stats.At<int>(id, 2), stats.At<int>(id, 3));
            double scale = Math.Sqrt(area / 395.0);
            if (box.X == 0 || box.Y == 0 || box.Right == bgra.Width || box.Bottom == bgra.Height ||
                Math.Min(box.Width, box.Height) < 22 * scale ||
                Math.Max(box.Width, box.Height) > 42 * scale) continue;

            using var region = new Mat(labels, box);
            using var component = new Mat();
            Cv2.InRange(region, Scalar.All(id), Scalar.All(id), component);
            using var transform = Mat.FromArray(new double[,] {
                {1 / scale, 0, 23.5 - (centers.At<double>(id, 0) - box.X) / scale},
                {0, 1 / scale, 24 - (centers.At<double>(id, 1) - box.Y) / scale}
            });
            using var normalized = new Mat();
            Cv2.WarpAffine(component, normalized, transform, new Size(48, 48));
            Cv2.Threshold(normalized, normalized, 127, 255, ThresholdTypes.Binary);
            var reading = detector.MatchMask(normalized);
            if (reading.Degrees.HasValue && reading.Match >= 0.86 &&
                (best == null || reading.Match > best.Reading.Match))
                best = new(reading, box);
        }
        return best;
    }
}
