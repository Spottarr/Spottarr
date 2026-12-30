using System.Net;
using System.Net.Sockets;

namespace Spottarr.Tests;

/// <summary>
/// Answers the group command of a single NNTP connection on the loopback interface.
/// </summary>
internal sealed class NntpGroupServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly long _highWaterMark;
    private readonly Task _serving;

    public NntpGroupServer(long highWaterMark)
    {
        _highWaterMark = highWaterMark;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = Serve(_cancellation.Token);
    }

    public int Port { get; }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // A test that fails before it connects would otherwise leave the server waiting forever.
            await _cancellation.CancelAsync();
            await _serving;
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        finally
        {
            _listener.Dispose();
            _cancellation.Dispose();
        }
    }

    private async Task Serve(CancellationToken cancellationToken)
    {
        using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream) { AutoFlush = true, NewLine = "\r\n" };

        await writer.WriteLineAsync("200 ready".AsMemory(), cancellationToken);
        while (await reader.ReadLineAsync(cancellationToken) is { } command)
        {
            var response = command.Split(' ')[0].ToUpperInvariant() switch
            {
                "AUTHINFO" => "281 accepted",
                "GROUP" => $"211 {_highWaterMark} 1 {_highWaterMark} free.pt",
                "QUIT" => "205 bye",
                _ => "500 unknown command",
            };
            await writer.WriteLineAsync(response.AsMemory(), cancellationToken);

            if (response.StartsWith("205", StringComparison.Ordinal))
                break;
        }
    }
}
