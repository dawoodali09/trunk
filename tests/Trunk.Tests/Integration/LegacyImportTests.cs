using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trunk.Tests.Infrastructure;
using Trunk.Web.Data;
using Trunk.Web.Domain;
using Trunk.Web.LegacyImport;

namespace Trunk.Tests.Integration;

public sealed class LegacyImportTests : IAsyncLifetime
{
    private const string Owner = "owner@example.test";
    private const string Header = "mediaid,filename,filesize,filepath";

    private readonly TrunkFactory _factory = new();
    private readonly string _legacy = Path.Combine(Path.GetTempPath(), "trunk-tests", "legacy-" + Guid.NewGuid().ToString("N"));

    private string FilesDir => Path.Combine(_legacy, "UploadMediaFiles");

    private string ManifestPath => Path.Combine(_legacy, "MediaFiles.csv");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(FilesDir);
        await _factory.CreateUserAsync(Owner);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        try
        {
            Directory.Delete(_legacy, recursive: true);
        }
        catch (IOException)
        {
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Imports_files_with_names_dates_hashes_and_legacy_links()
    {
        var video = LegacyFile("My Holiday_20240115093000.mp4", 3000);
        LegacyFile("report_20231201080000.pdf", 1500);
        Manifest(
            "1,\"My Holiday\",2,~/UploadMediaFiles/My Holiday_20240115093000.mp4",
            "2,\"Q4, final \"\"v2\"\"\",1,~/UploadMediaFiles/report_20231201080000.pdf");

        var report = await ImportAsync();

        Assert.Equal(2, report.Count(LegacyRowOutcome.Imported));
        Assert.False(report.HasProblems);
        var files = await FilesAsync();
        Assert.Equal(2, files.Count);

        var holiday = files.Single(f => f.LegacyId == 1);
        Assert.Equal("My Holiday.mp4", holiday.DisplayName);
        Assert.Equal(FileKind.Video, holiday.Kind);
        Assert.Equal(".mp4", holiday.Extension);
        Assert.Equal(3000, holiday.SizeBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(video)), holiday.Sha256);
        Assert.Equal("~/UploadMediaFiles/My Holiday_20240115093000.mp4", holiday.LegacyPath);
        // 09:30 NZDT (UTC+13) on 15 Jan 2024.
        Assert.Equal(new DateTime(2024, 1, 14, 20, 30, 0, DateTimeKind.Utc), holiday.UploadedUtc);
        Assert.Equal((await _factory.FindUserAsync(Owner))!.Id, holiday.OwnerId);

        Assert.Equal("Q4, final \"v2\".pdf", files.Single(f => f.LegacyId == 2).DisplayName);

        using var browser = _factory.CreateBrowser();
        await browser.SignInAsync(Owner);
        using var legacyLink = await browser.Http.GetAsync("/UploadMediaFiles/My Holiday_20240115093000.mp4");
        Assert.Equal(HttpStatusCode.Redirect, legacyLink.StatusCode);
        using var content = await browser.Http.GetAsync(legacyLink.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal(video, await content.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Dry_run_writes_nothing()
    {
        LegacyFile("clip_20240101000000.mp4", 10);
        Manifest("1,clip,0,~/UploadMediaFiles/clip_20240101000000.mp4");

        var report = await ImportAsync(dryRun: true);

        Assert.Equal(1, report.Count(LegacyRowOutcome.WouldImport));
        Assert.Empty(await FilesAsync());
        Assert.False(Directory.Exists(_factory.FilesPath) && Directory.EnumerateFiles(_factory.FilesPath, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task Re_running_skips_rows_already_imported()
    {
        LegacyFile("a_20240101000000.png", 10);
        Manifest("7,a,0,~/UploadMediaFiles/a_20240101000000.png");
        await ImportAsync();

        LegacyFile("b_20240102000000.png", 20);
        Manifest(
            "7,a,0,~/UploadMediaFiles/a_20240101000000.png",
            "8,b,0,~/UploadMediaFiles/b_20240102000000.png");
        var second = await ImportAsync();

        Assert.Equal(1, second.Count(LegacyRowOutcome.AlreadyImported));
        Assert.Equal(1, second.Count(LegacyRowOutcome.Imported));
        Assert.Equal(2, (await FilesAsync()).Count);
    }

    [Fact]
    public async Task Bad_rows_are_reported_and_good_rows_still_import()
    {
        LegacyFile("ok_20240101000000.jpg", 10);
        LegacyFile("stray.txt", 5);
        File.WriteAllText(Path.Combine(_legacy, "secret.txt"), "outside");
        Manifest(
            "1,ok,0,~/UploadMediaFiles/ok_20240101000000.jpg",
            "2,gone,1,~/UploadMediaFiles/gone_20240101000000.jpg",
            "3,escape,0,~/UploadMediaFiles/../secret.txt",
            "4,elsewhere,0,~/App_Data/secret.txt",
            "NULL,noid,0,~/UploadMediaFiles/ok_20240101000000.jpg",
            "1,duplicate,0,~/UploadMediaFiles/ok_20240101000000.jpg",
            "5,nopath,0,NULL");

        var report = await ImportAsync();

        Assert.True(report.HasProblems);
        Assert.Equal(1, report.Count(LegacyRowOutcome.Imported));
        Assert.Equal(1, report.Count(LegacyRowOutcome.Missing));
        Assert.Equal(5, report.Count(LegacyRowOutcome.Invalid));
        Assert.Equal(["stray.txt"], report.UnreferencedFiles);
        Assert.Single(await FilesAsync());
    }

    [Fact]
    public async Task Unknown_types_import_as_download_only_and_size_mismatch_is_a_warning()
    {
        LegacyFile("tool_20240101000000.exe", 4096);
        Manifest("1,tool,99,~/UploadMediaFiles/tool_20240101000000.exe");

        var report = await ImportAsync();

        var row = Assert.Single(report.Rows);
        Assert.Equal(LegacyRowOutcome.Imported, row.Outcome);
        Assert.Contains("allow-list", row.Detail);
        Assert.Contains("differs", row.Detail);
        var file = Assert.Single(await FilesAsync());
        Assert.Equal(FileKind.Other, file.Kind);
        Assert.Equal("application/octet-stream", file.ContentType);
    }

    [Fact]
    public async Task Missing_name_falls_back_to_stored_name_without_stamp_and_bad_stamp_uses_file_time()
    {
        var path = Path.Combine(FilesDir, "notes_2024.txt");
        File.WriteAllText(path, "hello");
        var modified = new DateTime(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, modified);
        LegacyFile("scan_20240101000000.pdf", 10);
        Manifest(
            "1,NULL,0,~/UploadMediaFiles/notes_2024.txt",
            "2,,0,~/UploadMediaFiles/scan_20240101000000.pdf");

        await ImportAsync();

        var files = await FilesAsync();
        var notes = files.Single(f => f.LegacyId == 1);
        Assert.Equal("notes_2024.txt", notes.DisplayName);
        Assert.Equal(modified, notes.UploadedUtc);
        Assert.Equal("scan.pdf", files.Single(f => f.LegacyId == 2).DisplayName);
    }

    [Fact]
    public async Task Command_parses_arguments_writes_report_and_returns_exit_codes()
    {
        LegacyFile("a_20240101000000.png", 10);
        Manifest("1,a,0,~/UploadMediaFiles/a_20240101000000.png", "2,b,0,~/UploadMediaFiles/b_20240101000000.png");
        var reportPath = Path.Combine(_legacy, "report.csv");
        var output = new StringWriter();

        var exit = await LegacyImportCommand.RunAsync(
            _factory.Services,
            ["import-legacy", "--manifest", ManifestPath, "--files", FilesDir, "--owner", Owner, "--report", reportPath],
            output);

        Assert.Equal(LegacyImportCommand.CompletedWithProblems, exit);
        Assert.Contains("Imported:           1", output.ToString());
        var lines = File.ReadAllLines(reportPath);
        Assert.Equal("line,mediaid,legacy_name,display_name,outcome,bytes,detail", lines[0]);
        Assert.Contains(lines, l => l.Contains(",Missing,", StringComparison.Ordinal));

        Assert.Equal(LegacyImportCommand.Fatal, await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--manifest", ManifestPath, "--files", FilesDir, "--owner", "nobody@example.test"], new StringWriter()));
        Assert.Equal(LegacyImportCommand.Fatal, await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--manifest", ManifestPath], new StringWriter()));
        Assert.Equal(LegacyImportCommand.Fatal, await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--manifest", ManifestPath, "--dry-run", "--bogus"], new StringWriter()));

        Manifest("1,a,0,~/UploadMediaFiles/a_20240101000000.png");
        Assert.Equal(LegacyImportCommand.Success, await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--manifest", ManifestPath, "--files", FilesDir, "--owner", Owner, "--dry-run"], new StringWriter()));
    }

    [Fact]
    public async Task Manifest_without_required_columns_is_fatal()
    {
        File.WriteAllText(ManifestPath, "id,name\n1,x\n");
        var output = new StringWriter();

        var exit = await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--manifest", ManifestPath, "--files", FilesDir, "--owner", Owner], output);

        Assert.Equal(LegacyImportCommand.Fatal, exit);
        Assert.Contains("missing column", output.ToString());
    }

    [Fact]
    public async Task Folder_only_import_needs_no_legacy_database_and_is_idempotent()
    {
        var video = LegacyFile("My Holiday_20240115093000.mp4", 3000);
        LegacyFile("tool.exe", 10);
        Directory.CreateDirectory(Path.Combine(FilesDir, "nested"));
        File.WriteAllText(Path.Combine(FilesDir, "nested", "skip.txt"), "x");

        var dry = await ImportAsync(dryRun: true, manifest: false);
        Assert.Equal(2, dry.Count(LegacyRowOutcome.WouldImport));
        Assert.Empty(await FilesAsync());

        var first = await ImportAsync(manifest: false);
        Assert.Equal(2, first.Count(LegacyRowOutcome.Imported));
        Assert.False(first.HasProblems);
        Assert.Empty(first.UnreferencedFiles);

        var holiday = (await FilesAsync()).Single(f => f.Extension == ".mp4");
        Assert.Equal("My Holiday.mp4", holiday.DisplayName);
        Assert.Null(holiday.LegacyId);
        Assert.Equal("~/UploadMediaFiles/My Holiday_20240115093000.mp4", holiday.LegacyPath);
        Assert.Equal(new DateTime(2024, 1, 14, 20, 30, 0, DateTimeKind.Utc), holiday.UploadedUtc);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(video)), holiday.Sha256);

        LegacyFile("new_20240301000000.pdf", 20);
        var second = await ImportAsync(manifest: false);
        Assert.Equal(2, second.Count(LegacyRowOutcome.AlreadyImported));
        Assert.Equal(1, second.Count(LegacyRowOutcome.Imported));
        Assert.Equal(3, (await FilesAsync()).Count);
    }

    [Fact]
    public async Task Switching_between_folder_and_manifest_modes_never_duplicates()
    {
        LegacyFile("a_20240101000000.png", 10);
        await ImportAsync(manifest: false);

        Manifest("7,a,0,~/UploadMediaFiles/a_20240101000000.png");
        var report = await ImportAsync();

        Assert.Equal(1, report.Count(LegacyRowOutcome.AlreadyImported));
        Assert.Single(await FilesAsync());
    }

    [Fact]
    public async Task Command_runs_without_a_manifest()
    {
        LegacyFile("a_20240101000000.png", 10);
        var output = new StringWriter();

        var exit = await LegacyImportCommand.RunAsync(
            _factory.Services, ["import-legacy", "--files", FilesDir, "--owner", Owner], output);

        Assert.Equal(LegacyImportCommand.Success, exit);
        Assert.Contains("Imported:           1", output.ToString());
    }

    private byte[] LegacyFile(string name, int size)
    {
        var bytes = RandomNumberGenerator.GetBytes(size);
        File.WriteAllBytes(Path.Combine(FilesDir, name), bytes);
        return bytes;
    }

    private void Manifest(params string[] rows) =>
        File.WriteAllText(ManifestPath, "\uFEFF" + Header + "\r\n" + string.Join("\r\n", rows) + "\r\n");

    private async Task<LegacyImportReport> ImportAsync(bool dryRun = false, bool manifest = true)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LegacyImporter>()
            .ImportAsync(new LegacyImportOptions(manifest ? ManifestPath : null, FilesDir, Owner, dryRun));
    }

    private async Task<List<StoredFile>> FilesAsync()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Files.AsNoTracking().ToListAsync();
    }
}
