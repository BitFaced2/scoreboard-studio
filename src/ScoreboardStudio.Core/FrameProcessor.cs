namespace ScoreboardStudio.Core;

public static class FrameProcessor
{
    public static VideoFrame Crop(VideoFrame input, Crop region)
    {
        region = region.Clamp();
        int x = Math.Min(input.Width - 1, (int)(region.X * input.Width));
        int y = Math.Min(input.Height - 1, (int)(region.Y * input.Height));
        int width = Math.Clamp((int)Math.Round(region.Width * input.Width), 1, input.Width - x);
        int height = Math.Clamp((int)Math.Round(region.Height * input.Height), 1, input.Height - y);
        var pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(input.Pixels, ((y + row) * input.Width + x) * 4, pixels, row * width * 4, width * 4);
        return new(width, height, pixels);
    }

    public static VideoFrame Process(VideoFrame input, Crop region, Cleanup settings)
    {
        var crop = Crop(input, region);
        var s = settings.Validated();
        int w = crop.Width, h = crop.Height;
        var alpha = new byte[w * h];
        for (int i = 0; i < alpha.Length; i++)
        {
            int p = i * 4;
            int level = PixelIsolation.Level(crop.Pixels[p], crop.Pixels[p + 1], crop.Pixels[p + 2], s.Isolation);
            double mask = s.RemoveBackground ? Math.Clamp((level - s.Threshold) / (double)s.Softness, 0, 1) : 1;
            alpha[i] = (byte)Math.Round(mask * crop.Pixels[p + 3]);
        }
        var sourceAlpha = alpha;
        if (s.RemoveSpeckles && s.RemoveBackground)
        {
            var filtered = (byte[])alpha.Clone();
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int neighbors = 0;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h && alpha[(y + dy) * w + x + dx] > 32) neighbors++;
                if (neighbors < 2) filtered[y * w + x] = 0;
            }
            alpha = filtered;
        }
        double weight = s.StrokeWeight ?? s.Thickness;
        double smoothing = s.EdgeSmoothing ?? (s.Smooth ? 1 : 0);
        if (s.RemoveBackground)
        {
            // Repair before thickening, then soften the final silhouette. These
            // operations act on this frame only; clocks never retain older pixels.
            if (s.GapClosing > 0)
                alpha = CloseGaps(alpha, w, h, s.GapClosing);
            if (weight != 0)
                alpha = s.StrokeWeight.HasValue ? RoundWeight(alpha, w, h, weight) :
                    MorphMask(alpha, w, h, Math.Abs(s.Thickness), s.Thickness > 0);
            if (smoothing > 0)
                alpha = Blend(alpha, SmoothMask(alpha, w, h), smoothing);
        }
        var color = Convert.ToInt32(s.CustomColor[1..], 16);
        // NDI requires even widths; pad with transparency without distorting the crop.
        int outputWidth = (w + 1) & ~1;
        var output = new byte[outputWidth * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int source = (y * w + x) * 4, target = (y * outputWidth + x) * 4;
            // Expanded original-color edges borrow a foreground color instead of
            // making previously black background pixels opaque around the digit.
            if (s.Color == "Original" && alpha[y * w + x] > sourceAlpha[y * w + x])
            {
                int radius = (int)Math.Ceiling(Math.Max(0, weight)) + (int)Math.Ceiling(s.GapClosing) + (smoothing > 0 ? 1 : 0);
                byte strongest = sourceAlpha[y * w + x];
                for (int dy = -radius; dy <= radius && strongest < 255; dy++) for (int dx = -radius; dx <= radius; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    if (sourceAlpha[ny * w + nx] > strongest)
                    {
                        strongest = sourceAlpha[ny * w + nx];
                        source = (ny * w + nx) * 4;
                        if (strongest == 255) break;
                    }
                }
            }
            for (int c = 0; c < 3; c++)
            {
                int value = s.Color == "Original" ? crop.Pixels[source + c] : s.Color == "Custom" ? (color >> (8 * c)) & 255 : 255;
                output[target + c] = (byte)Math.Clamp((int)(value * s.Brightness), 0, 255);
            }
            output[target + 3] = alpha[y * w + x];
        }
        return new(outputWidth, h, output);
    }

    private static byte[] Blend(byte[] original, byte[] adjusted, double amount)
    {
        if (amount >= 1) return adjusted;
        var result = new byte[original.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = (byte)Math.Round(original[i] + (adjusted[i] - original[i]) * amount);
        return result;
    }

    private static byte[] RoundWeight(byte[] alpha, int w, int h, double weight)
    {
        double radius = Math.Abs(weight);
        int reach = (int)Math.Ceiling(radius);
        var kernel = new List<(int X, int Y, double Coverage)>();
        for (int y = -reach; y <= reach; y++) for (int x = -reach; x <= reach; x++)
        {
            // A soft circular boundary gives fractional weights without the
            // hard diagonal corners of a square dilation kernel.
            double coverage = Math.Clamp(radius + 1 - Math.Sqrt(x * x + y * y), 0, 1);
            if (coverage > 0 && (x != 0 || y != 0)) kernel.Add((x, y, coverage));
        }
        var result = (byte[])alpha.Clone();
        if (weight > 0)
        {
            // Spread the circular mask from stroke edges instead of searching a
            // full disk at every background pixel. An interior pixel cannot win
            // at another location: a neighbor at least as opaque is closer.
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                byte a = alpha[i];
                if (a == 0 || ((x == 0 || alpha[i-1] >= a) && (x == w-1 || alpha[i+1] >= a) &&
                               (y == 0 || alpha[i-w] >= a) && (y == h-1 || alpha[i+w] >= a))) continue;
                foreach (var tap in kernel)
                {
                    int nx = x + tap.X, ny = y + tap.Y;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int target = ny * w + nx;
                    if (result[target] < a)
                        result[target] = Math.Max(result[target], (byte)Math.Round(a * tap.Coverage));
                }
            }
            return result;
        }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            double value = alpha[y * w + x];
            foreach (var tap in kernel)
            {
                int nx = x + tap.X, ny = y + tap.Y;
                byte sample = nx >= 0 && nx < w && ny >= 0 && ny < h ? alpha[ny * w + nx] : (byte)0;
                value = Math.Min(value, 255 - (255 - sample) * tap.Coverage);
            }
            result[y * w + x] = (byte)Math.Round(value);
        }
        return result;
    }

    private static byte[] CloseGaps(byte[] alpha, int w, int h, double radius)
    {
        byte[] Close(int r)
        {
            if (r == 0) return alpha;
            var closed = MorphMask(MorphMask(alpha, w, h, r, true, true), w, h, r, false, true);
            // Closing must not remove valid segments, even at the crop boundary.
            for (int i = 0; i < closed.Length; i++) closed[i] = Math.Max(alpha[i], closed[i]);
            return closed;
        }
        int lower = (int)Math.Floor(radius), upper = (int)Math.Ceiling(radius);
        var low = Close(lower);
        return lower == upper ? low : Blend(low, Close(upper), radius - lower);
    }

    // Separable square dilation/erosion: preserves the legacy silhouette while
    // keeping the work linear in crop size and kernel width, rather than area.
    private static byte[] MorphMask(byte[] input, int w, int h, int radius, bool grow, bool clampEdges = false)
    {
        if (radius == 0) return input;
        var horizontal = new byte[input.Length];
        var result = new byte[input.Length];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            byte value = grow ? (byte)0 : (byte)255;
            for (int dx = -radius; dx <= radius; dx++)
            {
                int nx = x + dx;
                byte sample = clampEdges ? input[y * w + Math.Clamp(nx, 0, w - 1)] :
                    nx >= 0 && nx < w ? input[y * w + nx] : (byte)0;
                value = grow ? Math.Max(value, sample) : Math.Min(value, sample);
            }
            horizontal[y * w + x] = value;
        }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            byte value = grow ? (byte)0 : (byte)255;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int ny = y + dy;
                byte sample = clampEdges ? horizontal[Math.Clamp(ny, 0, h - 1) * w + x] :
                    ny >= 0 && ny < h ? horizontal[ny * w + x] : (byte)0;
                value = grow ? Math.Max(value, sample) : Math.Min(value, sample);
            }
            result[y * w + x] = value;
        }
        return result;
    }

    private static byte[] SmoothMask(byte[] alpha, int w, int h)
    {
        var result = new byte[alpha.Length];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int sum = 0;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                sum += alpha[Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)] *
                    (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1);
            result[y * w + x] = (byte)(sum / 16);
        }
        return result;
    }

}
