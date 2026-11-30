using AudioCutter;

static void Check(double duration, (double Start, double End)[] occupied, double? selectedEnd, (double Start, double End)? expected)
{
    var actual = FramePlacement.FindGap(duration, occupied, selectedEnd);
    if (actual.HasValue != expected.HasValue || (actual.HasValue &&
        (Math.Abs(actual.Value.Start - expected!.Value.Start) > 1e-8 || Math.Abs(actual.Value.End - expected.Value.End) > 1e-8)))
        throw new Exception($"Unexpected placement: {actual}; expected {expected}.");
    if (actual is { } range && occupied.Any(frame => range.Start < frame.End && range.End > frame.Start))
        throw new Exception("The new frame overlaps an existing frame.");
}
Check(10, [(0, 1), (3, 4)], 1, (1, 3));
Check(20, [(0, 1), (10, 12)], 1, (1, 6));
Check(10, [(0, 1), (1, 2), (5, 10)], 1, (2, 5));
Check(10, [(6, 10), (1, 3), (2, 5)], 3, (0, 1));
Check(10, [(3, 4), (5, 6)], null, (0, 3));
Check(10, [(0, 10)], 10, null);
Check(1, [(0, .99)], null, null);
Check(.01, [], null, null);
Check(10, [], null, (0, 5));
Console.WriteLine("Gap placement, limits, overlap handling, and no-space cases passed.");
