using System;
using System.IO;
using System.Threading;

namespace FanControl.NzxtHub;

internal sealed class HubWorker
{
    private readonly Func<IHubTransport> open;
    private readonly Func<TimeSpan> clock;
    private readonly Action<string> log;
    private readonly HubModel model;
    internal static readonly TimeSpan InitialTimeout = TimeSpan.FromSeconds(6);
    internal static readonly TimeSpan ResumeDelay = TimeSpan.FromSeconds(2);
    private volatile int powerGeneration; // odd while suspended, even while awake
    private readonly Thread thread;
    private readonly object lifecycle = new object();
    private bool started;
    private volatile bool stopped;

    private IHubTransport? active;

    internal string Id { get; }
    internal HubState State { get; }
    internal HubModel Model => model;

    internal HubWorker(string id, HubModel model, Func<IHubTransport> open, Func<TimeSpan> clock, Action<string> log)
    {
        Id = id;
        this.model = model;
        this.open = open;
        this.clock = clock;
        this.log = log;
        State = new HubState(model);
        thread = new Thread(Run) { IsBackground = true, Name = "NZXT hub " + id };
    }

    internal void Start()
    {
        lock (lifecycle)
        {
            if (started || stopped) return;
            State.Heartbeat(clock());
            thread.Start();
            started = true;
        }
    }

    internal void RequestStop()
    {
        lock (lifecycle)
        {
            stopped = true;
            Monitor.PulseAll(lifecycle);
        }
    }

    internal void Join()
    {
        lock (lifecycle)
        {
            if (!started)
            {
                stopped = true;
                return;
            }
        }
        if (!thread.Join(TimeSpan.FromSeconds(4)))
        {
            log("NZXT hub did not stop within 4 seconds; closing its USB handle.");
            try { Volatile.Read(ref active)?.Dispose(); }
            catch (Exception error) { log("USB close failed: " + error.Message); }
        }
    }

    internal void SetSuspended(bool suspended)
    {
        lock (lifecycle)
        {
            // Windows can send both automatic and user-initiated resume events.
            if (stopped || ((powerGeneration & 1) != 0) == suspended) return;
            powerGeneration++;
            Monitor.PulseAll(lifecycle);
        }
    }

    private bool Interrupted(int generation) => stopped || generation != powerGeneration;

    private bool Wait(int generation, TimeSpan delay)
    {
        lock (lifecycle)
        {
            if (!Interrupted(generation)) Monitor.Wait(lifecycle, delay);
            return Interrupted(generation);
        }
    }

    internal static int RetrySeconds(int failures) => failures <= 1 ? 1 : failures == 2 ? 2 : failures == 3 ? 4 : 5;

    private void Run()
    {
        var generation = 0;
        var failures = 0;
        while (!stopped)
        {
            if (generation != powerGeneration)
            {
                generation = powerGeneration;
                if ((generation & 1) != 0)
                {
                    log("Windows suspend: USB polling paused.");
                    Wait(generation, Timeout.InfiniteTimeSpan);
                    continue;
                }
                failures = 0;
                log("Windows resume: waiting 2 seconds before reopening USB.");
                if (Wait(generation, ResumeDelay)) continue;
            }

            IHubTransport? transport = null;
            var phase = "open";
            try
            {
                transport = open();
                Volatile.Write(ref active, transport);
                foreach (var report in Protocol.Initialize())
                {
                    if (Interrupted(generation)) break;
                    phase = "initialization write " + report[0].ToString("X2");
                    transport.Write(report);
                }
                if (!Interrupted(generation))
                {
                    phase = "polling";
                    Poll(transport, generation, ref failures);
                }
            }
            catch (Exception error)
            {
                log("USB " + phase + " failed (" + error.GetType().Name + "): " + error.Message);
            }
            finally
            {
                if (transport != null) CloseTransport(transport);
                Volatile.Write(ref active, null);
            }
            if (Interrupted(generation)) continue;
            var seconds = RetrySeconds(++failures);
            log("Reconnecting in " + seconds + " s (attempt " + failures + ").");
            Wait(generation, TimeSpan.FromSeconds(seconds));
        }
    }

