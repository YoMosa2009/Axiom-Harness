using System.Net;
using System.Security.Cryptography;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>A download that breaks off goes on where it stopped, and nothing that fails its check is kept.</summary>
[Collection("Update address")] // UpdateAddressTests sets the same address.
public sealed class UpdateRetryTests : IDisposable
{
    private readonly byte[] _package = RandomNumberGenerator.GetBytes(300_000);
    private readonly HttpListener _listener;
    private readonly string _address;
    private readonly List<string?> _ranges = [];
    private readonly TimeSpan[] _waits = UpdateCheckService.RetryWaits;
    private readonly TimeSpan _idle = UpdateDownloadFile.IdleTimeout;
    private readonly string _name = $"retry-{Guid.NewGuid():N}.tar.gz";

    public UpdateRetryTests()
    {
        (_listener, _address) = FakeChatServer.Listen();
        UpdateCheckService.RetryWaits = [TimeSpan.Zero, TimeSpan.Zero];
    }

    public void Dispose()
    {
        UpdateCheckService.RetryWaits = _waits;
        UpdateDownloadFile.IdleTimeout = _idle;
        _listener.Close();
        foreach (string file in Directory.Exists(Folder) ? Directory.GetFiles(Folder, _name + "*") : [])
            File.Delete(file);
    }

    private static string Folder => Path.Combine(UpdateStoragePaths.Root, "downloads", "99.0.1");

    private UpdateCheckResult Update(bool digest = true) => new()
    {
        LatestVersion = new Version(99, 0, 1),
        PackageDownloadUrl = _address + _name,
        PackageFileName = _name,
        PackageSizeBytes = _package.Length,
        PackageSha256 = digest ? Convert.ToHexString(SHA256.HashData(_package)) : string.Empty,
        PackageKind = UpdatePackageKind.Zip,
    };

    /// <summary>Answers one request with the given bytes; "cut" stops after that many and drops the connection.</summary>
    private async Task AnswerAsync(byte[] file, int cut = -1, bool ranges = true)
    {
        HttpListenerContext context = await _listener.GetContextAsync();
        string? range = context.Request.Headers["Range"];
        _ranges.Add(range);
        int from = ranges && range != null ? int.Parse(range["bytes=".Length..].TrimEnd('-')) : 0;
        HttpListenerResponse response = context.Response;
        if (from > 0)
        {
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {from}-{file.Length - 1}/{file.Length}";
        }
        response.ContentLength64 = file.Length - from;
        await response.OutputStream.WriteAsync(file.AsMemory(from, cut < 0 ? file.Length - from : cut));
        await response.OutputStream.FlushAsync();
        if (cut < 0)
            response.Close();
        else
        {
            await Task.Delay(300); // Lets the bytes arrive before the connection is dropped.
            response.Abort();
        }
    }

    private Task<string> Download(bool digest = true) =>
        UpdateCheckService.DownloadPackageAsync(Update(digest), null, TestContext.Current.CancellationToken);

    [Fact(Timeout = 30_000)]
    public async Task ABrokenDownloadGoesOnWhereItStopped()
    {
        Task serve = Task.Run(async () =>
        {
            await AnswerAsync(_package, cut: 100_000);
            await AnswerAsync(_package);
        }, TestContext.Current.CancellationToken);
        string file = await Download();
        await serve;
        Assert.Equal(_package, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Null(_ranges[0]);
        Assert.StartsWith("bytes=", _ranges[1]);
    }

    [Fact(Timeout = 30_000)]
    public async Task APartLeftByAnEarlierTryIsUsed()
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(Path.Combine(Folder, _name + ".partial"), _package[..1000], TestContext.Current.CancellationToken);
        Task serve = AnswerAsync(_package);
        Assert.Equal(_package, await File.ReadAllBytesAsync(await Download(), TestContext.Current.CancellationToken));
        await serve;
        Assert.Equal(["bytes=1000-"], _ranges);
    }

