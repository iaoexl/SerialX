using System.Reflection;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class TimelineStatsTests
{
    [Fact]
    public async Task MultiSessionFrames_ReachAggregatorWithSessionStats()
    {
        await using var aggregator = new SessionTimelineAggregator(capacity: 200);

        var sessions = new List<Session>();
        var writers = new List<LoopbackTransport>();

        for (ushort i = 0; i < 2; i++)
        {
            var (a, b) = VirtualLoopbackTransport.CreatePair($"stats-{i}");
            await a.OpenAsync();
            await b.OpenAsync();

            var session = new Session(i, $"s{i}", b, new FixedLengthFramer(1), displayCapacity: 2);
            await session.OpenAsync();
            aggregator.Register(session);
            sessions.Add(session);
            writers.Add(a);
        }

        try
        {
            for (ushort i = 0; i < 2; i++)
            {
                for (int n = 0; n < 50; n++)
                {
                    await writers[i].WriteAsync(new byte[] { (byte)i });
                }
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (aggregator.Reader.Count < 100 && !timeout.IsCancellationRequested)
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.Equal(100, aggregator.Reader.Count);

            var ids = new HashSet<ushort>();
            while (aggregator.Reader.TryRead(out Frame frame))
            {
                ids.Add(frame.SessionId);
            }

            Assert.Equal(new ushort[] { 0, 1 }, ids.Order());

            foreach (Session session in sessions)
            {
                SessionStatsSnapshot snapshot = session.GetStatsSnapshot();
                Assert.Equal(50, snapshot.CapturedCount);
                Assert.True(snapshot.ChannelDroppedCount > 0,
                    $"Session {session.Id} 显示通道容量 2，应发生通道丢弃");
            }
        }
        finally
        {
            foreach (Session session in sessions)
            {
                await session.DisposeAsync();
            }
        }
    }

    [Fact]
    public void TimelineViewModel_PushFrameAndRefresh_UpdatesFourCounters()
    {
        var vm = new TimelineViewModel();
        try
        {
            for (int i = 0; i < 20; i++)
            {
                vm.PushFrame(new Frame(
                    (ulong)(i + 1) * 1_000_000UL,
                    (ushort)(i % 2),
                    Direction.Rx,
                    FrameFlags.None,
                    new byte[] { (byte)i }));
            }

            MethodInfo? refresh = typeof(TimelineViewModel).GetMethod(
                "OnRefresh",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(refresh);
            refresh!.Invoke(vm, new object?[] { null, EventArgs.Empty });

            Assert.Equal(20, vm.DisplayCount);
            Assert.Equal(0, vm.TimelineDroppedCount);
            Assert.Equal(20, vm.Rows.Count);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void DisplayMode_OnlyAffectsNewRows()
    {
        var vm = new TimelineViewModel();
        try
        {
            vm.PushFrame(new Frame(1_000_000, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x41, 0x20, 0x42 }));
            Refresh(vm);
            Assert.Equal("41 20 42", vm.Rows[0].Preview);

            vm.IsAsciiDisplay = true;
            vm.PushFrame(new Frame(2_000_000, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x41, 0x20, 0x42 }));
            Refresh(vm);

            Assert.Equal("41 20 42", vm.Rows[0].Preview);
            Assert.Equal("A B", vm.Rows[1].Preview);
            Assert.Equal("A B", vm.Rows[1].AsciiText);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task Pause_KeepsCapturingAndReleasesRowsAfterResume()
    {
        await using var aggregator = new SessionTimelineAggregator(capacity: 200);
        var vm = new TimelineViewModel();
        vm.AttachAggregator(aggregator);
        try
        {
            var (a, b) = VirtualLoopbackTransport.CreatePair("pause");
            await a.OpenAsync();
            await b.OpenAsync();
            var session = new Session(1, "pause", b, new FixedLengthFramer(1));
            await session.OpenAsync();
            aggregator.Register(session);
            vm.AttachSession(session);

            vm.IsPaused = true;
            for (int i = 0; i < 5; i++)
                await a.WriteAsync(new byte[] { 1 });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (aggregator.Reader.Count < 5 && !timeout.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);

            for (int i = 0; i < 20; i++)
                Refresh(vm);

            Assert.Equal(5, vm.SessionCapturedCount);
            Assert.Empty(vm.Rows);

            vm.IsPaused = false;
            Refresh(vm);
            Assert.Equal(5, vm.Rows.Count);
            Assert.Equal(5, vm.SessionCapturedCount);

            await session.DisposeAsync();
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task Redirect_WritesFramesAndClosesFile()
    {
        var vm = new TimelineViewModel();
        string path = Path.Combine(Path.GetTempPath(), $"serialx-redirect-{Guid.NewGuid():N}.txt");
        try
        {
            vm.StartRedirect(path);
            for (int i = 0; i < 3; i++)
            {
                vm.PushFrame(new Frame((ulong)(i + 1) * 1_000_000, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x41 }));
            }

            await vm.StopRedirectAsync();

            Assert.Equal(3, vm.RedirectedFrames);
            string[] lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(4, lines.Length);
            Assert.Contains("41", lines[1]);
            Assert.Contains("A", lines[1]);
        }
        finally
        {
            vm.Dispose();
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static void Refresh(TimelineViewModel vm)
    {
        MethodInfo method = typeof(TimelineViewModel).GetMethod("OnRefresh", BindingFlags.NonPublic | BindingFlags.Instance)!;
        method.Invoke(vm, new object?[] { null, EventArgs.Empty });
    }
}
