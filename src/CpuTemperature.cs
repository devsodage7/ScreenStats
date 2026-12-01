using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

internal sealed class CpuTemperature : IDisposable
{
    private const ulong NoHandle = ulong.MaxValue;
    private const string DriverKey = @"SYSTEM\CurrentControlSet\Services\ipfsvc";
    private readonly object sensorLock = new object();
    private readonly List<Delegate> callbacks = new List<Delegate>();
    private readonly IntPtr temperatureBuffer = Marshal.AllocHGlobal(sizeof(uint));
    private IntPtr library;
    private IpfInterface api;
    private bool initialized;
    private ulong session = NoHandle;
    private ulong esifHandle, participant = NoHandle, domain = NoHandle;
    private ReadPrimitive primitive;
    private DateTime nextAttempt;

    public double? Read()
    {
        if (session == NoHandle && !Connect())
            return null;

        ReadPrimitive read;
        ulong receiver, processor, sensor;
        lock (sensorLock)
        {
            read = primitive;
            receiver = esifHandle;
            processor = participant;
            sensor = domain;
        }
        if (read == null || sensor == NoHandle)
        {
            Disconnect();
            return null;
        }

        const int GetTemperature = 14;
        var request = new EsifData { Type = 24 }; // ESIF_DATA_VOID
        var response = new EsifData { Type = 6, Buffer = temperatureBuffer, Capacity = sizeof(uint) };
        if (read(receiver, processor, sensor, ref request, ref response, GetTemperature, 255) != 0)
        {
            Disconnect();
            return null;
        }
        if (response.Length != sizeof(uint))
            return null;

        // IPF reports temperature in tenths of a kelvin.
        double celsius = Marshal.ReadInt32(temperatureBuffer) / 10.0 - 273.15;
        return celsius > 0 && celsius <= 125 ? celsius : (double?)null;
    }

