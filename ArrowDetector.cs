using OpenCvSharp;

record struct Reading(int? Degrees, double Match)
{
    public string Direction => DirectionFor(3);
    public string DirectionFor(int tolerance) => Degrees switch
    {
        null => "인식 불가",
        180 => "후방",
        int angle when Math.Abs(angle) <= tolerance => "정면",
        < 0 => "왼쪽",
        _ => "오른쪽"
    };
}

// Coordinates and sprite size are calibrated to the 1920 x 1008 recording.
// Pixel centers lie at integer indices. The pivot is slightly above the centroid.
sealed class ArrowDetector
{
    public const int X = 980, Y = 182;
    const int Side = 48;
    const double MinMatch = 0.82;
    readonly byte[][] templates = new byte[360][];
    readonly int[] areas = new int[360];

    public ArrowDetector(bool centerOnMass = false)
    {
        // The concave notch distinguishes the tail from the tip, even near 180°.
        for (int a = 0; a < 360; a++)
        {
            var (s, c) = Math.SinCos(a * Math.PI / 180);
            var mask = templates[a] = new byte[Side * Side];
            for (int i = 0; i < mask.Length; i++)
            {
                double dx = i % Side - Side / 2 + 0.5, dy = i / Side - Side / 2;
                // Live candidates are aligned by centroid, not the fixed UI pivot.
                double x = Math.Abs(dx * c + dy * s), y = -dx * s + dy * c + (centerOnMass ? 2.28 : 0);
                if (y >= -18.25 + x * 35.75 / 15.35 && y <= 7.6 + x * 9.9 / 15.35)
                {
                    mask[i] = 1;
                    areas[a]++;
                }
            }
        }
    }

    public Reading Measure(Mat frame)
    {
        using var roi = new Mat(frame, new Rect(X - Side / 2, Y - Side / 2, Side, Side));
        using var hsv = new Mat();
        using var mask = new Mat();
        Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(9, 90, 132), new Scalar(38, 255, 255), mask);
        return MatchMask(mask);
    }

    public Reading MatchMask(Mat mask)
    {
        if (mask.Width != Side || mask.Height != Side || mask.Type() != MatType.CV_8UC1)
            throw new ArgumentException("Expected a 48x48 binary mask.");
        using var pixels = new Mat();
        Cv2.FindNonZero(mask, pixels);
        if (pixels.Empty()) return new(null, 0);
        Span<int> offsets = stackalloc int[pixels.Rows];
        for (int i = 0; i < pixels.Rows; i++)
        {
            var p = pixels.At<OpenCvSharp.Point>(i);
            offsets[i] = p.Y * Side + p.X;
        }

        Span<double> scores = stackalloc double[360];
        int best = 0;
        for (int a = 0; a < 360; a++)
        {
            var template = templates[a];
            int overlap = 0;
            foreach (int i in offsets) overlap += template[i];
            scores[a] = 2.0 * overlap / (areas[a] + offsets.Length); // Sørensen–Dice
            if (scores[a] > scores[best]) best = a;
        }
        if (scores[best] < MinMatch) return new(null, scores[best]);

        // Fit the local peak across neighboring templates to reduce rasterization jitter.
        double left = scores[(best + 356) % 360], right = scores[(best + 4) % 360];
        double curvature = 2 * scores[best] - left - right;
        double delta = curvature > 0 ? 2 * (right - left) / curvature : 0;
        int angle = (int)Math.Round(best + delta);
        return new((angle + 539) % 360 - 179, scores[best]);
    }
}
