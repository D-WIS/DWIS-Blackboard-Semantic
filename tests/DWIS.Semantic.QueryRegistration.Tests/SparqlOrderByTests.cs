namespace DWIS.Semantic.QueryRegistration.Tests;

/// <summary>The ORDER BY detection of decision D-92: by parsing, with a word search as the fallback.</summary>
public sealed class SparqlOrderByTests
{
    [Theory]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . } ORDER BY ?s")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . }\r\nORDER BY DESC(?o)")]
    [InlineData("PREFIX ddhub: <http://ddhub.no/>\nSELECT ?signal ?score WHERE { ?dp ddhub:HasDynamicValue ?signal . OPTIONAL { ?r ddhub:Rates ?signal ; ddhub:RatingScore ?score } }\norder by desc(?score) ?signal")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . } ORDER BY ?s LIMIT 10")]
    public void A_query_with_an_order_by_is_recognised(string query) => SparqlOrderBy.Has(query).Should().BeTrue();

    [Theory]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> \"ORDER BY ?s\" . }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . } # no ORDER BY here")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> 'ORDER BY' . } LIMIT 5")]
    [InlineData("")]
    [InlineData("   ")]
    public void A_query_without_one_is_not(string query) => SparqlOrderBy.Has(query).Should().BeFalse();

    [Fact]
    public void A_text_the_parser_cannot_read_is_searched_for_the_words_outside_literals_and_comments()
    {
        SparqlOrderBy.Has("bad").Should().BeFalse();
        SparqlOrderBy.Has("SELECT ?s WHERE { ?s <urn:p> ?o . ORDER BY ?s").Should().BeTrue("the words are there, outside any literal");
        SparqlOrderBy.Has("SELECT ?s WHERE { ?s <urn:p> \"ORDER BY\" . # ORDER BY\n").Should().BeFalse("only inside a literal and a comment");
    }
}
