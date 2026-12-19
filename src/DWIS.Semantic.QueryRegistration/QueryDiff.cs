using System.Collections.Immutable;

namespace DWIS.Semantic.QueryRegistration;

/// <summary>
/// What changed in a registered query's answer: the rows added and the rows removed (R-QR-1). A first answer
/// is a diff from nothing: every row is added. Rows are compared by value (<see cref="QueryRow"/>). The order
/// of the rows carries no meaning, except for a query with an ORDER BY (decision D-92): a change of its order
/// is a change too, reported as the full order in <see cref="Ordered"/>.
/// </summary>
public sealed class QueryDiff
{
    private QueryDiff(int queryId, ImmutableArray<string> variables, ImmutableArray<QueryRow> added, ImmutableArray<QueryRow> removed, ImmutableArray<QueryRow> ordered)
    {
        QueryId = queryId;
        Variables = variables;
        Added = added;
        Removed = removed;
        Ordered = ordered;
    }

    /// <summary>The registered query.</summary>
    public int QueryId { get; }

    /// <summary>The variables of the rows.</summary>
    public ImmutableArray<string> Variables { get; }

    /// <summary>The rows that are in the new answer and were not in the old one, in the order of the new answer.</summary>
    public ImmutableArray<QueryRow> Added { get; }

    /// <summary>The rows that were in the old answer and are not in the new one.</summary>
    public ImmutableArray<QueryRow> Removed { get; }

    /// <summary>
    /// All the rows of the new answer, in its order (the old server's pull request 12). Filled only for a query
    /// with an ORDER BY, and only when taking the removed rows out of the old answer and putting the added rows
    /// at its end would not give the new order: a change of order alone, or a new row that does not come last.
    /// Empty otherwise. A client that gets it replaces its whole list with it.
    /// </summary>
    public ImmutableArray<QueryRow> Ordered { get; }

    /// <summary>True when nothing changed: no row added or removed, and the order did not move.</summary>
    public bool IsEmpty => Added.IsEmpty && Removed.IsEmpty && Ordered.IsEmpty;

    /// <summary>
    /// The diff from an old answer (null: nothing, so a full snapshot) to a new one. With <paramref name="ordered"/>
    /// (the query has an ORDER BY), a change of order is reported too (<see cref="Ordered"/>).
    /// </summary>
    public static QueryDiff Between(int queryId, QueryRows? before, QueryRows after, bool ordered = false)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (before is null)
        {
            return new QueryDiff(queryId, after.Variables, after.Rows.Distinct().ToImmutableArray(), [], []);
        }

        var old = before.Rows.ToHashSet();
        var current = after.Rows.ToHashSet();
        var added = after.Rows.Where(r => !old.Contains(r)).Distinct().ToImmutableArray();
        var removed = before.Rows.Where(r => !current.Contains(r)).Distinct().ToImmutableArray();
        var fullOrder = ImmutableArray<QueryRow>.Empty;
        if (ordered)
        {
            // What a client that only applies Added and Removed holds: the old rows that stay, then the new ones.
            var simple = before.Rows.Where(current.Contains).Concat(added);
            if (!simple.SequenceEqual(after.Rows))
            {
                fullOrder = after.Rows;
            }
        }

        return new QueryDiff(queryId, after.Variables, added, removed, fullOrder);
    }
}

/// <summary>The outcome of a round: the non-empty diffs of the registered queries whose answer changed.</summary>
public sealed class RoundResult
{
    /// <summary>Creates the outcome.</summary>
    public RoundResult(IEnumerable<QueryDiff> diffs)
    {
        ArgumentNullException.ThrowIfNull(diffs);
        Diffs = [.. diffs];
    }

    /// <summary>Nothing changed, or nothing registered.</summary>
    public static RoundResult Empty { get; } = new([]);

    /// <summary>The diffs, one per query whose answer changed.</summary>
    public ImmutableArray<QueryDiff> Diffs { get; }
}