    private void Poll(IHubTransport transport, int generation, ref int failures)
    {
        log("Fan-report initialization sent; waiting for 67 02 status.");
        var start = clock();
        var lastValid = start;
        var received = false;
        var retrying = false;
        var stalled = false;
        var empty = 0;
        var rejected = 0;
        var lastRejected = "none";
        var buffer = new byte[transport.InputReportLength];
        while (!Interrupted(generation))
        {
            int length;
            try { length = transport.Read(buffer); }
            catch (Exception error) { throw new IOException("HID read failed: " + error.Message, error); }
            if (Interrupted(generation)) return;
            var now = clock();
            if (length > 0 && State.Accept(buffer, length, now))
            {
                if (!received)
                {
                    log("Received first valid fan status (" + length + " bytes) after " +
                        (int)(now - start).TotalMilliseconds + " ms.");
                    if (failures != 0) log("NZXT Control Hub connection recovered.");
                    received = true;
                }
                lastValid = now;
                empty = rejected = 0;
                lastRejected = "none";
            }
            else
            {
                if (length <= 0) empty++;
                else
                {
                    rejected++;
                    lastRejected = length + " bytes, prefix " + BitConverter.ToString(buffer, 0,
                        Math.Min(2, Math.Min(length, buffer.Length)));
                }
                var timeout = received ? HubState.StaleAfter : InitialTimeout;
                if (now - lastValid >= timeout)
                    throw new IOException((received ? "Fan status stale" : "No initial fan status") +
                        " after " + timeout.TotalSeconds + " s; empty reads=" + empty +
                        ", rejected reports=" + rejected + ", last rejected=" + lastRejected + ".");
            }

            if (received)
            {
                var hostStalled = State.HostStalled(now);
                if (hostStalled != stalled)
                    log(hostStalled ? "Host heartbeat missing for 5 s; defaulting managed fans to 100%." :
                        "Host heartbeat recovered.");
                stalled = hostStalled;
                retrying = WritePending(transport, generation, retrying);
                if (!retrying && now - start >= TimeSpan.FromSeconds(10)) failures = 0;
            }
            Wait(generation, TimeSpan.FromMilliseconds(10));
        }
    }

    private bool WritePending(IHubTransport transport, int generation, bool retrying)
    {
        foreach (var command in State.Pending(clock()))
        {
            if (Interrupted(generation)) return false;
            try { transport.Write(Protocol.SetDuty(model, command.Port, command.Duty)); }
            catch (TimeoutException) when (!retrying && !command.Release && command.Duty < 100)
            {
                // Recompute targets and watchdogs on the next read, never replay a stale batch.
                State.WriteUncertain(command.Port);
                log("Duty write timed out on fan " + (command.Port + 1) + "; retrying once after next read.");
                return true;
            }
            catch (Exception error)
            {
                throw new IOException("Duty write failed on fan " + (command.Port + 1) + ": " + error.Message, error);
            }
            State.Sent(command, clock());
        }
        if (retrying) log("Duty update recovered without reconnecting.");
        return false;
    }

    private void CloseTransport(IHubTransport transport)
    {
        var commands = State.Pending(clock(), stopping: true);
        State.Disconnected();
        if (commands.Count > 0)
            log("Closing USB session; requesting 100% on " + commands.Count + " managed port(s).");
        foreach (var command in commands)
        {
            try { transport.Write(Protocol.SetDuty(model, command.Port, 100)); }
            catch (Exception error) { log("Could not set fan " + (command.Port + 1) + " to 100%: " + error.Message); }
        }
        try { transport.Dispose(); }
        catch (Exception error) { log("USB dispose failed: " + error.Message); }
    }
}
