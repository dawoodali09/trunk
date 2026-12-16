using Trunk.Web.Domain;
using Trunk.Web.Services;

namespace Trunk.Tests.Unit;

public class FileQueryTests
{
    [Fact]
    public void Normalize_cleans_text_drops_unknown_values_and_orders_dates()
    {
        var query = new FileQuery
        {
            Q = "  holiday \t  photos  ",
            Kind = (FileKind)42,
            Size = (FileSizeRange)9,
            Sort = (FileSort)7,
            From = new DateOnly(2024, 5, 1),
            To = new DateOnly(2024, 1, 1),
        }.Normalize();

        Assert.Equal("holiday photos", query.Q);
        Assert.Null(query.Kind);
        Assert.Equal(FileSizeRange.Any, query.Size);
        Assert.Equal(FileSort.Newest, query.Sort);
        Assert.Equal(new DateOnly(2024, 1, 1), query.From);
        Assert.Equal(new DateOnly(2024, 5, 1), query.To);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("   ", false)]
    [InlineData("x", true)]
    public void Blank_search_is_not_a_filter(string? q, bool filtered) =>
        Assert.Equal(filtered, new FileQuery { Q = q }.Normalize().IsFiltered);

    [Fact]
    public void Sort_alone_is_not_a_filter() =>
        Assert.False(new FileQuery { Sort = FileSort.Name }.Normalize().IsFiltered);

    [Fact]
    public void Search_text_is_bounded()
    {
        var query = new FileQuery { Q = new string('a', 500) }.Normalize();

        Assert.Equal(FileQuery.MaxSearchLength, query.Q!.Length);
    }

    [Fact]
    public void Terms_are_distinct_and_capped()
    {
        var query = new FileQuery { Q = "a A b c d e f g" }.Normalize();

        Assert.Equal(["a", "b", "c", "d", "e"], query.Terms);
    }

    [Theory]
    [InlineData("plain", "%plain%")]
    [InlineData("50%", @"%50\%%")]
    [InlineData("my_file", @"%my\_file%")]
    [InlineData("[x]", @"%\[x]%")]
    [InlineData(@"a\b", @"%a\\b%")]
    public void Like_patterns_escape_wildcards(string term, string expected) =>
        Assert.Equal(expected, FileQuery.LikeContains(term));

    [Fact]
    public void Route_values_include_only_non_default_filters()
    {
        Assert.Empty(new FileQuery().ToRouteValues(1));

        var values = new FileQuery
        {
            Q = "tax",
            Kind = FileKind.Document,
            Size = FileSizeRange.Large,
            From = new DateOnly(2024, 1, 2),
            To = new DateOnly(2024, 3, 4),
            Sort = FileSort.Largest,
        }.ToRouteValues(3);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["q"] = "tax",
                ["kind"] = "document",
                ["size"] = "large",
                ["from"] = "2024-01-02",
                ["to"] = "2024-03-04",
                ["sort"] = "largest",
                ["page"] = "3",
            },
            values);
    }
}