    [Fact(Timeout = 30_000)]
    public async Task AServerWithoutRangesGivesTheWholeFileAgain()
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(Path.Combine(Folder, _name + ".partial"), _package[..1000], TestContext.Current.CancellationToken);
        Task serve = AnswerAsync(_package, ranges: false);
        Assert.Equal(_package, await File.ReadAllBytesAsync(await Download(), TestContext.Current.CancellationToken));
        await serve;
    }

    [Fact(Timeout = 30_000)]
    public async Task ABadPartIsThrownAwayAndTheFileIsFetchedAgain()
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(Path.Combine(Folder, _name + ".partial"), new byte[1000], TestContext.Current.CancellationToken);
        Task serve = Task.Run(async () =>
        {
            await AnswerAsync(_package);
            await AnswerAsync(_package);
        }, TestContext.Current.CancellationToken);
        Assert.Equal(_package, await File.ReadAllBytesAsync(await Download(), TestContext.Current.CancellationToken));
        await serve;
        Assert.Equal(["bytes=1000-", null], _ranges);
    }

    [Fact(Timeout = 30_000)]
    public async Task AFileWithTheWrongHashIsNotKept()
    {
        byte[] other = (byte[])_package.Clone();
        other[5] ^= 1;
        Task serve = AnswerAsync(other);
        await Assert.ThrowsAsync<InvalidDataException>(() => Download());
        await serve;
        Assert.Empty(Directory.GetFiles(Folder, _name + "*"));
    }

    [Fact(Timeout = 30_000)]
    public async Task AFileWithoutADigestIsNotAccepted()
    {
        // Also not one that lies there already with the right size.
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(Path.Combine(Folder, _name), _package, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Download(digest: false));
        Assert.Contains("checksum", error.Message);
        Assert.Empty(_ranges);
    }

    [Fact(Timeout = 30_000)]
    public async Task ADownloadThatKeepsBreakingEndsWithAnErrorAndKeepsThePart()
    {
        Task serve = Task.Run(async () =>
        {
            for (int i = 0; i < 3; i++)
                await AnswerAsync(_package, cut: 50_000);
        }, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => Download());
        await serve;
        Assert.False(File.Exists(Path.Combine(Folder, _name)));
        Assert.True(new FileInfo(Path.Combine(Folder, _name + ".partial")).Length > 0);
    }

    [Fact(Timeout = 30_000)]
    public async Task AConnectionThatGoesQuietIsGivenUp()
    {
        UpdateDownloadFile.IdleTimeout = TimeSpan.FromMilliseconds(300);
        Task serve = Task.Run(async () =>
        {
            HttpListenerContext quiet = await _listener.GetContextAsync();
            quiet.Response.ContentLength64 = _package.Length;
            await quiet.Response.OutputStream.WriteAsync(_package.AsMemory(0, 1000));
            await quiet.Response.OutputStream.FlushAsync();
            await AnswerAsync(_package);
            quiet.Response.Abort();
        }, TestContext.Current.CancellationToken);
        Assert.Equal(_package, await File.ReadAllBytesAsync(await Download(), TestContext.Current.CancellationToken));
        await serve;
    }

    [Fact(Timeout = 30_000)]
    public async Task TwoRequestsForTheSameFileFetchItOnce()
    {
        Task serve = AnswerAsync(_package);
        string[] files = await Task.WhenAll(Download(), Download());
        await serve;
        Assert.Equal(files[0], files[1]);
        Assert.Single(_ranges);
    }

    [Fact(Timeout = 30_000)]
    public async Task TwoChecksAtTheSameTimeAskOnce()
    {
        UpdateSource before = UpdateCheckService.Source;
        try
        {
            UpdateCheckService.Source = new(_address + "latest", (_, installed) => new UpdateCheckResult { CurrentVersion = installed }, new Version(1, 0, 0));
            Task<UpdateCheckResult?> first = UpdateCheckService.CheckForUpdateAsync(TestContext.Current.CancellationToken);
            Task<UpdateCheckResult?> second = UpdateCheckService.CheckForUpdateAsync(TestContext.Current.CancellationToken);
            await AnswerAsync([1]);
            Assert.Same(await first, await second);
            Assert.Single(_ranges);
        }
        finally { UpdateCheckService.Source = before; }
    }
}
