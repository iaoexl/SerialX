using System.Diagnostics;
using System.IO.Ports;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.Core.Tests.Transport;

public sealed class SerialTransportTests
{
    [Fact]
    public async Task OpenAsync_NonexistentPort_ThrowsIOException_AndSetsFailed()
    {
        const string port = "COM98765";
        await using var transport = new SerialTransport(new SerialTransportOptions { Port = port });

        var ex = await Assert.ThrowsAsync<IOException>(async () => await transport.OpenAsync(TestContext.Current.CancellationToken));

        Assert.Contains(port, ex.Message);
        var status = transport.Status;
        Assert.Equal(TransportState.Failed, status.State);
        Assert.NotNull(status.LastError);
        Assert.Contains(port, status.LastError!);
    }

    [Fact]
    public async Task Status_Description_FormatsPortBaudAndFraming()
    {
        await using var transport = new SerialTransport(new SerialTransportOptions
        {
            Port = "COM3",
            BaudRate = 115200,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One,
        });

        Assert.Equal("COM3", transport.Id);
        Assert.Equal("COM3 115200 8N1", transport.Status.Description);
        Assert.Equal(TransportState.Closed, transport.Status.State);
        Assert.Null(transport.Status.LastError);
    }

    [Fact]
    public void Options_DefaultReadTimeout_Is200Ms()
    {
        Assert.Equal(200, new SerialTransportOptions { Port = "COM3" }.ReadTimeoutMs);
    }

    [Fact]
    public async Task ReadAsync_DefaultTimeout_ReturnsZeroAfter200Ms()
    {
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0" },
            () => new FakeHandle(new NeverCompletingStream()));
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        var read = await transport.ReadAsync(new byte[8], TestContext.Current.CancellationToken);
        sw.Stop();

        Assert.Equal(0, read);
        Assert.InRange(sw.ElapsedMilliseconds, 150, 2000);
        Assert.Equal(TransportState.Open, transport.Status.State);
    }

    [Fact]
    public async Task CloseAsync_BeforeOpen_IsIdempotent()
    {
        await using var transport = new SerialTransport(new SerialTransportOptions { Port = "COM3" });

        await transport.CloseAsync();
        await transport.CloseAsync();

        Assert.Equal(TransportState.Closed, transport.Status.State);
    }

    [Fact]
    public async Task CloseAsync_AfterOpen_IsIdempotent()
    {
        var handle = new FakeHandle(new MemoryStream());
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0" }, () => handle);
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        await transport.CloseAsync();
        await transport.CloseAsync();

        Assert.Equal(TransportState.Closed, transport.Status.State);
        Assert.Equal(1, handle.DisposeCount);
    }

    [Fact]
    public async Task ReadWriteAsync_BeforeOpen_ThrowInvalidOperation()
    {
        await using var transport = new SerialTransport(new SerialTransportOptions { Port = "COM3" });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await transport.ReadAsync(new byte[4], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await transport.WriteAsync(new byte[] { 1 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OpenClose_StateMachine_GoesClosedOpenClosed()
    {
        await using var transport = CreateFakeTransport(new MemoryStream());

        Assert.Equal(TransportState.Closed, transport.Status.State);
        await transport.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Equal(TransportState.Open, transport.Status.State);
        await transport.CloseAsync();
        Assert.Equal(TransportState.Closed, transport.Status.State);
    }

    [Fact]
    public async Task OpenAsync_WhenAlreadyOpen_DoesNotOpenTwice()
    {
        var handle = new CountingHandle(new MemoryStream());
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0" },
            () => handle);

        await transport.OpenAsync(TestContext.Current.CancellationToken);
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, handle.OpenCount);
    }

    [Fact]
    public async Task ReadAsync_WithNoData_ReturnsZeroAfterTimeout()
    {
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0", ReadTimeoutMs = 50 },
            () => new FakeHandle(new NeverCompletingStream()));
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        var read = await transport.ReadAsync(new byte[8], TestContext.Current.CancellationToken);
        sw.Stop();

        Assert.Equal(0, read);
        Assert.InRange(sw.ElapsedMilliseconds, 40, 2000);
        Assert.Equal(TransportState.Open, transport.Status.State);
    }

    [Fact]
    public async Task ReadAsync_WhenCallerCancels_ThrowsOperationCanceled()
    {
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0", ReadTimeoutMs = 5000 },
            () => new FakeHandle(new NeverCompletingStream()));
        await transport.OpenAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(30);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await transport.ReadAsync(new byte[8], cts.Token));
    }

    [Fact]
    public async Task WriteAsync_WritesAllBytesToStream()
    {
        var stream = new MemoryStream();
        await using var transport = CreateFakeTransport(stream);
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        byte[] payload = [0x01, 0x03, 0x00, 0x00, 0x00, 0x01];
        var written = await transport.WriteAsync(payload, TestContext.Current.CancellationToken);

        Assert.Equal(payload.Length, written);
        Assert.Equal(payload, stream.ToArray());
    }

    [Fact]
    public async Task ReadAsync_WhenStreamThrowsIo_MarksFailed()
    {
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0" },
            () => new FakeHandle(new ThrowingStream()));
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(async () => await transport.ReadAsync(new byte[8], TestContext.Current.CancellationToken));

        Assert.Equal(TransportState.Failed, transport.Status.State);
        Assert.Contains("拔线", transport.Status.LastError!);
    }

    private static SerialTransport CreateFakeTransport(Stream stream) =>
        new(new SerialTransportOptions { Port = "FAKE0" }, () => new FakeHandle(stream));

    private sealed class FakeHandle : ISerialPortHandle
    {
        private readonly Stream _stream;

        public FakeHandle(Stream stream) => _stream = stream;

        public int DisposeCount { get; private set; }

        public Stream BaseStream => _stream;

        public void Configure(SerialTransportOptions options)
        {
        }

        public void Open()
        {
        }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class CountingHandle : ISerialPortHandle
    {
        private readonly Stream _stream;

        public CountingHandle(Stream stream) => _stream = stream;

        public int OpenCount { get; private set; }

        public Stream BaseStream => _stream;

        public void Configure(SerialTransportOptions options)
        {
        }

        public void Open() => OpenCount++;

        public void Dispose()
        {
        }
    }

    private class NeverCompletingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            WaitForCancellation(cancellationToken);

        private static async ValueTask<int> WaitForCancellation(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }
    }

    private sealed class ThrowingStream : NeverCompletingStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("拔线模拟"));
    }
}
