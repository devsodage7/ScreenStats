using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class Readings
{
    public double? CpuLoad;
    public double? CpuTemp;
    public double? GpuLoad;
    public double? GpuTemp;
    public PhysicalMemory? Memory;
    public double? Fps;
}

internal sealed class StatsSampler : IDisposable
{
    private static readonly Readings Empty = new Readings();
    private readonly object sync = new object();
    private readonly ManualResetEvent stop = new ManualResetEvent(false);
    private Thread sensorWorker, fpsWorker;
    private Readings current = Empty;
    private Rectangle overlayBounds;
    public volatile bool Enabled;

    public Rectangle OverlayBounds
    {
        set { lock (sync) overlayBounds = value; }
    }

    public Readings Current
    {
        get { lock (sync) return current; }
    }

    public void Start()
    {
        // Sensors can block for a moment; frames keep their own half-second cadence.
        fpsWorker = new Thread(SampleFrames) { IsBackground = true, Name = "Screen Stats frames" };
        sensorWorker = new Thread(SampleSensors) { IsBackground = true, Name = "Screen Stats sensors" };
        fpsWorker.Start();
        sensorWorker.Start();
    }

    private void SampleFrames()
    {
        while (!stop.WaitOne(0))
        {
            using (var screen = new ScreenFrames())
            {
                while (Enabled && !stop.WaitOne(0))
                {
                    Rectangle bounds;
                    lock (sync)
                        bounds = overlayBounds;
                    double? fps = screen.Read(bounds, stop);
                    lock (sync)
                    {
                        Readings next = Copy(current);
                        next.Fps = fps;
                        current = next;
                    }
                    if (!fps.HasValue)
                        break;
                }
            }
            if (stop.WaitOne(500))
                break;
        }
    }

    private void SampleSensors()
    {
        var cpu = new CpuLoad();
        using (var cpuTemp = new CpuTemperature())
        using (var gpu = new NvidiaReadings())
        {
            do
            {
                if (Enabled)
                {
                    var next = new Readings
                    {
                        CpuLoad = cpu.Read(),
                        CpuTemp = cpuTemp.Read(),
                        Memory = PhysicalMemory.Read()
                    };
                    gpu.Read(next);
                    lock (sync)
                    {
                        next.Fps = current.Fps;
                        current = next;
                    }
                }
                else
                {
                    lock (sync)
                        current = Empty;
                }
            }
            while (!stop.WaitOne(1000));
        }
    }

    private static Readings Copy(Readings source)
    {
        return new Readings
        {
            CpuLoad = source.CpuLoad,
            CpuTemp = source.CpuTemp,
            GpuLoad = source.GpuLoad,
            GpuTemp = source.GpuTemp,
            Memory = source.Memory,
            Fps = source.Fps
        };
    }

    public void Dispose()
    {
        stop.Set();
        bool idle = fpsWorker == null || fpsWorker.Join(1500);
        idle &= sensorWorker == null || sensorWorker.Join(1500);
        if (idle)
            stop.Dispose();
    }
}

internal struct PhysicalMemory
{
    public readonly uint Percent;
    public readonly ulong UsedBytes, TotalBytes;
    private static readonly uint StatusSize = (uint)Marshal.SizeOf(typeof(MemoryStatus));

    private PhysicalMemory(MemoryStatus status)
    {
        Percent = status.Load;
        TotalBytes = status.TotalPhysical;
        UsedBytes = TotalBytes - status.AvailablePhysical;
    }

    public static PhysicalMemory? Read()
    {
        var status = new MemoryStatus { Length = StatusSize };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0 ||
            status.AvailablePhysical > status.TotalPhysical || status.Load > 100)
            return null;
        return new PhysicalMemory(status);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

internal sealed class CpuLoad
{
    private ulong previousIdle;
    private ulong previousTotal;

    public double? Read()
    {
        ulong idle, kernel, user;
        if (!GetSystemTimes(out idle, out kernel, out user))
            return null;

        // Windows includes idle time in the kernel total.
        ulong total = kernel + user;
        double? result = null;
        if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
        {
            double idleShare = (idle - previousIdle) / (double)(total - previousTotal);
            result = Math.Max(0, Math.Min(100, 100 * (1 - idleShare)));
        }
        previousIdle = idle;
        previousTotal = total;
        return result;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}

internal sealed class NvidiaReadings : IDisposable
{
    private IntPtr device;
    private bool initialized;
    private DateTime nextAttempt;

    public void Read(Readings readings)
    {
        if (device == IntPtr.Zero && !Connect())
            return;

        Utilization utilization;
        uint degrees;
        if (nvmlDeviceGetUtilizationRates(device, out utilization) == 0 && utilization.Gpu <= 100)
            readings.GpuLoad = utilization.Gpu;
        if (nvmlDeviceGetTemperature(device, 0, out degrees) == 0 && degrees > 0 && degrees <= 125)
            readings.GpuTemp = degrees;
        if (!readings.GpuLoad.HasValue && !readings.GpuTemp.HasValue)
            device = IntPtr.Zero;
    }

    private bool Connect()
    {
        if (DateTime.UtcNow < nextAttempt)
            return false;
        nextAttempt = DateTime.UtcNow.AddSeconds(10);

        try
        {
            if (!initialized)
                initialized = nvmlInit_v2() == 0;
            return initialized && nvmlDeviceGetHandleByIndex_v2(0, out device) == 0;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    public void Dispose()
    {
        if (initialized)
            nvmlShutdown();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu, Memory;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint degrees);
}

internal static class VendorDll
{
    public static IntPtr Load(string path)
    {
        const uint SearchDllDirectoryAndSystem32 = 0x900;
        return LoadLibraryEx(path, IntPtr.Zero, SearchDllDirectoryAndSystem32);
    }

    public static T Export<T>(IntPtr library, string name) where T : class
    {
        IntPtr address = GetProcAddress(library, name);
        if (address == IntPtr.Zero)
            throw new EntryPointNotFoundException(name);
        return Function<T>(address);
    }

    public static T Function<T>(IntPtr address) where T : class
    {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    public static extern bool FreeLibrary(IntPtr module);
}
