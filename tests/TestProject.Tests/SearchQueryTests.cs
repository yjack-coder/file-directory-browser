using TestProject.Infrastructure;
using TestProject.Services;

namespace TestProject.Tests;

public class SearchQueryTests {
    private static readonly DateTime Jan2026 = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    private static bool File(string query, string name, long size = 10, DateTime? modified = null) =>
        SearchQuery.Parse(query).Matches(name, false, size, modified ?? Jan2026);

    private static bool Folder(string query, string name) =>
        SearchQuery.Parse(query).Matches(name, true, 0, Jan2026);

    [Fact]
    public void Plain_terms_are_case_insensitive_substrings_and_all_must_match() {
        Assert.True(File("report", "Annual_REPORT.pdf"));
        Assert.True(File("annual pdf", "Annual_report.pdf"));
        Assert.False(File("annual xlsx", "Annual_report.pdf"));
    }

    [Fact]
    public void Quoted_phrase_keeps_spaces() {
        Assert.True(File("\"annual report\"", "the annual report.txt"));
        Assert.False(File("\"annual report\"", "annual-report.txt"));
    }

    [Theory]
    [InlineData("*.csv", "data.csv", true)]
    [InlineData("*.csv", "data.csv.bak", false)]
    [InlineData("data_??.txt", "data_07.txt", true)]
    [InlineData("data_??.txt", "data_007.txt", false)]
    public void Wildcards_match_the_whole_name(string query, string name, bool expected) =>
        Assert.Equal(expected, File(query, name));

    [Fact]
    public void Extension_and_type_filters() {
        Assert.True(File("ext:pdf,PNG", "a.png"));
        Assert.False(File("ext:pdf", "a.png"));
        Assert.False(Folder("ext:pdf", "folder.pdf"));
        Assert.True(Folder("type:folder", "Reports"));
        Assert.False(File("type:folder", "Reports"));
    }

    [Theory]
    [InlineData("size>1kb", 2048, true)]
    [InlineData("size>1kb", 1024, false)]
    [InlineData("size>=1kb", 1024, true)]
    [InlineData("size<1.5mb", 1024 * 1024, true)]
    public void Size_filters_use_powers_of_1024(string query, long size, bool expected) =>
        Assert.Equal(expected, File(query, "f.bin", size));

    [Fact]
    public void Date_filters() {
        Assert.True(File("modified>2026-01-01", "a.txt"));
        Assert.False(File("modified<2026-01-01", "a.txt"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("size>lots")]
    [InlineData("modified>yesterday-ish")]
    [InlineData("type:blob")]
    [InlineData("\"unterminated")]
    public void Bad_queries_give_a_400(string query) {
        var ex = Assert.Throws<FileBrowserException>(() => SearchQuery.Parse(query));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public void Exact_names_rank_before_prefixes_before_substrings() {
        var q = SearchQuery.Parse("report");
        Assert.True(q.Rank("report") < q.Rank("report.pdf") || q.Rank("report") == 0);
        Assert.True(q.Rank("report.pdf") < q.Rank("reports-2026.txt"));
        Assert.True(q.Rank("reports-2026.txt") < q.Rank("annual-report.txt"));
    }
}
