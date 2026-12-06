namespace QuotaLab.Presentation.Shared;

/// <summary>
/// Lightweight, zero-allocation re-entrancy guard replacing ad-hoc <c>bool updating*</c> try/finally flags.
/// Supports nested scopes cleanly via depth counting.
/// </summary>
internal sealed class ReentrancyGuard
{
    private int depth;

    internal bool IsActive => depth > 0;

    internal Scope Enter()
    {
        depth++;
        return new Scope(this);
    }

    internal readonly struct Scope(ReentrancyGuard owner) : IDisposable
    {
        public void Dispose() => owner.depth = Math.Max(0, owner.depth - 1);
    }
}
