using Trunk.Web.Domain;
using Trunk.Web.Models;
using Trunk.Web.Services;

namespace Trunk.Tests.Unit;

public sealed class QuotaPolicyTests
{
    private const long Default = 50L * 1024 * 1024 * 1024;

    [Theory]
    [InlineData(null, Default)]
    [InlineData(0L, 0L)]
    [InlineData(1234L, 1234L)]
    [InlineData(-5L, 0L)]
    public void Effective_quota_falls_back_to_default_and_treats_zero_as_unlimited(long? user, long expected) =>
        Assert.Equal(expected, QuotaPolicy.Effective(user, Default));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536 * 1024, "1.5 MB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.00 GB")]
    [InlineData(3L * 1024 * 1024 * 1024 * 1024, "3.00 TB")]
    public void Format_matches_the_original_ui(long bytes, string expected) =>
        Assert.Equal(expected, QuotaPolicy.Format(bytes).Replace(',', '.'));

    [Theory]
    [InlineData(QuotaMode.Default, 3.0, null)]
    [InlineData(QuotaMode.Unlimited, 3.0, 0L)]
    [InlineData(QuotaMode.Custom, 1.0, 1073741824L)]
    [InlineData(QuotaMode.Custom, 0.01, 10737418L)]
    public void Form_quota_converts_to_bytes(QuotaMode mode, double gb, long? expected) =>
        Assert.Equal(expected, new CreateUserViewModel { QuotaMode = mode, QuotaGb = gb }.ToQuotaBytes());

    [Theory]
    [InlineData(null, QuotaMode.Default, null)]
    [InlineData(0L, QuotaMode.Unlimited, null)]
    [InlineData(2147483648L, QuotaMode.Custom, 2.0)]
    public void Form_quota_round_trips_from_stored_bytes(long? stored, QuotaMode mode, double? gb)
    {
        var form = new EditUserViewModel();
        form.SetQuotaFrom(stored);
        Assert.Equal(mode, form.QuotaMode);
        Assert.Equal(gb, form.QuotaGb);
    }
}

public sealed class FileTypePolicyTests
{
    [Theory]
    [InlineData(".mp4", FileKind.Video, "video/mp4", true)]
    [InlineData(".MOV", FileKind.Video, "video/quicktime", true)]
    [InlineData(".mkv", FileKind.Video, "video/x-matroska", false)]
    [InlineData(".jpg", FileKind.Image, "image/jpeg", true)]
    [InlineData(".pdf", FileKind.Document, "application/pdf", true)]
    [InlineData(".docx", FileKind.Document, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", false)]
    [InlineData(".txt", FileKind.Document, "text/plain; charset=utf-8", false)]
    [InlineData(".md", FileKind.Document, "text/markdown; charset=utf-8", false)]
    [InlineData(".zip", FileKind.Archive, "application/zip", false)]
    public void Known_types_map_to_server_side_content_types(string ext, FileKind kind, string contentType, bool inline)
    {
        Assert.True(FileTypePolicy.TryGet(ext, out var info));
        Assert.Equal(kind, info.Kind);
        Assert.Equal(contentType, info.ContentType);
        Assert.Equal(inline, info.InlineSafe);
    }

    [Theory]
    [InlineData(".exe")]
    [InlineData(".html")]
    [InlineData(".htm")]
    [InlineData(".svg")]
    [InlineData(".js")]
    [InlineData(".bat")]
    [InlineData(".ps1")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_and_active_content_types_are_download_only(string? ext)
    {
        Assert.False(FileTypePolicy.TryGet(ext, out var info));
        Assert.Equal(FileKind.Other, info.Kind);
        Assert.Equal("application/octet-stream", info.ContentType);
        Assert.False(info.InlineSafe);
    }

    [Fact]
    public void Text_like_types_are_never_rendered_inline() =>
        Assert.All(new[] { ".txt", ".csv", ".md" }, ext =>
        {
            FileTypePolicy.TryGet(ext, out var info);
            Assert.False(info.InlineSafe);
        });

    [Theory]
    [InlineData("holiday.mp4", "holiday.mp4")]
    [InlineData(@"C:\Users\me\Videos\clip.mp4", "clip.mp4")]
    [InlineData("../../etc/passwd.txt", "passwd.txt")]
    [InlineData("  spaced.pdf  ", "spaced.pdf")]
    [InlineData("bad\u0000na\u001fme.pdf", "badname.pdf")]
    [InlineData("...", "file")]
    [InlineData("", "file")]
    [InlineData(null, "file")]
    public void Display_names_are_sanitised(string? input, string expected) =>
        Assert.Equal(expected, FileTypePolicy.SanitizeDisplayName(input));

    [Fact]
    public void Long_names_are_truncated_keeping_the_extension()
    {
        var name = FileTypePolicy.SanitizeDisplayName(new string('a', 500) + ".pdf");
        Assert.Equal(200, name.Length);
        Assert.EndsWith(".pdf", name, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Movie.MP4", ".mp4")]
    [InlineData("archive.tar.gz", ".gz")]
    [InlineData("noext", "")]
    [InlineData("folder/evil.exe", ".exe")]
    public void Extension_is_normalised_from_the_sanitised_name(string input, string expected) =>
        Assert.Equal(expected, FileTypePolicy.NormalizeExtension(input));
}
