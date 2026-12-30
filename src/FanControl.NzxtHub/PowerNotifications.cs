using System;
using System.Runtime.InteropServices;

namespace FanControl.NzxtHub;

// Works without a window or UI message loop (including Fan Control service mode).
internal sealed class PowerNotifications : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint Suspend = 4, ResumeSuspend = 7, ResumeAutomatic = 18;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Callback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerRegisterSuspendResumeNotification(
        uint flags, ref Parameters recipient, out IntPtr registration);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registration);

    private IntPtr registration;
    private GCHandle callbackRoot;
    private readonly Action<string> log;

    internal PowerNotifications(HubWorker[] workers, Action<string> log)
    {
        this.log = log;
        Callback callback = (_, type, __) =>
        {
            // Queue state changes only. USB operations and logging stay on the worker.
            try
            {
                if (type == Suspend || type == ResumeAutomatic || type == ResumeSuspend)
                    foreach (var worker in workers) worker.SetSuspended(type == Suspend);
            }
            catch (Exception) { /* Never unwind through the native callback. */ }
            return 0;
        };
        var parameters = new Parameters { Callback = Marshal.GetFunctionPointerForDelegate(callback) };
        callbackRoot = GCHandle.Alloc(callback);
        try
        {
            var result = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, ref parameters, out registration);
            if (result == 0) return;
            log("Power notifications unavailable (Windows error " + result + "). Using USB recovery.");
        }
        catch (Exception error)
        {
            log("Power notifications unavailable. Using USB recovery: " + error.Message);
        }
        registration = IntPtr.Zero;
        callbackRoot.Free();
    }

    public void Dispose()
    {
        if (registration == IntPtr.Zero) return;
        var result = PowerUnregisterSuspendResumeNotification(registration);
        registration = IntPtr.Zero;
        // Never allow native code to call a garbage-collected delegate.
        if (result == 0) callbackRoot.Free();
        else log("Could not unregister power notifications (Windows error " + result + ").");
    }
}
