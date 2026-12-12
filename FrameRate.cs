using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal readonly record struct FrameRateReading(double Fps, double FrameMs, double WorstMs);

/// <summary>
/// Counts presented frames from the DXGI, Direct3D 9 and DirectX kernel ETW providers, like PresentMon.
/// A real-time ETW session needs administrator rights, so this runs in a short-lived elevated copy of Midna
/// that Midna starts on request and that exits with Midna. The helper only reads a process id and writes numbers.
/// </summary>
internal static class FrameRateHelper
{
    internal const string Argument = "--frame-rate-helper";
    private const string SessionName = "Midna Frame Rate";
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    // One counter per source; the kernel's present, blit and flip events are kept apart so a frame is not counted twice.
    private const int Sources = 5;
    private static readonly object Gate = new();
    // Recent present times per source (FILETIME). Real-time ETW delivers events in bursts about once a second,
    // so rates come from the events' own timestamps, never from when they arrive.
    private const int History = 4096;
    private static readonly long[][] Times = Enumerable.Range(0, Sources).Select(_ => new long[History]).ToArray();
    private static readonly int[] Next = new int[Sources], Stored = new int[Sources];
    private static volatile uint target;
    private static EventRecordCallback? callback;

    internal static int Run(string pipeName, int owner)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { pipe.Connect(10_000); }
        catch (Exception error) when (error is TimeoutException or IOException) { return 3; }
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        using var stop = new CancellationTokenSource();

        nint properties = Properties();
        ulong session = 0, trace = ulong.MaxValue;
        try
        {
            ControlTrace(0, SessionName, properties, 1);
            Marshal.FreeHGlobal(properties);
            properties = Properties();
            uint status = StartTrace(out session, SessionName, properties);
            if (status != 0) { writer.WriteLine("error " + status); return 4; }
            const ulong analytic = 0x8000000000000000, events = 0x2, present = 0x8000000;
            Enable(session, Dxgi, analytic | events);
            Enable(session, D3D9, analytic | events);
            Enable(session, DxgKrnl, present);
            trace = Open(out var name);
            if (trace == ulong.MaxValue) { writer.WriteLine("error open"); return 5; }
            writer.WriteLine("ready");

            var processing = new Thread(() =>
            {
                ProcessTrace([trace], 1, 0, 0);
                stop.Cancel();
            }) { IsBackground = true, Name = "Midna frame rate trace" };
            processing.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await reader.ReadLineAsync(stop.Token) is { } line)
                        if (uint.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != target) Retarget(id);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
                stop.Cancel();
            });
            _ = Task.Run(() =>
            {
                try { using var midna = Process.GetProcessById(owner); midna.WaitForExit(); }
                catch (ArgumentException) { }
                stop.Cancel();
            });

            while (!stop.Token.WaitHandle.WaitOne(1000))
            {
                string line = "none";
                lock (Gate)
                {
                    long now = DateTime.UtcNow.ToFileTimeUtc();
                    var windows = Enumerable.Range(0, Sources).Select(source => Window(source, now)).ToArray();
                    // The API-level events describe what the game presented; fall back to the kernel for OpenGL and Vulkan.
                    var chosen = windows[0].Frames > 0 ? windows[0] : windows[1].Frames > 0 ? windows[1] : windows.Skip(2).MaxBy(window => window.Frames);
                    if (chosen.Frames > 0)
                    {
                        double span = chosen.Span / 10_000.0;
                        line = string.Create(CultureInfo.InvariantCulture,
                            $"{chosen.Frames * 1000 / span:0.0} {span / chosen.Frames:0.00} {chosen.Worst / 10_000.0:0.00}");
                    }
                }
                try { writer.WriteLine(line); }
                catch (IOException) { break; }
            }
            GC.KeepAlive(name);
        }
        finally
        {
            if (trace != ulong.MaxValue) CloseTrace(trace);
            if (session != 0)
            {
                ControlTrace(session, null, properties, 1);
            }
            Marshal.FreeHGlobal(properties);
        }
        return 0;
    }

    /// <summary>Frame intervals in the last second of event time for one source, if it presented recently.</summary>
    private static (int Frames, long Span, long Worst) Window(int source, long now)
    {
        int stored = Stored[source];
        if (stored < 2) return default;
        var times = Times[source];
        long newest = times[(Next[source] - 1 + History) % History];
        // Nothing for 2.5 s, allowing for the trace's one-second flush: the app stopped presenting.
        if (newest < now - 25_000_000) return default;
        long oldest = newest, worst = 0, later = newest;
        int frames = 0;
        for (int i = 2; i <= stored; i++)
        {
            long time = times[(Next[source] - i + History) % History];
            if (time < newest - 10_000_000) break;
            worst = Math.Max(worst, later - time);
            later = oldest = time;
            frames++;
        }
        return frames == 0 || newest <= oldest ? default : (frames, newest - oldest, worst);
    }

    private static void Retarget(uint id)
    {
        lock (Gate)
        {
            target = id;
            Array.Clear(Stored);
        }
    }

    private static void Received(nint record)
    {
        // EVENT_RECORD: EVENT_HEADER.ProcessId at 12, TimeStamp (FILETIME) at 16, ProviderId at 24, EventDescriptor.Id at 40.
        uint process = (uint)Marshal.ReadInt32(record, 12);
        if (process != target || process == 0) return;
        var provider = Marshal.PtrToStructure<Guid>(record + 24);
        int id = (ushort)Marshal.ReadInt16(record, 40);
        int source;
        if (provider == Dxgi) source = id is 42 or 55 ? 0 : -1;
        else if (provider == D3D9) source = id == 1 ? 1 : -1;
        else if (provider == DxgKrnl) source = id switch { 184 => 2, 168 or 252 => 3, 166 => 4, _ => -1 };
        else source = -1;
        if (source < 0) return;
        long time = Marshal.ReadInt64(record, 16);
        lock (Gate)
        {
            if (process != target) return;
            Times[source][Next[source]] = time;
            Next[source] = (Next[source] + 1) % History;
            if (Stored[source] < History) Stored[source]++;
        }
    }

    private static void Enable(ulong session, Guid provider, ulong keywords) =>
        EnableTraceEx2(session, ref provider, 1, 4, keywords, 0, 0, 0);

    private const int PropertiesSize = 120, NameOffset = PropertiesSize;

    private static nint Properties()
    {
        int size = PropertiesSize + 2 * 1024;
        nint buffer = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
        Marshal.WriteInt32(buffer, 0, size);           // Wnode.BufferSize
        Marshal.WriteInt32(buffer, 40, 1);             // Wnode.ClientContext: query performance counter
        Marshal.WriteInt32(buffer, 44, 0x00020000);    // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(buffer, 48, 64);            // BufferSize (KB)
        Marshal.WriteInt32(buffer, 52, 4);             // MinimumBuffers
        Marshal.WriteInt32(buffer, 56, 16);            // MaximumBuffers
        Marshal.WriteInt32(buffer, 64, 0x100);         // EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(buffer, 68, 1);             // FlushTimer (s)
        Marshal.WriteInt32(buffer, 116, NameOffset);   // LoggerNameOffset
        return buffer;
    }

    private static ulong Open(out nint name)
    {
        const int size = 448;
        nint logfile = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(logfile, i, 0);
        name = Marshal.StringToHGlobalUni(SessionName);
        callback = Received;
        Marshal.WriteIntPtr(logfile, 8, name);                                         // LoggerName
        Marshal.WriteInt32(logfile, 28, 0x100 | 0x10000000);                           // real time, EVENT_RECORD callbacks
        Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback)); // EventRecordCallback
        ulong handle = OpenTrace(logfile);
        Marshal.FreeHGlobal(logfile);
        return handle;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void EventRecordCallback(nint record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint StartTrace(out ulong session, string name, nint properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint ControlTrace(ulong session, string? name, nint properties, uint control);
    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong session, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, nint parameters);
    [DllImport("advapi32.dll", EntryPoint = "OpenTraceW")] private static extern ulong OpenTrace(nint logfile);
    [DllImport("advapi32.dll")] private static extern uint ProcessTrace(ulong[] handles, uint count, nint start, nint end);
    [DllImport("advapi32.dll")] private static extern uint CloseTrace(ulong trace);
}

