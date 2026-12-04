namespace Pulse.Core.Clipboard;

/// <summary>One copied text. <see cref="Id"/> stays the same while the entry lives.</summary>
public sealed record ClipboardEntry(long Id, string Text, DateTime CopiedAt)
{
    /// <summary>The first few lines in one line: whitespace runs collapsed, cut at <paramref name="max"/> characters.</summary>
    public string Preview(int max = 160)
    {
        var sb = new System.Text.StringBuilder(Math.Min(Text.Length, max + 1));
        bool space = false;
        foreach (char c in Text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
            if (sb.Length > max) break;
        }
        return sb.Length > max ? sb.ToString(0, max).TrimEnd() + "…" : sb.ToString();
    }
}

/// <summary>
/// The texts copied recently, newest first, in memory only (nothing is written to disk). Copying
/// a text that is already listed moves it to the top. Thread-safe; <see cref="Changed"/> is
/// raised on the caller's thread with the new list.
/// </summary>
public sealed class ClipboardHistory
{
    /// <summary>Longer texts are not kept (a huge paste is rarely worth a slot).</summary>
    public const int MaxTextLength = 100_000;

    private readonly object _lock = new();
    private List<ClipboardEntry> _items = [];
    private int _capacity;
    private long _nextId = 1;
    private volatile bool _paused;

    public ClipboardHistory(int capacity) => _capacity = Math.Max(1, capacity);

    public event Action<IReadOnlyList<ClipboardEntry>>? Changed;

    public IReadOnlyList<ClipboardEntry> Items
    {
        get { lock (_lock) return _items; }
    }

    /// <summary>While paused, new copies are not recorded (the list stays).</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            Raise(Items);
        }
    }

    public int Capacity
    {
        get { lock (_lock) return _capacity; }
        set => Update(() =>
        {
            _capacity = Math.Max(1, value);
            return _items.Count > _capacity ? _items.Take(_capacity).ToList() : null;
        });
    }

    /// <returns>False when the text was not recorded (paused, empty or too long).</returns>
    public bool Add(string text, DateTime now)
    {
        if (_paused || string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength) return false;
        Update(() =>
        {
            var list = new List<ClipboardEntry>(Math.Min(_items.Count + 1, _capacity))
            {
                new(_nextId++, text, now),
            };
            foreach (var item in _items)
            {
                if (list.Count >= _capacity) break;
                if (!string.Equals(item.Text, text, StringComparison.Ordinal)) list.Add(item);
            }
            return list;
        });
        return true;
    }

    public void Remove(long id) => Update(() =>
        _items.Any(i => i.Id == id) ? _items.Where(i => i.Id != id).ToList() : null);

    public void Clear() => Update(() => _items.Count > 0 ? [] : null);

    /// <param name="change">Returns the new list, or null for "no change". Runs under the lock.</param>
    private void Update(Func<List<ClipboardEntry>?> change)
    {
        IReadOnlyList<ClipboardEntry> now;
        lock (_lock)
        {
            var next = change();
            if (next is null) return;
            _items = next;
            now = next;
        }
        Raise(now);
    }

    private void Raise(IReadOnlyList<ClipboardEntry> items)
    {
        var handlers = Changed;
        if (handlers is null) return;
        foreach (Action<IReadOnlyList<ClipboardEntry>> handler in handlers.GetInvocationList())
        {
            try { handler(items); }
            catch (Exception ex) { Log.Error("Clipboard subscriber failed", ex); }
        }
    }
}
