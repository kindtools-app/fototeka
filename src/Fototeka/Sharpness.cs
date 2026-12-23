namespace Fototeka;

/// <summary>
/// How sharp a photo is, to pick the best shot of a series (Similar.cs). Only shots of the same scene are compared, so a
/// simple measure is enough: the variance of the Laplacian (how strongly neighbouring pixels differ).
/// </summary>
public static class Sharpness
{
    const int Tiles = 8;

    /// <summary>
    /// The mean of the sharpest quarter of an 8×8 grid (a portrait's soft background says nothing about the face),
    /// lowered by the part of the picture that is burnt out or black.
    /// </summary>
    public static double Score(byte[] gray, int w, int h)
    {
        if (w < Tiles * 4 || h < Tiles * 4 || gray.Length < w * h) return 0;
        var v = new double[Tiles * Tiles];
        for (int ty = 0; ty < Tiles; ty++)
            for (int tx = 0; tx < Tiles; tx++)
            {
                int x0 = Math.Max(1, tx * w / Tiles), x1 = Math.Min(w - 1, (tx + 1) * w / Tiles);
                int y0 = Math.Max(1, ty * h / Tiles), y1 = Math.Min(h - 1, (ty + 1) * h / Tiles);
                long sum = 0, sq = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0, i = y * w + x0; x < x1; x++, i++)
                    {
                        int l = 4 * gray[i] - gray[i - 1] - gray[i + 1] - gray[i - w] - gray[i + w];
                        sum += l;
                        sq += l * l;
                    }
                double n = (x1 - x0) * (double)(y1 - y0), mean = sum / n;
                v[ty * Tiles + tx] = sq / n - mean * mean;
            }
        long clipped = 0;
        for (int i = 0; i < w * h; i++) if (gray[i] is <= 2 or >= 253) clipped++;
        return v.OrderDescending().Take(v.Length / 4).Average() * (1 - clipped / (double)(w * h));
    }
}
