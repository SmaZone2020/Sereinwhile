using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace Sereinwhile.Tools;

/// <summary>
/// Newline-delimited JSON-RPC over a configured child process. The transport
/// never uses a shell, does not inherit the parent environment, bounds every
/// line and drains stderr without logging it. It does not interpret messages.
/// </summary>
internal sealed class McpStdioTransport : IMcpTransport
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly Process _process;
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly int _maxMessageBytes;
    private readonly CancellationTokenSource _dispose = new();
    private readonly byte[] _readBuffer = new byte[8_192];
    private readonly Task _stderrDrain;
    private int _readStart;
    private int _readEnd;
    private bool _disposed;

    private McpStdioTransport(Process process, int maxMessageBytes)
    {
        _process = process;
        _input = process.StandardInput.BaseStream;
        _output = process.StandardOutput.BaseStream;
        _maxMessageBytes = maxMessageBytes;
        _stderrDrain = DrainStandardErrorAsync();
    }

    public static IMcpTransport Start(McpServerOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Command)
            || options.Command.Length > 1_024
            || options.Command.Contains('\r')
            || options.Command.Contains('\n'))
        {
            throw new McpTransportException(McpError.InvalidRequest, "invalid MCP command");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = options.Command,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = StrictUtf8,
            StandardErrorEncoding = StrictUtf8,
        };

        foreach (string argument in options.Arguments ?? [])
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
        {
            startInfo.WorkingDirectory = options.WorkingDirectory;
        }

        startInfo.Environment.Clear();
        foreach ((string key, string value) in options.EnvironmentVariables ?? new Dictionary<string, string>())
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new McpTransportException(McpError.ProcessFailed, "the MCP process did not start");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            process.Dispose();
            throw new McpTransportException(McpError.ProcessFailed, "the MCP process could not be started");
        }
        catch (InvalidOperationException)
        {
            process.Dispose();
            throw new McpTransportException(McpError.ProcessFailed, "the MCP process configuration is invalid");
        }

        return new McpStdioTransport(process, options.MaxMessageBytes);
    }

    public async ValueTask SendAsync(string message, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] bytes = StrictUtf8.GetBytes(message);
        if (bytes.Length + 1 > _maxMessageBytes)
        {
            throw new McpTransportException(McpError.TooLarge, "the MCP request exceeds the message limit");
        }

        try
        {
            await _input.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _input.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            await _input.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new McpTransportException(McpError.Transport, "the MCP request could not be written");
        }
        catch (ObjectDisposedException)
        {
            throw new McpTransportException(McpError.Transport, "the MCP process input is closed");
        }
    }

    public async ValueTask<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var line = new ArrayBufferWriter<byte>(256);

        while (true)
        {
            if (_readStart == _readEnd)
            {
                int read;
                try
                {
                    read = await _output.ReadAsync(_readBuffer, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    throw new McpTransportException(McpError.Transport, "the MCP response could not be read");
                }
                catch (ObjectDisposedException)
                {
                    throw new McpTransportException(McpError.Transport, "the MCP process output is closed");
                }

                if (read == 0)
                {
                    if (line.WrittenCount == 0)
                    {
                        return null;
                    }

                    throw new McpTransportException(McpError.Transport, "the MCP response is incomplete");
                }

                _readStart = 0;
                _readEnd = read;
            }

            ReadOnlySpan<byte> available = _readBuffer.AsSpan(_readStart, _readEnd - _readStart);
            int newline = available.IndexOf((byte)'\n');
            int take = newline < 0 ? available.Length : newline;
            if (line.WrittenCount + take > _maxMessageBytes)
            {
                throw new McpTransportException(McpError.TooLarge, "the MCP response exceeds the message limit");
            }

            line.Write(available[..take]);
            _readStart += take;
            if (newline < 0)
            {
                continue;
            }

            _readStart++;
            int length = line.WrittenCount;
            if (length > 0 && line.WrittenSpan[length - 1] == (byte)'\r')
            {
                length--;
            }

            try
            {
                return StrictUtf8.GetString(line.WrittenSpan[..length]);
            }
            catch (DecoderFallbackException)
            {
                throw new McpTransportException(McpError.Protocol, "the MCP response is not valid UTF-8");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dispose.Cancel();
        try
        {
            _process.StandardInput.Close();
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }

        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            try
            {
                await _process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
        }

        try
        {
            await _stderrDrain.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        _process.Dispose();
        _dispose.Dispose();
    }

    private async Task DrainStandardErrorAsync()
    {
        char[] buffer = new char[4_096];
        try
        {
            while (await _process.StandardError.ReadAsync(buffer.AsMemory(), _dispose.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
