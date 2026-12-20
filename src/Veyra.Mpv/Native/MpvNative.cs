using System.Reflection;
using System.Runtime.InteropServices;

namespace Veyra.Mpv.Native;

/// <summary>Raw bindings to the libmpv client API (client.h, API version 2.x).</summary>
internal static unsafe partial class MpvNative
{
    private const string Library = "mpv";

    static MpvNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, Resolve);
    }

    /// <summary>Forces the static constructor (and the resolver) to run before the first call.</summary>
    internal static void EnsureLoaded() { }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library)
        {
            return IntPtr.Zero;
        }

        string[] candidates = OperatingSystem.IsWindows()
            ? ["libmpv-2.dll", "mpv-2.dll", "mpv-1.dll"]
            : OperatingSystem.IsMacOS()
                ? ["libmpv.2.dylib", "libmpv.dylib"]
                : ["libmpv.so.2", "libmpv.so"];

        foreach (string candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
            {
                return handle;
            }
        }

        throw new DllNotFoundException(
            $"libmpv could not be loaded. Looked for: {string.Join(", ", candidates)}.");
    }

    [LibraryImport(Library, EntryPoint = "mpv_client_api_version")]
    internal static partial ulong ClientApiVersion();

    [LibraryImport(Library, EntryPoint = "mpv_create")]
    internal static partial IntPtr Create();

    [LibraryImport(Library, EntryPoint = "mpv_initialize")]
    internal static partial int Initialize(IntPtr ctx);

    [LibraryImport(Library, EntryPoint = "mpv_terminate_destroy")]
    internal static partial void TerminateDestroy(IntPtr ctx);

    [LibraryImport(Library, EntryPoint = "mpv_wakeup")]
    internal static partial void Wakeup(IntPtr ctx);

    [LibraryImport(Library, EntryPoint = "mpv_error_string")]
    internal static partial IntPtr ErrorString(int error);

    [LibraryImport(Library, EntryPoint = "mpv_free")]
    internal static partial void Free(IntPtr data);

    [LibraryImport(Library, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SetOptionString(IntPtr ctx, string name, string data);

    [LibraryImport(Library, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SetPropertyString(IntPtr ctx, string name, string data);

    [LibraryImport(Library, EntryPoint = "mpv_set_property", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SetProperty(IntPtr ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Library, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int GetProperty(IntPtr ctx, string name, MpvFormat format, void* data);

    [LibraryImport(Library, EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr GetPropertyString(IntPtr ctx, string name);

    [LibraryImport(Library, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int ObserveProperty(IntPtr ctx, ulong replyUserdata, string name, MpvFormat format);

    [LibraryImport(Library, EntryPoint = "mpv_command")]
    internal static partial int Command(IntPtr ctx, IntPtr* args);

    [LibraryImport(Library, EntryPoint = "mpv_command_async")]
    internal static partial int CommandAsync(IntPtr ctx, ulong replyUserdata, IntPtr* args);

    [LibraryImport(Library, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int RequestLogMessages(IntPtr ctx, string minLevel);

    [LibraryImport(Library, EntryPoint = "mpv_wait_event")]
    internal static partial MpvEvent* WaitEvent(IntPtr ctx, double timeout);
}

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
    NodeArray = 7,
    NodeMap = 8,
    ByteArray = 9,
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25,
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserdata;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public IntPtr Name;
    public MpvFormat Format;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public int Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventLogMessage
{
    public IntPtr Prefix;
    public IntPtr Level;
    public IntPtr Text;
    public int LogLevel;
}
