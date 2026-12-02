using System.Windows;

namespace Qinglan;

internal sealed class ThumbnailJob(PhotoItem item, int version, int edge, CancellationToken token) : IDisposable
{
    private readonly CancellationTokenSource _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
    public PhotoItem Item { get; } = item;
    public int Version { get; } = version;
    public int Edge { get; } = edge;
    public CancellationToken Token => _cancel.Token;
    public void Cancel() => _cancel.Cancel();
    public void Dispose() => _cancel.Dispose();
}

// Owned by the UI thread. Reflow preserves useful work; only obsolete jobs are canceled.
internal sealed class ThumbnailWorkSet
{
    private readonly Dictionary<string, ThumbnailJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<ThumbnailJob> Update(IEnumerable<PhotoItem> wanted, int version, int edge, CancellationToken token)
    {
        var items = wanted.ToArray(); var paths = items.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in _jobs.Values) if (!paths.Contains(old.Item.Path)) old.Cancel();
        var added = new List<ThumbnailJob>();
        foreach (var item in items)
        {
            if (_jobs.TryGetValue(item.Path, out var old))
            {
                if (!old.Token.IsCancellationRequested && old.Version == version && old.Edge >= edge) continue;
                old.Cancel();
            }
            var job = new ThumbnailJob(item, version, edge, token); _jobs[item.Path] = job; added.Add(job);
        }
        return added;
    }
    public bool Complete(ThumbnailJob job)
    {
        bool current = _jobs.TryGetValue(job.Item.Path, out var existing) && ReferenceEquals(existing, job);
        if (current) _jobs.Remove(job.Item.Path); job.Dispose(); return current;
    }
    public void Clear() { foreach (var job in _jobs.Values) job.Cancel(); _jobs.Clear(); }
    public static IEnumerable<WallEntry> Prioritize(IEnumerable<WallEntry> entries, double top, double height) => entries
        .OrderBy(e => e.Bounds.Bottom > top && e.Bounds.Top < top + height ? 0 : 1)
        .ThenBy(e => e.Bounds.Bottom > top && e.Bounds.Top < top + height ? e.Bounds.Top : Math.Min(Math.Abs(e.Bounds.Bottom - top), Math.Abs(e.Bounds.Top - top - height)))
        .ThenBy(e => e.Bounds.Left);
}
