using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace GameSave.App;

/// <summary>Tells a second start of GameSave the link of the page. The pipe works only between programs of the same user.</summary>
public sealed class RunningPage : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    public RunningPage(string vault, string url) => _ = Task.Run(() => ServeAsync(NameOf(vault), Encoding.UTF8.GetBytes(url), _stop.Token));

    private static string NameOf(string vault) => "GameSave-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(vault)).ToUpperInvariant())))[..24];

    private static async Task ServeAsync(string name, byte[] url, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                await pipe.WriteAsync(url, stop);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The other side has gone, or somebody else holds the name. The link is also in the window.
                await Task.Delay(500, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>The link of the GameSave that uses this vault, or null if none of this user answers.</summary>
    public static async Task<string?> AskAsync(string vault, TimeSpan? patience = null)
    {
        try
        {
            using var end = new CancellationTokenSource(patience ?? TimeSpan.FromSeconds(5));
            await using var pipe = new NamedPipeClientStream(".", NameOf(vault), PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(end.Token);
            var url = await new StreamReader(pipe, Encoding.UTF8).ReadToEndAsync(end.Token);
            return url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) ? url : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            return null;
        }
    }

    public void Dispose() => _stop.Cancel();
}
