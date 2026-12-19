namespace DWIS.Semantic.QueryRegistration.Tests;

/// <summary>Rows are compared by value, in any order; a diff from nothing is a full snapshot.</summary>
public sealed class QueryDiffTests
{
    [Fact]
    public void Rows_are_equal_by_value_and_order_does_not_matter()
    {
        var before = new QueryRows(["s", "o"], [new QueryRow("urn:a", "1"), new QueryRow("urn:b", null)]);
        var after = new QueryRows(["s", "o"], [new QueryRow("urn:b", null), new QueryRow("urn:c", "3"), new QueryRow("urn:a", "1")]);
        var diff = QueryDiff.Between(7, before, after);
        diff.QueryId.Should().Be(7);
        diff.Variables.Should().Equal("s", "o");
        diff.Added.Should().ContainSingle().Which.Should().Be(new QueryRow("urn:c", "3"));
        diff.Removed.Should().BeEmpty();
        QueryDiff.Between(7, after, after).IsEmpty.Should().BeTrue();
        QueryDiff.Between(7, after, before).Removed.Should().ContainSingle().Which[0].Should().Be("urn:c");
    }

    [Fact]
    public void A_snapshot_is_a_diff_from_nothing_without_duplicate_rows()
    {
        var rows = new QueryRows(["s"], [new QueryRow("urn:a"), new QueryRow("urn:a"), new QueryRow("urn:b")]);
        var snapshot = QueryDiff.Between(1, null, rows);
        snapshot.Added.Should().HaveCount(2);
        snapshot.Removed.Should().BeEmpty();
        snapshot.IsEmpty.Should().BeFalse();
        QueryDiff.Between(1, null, QueryRows.Empty).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Added_rows_keep_the_order_of_the_new_answer()
    {
        var before = new QueryRows(["s"], [new QueryRow("urn:b")]);
        var after = new QueryRows(["s"], [new QueryRow("urn:c"), new QueryRow("urn:b"), new QueryRow("urn:a")]);
        QueryDiff.Between(1, before, after).Added.Select(r => r[0]).Should().Equal("urn:c", "urn:a");
        QueryDiff.Between(1, null, after).Added.Select(r => r[0]).Should().Equal("urn:c", "urn:b", "urn:a");
    }

    [Fact]
    public void For_an_ordered_query_a_change_of_order_alone_is_a_change_that_carries_the_full_order()
    {
        // Decision D-92, the old server's pull request 12: the same rows in another order.
        var before = new QueryRows(["s"], [new QueryRow("urn:one"), new QueryRow("urn:two"), new QueryRow("urn:three")]);
        var after = new QueryRows(["s"], [new QueryRow("urn:three"), new QueryRow("urn:one"), new QueryRow("urn:two")]);

        var diff = QueryDiff.Between(1, before, after, ordered: true);

        diff.Added.Should().BeEmpty();
        diff.Removed.Should().BeEmpty();
        diff.Ordered.Select(r => r[0]).Should().Equal("urn:three", "urn:one", "urn:two");
        diff.IsEmpty.Should().BeFalse("the order moved");
        QueryDiff.Between(1, after, after, ordered: true).IsEmpty.Should().BeTrue();
        QueryDiff.Between(1, before, after).IsEmpty.Should().BeTrue("without ORDER BY the order has no meaning");
    }

    [Fact]
    public void For_an_ordered_query_a_new_row_that_does_not_come_last_also_gives_the_full_order()
    {
        var before = new QueryRows(["s"], [new QueryRow("urn:one"), new QueryRow("urn:two")]);
        var after = new QueryRows(["s"], [new QueryRow("urn:zero"), new QueryRow("urn:one"), new QueryRow("urn:two")]);

        var diff = QueryDiff.Between(1, before, after, ordered: true);

        diff.Added.Select(r => r[0]).Should().Equal("urn:zero");
        diff.Removed.Should().BeEmpty();
        diff.Ordered.Select(r => r[0]).Should().Equal("urn:zero", "urn:one", "urn:two");
    }

    [Fact]
    public void For_an_ordered_query_a_new_last_row_and_a_removed_row_need_no_full_order()
    {
        // A client that takes the removed rows out and puts the added rows at the end holds the right order already.
        var before = new QueryRows(["s"], [new QueryRow("urn:one"), new QueryRow("urn:two"), new QueryRow("urn:three")]);
        var after = new QueryRows(["s"], [new QueryRow("urn:one"), new QueryRow("urn:three"), new QueryRow("urn:four")]);

        var diff = QueryDiff.Between(1, before, after, ordered: true);

        diff.Added.Select(r => r[0]).Should().Equal("urn:four");
        diff.Removed.Select(r => r[0]).Should().Equal("urn:two");
        diff.Ordered.Should().BeEmpty();
        QueryDiff.Between(1, null, after, ordered: true).Ordered.Should().BeEmpty("a snapshot holds every row in order already");
    }
}
