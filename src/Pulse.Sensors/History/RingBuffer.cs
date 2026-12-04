namespace Pulse.Sensors.History;

/// <summary>Fixed-size history of samples. Writes and copies are guarded by a lock (tiny, uncontended).</summary>
public sealed class RingBuffer
{
    private readonly float[] _items;
    private readonly object _gate = new();
    private int _next;
    private int _count;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new float[capacity];
    }

    public int Capacity => _items.Length;

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    public void Add(float value)
    {
        lock (_gate)
        {
            _items[_next] = value;
            _next = (_next + 1) % _items.Length;
            if (_count < _items.Length) _count++;
        }
    }

    /// <summary>
    /// Copies the newest <paramref name="destination"/>.Length samples, oldest first. When fewer
    /// samples exist, the start of the destination is filled with <see cref="float.NaN"/>.
    /// Returns how many real samples were copied.
    /// </summary>
    public int CopyLatest(Span<float> destination)
    {
        lock (_gate)
        {
            int take = Math.Min(destination.Length, _count);
            int pad = destination.Length - take;
            destination[..pad].Fill(float.NaN);
            int start = (_next - take + _items.Length) % _items.Length;
            for (int i = 0; i < take; i++)
                destination[pad + i] = _items[(start + i) % _items.Length];
            return take;
        }
    }

    public float Max(int lastN)
    {
        Span<float> tmp = stackalloc float[Math.Min(lastN, _items.Length)];
        int n = CopyLatest(tmp);
        float max = 0;
        foreach (var v in tmp[^n..]) if (v > max) max = v;
        return max;
    }
}
