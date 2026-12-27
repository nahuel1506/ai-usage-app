namespace QuotaLab.Core.Models;

/// <summary>
/// Tracks current page index and coherent page size for any paginated table, card grid, or list.
/// Pure non-UI state model.
/// </summary>
internal sealed class PaginatorState(int defaultPageSize)
{
    public int Page { get; set; }
    public int PageSize { get; set; } = defaultPageSize;
    public int FirstItemIndex => Page * Math.Max(1, PageSize);

    public void Reset() => Page = 0;

    public (T[] Items, int TotalPages) Slice<T>(IReadOnlyList<T> source, int skip = 0)
    {
        var size = Math.Max(1, PageSize);
        skip = Math.Clamp(skip, 0, source.Count);
        var total = source.Count - skip;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)size));
        Page = Math.Clamp(Page, 0, totalPages - 1);
        if (total == 0) return ([], 1);
        var start = FirstItemIndex;
        var take = Math.Min(size, total - start);
        var slice = new T[take];
        for (var i = 0; i < take; i++) slice[i] = source[skip + start + i];
        return (slice, totalPages);
    }
}
