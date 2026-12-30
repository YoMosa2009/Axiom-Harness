using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI
{
    /// <summary>Where new versions are looked up, how the answer is read, and the version that is installed.</summary>
    internal sealed record UpdateSource(string Url, Func<string, Version, UpdateCheckResult?> Parse, Version Installed);

    /// <summary>
    /// Checks Axiom's latest stable GitHub release and downloads its published Windows package.
    /// User data remains under AppDataPaths.Root and is never part of the install-folder swap.
    /// </summary>
    public static class UpdateCheckService
    {
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/YoMosa2009/Axiom-Harness/releases/latest";
        private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024;
        private static readonly HttpClient Http = CreateClient();

        /// <summary>The pauses before an interrupted download is taken up again.</summary>
        internal static TimeSpan[] RetryWaits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
        private static readonly SemaphoreSlim DownloadGate = new(1, 1);
        private static readonly object CheckLock = new();
        private static Task<UpdateCheckResult?>? _runningCheck;

        /// <summary>The Linux and macOS edition replaces this with its own packages; Windows never does.</summary>
        internal static UpdateSource Source { get; set; } = new(
            LatestReleaseApiUrl, UpdateReleaseParser.Parse, Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0));

        public static bool CanApplyUpdates
        {
            get
            {
#if DEBUG
                return false;
#else
                return true;
#endif
            }
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Axiom-Updater/1.7");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            return client;
        }

        public static Version GetCurrentVersion()
            => UpdateReleaseParser.NormalizeVersion(Source.Installed);

        public static string GetCurrentVersionText()
            => UpdateReleaseParser.FormatVersion(GetCurrentVersion());

        /// <summary>Asks for the newest release. Whoever asks while a question is under way gets its answer.</summary>
        public static Task<UpdateCheckResult?> CheckForUpdateAsync(CancellationToken token = default)
        {
            lock (CheckLock)
            {
                if (_runningCheck is not { IsCompleted: false })
                    _runningCheck = Task.Run(AskForUpdateAsync);
                return _runningCheck.WaitAsync(token);
            }
        }

        private static async Task<UpdateCheckResult?> AskForUpdateAsync()
        {
            try
            {
                using var checkCts = new CancellationTokenSource();
                checkCts.CancelAfter(TimeSpan.FromSeconds(15));
                using HttpResponseMessage response = await Http.GetAsync(Source.Url, checkCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    await BackendLogService.LogEventAsync(
                        "UpdateCheck",
                        $"Latest-release request returned {(int)response.StatusCode} ({response.StatusCode}).").ConfigureAwait(false);
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync(checkCts.Token).ConfigureAwait(false);
                return Source.Parse(json, GetCurrentVersion());
            }
            catch (OperationCanceledException)
            {
                await BackendLogService.LogEventAsync("UpdateCheck", "GitHub release check timed out after 15 seconds.").ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                await BackendLogService.LogErrorAsync("UpdateCheck", ex).ConfigureAwait(false);
                return null;
            }
        }

        /// <summary>One download at a time: a second request for the same file finds it finished.</summary>
        public static async Task<string> DownloadPackageAsync(
            UpdateCheckResult update,
            IProgress<double>? progress,
            CancellationToken token)
        {
            await DownloadGate.WaitAsync(token).ConfigureAwait(false);
            try { return await DownloadOnceAsync(update, progress, token).ConfigureAwait(false); }
            finally { DownloadGate.Release(); }
        }

        private static async Task<string> DownloadOnceAsync(
            UpdateCheckResult update,
            IProgress<double>? progress,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(update);
            if (!update.HasPackageAsset)
                throw new InvalidOperationException("The GitHub release does not contain a supported Yardcat update package.");
            if (update.PackageSizeBytes > MaximumPackageBytes)
                throw new InvalidOperationException("The update package is larger than Yardcat's 4 GB safety limit.");
            // Size alone says nothing about what is in a file. GitHub lists a digest for every file of our releases.
            if (string.IsNullOrWhiteSpace(update.PackageSha256))
                throw new InvalidDataException("GitHub lists no checksum for this update, so Yardcat cannot check it and will not install it. "
                    + "Try again later, or download it from the release page.");

            string safeName = Path.GetFileName(update.PackageFileName.Trim());
            if (string.IsNullOrWhiteSpace(safeName))
                safeName = update.PackageKind == UpdatePackageKind.Zip ? "AxiomUpdate.zip" : "AxiomUpdate.exe";

            string versionFolder = UpdateReleaseParser.FormatVersion(update.LatestVersion);

            // Resolve a usable folder BEFORE touching the disk. Creating the configured folder
            // first threw "Could not find a part of the path" whenever AXIOM_UPDATE_DIR named a
            // disconnected drive, so the fallback below never got a chance to run. This also
            // checks free space before opening a socket, instead of failing after streaming
            // hundreds of megabytes.
            if (!UpdateStoragePaths.TryResolveUsableRoot(update.PackageSizeBytes, out string usableRoot, out string? spaceNotice))
            {
                throw new IOException(
                    $"There is not enough room to download the update: {spaceNotice}. "
                    + "Free some space, or set AXIOM_UPDATE_DIR to a drive that has room.");
            }

            if (!string.IsNullOrWhiteSpace(spaceNotice))
                await BackendLogService.LogEventAsync("UpdateDownload", spaceNotice).ConfigureAwait(false);

            string downloadDirectory = Path.Combine(usableRoot, "downloads", versionFolder);
            Directory.CreateDirectory(downloadDirectory);

            string targetPath = Path.Combine(downloadDirectory, safeName);
            if (File.Exists(targetPath) && await IsDownloadedPackageValidAsync(targetPath, update, token).ConfigureAwait(false))
            {
                progress?.Report(100);
                return targetPath;
            }

            string partialPath = targetPath + ".partial";
            // A part is only continued when the finished file can also be checked against GitHub's size.
            bool canContinue = update.PackageSizeBytes > 0;

            for (int attempt = 0; ; attempt++)
            {
                if (!canContinue)
                    TryDeleteFile(partialPath);
                try
                {
                    await FetchAsync(update, partialPath, progress, token).ConfigureAwait(false);
                    File.Move(partialPath, targetPath, overwrite: true);
                    progress?.Report(100);
                    return targetPath;
                }
                catch (Exception ex) when (IsInterruption(ex, token))
                {
                    if (!canContinue)
                        TryDeleteFile(partialPath);
                    if (attempt >= RetryWaits.Length)
                        throw;
                    await BackendLogService.LogEventAsync("UpdateDownload", $"The download was interrupted ({ex.Message}); trying again.").ConfigureAwait(false);
                    await Task.Delay(RetryWaits[attempt], token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    TryDeleteFile(partialPath);
                    throw;
                }
            }
        }

        /// <summary>Brings the part file to the whole, checked file.</summary>
        private static async Task FetchAsync(UpdateCheckResult update, string partialPath, IProgress<double>? progress, CancellationToken token)
        {
            long have = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
            if (have > 0 && have >= update.PackageSizeBytes)
            {
                if (await IsDownloadedPackageValidAsync(partialPath, update, token).ConfigureAwait(false))
                    return;
                TryDeleteFile(partialPath);
                have = 0;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, update.PackageDownloadUrl);
            if (have > 0)
                request.Headers.Range = new RangeHeaderValue(have, null);
            using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (have > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                TryDeleteFile(partialPath);
                throw new IOException("The server could not continue the download.");
            }
            response.EnsureSuccessStatusCode();

            if (response.StatusCode != HttpStatusCode.PartialContent)
                have = 0; // The whole file again.
            else if (have == 0 || response.Content.Headers.ContentRange?.From != have)
            {
                TryDeleteFile(partialPath);
                throw new IOException("The server sent another part of the file than asked for.");
            }
            bool continued = have > 0;

            long contentLength = response.Content.Headers.ContentLength ?? -1;
            if (contentLength > MaximumPackageBytes)
                throw new InvalidOperationException("The downloaded update exceeds Yardcat's 4 GB safety limit.");

            Stream source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            long expected = update.PackageSizeBytes > 0 ? update.PackageSizeBytes : contentLength;
            long received = await UpdateDownloadFile.WriteAsync(source, partialPath, MaximumPackageBytes, expected, progress, token, have).ConfigureAwait(false);

            if (update.PackageSizeBytes > 0 && received != update.PackageSizeBytes)
            {
                string message = $"The update download is incomplete ({received:N0} of {update.PackageSizeBytes:N0} bytes).";
                if (received < update.PackageSizeBytes)
                    throw new IOException(message);
                throw new InvalidDataException(message);
            }

            if (!await IsDownloadedPackageValidAsync(partialPath, update, token).ConfigureAwait(false))
            {
                TryDeleteFile(partialPath);
                // The older part may have been the bad one: fetch once more from the start.
                if (continued)
                    throw new IOException("The continued download did not match GitHub's digest.");
                throw new InvalidDataException("The update package checksum does not match GitHub's release asset digest.");
            }
        }

        /// <summary>A broken or silent connection, or a server that has trouble for the moment.</summary>
        private static bool IsInterruption(Exception ex, CancellationToken token) => ex switch
        {
            IOException => true,
            HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError } => true,
            OperationCanceledException => !token.IsCancellationRequested,
            _ => false,
        };

        /// <summary>Downloads a delta package with the same checks as the full ZIP (size, GitHub digest).</summary>
        public static Task<string> DownloadDeltaAsync(
            UpdateCheckResult update,
            UpdateDeltaAsset delta,
            IProgress<double>? progress,
            CancellationToken token)
        {
            var package = new UpdateCheckResult
            {
                LatestVersion = update.LatestVersion,
                LatestVersionTag = update.LatestVersionTag,
                CurrentVersion = update.CurrentVersion,
                PackageDownloadUrl = delta.DownloadUrl,
                PackageFileName = delta.Name,
                PackageSha256 = delta.Sha256,
                PackageSizeBytes = delta.SizeBytes,
                PackageKind = UpdatePackageKind.Zip
            };
            return DownloadPackageAsync(package, progress, token);
        }

        private static async Task<bool> IsDownloadedPackageValidAsync(
            string path,
            UpdateCheckResult update,
            CancellationToken token)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0)
                return false;
            if (update.PackageSizeBytes > 0 && info.Length != update.PackageSizeBytes)
                return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
            byte[] digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
            string actual = Convert.ToHexString(digest);
            return string.Equals(actual, update.PackageSha256, StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // A later download will report the real access error when it opens the path.
            }
        }
    }
}
