using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI
{
    internal static class UpdateDownloadFile
    {
        /// <summary>A connection that sends nothing for this long is given up, for instance after the computer slept.</summary>
        internal static TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

        internal static async Task<long> WriteAsync(
            Stream source,
            string destinationPath,
            long maximumBytes,
            long expectedBytes,
            IProgress<double>? progress,
            CancellationToken token,
            long alreadyWritten = 0)
        {
            await using (source.ConfigureAwait(false))
            await using (var target = new FileStream(
                destinationPath,
                alreadyWritten > 0 ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                1024 * 1024,
                useAsync: true))
            {
                var buffer = new byte[1024 * 1024];
                long received = alreadyWritten;
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                while (true)
                {
                    int read;
                    idle.CancelAfter(IdleTimeout);
                    try { read = await source.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new IOException("The download stopped receiving data.");
                    }
                    if (read <= 0)
                        break;

                    received += read;
                    if (received > maximumBytes)
                        throw new InvalidOperationException("The downloaded update exceeds Yardcat's 4 GB safety limit.");

                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    if (expectedBytes > 0)
                        progress?.Report(Math.Clamp(received * 100.0 / expectedBytes, 0, 100));
                }

                await target.FlushAsync(token).ConfigureAwait(false);
                return received;
            }
        }
    }
}