    private bool Connect()
    {
        if (DateTime.UtcNow < nextAttempt)
            return false;
        nextAttempt = DateTime.UtcNow.AddSeconds(20);

        try
        {
            if (OpenDriver())
            {
                var app = new AppInterface
                {
                    Version = 4,
                    Size = (ushort)Marshal.SizeOf(typeof(AppInterface)),
                    Create = Keep(new AppCreate(OnAppCreate)),
                    Destroy = Keep(new AppCall(OnAppDestroy)),
                    GetVersion = Keep(new AppText(data => WriteText(data, "1.0"))),
                    GetIntro = Keep(new AppIntro((handle, data) => WriteText(data, "Screen Stats"))),
                    GetDescription = Keep(new AppText(data => WriteText(data, "Screen Stats CPU temperature"))),
                    GetName = Keep(new AppText(data => WriteText(data, "screenstats"))),
                    ParticipantCreate = Keep(new ParticipantCreate((appHandle, id, data, state) => 0)),
                    ParticipantDestroy = Keep(new ParticipantDestroy((appHandle, id) => 0)),
                    DomainCreate = Keep(new DomainCreate(OnDomainCreate)),
                    DomainDestroy = Keep(new DomainDestroy(OnDomainDestroy))
                };
                if (VendorDll.Function<SetAppInterface>(api.SetAppInterface)(ref app) == 0)
                {
                    // Null uses Intel's public, unprivileged session.
                    session = VendorDll.Function<CreateSession>(api.CreateSession)(IntPtr.Zero);
                    if (session != NoHandle && VendorDll.Function<ConnectSession>(api.ConnectSession)(session) == 0)
                        return true;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (EntryPointNotFoundException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }

        Disconnect();
        return false;
    }

    private bool OpenDriver()
    {
        string image;
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(DriverKey))
            image = key == null ? null : key.GetValue("ImagePath") as string;
        if (string.IsNullOrWhiteSpace(image))
            return false;

        string driverStore = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository") + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(image.Trim('"')), "ipfcore.dll"));
        if (!path.StartsWith(driverStore, StringComparison.OrdinalIgnoreCase))
            return false;
        library = VendorDll.Load(path);
        if (library == IntPtr.Zero)
            return false;

        // Intel's public IPF/ESIF SDK v1; interface layout from ipf_core_iface.h.
        api = new IpfInterface { Type = 7, Version = 1, Size = (ushort)Marshal.SizeOf(typeof(IpfInterface)), ClientSdk = "1.0.11402" };
        var getInterface = VendorDll.Export<GetIpfInterface>(library, "GetIpfInterface");
        initialized = getInterface(ref api) == 0 && VendorDll.Function<Initialize>(api.Initialize)() == 0;
        return initialized;
    }

    private IntPtr Keep(Delegate callback)
    {
        callbacks.Add(callback);
        return Marshal.GetFunctionPointerForDelegate(callback);
    }

    private int OnAppCreate(IntPtr table, ulong receiver, out ulong app, IntPtr data, int state)
    {
        var appInterface = (AppInterface)Marshal.PtrToStructure(table, typeof(AppInterface));
        lock (sensorLock)
        {
            esifHandle = receiver;
            primitive = VendorDll.Function<ReadPrimitive>(appInterface.Primitive);
        }
        app = 1;
        return 0;
    }

    private int OnAppDestroy(ulong app)
    {
        lock (sensorLock)
        {
            primitive = null;
            participant = domain = NoHandle;
        }
        return 0;
    }

    private int OnDomainCreate(ulong app, ulong id, ulong sensor, IntPtr data, int state)
    {
        var metadata = (DomainData)Marshal.PtrToStructure(data, typeof(DomainData));
        const int ProcessorDomain = 0;
        if (metadata.Type == ProcessorDomain)
        {
            lock (sensorLock)
            {
                participant = id;
                domain = sensor;
            }
        }
        return 0;
    }

    private int OnDomainDestroy(ulong app, ulong id, ulong sensor)
    {
        lock (sensorLock)
        {
            if (domain == sensor && participant == id)
                participant = domain = NoHandle;
        }
        return 0;
    }

    private static int WriteText(IntPtr destination, string value)
    {
        var data = (EsifData)Marshal.PtrToStructure(destination, typeof(EsifData));
        byte[] text = Encoding.ASCII.GetBytes(value + "\0");
        data.Length = (uint)text.Length;
        Marshal.StructureToPtr(data, destination, false);
        if (data.Capacity < data.Length)
            return 1300; // ESIF_E_NEED_LARGER_BUFFER
        Marshal.Copy(text, 0, data.Buffer, text.Length);
        return 0;
    }

    private void Disconnect()
    {
        if (session != NoHandle)
            VendorDll.Function<DestroySession>(api.DestroySession)(session);
        if (initialized)
            VendorDll.Function<Exit>(api.Exit)();
        if (library != IntPtr.Zero)
            VendorDll.FreeLibrary(library);
        OnAppDestroy(1);
        session = NoHandle;
        initialized = false;
        library = IntPtr.Zero;
        callbacks.Clear();
    }

    public void Dispose()
    {
        Disconnect();
        Marshal.FreeHGlobal(temperatureBuffer);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Ansi)]
    private struct IpfInterface
    {
        public int Type;
        public ushort Version, Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 20)] public string DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 20)] public string DriverSdk;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 20)] public string ClientSdk;
        public IntPtr Initialize, Exit, SetAppInterface, CreateSession, DestroySession, ConnectSession;
        public IntPtr DisconnectSession, WaitForStop, Execute, RegisterEvent, UnregisterEvent;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct AppInterface
    {
        public int Type;
        public ushort Version, Size;
        public IntPtr Create, Destroy, Suspend, Resume, GetVersion, Command, GetIntro, GetDescription, GetName, GetStatus;
        public IntPtr ParticipantCreate, ParticipantDestroy, DomainCreate, DomainDestroy, Event;
        public IntPtr GetConfig, SetConfig, Primitive, WriteLog, RegisterEvent, UnregisterEvent, SendEvent, SendCommand;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DomainData
    {
        public uint Header;
        public EsifData Name, Description, Guid;
        public int Type;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct EsifData
    {
        public int Type;
        public IntPtr Buffer;
        public uint Capacity, Length;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetIpfInterface(ref IpfInterface api);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Initialize();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Exit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetAppInterface(ref AppInterface app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong CreateSession(IntPtr info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ConnectSession(ulong session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DestroySession(ulong session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AppCreate(IntPtr table, ulong esif, out ulong app, IntPtr data, int state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AppCall(ulong app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AppText(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AppIntro(ulong app, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ParticipantCreate(ulong app, ulong participant, IntPtr data, int state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ParticipantDestroy(ulong app, ulong participant);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DomainCreate(ulong app, ulong participant, ulong domain, IntPtr data, int state);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DomainDestroy(ulong app, ulong participant, ulong domain);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadPrimitive(
        ulong esif, ulong participant, ulong domain, ref EsifData request, ref EsifData response, int command, byte instance);
}
