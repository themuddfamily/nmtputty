using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;

const int maximumTranscriptBytes = 1024 * 1024;
const int defaultAcceptTimeoutSeconds = 120;
const int maximumConnections = 128;

try
{
    var options = ParseOptions(args);
    Directory.CreateDirectory(
        Path.GetDirectoryName(options.ReadyFilePath)
        ?? throw new InvalidOperationException(
            "The ready-file path must have a parent directory."));
    Directory.CreateDirectory(
        Path.GetDirectoryName(options.TranscriptFilePath)
        ?? throw new InvalidOperationException(
            "The transcript path must have a parent directory."));

    using var listener = new TcpListener(IPAddress.Loopback, options.Port);
    listener.Start(backlog: 1);
    var endpoint = (IPEndPoint)listener.LocalEndpoint;
    await File.WriteAllTextAsync(
        options.ReadyFilePath,
        endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    Console.WriteLine($"READY {endpoint.Port}");

    await using var transcript = new FileStream(
        options.TranscriptFilePath,
        FileMode.Create,
        FileAccess.Write,
        FileShare.Read,
        bufferSize: 4096,
        FileOptions.Asynchronous | FileOptions.WriteThrough);

    var transcriptWriter = new BoundedTranscriptWriter(
        transcript,
        maximumTranscriptBytes);
    var connectionTasks = new List<Task>(options.Connections);
    for (var connectionIndex = 1;
         connectionIndex <= options.Connections;
         connectionIndex++)
    {
        using var acceptTimeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(options.AcceptTimeoutSeconds));
        var client = await listener.AcceptTcpClientAsync(
            acceptTimeout.Token);
        client.NoDelay = true;
        if (options.Connections > 1)
        {
            Console.WriteLine($"CONNECTED {connectionIndex}");
        }

        connectionTasks.Add(
            HandleClientAsync(
                client,
                connectionIndex,
                options.Connections,
                transcriptWriter,
                $"{options.TranscriptFilePath}.connection-" +
                $"{connectionIndex}.bin"));
    }

    await Task.WhenAll(connectionTasks);
    if (options.Connections > 1)
    {
        Console.WriteLine(
            $"COMPLETE {options.Connections} {transcriptWriter.BytesWritten}");
    }

    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("The fixture timed out waiting for a loopback client.");
    return 2;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Fixture failed: {exception.Message}");
    return 1;
}

static FixtureOptions ParseOptions(string[] arguments)
{
    string? readyFile = null;
    string? transcriptFile = null;
    var port = 0;
    var acceptTimeoutSeconds = defaultAcceptTimeoutSeconds;
    var connections = 1;

    for (var index = 0; index < arguments.Length; index++)
    {
        var value = index + 1 < arguments.Length
            ? arguments[index + 1]
            : null;
        switch (arguments[index])
        {
            case "--ready-file" when value is not null:
                readyFile = Path.GetFullPath(value);
                index++;
                break;
            case "--transcript-file" when value is not null:
                transcriptFile = Path.GetFullPath(value);
                index++;
                break;
            case "--port" when
                int.TryParse(
                    value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsedPort) &&
                parsedPort is >= 0 and <= 65535:
                port = parsedPort;
                index++;
                break;
            case "--accept-timeout-seconds" when
                int.TryParse(
                    value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsedTimeout) &&
                parsedTimeout is >= 1 and <= 600:
                acceptTimeoutSeconds = parsedTimeout;
                index++;
                break;
            case "--connections" when
                int.TryParse(
                    value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsedConnections) &&
                parsedConnections is >= 1 and <= maximumConnections:
                connections = parsedConnections;
                index++;
                break;
            default:
                throw new ArgumentException(
                    $"Unknown or invalid fixture argument: {arguments[index]}");
        }
    }

    if (readyFile is null || transcriptFile is null)
    {
        throw new ArgumentException(
            "--ready-file and --transcript-file are required.");
    }

    if (string.Equals(
            readyFile,
            transcriptFile,
            StringComparison.OrdinalIgnoreCase))
    {
        throw new ArgumentException(
            "Ready and transcript files must be different.");
    }

    return new FixtureOptions(
        readyFile,
        transcriptFile,
        port,
        acceptTimeoutSeconds,
        connections);
}

static bool IsRemoteConnectionClosure(IOException exception)
{
    for (Exception? current = exception;
         current is not null;
         current = current.InnerException)
    {
        if (current is not SocketException socketException)
        {
            continue;
        }

        return socketException.SocketErrorCode is
            SocketError.ConnectionAborted or
            SocketError.ConnectionReset or
            SocketError.OperationAborted or
            SocketError.Shutdown;
    }

    return false;
}

static async Task HandleClientAsync(
    TcpClient client,
    int connectionIndex,
    int connectionCount,
    BoundedTranscriptWriter transcriptWriter,
    string connectionTranscriptPath)
{
    using (client)
    {
        var connectedAt = Stopwatch.GetTimestamp();
        var recordedFirstInput = false;
        await using var stream = client.GetStream();
        await using var connectionTranscript = new FileStream(
            connectionTranscriptPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        var title = connectionCount == 1
            ? "NMT Acceptance Terminal"
            : $"NMT Acceptance Terminal {connectionIndex}";
        var connectionLabel = connectionCount == 1
            ? string.Empty
            : $"CONNECTION {connectionIndex}/{connectionCount}\r\n";
        var banner = Encoding.ASCII.GetBytes(
            $"\u001b]0;{title}\u0007" +
            "NMT PuTTY native acceptance fixture\r\n" +
            connectionLabel +
            "READY> ");
        await stream.WriteAsync(banner);
        await stream.FlushAsync();

        var buffer = new byte[4096];
        var connectionBytes = 0;
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer);
            }
            catch (IOException exception) when (
                IsRemoteConnectionClosure(exception))
            {
                break;
            }

            if (read == 0)
            {
                break;
            }

            if (!recordedFirstInput)
            {
                recordedFirstInput = true;
                await File.WriteAllTextAsync(connectionTranscriptPath + ".first-input-delay-ms",
                    Stopwatch.GetElapsedTime(connectedAt).TotalMilliseconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
            await transcriptWriter.WriteAsync(buffer.AsMemory(0, read));
            await connectionTranscript.WriteAsync(buffer.AsMemory(0, read));
            await connectionTranscript.FlushAsync();
            connectionBytes += read;

            try
            {
                await stream.WriteAsync(buffer.AsMemory(0, read));
                await stream.FlushAsync();
            }
            catch (IOException exception) when (
                IsRemoteConnectionClosure(exception))
            {
                break;
            }
        }

        Console.WriteLine(
            connectionCount == 1
                ? $"CLOSED {connectionBytes}"
                : $"CLOSED {connectionIndex} {connectionBytes}");
    }
}

internal sealed record FixtureOptions(
    string ReadyFilePath,
    string TranscriptFilePath,
    int Port,
    int AcceptTimeoutSeconds,
    int Connections);

internal sealed class BoundedTranscriptWriter(
    FileStream stream,
    int maximumBytes)
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public int BytesWritten { get; private set; }

    public async Task WriteAsync(ReadOnlyMemory<byte> data)
    {
        await _writeLock.WaitAsync();
        try
        {
            if (BytesWritten + data.Length > maximumBytes)
            {
                throw new InvalidDataException(
                    $"Transcript exceeded {maximumBytes} bytes.");
            }

            await stream.WriteAsync(data);
            await stream.FlushAsync();
            BytesWritten += data.Length;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
