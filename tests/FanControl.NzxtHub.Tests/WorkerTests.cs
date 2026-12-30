using System.Collections.Concurrent;
using FanControl.Plugins;

namespace FanControl.NzxtHub.Tests;

public sealed class WorkerTests
{
    private sealed class FakeTransport : IHubTransport
    {
        internal readonly ConcurrentQueue<byte[]> Writes = new();
        internal readonly BlockingCollection<byte[]> Reads = new();
        internal volatile bool Disposed;
        internal volatile bool FailReads;
        internal Action<byte[]>? BeforeWrite;
        internal int ReadCount;
        public int InputReportLength { get; init; } = 64;

        public int Read(byte[] buffer)
        {
            Interlocked.Increment(ref ReadCount);
            if (FailReads) throw new IOException("Disconnected test hub");
            if (buffer.Length != InputReportLength)
                throw new IOException($"Read buffer is {buffer.Length} bytes; HID descriptor requires {InputReportLength}.");
            if (!Reads.TryTake(out var bytes, 20)) return 0;
            bytes.CopyTo(buffer, 0);
            return bytes.Length;
        }

        public void Write(byte[] report)
        {
            if (Disposed || FailReads) throw new IOException("Disconnected test hub");
            BeforeWrite?.Invoke(report);
            Writes.Enqueue((byte[])report.Clone());
        }

        public void Dispose() => Disposed = true;
    }

