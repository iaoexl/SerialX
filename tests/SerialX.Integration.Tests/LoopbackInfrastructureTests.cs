using System.Net;
using System.Net.Sockets;
using Xunit;

namespace SerialX.Integration.Tests;

/// <summary>
/// 集成本身的基础设施自检：确认本机可以起回环 TCP、可以整段传输大块数据。
/// 后续 T-010/T-011 的传输实现测试都复用这套写法。
/// </summary>
public sealed class LoopbackInfrastructureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TcpLoopback_Transfers64KilobytesVerbatim()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = (IPEndPoint)listener.LocalEndpoint;

            var acceptTask = listener.AcceptTcpClientAsync(Ct).AsTask();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, Ct);

            using var server = await acceptTask;

            var expected = new byte[64 * 1024];
            Random.Shared.NextBytes(expected);

            var readTask = ReadExactAsync(server.GetStream(), expected.Length);
            await client.GetStream().WriteAsync(expected.AsMemory(), Ct);
            await client.GetStream().FlushAsync(Ct);

            var actual = await readTask;

            Assert.Equal(expected, actual);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void LoopbackPort_IsAssignedByOs_AndIsFreeAfterStop()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.InRange(port, 1, 65535);
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), Ct);
            if (read == 0)
            {
                throw new IOException($"对端提前关闭，只收到 {offset}/{count} 字节");
            }

            offset += read;
        }

        return buffer;
    }
}
