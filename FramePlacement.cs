namespace AudioCutter;

public static class FramePlacement
{
    public const double MinimumLength = .02;
    public const double MaximumLength = 5;
    private const double Epsilon = 1e-9;

    public static (double Start, double End)? FindGap(double duration, IEnumerable<(double Start, double End)> frames, double? selectedEnd)
    {
        if (!double.IsFinite(duration) || duration < MinimumLength) return null;
        var occupied = frames.Where(frame => double.IsFinite(frame.Start) && double.IsFinite(frame.End))
            .Select(frame => (Start: Math.Clamp(frame.Start, 0, duration), End: Math.Clamp(frame.End, 0, duration)))
            .Where(frame => frame.End > frame.Start)
            .OrderBy(frame => frame.Start).ThenBy(frame => frame.End);
        var gaps = new List<(double Start, double End)>();
        var cursor = 0d;
        foreach (var frame in occupied)
        {
            if (frame.Start - cursor + Epsilon >= MinimumLength) gaps.Add((cursor, frame.Start));
            cursor = Math.Max(cursor, frame.End);
        }
        if (duration - cursor + Epsilon >= MinimumLength) gaps.Add((cursor, duration));
        if (selectedEnd is double end && double.IsFinite(end))
        {
            foreach (var gap in gaps)
            {
                if (end + Epsilon >= gap.Start && end < gap.End && gap.End - end + Epsilon >= MinimumLength)
                    return (end, Math.Min(gap.End, end + MaximumLength));
            }
        }
        return gaps.Count == 0 ? null : (gaps[0].Start, Math.Min(gaps[0].End, gaps[0].Start + MaximumLength));
    }
}