/// <summary>Midna's side of the frame rate helper: starts it once when asked, tells it which process to watch, and keeps its last reading.</summary>
internal sealed class FrameRateClient : IDisposable
{
    internal enum State { Off, Starting, Running, Declined, Failed }

    private CancellationTokenSource? stop;
    private StreamWriter? writer;
    private uint target;
    private FrameRateReading? latest;
    private long latestAt;

    internal State Status { get; private set; }

    internal FrameRateReading? Latest => Environment.TickCount64 - Volatile.Read(ref latestAt) < 2500 ? latest : null;

    /// <summary>Starts the helper. Windows asks for administrator permission unless Midna already has it.</summary>
    internal void Start()
    {
        if (Status is State.Starting or State.Running) return;
        Status = State.Starting;
        stop = new CancellationTokenSource();
        var token = stop.Token;
        _ = Task.Run(() => Connect(token));
    }

    internal void Watch(uint process)
    {
        if (process == target) return;
        target = process;
        latest = null;
        Send(process);
    }

    private void Send(uint process)
    {
        try { writer?.WriteLine(process.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task Connect(CancellationToken token)
    {
        string name = "Midna.FrameRate." + Guid.NewGuid().ToString("N");
        try
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            string? executable = Environment.ProcessPath;
            if (executable is null || Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            { Status = State.Failed; return; }
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
                Verb = IsElevated() ? "" : "runas", WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add(FrameRateHelper.Argument);
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            try { using var helper = Process.Start(start); }
            catch (Win32Exception error)
            {
                // 1223: the person declined the permission prompt.
                Status = error.NativeErrorCode == 1223 ? State.Declined : State.Failed;
                return;
            }
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            }
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            if (await reader.ReadLineAsync(token).ConfigureAwait(false) != "ready") { Status = State.Failed; return; }
            writer = output;
            Status = State.Running;
            if (target != 0) Send(target);
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                var parts = line.Split(' ');
                if (parts.Length == 3 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double frame) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double worst))
                    latest = new FrameRateReading(fps, frame, Math.Max(worst, frame));
                else latest = null;
                Volatile.Write(ref latestAt, Environment.TickCount64);
            }
            Status = State.Failed;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
        {
            if (Status != State.Off) Status = token.IsCancellationRequested ? State.Off : State.Failed;
        }
        finally { writer = null; }
    }

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>Stops the helper; it ends its trace session when the pipe closes.</summary>
    public void Dispose()
    {
        Status = State.Off;
        stop?.Cancel();
        stop = null;
    }
}
