using System.IO.Ports;

namespace SerialX.Core.Transport;

/// <summary>
/// 基于 <see cref="SerialPort"/> 的串口传输。只负责字节进出，不解析内容、不分帧、不自行重连。
/// </summary>
public sealed class SerialTransport : ITransport
{
    private readonly SerialTransportOptions _options;
    private readonly Func<ISerialPortHandle> _handleFactory;
    private readonly object _gate = new();
    private ISerialPortHandle? _handle;
    private TransportState _state = TransportState.Closed;
    private string? _lastError;

    public SerialTransport(SerialTransportOptions options)
        : this(options, static () => new SerialPortHandle())
    {
    }

    internal SerialTransport(SerialTransportOptions options, Func<ISerialPortHandle> handleFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handleFactory);
        _options = options;
        _handleFactory = handleFactory;
    }

    public string Id => _options.Port;

    public TransportStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new TransportStatus(_state, _options.BuildDescription(), _lastError);
            }
        }
    }

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _options.Validate();

        lock (_gate)
        {
            if (_state is TransportState.Open or TransportState.Opening)
            {
                return ValueTask.CompletedTask;
            }

            _state = TransportState.Opening;
            _lastError = null;
        }

        ISerialPortHandle? handle = null;
        try
        {
            handle = _handleFactory();
            handle.Configure(_options);
            handle.Open();
            lock (_gate)
            {
                _handle = handle;
                _state = TransportState.Open;
            }

            return ValueTask.CompletedTask;
        }
        catch (Exception ex) when (ex is IOException
                                     or UnauthorizedAccessException
                                     or InvalidOperationException
                                     or ArgumentException
                                     or NotSupportedException)
        {
            handle?.Dispose();
            var message = $"打开串口 {_options.Port} 失败：{ex.Message}";
            lock (_gate)
            {
                _handle = null;
                _state = TransportState.Failed;
                _lastError = message;
            }

            throw new IOException(message, ex);
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var handle = GetOpenHandle();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ReadTimeoutMs);

        try
        {
            return await handle.BaseStream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (TimeoutException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            var message = $"读取串口 {_options.Port} 失败：{ex.Message}";
            MarkFailed(message, handle);
            throw new IOException(message, ex);
        }
    }

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var handle = GetOpenHandle();

        try
        {
            await handle.BaseStream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            return data.Length;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            var message = $"写入串口 {_options.Port} 失败：{ex.Message}";
            MarkFailed(message, handle);
            throw new IOException(message, ex);
        }
    }

    public ValueTask CloseAsync()
    {
        ISerialPortHandle? handle;
        lock (_gate)
        {
            handle = _handle;
            _handle = null;
            _state = TransportState.Closed;
            _lastError = null;
        }

        handle?.Dispose();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => CloseAsync();

    private ISerialPortHandle GetOpenHandle()
    {
        lock (_gate)
        {
            if (_state != TransportState.Open || _handle is null)
            {
                throw new InvalidOperationException("串口未打开，无法读写。");
            }

            return _handle;
        }
    }

    private void MarkFailed(string message, ISerialPortHandle handle)
    {
        lock (_gate)
        {
            _handle = null;
            _state = TransportState.Failed;
            _lastError = message;
        }

        handle.Dispose();
    }
}

/// <summary>串口句柄抽象，便于在无硬件环境下注入假实现。</summary>
internal interface ISerialPortHandle : IDisposable
{
    Stream BaseStream { get; }

    void Configure(SerialTransportOptions options);

    void Open();
}

internal sealed class SerialPortHandle : ISerialPortHandle
{
    private readonly SerialPort _serialPort = new();

    public Stream BaseStream => _serialPort.BaseStream;

    public void Configure(SerialTransportOptions options)
    {
        _serialPort.PortName = options.Port;
        _serialPort.BaudRate = options.BaudRate;
        _serialPort.DataBits = options.DataBits;
        _serialPort.Parity = options.Parity;
        _serialPort.StopBits = options.StopBits;
        _serialPort.Handshake = options.Handshake;
        _serialPort.ReadTimeout = options.ReadTimeoutMs;
    }

    public void Open() => _serialPort.Open();

    public void Dispose() => _serialPort.Dispose();
}
