namespace DisplayCore.Application.Presentation;

// Immutable drag geometry: animated rows must never feed back into hit testing.
public sealed class ProfileReorderLayout
{
    private readonly double[] _heights;
    private readonly double[] _tops;
    private readonly double _spacing;

    public ProfileReorderLayout(IReadOnlyList<double> heights, double spacing)
    {
        if (heights.Count == 0 || heights.Any(height => !double.IsFinite(height) || height <= 0)
            || !double.IsFinite(spacing) || spacing < 0)
            throw new ArgumentException("Drag rows must have finite positive heights and nonnegative spacing.");
        _heights = heights.ToArray();
        _spacing = spacing;
        _tops = new double[heights.Count];
        for (var index = 1; index < _tops.Length; index++)
            _tops[index] = _tops[index - 1] + _heights[index - 1] + spacing;
    }

    public int Destination(int source, double center) => ProfileOrderPreferences.InsertionIndex(center,
        Enumerable.Range(0, _heights.Length).Where(index => index != source)
            .Select(index => _tops[index] + _heights[index] / 2).ToArray());

    public ProfileReorderPreview Preview(int source, int destination)
    {
        if (source < 0 || source >= _heights.Length || destination < 0 || destination >= _heights.Length)
            throw new ArgumentOutOfRangeException(nameof(destination));
        var indices = Enumerable.Range(0, _heights.Length).ToList();
        indices.RemoveAt(source);
        indices.Insert(destination, source);
        var offsets = new double[_heights.Length];
        double top = 0, gapTop = 0;
        foreach (var index in indices)
        {
            if (index == source) gapTop = top;
            else offsets[index] = top - _tops[index];
            top += _heights[index] + _spacing;
        }
        return new(offsets, gapTop, _heights[source]);
    }
}

public sealed record ProfileReorderPreview(IReadOnlyList<double> Offsets, double GapTop, double GapHeight);
