using Trunk.Web.LegacyImport;

namespace Trunk.Tests.Unit;

public class LegacyManifestTests
{
    [Fact]
    public void Parses_quoted_fields_commas_escaped_quotes_newlines_and_nulls()
    {
        const string csv = "\"MediaId\",\"FileName\",\"FileSize\",\"FilePath\",\"Extra\"\r\n"
            + "\"1\",\"a, b \"\"c\"\"\",\"12\",\"~/UploadMediaFiles/a_20240101000000.mp4\",\"x\"\r\n"
            + "2,\"two\nlines\",NULL,~/UploadMediaFiles/b.png,\r\n"
            + "\r\n"
            + "3,,,";

        var rows = LegacyManifest.Read(new StringReader(csv));

        Assert.Equal(3, rows.Count);
        Assert.Equal(new LegacyRow(2, 1, "a, b \"c\"", 12, "~/UploadMediaFiles/a_20240101000000.mp4"), rows[0]);
        Assert.Equal(new LegacyRow(3, 2, "two\nlines", null, "~/UploadMediaFiles/b.png"), rows[1]);
        Assert.Equal(new LegacyRow(6, 3, null, null, null), rows[2]);
    }

    [Fact]
    public void Columns_can_be_in_any_order()
    {
        var rows = LegacyManifest.Read(new StringReader("filepath,filesize,filename,mediaid\n~/UploadMediaFiles/x.pdf,4,x,9\n"));

        Assert.Equal(new LegacyRow(2, 9, "x", 4, "~/UploadMediaFiles/x.pdf"), Assert.Single(rows));
    }

    [Theory]
    [InlineData("")]
    [InlineData("mediaid,filename,filepath\n1,a,b")]
    [InlineData("mediaid,filename,filesize,filepath\n1,\"unterminated,1,x")]
    public void Rejects_bad_manifests(string csv) =>
        Assert.Throws<FormatException>(() => LegacyManifest.Read(new StringReader(csv)));

    [Theory]
    [InlineData("~/UploadMediaFiles/clip.mp4", "clip.mp4")]
    [InlineData("/UploadMediaFiles/clip.mp4", "clip.mp4")]
    [InlineData("~\\UploadMediaFiles\\clip.mp4", "clip.mp4")]
    [InlineData("~/uploadmediafiles/Clip One.MP4", "Clip One.MP4")]
    [InlineData("~/UploadMediaFiles/../web.config", null)]
    [InlineData("~/UploadMediaFiles/sub/clip.mp4", null)]
    [InlineData("~/UploadMediaFiles/", null)]
    [InlineData("~/UploadMediaFiles/..", null)]
    [InlineData("~/Content/site.css", null)]
    [InlineData("C:/inetpub/UploadMediaFiles/x.mp4", null)]
    [InlineData(null, null)]
    public void Extracts_only_plain_names_from_the_legacy_folder(string? path, string? expected) =>
        Assert.Equal(expected, LegacyImporter.LegacyFileName(path));

    [Theory]
    [InlineData("Holiday", "Holiday_20240101000000.mp4", ".mp4", "Holiday.mp4")]
    [InlineData("Holiday.mp4", "Holiday_20240101000000.mp4", ".mp4", "Holiday.mp4")]
    [InlineData(null, "Holiday_20240101000000.mp4", ".mp4", "Holiday.mp4")]
    [InlineData("  ", "notes.txt", ".txt", "notes.txt")]
    [InlineData("README", "README_20240101000000", "", "README")]
    public void Display_name_restores_the_extension(string? legacyName, string stored, string extension, string expected) =>
        Assert.Equal(expected, LegacyImporter.DisplayNameFor(legacyName, stored, extension));

    [Theory]
    [InlineData("--manifest m.csv --files f --owner o", true, false, null)]
    [InlineData("--dry-run --owner o --files f --manifest m.csv --report r.csv", true, true, "r.csv")]
    [InlineData("--manifest m.csv --files f", false, false, null)]
    [InlineData("--manifest --files f --owner o", false, false, null)]
    [InlineData("--manifest m.csv --files f --owner o --force", false, false, null)]
    public void Parses_command_arguments(string args, bool ok, bool dryRun, string? report)
    {
        var parsed = LegacyImportCommand.TryParse(args.Split(' '), out var options, out var reportPath, out _);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal(("m.csv", "f", "o", dryRun), (options.ManifestPath, options.FilesPath, options.Owner, options.DryRun));
            Assert.Equal(report, reportPath);
        }
    }

    [Fact]
    public void Manifest_is_optional()
    {
        Assert.True(LegacyImportCommand.TryParse(["--files", "f", "--owner", "o"], out var options, out _, out _));
        Assert.Null(options.ManifestPath);
        Assert.False(LegacyImportCommand.TryParse(["--owner", "o"], out _, out _, out var error));
        Assert.Contains("--files", error);
    }
}
