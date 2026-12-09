using System.Collections.Concurrent;
using System.Reflection;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

/// <summary>
/// M2 全链路验收：8 Session 的 Transport → Framer → Session → Aggregator → Timeline，
/// 逐会话核对帧内容、SessionId 与 Timeline 显示计数。
/// </summary>
public sealed class EightSessionTimelineE2ETests
{
    [Fact]
    public async Task EightSessions_ThroughAggregator_ReachTimelineWithIsolation()
    {
        const int sessionCount = 8;
        const int framesPerSession = 200;

        await using var aggregator = new SessionTimelineAggregator(capacity: sessionCount * framesPerSession);
        var vm = new TimelineViewModel();
        vm.AttachAggregator(aggregator);

        var sessions = new List<Session>();
        var writers = new List<LoopbackTransport>();
        using var writeCts = new CancellationTokenSource();
        var writeTasks = new List<Task>();

        try
        {
            for (ushort i = 0; i < sessionCount; i++)
            {
                var (a, b) = VirtualLoopbackTransport.CreatePair($"e2e-{i}");
                await a.OpenAsync();
                await b.OpenAsync();

                var session = new Session(i, $"session-{i}", b, new FixedLengthFramer(4), displayCapacity: 8);
                await session.OpenAsync();
                aggregator.Register(session);
                vm.AttachSession(session);
                sessions.Add(session);
                writers.Add(a);
            }

            for (ushort i = 0; i < sessionCount; i++)
            {
                int sessionId = i;
                writeTasks.Add(Task.Run(async () =>
                {
                    for (int n = 0; n < framesPerSession && !writeCts.IsCancellationRequested; n++)
                    {
                        byte[] data = [(byte)sessionId, (byte)(n & 0xFF), (byte)(n >> 8), 0xEE];
                        await writers[sessionId].WriteAsync(data, writeCts.Token);
                    }
                }, writeCts.Token));
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (aggregator.Reader.Count < sessionCount * framesPerSession && !timeout.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);

            Assert.False(timeout.IsCancellationRequested, "汇聚器接收超时");
            await Task.WhenAll(writeTasks).WaitAsync(TimeSpan.FromSeconds(5));

            MethodInfo? refresh = typeof(TimelineViewModel).GetMethod(
                "OnRefresh",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(refresh);
            refresh!.Invoke(vm, new object?[] { null, EventArgs.Empty });

            Assert.Equal(sessionCount * framesPerSession, vm.SessionCapturedCount);
            Assert.Equal(sessionCount * framesPerSession, vm.DisplayCount);
            Assert.Equal(0, vm.AggregatorDroppedCount);
            Assert.Equal(0, vm.TimelineDroppedCount);

            var bySession = new ConcurrentDictionary<ushort, ConcurrentQueue<byte[]>>();
            for (ushort i = 0; i < sessionCount; i++)
                bySession[i] = new ConcurrentQueue<byte[]>();

            while (vm.Rows.Count > 0)
            {
                FrameRowModel row = vm.Rows[0];
                bySession[row.SessionId].Enqueue((byte[])row.Payload.Clone());
                vm.Rows.RemoveAt(0);
            }

            for (ushort i = 0; i < sessionCount; i++)
            {
                Assert.Equal(framesPerSession, bySession[i].Count);
                for (int n = 0; n < framesPerSession; n++)
                {
                    Assert.True(bySession[i].TryDequeue(out byte[]? payload));
                    Assert.Equal(new byte[] { (byte)i, (byte)(n & 0xFF), (byte)(n >> 8), 0xEE }, payload);
                }
            }
        }
        finally
        {
            writeCts.Cancel();
            try
            {
                await Task.WhenAll(writeTasks).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // 清理阶段取消 writer 是预期行为，不掩盖断言失败。
            }

            vm.Dispose();
            foreach (Session session in sessions)
                await session.DisposeAsync();
            foreach (LoopbackTransport writer in writers)
                await writer.DisposeAsync();
        }
    }
}