    [Theory]
    [InlineData(64, 64)]
    [InlineData(512, 64)]
    [InlineData(512, 512)]
    public void WorkerReadsDescriptorSizedReportsBeforeControllingTheFan(int descriptorLength, int receivedLength)
    {
        var transport = new FakeTransport { InputReportLength = descriptorLength };
        var report = new byte[receivedLength];
        ProtocolTests.Status().CopyTo(report, 0);
        transport.Reads.Add(report);
        var logs = new ConcurrentQueue<string>();
        var worker = new HubWorker("test", ProtocolTests.Model, () => transport, () => TimeSpan.Zero, logs.Enqueue);
        worker.State.Set(4, 70);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => transport.Writes.Any(r => r[0] == 0x62 && r[7] == 70), 2000),
                string.Join(Environment.NewLine, logs));
            Assert.Equal(1500, worker.State.Read(4, TimeSpan.Zero)!.Rpm);
            Assert.Equal(0x60, transport.Writes.ElementAt(0)[0]);
            Assert.Equal(0x66, transport.Writes.ElementAt(1)[0]);
            Assert.All(transport.Writes, report => Assert.Equal(64, report.Length));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void WorkerPairsSensorsWritesDutyAndLeavesManagedFanAtFullSpeedOnClose()
    {
        var transport = new FakeTransport();
        transport.Reads.Add(ProtocolTests.Status());
        var worker = new HubWorker("test", ProtocolTests.Model, () => transport, () => TimeSpan.Zero, _ => { });
        var rpm = new RpmSensor(worker, 2, () => TimeSpan.Zero);
        var control = new DutySensor(worker, 2, rpm.Id, () => TimeSpan.Zero, _ => { });
        Assert.IsAssignableFrom<IPluginControlSensor2>(control);
        Assert.Equal(rpm.Id, control.PairedFanSensorId);
        worker.Start();
        worker.Start(); // A repeated host Load must not start another USB thread.
        try
        {
            control.Set(45);
            Assert.True(SpinWait.SpinUntil(() => transport.Writes.Any(r => r[0] == 0x62 && r[5] == 45), 2000));
            Assert.Equal(900f, rpm.Value);
            Assert.Equal(50f, control.Value); // Observed duty, not the requested value.
        }
        finally { worker.RequestStop(); worker.Join(); }
        worker.RequestStop();
        worker.Join();
        Assert.True(transport.Disposed);
        var duties = transport.Writes.Where(r => r[0] == 0x62).ToArray();
        Assert.All(duties, r => Assert.Equal(4, r[2]));
        Assert.Equal(100, duties[^1][5]);
    }

    [Fact]
    public void CloseBeforeLoadIsSafeAndIdempotent()
    {
        var worker = new HubWorker("test", ProtocolTests.Model,
            () => throw new InvalidOperationException("Must not open"), () => TimeSpan.Zero, _ => { });
        worker.RequestStop();
        worker.Join();
        worker.RequestStop();
        worker.Join();
        worker.Start();
    }

    [Fact]
    public void ReconnectReinitializesAndReplaysOnlyTheManagedChannel()
    {
        var first = new FakeTransport();
        var second = new FakeTransport();
        first.Reads.Add(ProtocolTests.Status());
        second.Reads.Add(ProtocolTests.Status());
        var opens = 0;
        var worker = new HubWorker("test", ProtocolTests.Model,
            () => Interlocked.Increment(ref opens) == 1 ? first : second, () => TimeSpan.Zero, _ => { });
        worker.State.Set(4, 65);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => first.Writes.Any(r => r[0] == 0x62), 2000));
            first.FailReads = true;
            Assert.True(SpinWait.SpinUntil(() => first.Disposed, 2000));
            Assert.Null(worker.State.Read(4, TimeSpan.Zero));
            Assert.True(SpinWait.SpinUntil(() => second.Writes.Any(r => r[0] == 0x62 && r[7] == 65), 7000));
            Assert.Equal(0x60, second.Writes.ElementAt(0)[0]);
            Assert.Equal(0x66, second.Writes.ElementAt(1)[0]);
            Assert.All(second.Writes.Where(r => r[0] == 0x62), r => Assert.Equal(16, r[2]));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void StableIdsDoNotDependOnEnumerationOrderOrSerialCase()
    {
        Assert.Equal(NzxtHubPlugin.DeviceId("ABC", "path1"), NzxtHubPlugin.DeviceId("abc", "path2"));
        Assert.NotEqual(NzxtHubPlugin.DeviceId("ABC", "path1"), NzxtHubPlugin.DeviceId("DEF", "path1"));
        Assert.NotEqual(NzxtHubPlugin.DeviceId(null, "path1"), NzxtHubPlugin.DeviceId(null, "path2"));
    }

    [Fact]
    public void PublicAssemblySurfaceIsOnlyThePluginEntryPoint()
    {
        Assert.Equal(typeof(NzxtHubPlugin), Assert.Single(typeof(NzxtHubPlugin).Assembly.GetExportedTypes()));
        Assert.True(typeof(IPlugin2).IsAssignableFrom(typeof(NzxtHubPlugin)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DutyTimeoutRechecksTargetAndOnlyRepeatedFailureDisconnects(bool repeated)
    {
        var link = new FakeTransport();
        link.Reads.Add(ProtocolTests.Status());
        var logs = new ConcurrentQueue<string>();
        var worker = new HubWorker("test", ProtocolTests.Model, () => link, () => TimeSpan.Zero, logs.Enqueue);
        var attempts = 0;
        link.BeforeWrite = report =>
        {
            if (report[0] != 0x62 || report[3] == 100) return;
            if (++attempts == 1 || repeated)
            {
                worker.State.Set(0, 55);
                throw new TimeoutException("simulated write");
            }
        };
        worker.State.Set(0, 40);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => repeated ? link.Disposed :
                link.Writes.Any(r => r[0] == 0x62), 2000));
            Assert.Equal(2, attempts);
            var duty = Assert.Single(link.Writes, r => r[0] == 0x62);
            Assert.Equal(repeated ? 100 : 55, duty[3]);
            Assert.Equal(repeated, worker.State.Read(0, TimeSpan.Zero) == null);
            Assert.Contains(logs, entry => entry.Contains("retrying once"));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void StaleStatusDuringRetryNeverReplaysTheLowerDuty()
    {
        var link = new FakeTransport();
        link.Reads.Add(ProtocolTests.Status());
        var ms = 0;
        var worker = new HubWorker("test", ProtocolTests.Model, () => link,
            () => TimeSpan.FromMilliseconds(Volatile.Read(ref ms)), _ => { });
        var attempts = 0;
        link.BeforeWrite = report =>
        {
            if (report[0] == 0x62 && ++attempts == 1)
            {
                Volatile.Write(ref ms, 3000);
                throw new TimeoutException();
            }
        };
        worker.State.Set(0, 40);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => link.Disposed, 2000));
            Assert.Equal(100, Assert.Single(link.Writes, r => r[0] == 0x62)[3]);
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void LateFirstReportGetsExtraTimeButActiveTelemetryStillExpiresAtThreeSeconds()
    {
        var link = new FakeTransport();
        var logs = new ConcurrentQueue<string>();
        var ms = 0;
        var worker = new HubWorker("test", ProtocolTests.Model, () => link,
            () => TimeSpan.FromMilliseconds(Volatile.Read(ref ms)), logs.Enqueue);
        worker.State.Set(0, 40);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref link.ReadCount) >= 1, 2000));
            Volatile.Write(ref ms, 4000);
            link.Reads.Add(new byte[64]);
            link.Reads.Add(ProtocolTests.Status());
            Assert.True(SpinWait.SpinUntil(() => link.Writes.Any(r => r[0] == 0x62 && r[3] == 40), 2000));
            worker.State.Heartbeat(TimeSpan.FromSeconds(7));
            Volatile.Write(ref ms, 7000);
            Assert.True(SpinWait.SpinUntil(() => link.Disposed, 2000));
            Assert.Null(worker.State.Read(0, TimeSpan.FromSeconds(7)));
            Assert.Equal(100, link.Writes.Last()[3]);
            Assert.Contains(logs, line => line.Contains("Fan status stale"));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void MissingInitialReportLogsRejectedPrefixWithoutWritingDuty()
    {
        var link = new FakeTransport();
        var logs = new ConcurrentQueue<string>();
        var ms = 0;
        var worker = new HubWorker("test", ProtocolTests.Model, () => link,
            () => TimeSpan.FromMilliseconds(Volatile.Read(ref ms)), logs.Enqueue);
        worker.State.Set(0, 40);
        link.Reads.Add(new byte[] { 0x67, 0x01 });
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref link.ReadCount) >= 2, 2000));
            Volatile.Write(ref ms, 6000);
            Assert.True(SpinWait.SpinUntil(() => link.Disposed, 2000));
            Assert.DoesNotContain(link.Writes, r => r[0] == 0x62);
            Assert.Contains(logs, line => line.Contains("No initial fan status") && line.Contains("67-01"));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void SuspendClosesAndResumeWaitsForFreshStatusBeforeReplayingDuty()
    {
        var first = new FakeTransport();
        var second = new FakeTransport();
        var opens = 0;
        var logs = new ConcurrentQueue<string>();
        var worker = new HubWorker("test", ProtocolTests.Model,
            () => Interlocked.Increment(ref opens) == 1 ? first : second, () => TimeSpan.Zero, logs.Enqueue);
        first.Reads.Add(ProtocolTests.Status());
        worker.State.Set(0, 40);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => first.Writes.Any(r => r[3] == 40), 2000));
            worker.SetSuspended(true);
            Assert.True(SpinWait.SpinUntil(() => first.Disposed, 2000));
            Assert.Equal(100, first.Writes.Last()[3]);
            Assert.Null(worker.State.Read(0, TimeSpan.Zero));
            worker.SetSuspended(false);
            worker.SetSuspended(false);
            Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref opens) > 1, 250));
            Assert.True(SpinWait.SpinUntil(() => second.Writes.Count >= 2, 4000));
            Assert.DoesNotContain(second.Writes, r => r[0] == 0x62);
            second.Reads.Add(ProtocolTests.Status());
            Assert.True(SpinWait.SpinUntil(() => second.Writes.Any(r => r[3] == 40), 2000));
            Assert.Single(logs, line => line.Contains("Windows resume"));
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void FullSpeedTimeoutImmediatelyAttemptsEveryOwnedPortBeforeClosing()
    {
        var link = new FakeTransport();
        link.Reads.Add(ProtocolTests.Status());
        var logs = new ConcurrentQueue<string>();
        link.BeforeWrite = report =>
        {
            if (report[0] == 0x62 && report[2] == 1) throw new TimeoutException();
        };
        var worker = new HubWorker("test", ProtocolTests.Model, () => link, () => TimeSpan.Zero, logs.Enqueue);
        worker.State.Set(0, 100);
        worker.State.Set(3, 40);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => link.Disposed, 2000));
            Assert.DoesNotContain(logs, entry => entry.Contains("retrying once"));
            Assert.Contains(logs, entry => entry.Contains("Could not set fan 1"));
            var fallback = Assert.Single(link.Writes, r => r[0] == 0x62);
            Assert.Equal(8, fallback[2]);
            Assert.Equal(100, fallback[6]);
        }
        finally { worker.RequestStop(); worker.Join(); }
    }

    [Fact]
    public void StopInterruptsSuspendedWorkerWithoutReopeningUsb()
    {
        var opens = 0;
        var logs = new ConcurrentQueue<string>();
        var worker = new HubWorker("test", ProtocolTests.Model, () =>
        {
            Interlocked.Increment(ref opens);
            return new FakeTransport();
        }, () => TimeSpan.Zero, logs.Enqueue);
        worker.SetSuspended(true);
        worker.Start();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => logs.Any(l => l.Contains("suspend")), 2000));
        }
        finally { worker.RequestStop(); worker.Join(); }
        Assert.Equal(0, opens);
        Assert.DoesNotContain(logs, line => line.Contains("did not stop"));
    }

    [Fact]
    public void ReconnectDelayIsCapped()
    {
        Assert.Equal(new[] { 1, 2, 4, 5, 5 }, Enumerable.Range(1, 5).Select(HubWorker.RetrySeconds));
    }

    [Fact]
    public void CanSubscribeAndUnsubscribeOnWindowsWithoutOpeningHardware()
    {
        if (!OperatingSystem.IsWindows()) return;
        var errors = new List<string>();
        using (new PowerNotifications(Array.Empty<HubWorker>(), errors.Add)) { }
        Assert.Empty(errors);
    }
}
