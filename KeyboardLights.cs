using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Midna;

/// <summary>Vendor reports for the CHERRY MX-LP 2.1 over USB. One request is in flight at a time.</summary>
internal sealed class CherryKeyboard : IDisposable
{
    internal const string HardwareId = "vid_046a&pid_01b2";
    internal const int TableSize = 378, ChunkSize = 54;
    internal const byte ReadCapabilities = 3, ReadConfig = 5, WriteConfig = 6, ReadKeyTable = 7, ReadColors = 0x0A, WriteColors = 0x0B;
    private const int ReportSize = 64, HeaderSize = 8, ReplyTimeout = 400;
    private readonly SafeFileHandle handle;
    private readonly EventWaitHandle completed = new(false, EventResetMode.ManualReset);
    private readonly nint buffer = Marshal.AllocHGlobal(ReportSize), overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
    /// <summary>The slowest reply so far. The controller cannot scan keys while it is this busy.</summary>
    internal double SlowestReply { get; set; }

    internal CherryKeyboard()
    {
        // Collection 4 is the vendor interface; the others are the ordinary keyboard and media keys.
        string? path = Interfaces().FirstOrDefault(name =>
            name.Contains(HardwareId + "&col04#", StringComparison.OrdinalIgnoreCase));
        handle = path is null ? new SafeFileHandle() : CreateFile(path, 0xC0000000, 3, 0, 3, 0x40000000, 0);
        if (!handle.IsInvalid) return;
        int error = Marshal.GetLastWin32Error();
        Dispose();
        throw new IOException(path is null ? "The CHERRY keyboard is not connected by USB." : new Win32Exception(error).Message);
    }

    internal byte[] Read(byte command, int offset, int size)
    {
        var result = new byte[size];
        for (int at = 0; at < size; at += ChunkSize)
        {
            int count = Math.Min(ChunkSize, size - at);
            Request(command, offset + at, count, default).AsSpan(HeaderSize, count).CopyTo(result.AsSpan(at));
        }
        return result;
    }

    internal void Write(byte command, int offset, ReadOnlySpan<byte> data)
    {
        for (int at = 0; at < data.Length; at += ChunkSize)
        {
            var chunk = data.Slice(at, Math.Min(ChunkSize, data.Length - at));
            Request(command, offset + at, chunk.Length, chunk);
        }
    }

    private byte[] Request(byte command, int offset, int size, ReadOnlySpan<byte> payload)
    {
        var report = new byte[ReportSize];
        report[0] = 4;
        report[3] = command;
        report[4] = (byte)size;
        report[5] = (byte)offset;
        report[6] = (byte)(offset >> 8);
        report[7] = 0x55;
        payload.CopyTo(report.AsSpan(HeaderSize));
        long started = Stopwatch.GetTimestamp();
        Transfer(report, write: true);
        // Every open handle receives every reply, so another lighting app's answers can arrive in between. Windows queues 32 of them.
        for (int skipped = 0; skipped < 96; skipped++)
        {
            var reply = Transfer(new byte[ReportSize], write: false);
            if (reply[0] != 4 || reply[3] != command || reply[5] != report[5] || reply[6] != report[6]) continue;
            SlowestReply = Math.Max(SlowestReply, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (reply[7] is 0x55 || reply[7] is 0xFF && command is WriteConfig or WriteColors) return reply;
            throw new IOException("The keyboard rejected a lighting command.");
        }
        throw new IOException("The keyboard did not answer a lighting command.");
    }

    private byte[] Transfer(byte[] data, bool write)
    {
        completed.Reset();
        Marshal.StructureToPtr(new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() }, overlapped, false);
        Marshal.Copy(data, 0, buffer, ReportSize);
        bool done = write ? WriteFile(handle, buffer, ReportSize, 0, overlapped) : ReadFile(handle, buffer, ReportSize, 0, overlapped);
        if (!done && Marshal.GetLastWin32Error() is var error and not 997) throw new IOException(new Win32Exception(error).Message);
        bool timedOut = !completed.WaitOne(ReplyTimeout);
        if (timedOut) CancelIoEx(handle, overlapped);
        // Windows owns the buffer until a cancelled request finishes too.
        bool succeeded = GetOverlappedResult(handle, overlapped, out int count, true);
        if (timedOut || !succeeded || count != ReportSize) throw new IOException("The keyboard stopped responding.");
        Marshal.Copy(buffer, data, 0, ReportSize);
        return data;
    }

    private static string[] Interfaces()
    {
        var hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        if (CM_Get_Device_Interface_List_Size(out int length, ref hid, null, 0) != 0 || length < 2) return [];
        var names = new char[length];
        return CM_Get_Device_Interface_List(ref hid, null, names, length, 0) == 0
            ? new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    public void Dispose()
    {
        handle?.Dispose();
        completed.Dispose();
        Marshal.FreeHGlobal(buffer);
        Marshal.FreeHGlobal(overlapped);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle file, nint data, int size, nint read, nint overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(SafeFileHandle file, nint data, int size, nint written, nint overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetOverlappedResult(SafeFileHandle file, nint overlapped, out int count, bool wait);
    [DllImport("kernel32.dll")] private static extern bool CancelIoEx(SafeFileHandle file, nint overlapped);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static extern int CM_Get_Device_Interface_List_Size(out int length, ref Guid category, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static extern int CM_Get_Device_Interface_List(ref Guid category, string? device, [Out] char[] names, int length, uint flags);
}

/// <summary>The keys to light, as USB usages, likeliest first. Tab lights when it would finish the word.</summary>
internal sealed record KeyLights(int[] Keys, bool Tab);

/// <summary>
/// Keeps the keyboard white, and shows predictions, shortcuts, the bar and the heart on it without interrupting typing.
///
/// The controller applies colors at once, but about 350 ms after the last write it compares them with its stored profile
/// and saves any difference. Saving stops the key scan for 100 to 200 ms, which drops and delays keystrokes. So as long as
/// this object lives, a small write every <see cref="HoldInterval"/> keeps postponing that save, and the original lighting goes
/// back before the writes stop. The save then finds nothing to do: no pause, and no wear on the keyboard's storage.
/// </summary>
internal sealed class KeyboardLights : IDisposable
{
    private const int HoldInterval = 120, RetryDelay = 3000, CheckInterval = 5000;
    private const byte CustomMode = 8;
    private const int TabUsage = 0x2B, SemicolonUsage = 0x33;
    private static readonly int[] BarUsages = [0x49, 0x4C, 0x4B, 0x4E];
    private static readonly byte[][] Ranks = [[255, 25, 82], [140, 50, 255], [6, 100, 170]];
    internal static readonly byte[] Background = [110, 110, 110];
    private static readonly byte[] TabColor = [0, 255, 40];
    private readonly string backupPath;
    private readonly Thread thread;
    private readonly AutoResetEvent changed = new(false);
    private volatile KeyLights? typing;
    private volatile IReadOnlyDictionary<int, byte[]>? shortcuts, heart;
    private volatile byte[][]? bar;
    private volatile bool stopping;

    // Everything below belongs to the lights thread.
    private CherryKeyboard? keyboard;
    private Dictionary<int, int> offsets = [];
    private Original? original;
    private byte[] shown = [];
    private long lastWrite, lastCheck;

    private sealed record Original(string Header, string Colors);
    internal double SlowestReply { get; private set; }
    internal string? Error { get; private set; }

    internal KeyboardLights(string directory)
    {
        backupPath = Path.Combine(directory, "keyboard-lighting.json");
        thread = new Thread(Run) { IsBackground = true, Name = "Midna keyboard lights", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// <summary>Lights the likely next keys, or none when null.</summary>
    internal void Show(KeyLights? lights)
    {
        if (typing is null && lights is null) return;
        typing = lights;
        changed.Set();
    }

    /// <summary>Lights only these USB usages, over everything else, until null.</summary>
    internal void ShowShortcuts(IReadOnlyDictionary<int, byte[]>? colors)
    {
        if (shortcuts is null && colors is null) return;
        shortcuts = colors;
        changed.Set();
    }

    /// <summary>Colors Insert, Delete, Page Up and Page Down, from the top, or leaves them white when null.</summary>
    internal void ShowBar(byte[][]? colors)
    {
        var before = bar;
        bar = colors;
        if (!(before ?? []).SelectMany(color => color).SequenceEqual((colors ?? []).SelectMany(color => color))) changed.Set();
    }

    /// <summary>Colors these USB usages under everything else, until null.</summary>
    internal void ShowHeart(IReadOnlyDictionary<int, byte[]>? colors)
    {
        if (heart is null && colors is null) return;
        heart = colors;
        changed.Set();
    }

    private void Run()
    {
        long retryAt = 0;
        while (!stopping)
        {
            long next = keyboard is null ? retryAt : lastWrite + HoldInterval;
            changed.WaitOne((int)Math.Clamp(next - Environment.TickCount64, 0, RetryDelay));
            if (stopping) break;
            if (keyboard is null && Environment.TickCount64 < retryAt) continue;
            if (!Attempt(() => { if (keyboard is null) Enter(); else Draw(); })) retryAt = Environment.TickCount64 + RetryDelay;
        }
        if (keyboard is not null) Attempt(Leave);
    }

    private bool Attempt(Action action)
    {
        try
        {
            action();
            Error = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            // The backup stays, so the next connection restores the lighting.
            Error = error.Message;
            Close();
            return false;
        }
    }

    private void Enter()
    {
        keyboard = new CherryKeyboard();
        if (keyboard.Read(CherryKeyboard.ReadCapabilities, 0, 8) is not [0xAA, 0x55, ..]) throw new IOException("This CHERRY controller is not supported.");
        if (keyboard.Read(CherryKeyboard.ReadConfig, 0, 1)[0] != 0) throw new IOException("Select the keyboard's first lighting profile.");
        var table = keyboard.Read(CherryKeyboard.ReadKeyTable, 0, CherryKeyboard.TableSize);
        offsets = [];
        for (int offset = 0; offset < table.Length; offset += 3)
            if (table[offset] == 0x20 && table[offset + 1] == 0) offsets.TryAdd(table[offset + 2], offset);
        if (!Letters.All(offsets.ContainsKey)) throw new IOException("The CHERRY key table is missing letter keys.");

        // A Midna that stopped abruptly left its own colors on the keyboard, so the backup is what to restore.
        if (File.Exists(backupPath)) original = JsonSerializer.Deserialize<Original>(File.ReadAllText(backupPath));
        else
        {
            original = new(Convert.ToHexString(keyboard.Read(CherryKeyboard.ReadConfig, 1, 8)),
                Convert.ToHexString(keyboard.Read(CherryKeyboard.ReadColors, 0, CherryKeyboard.TableSize)));
            File.WriteAllText(backupPath + ".tmp", JsonSerializer.Serialize(original));
            File.Move(backupPath + ".tmp", backupPath, true);
        }
        if (original is not { Header.Length: 16, Colors.Length: CherryKeyboard.TableSize * 2 })
        {
            // Nothing useful to restore, and keeping it would block the lights for good.
            File.Delete(backupPath);
            throw new IOException("The keyboard lighting backup is incomplete.");
        }
        shown = Frame();
        keyboard.Write(CherryKeyboard.WriteColors, 0, shown);
        ShowCustomColors();
        lastWrite = lastCheck = Environment.TickCount64;
    }

    private void ShowCustomColors()
    {
        var header = Convert.FromHexString(original!.Header);
        // Mode 8 shows the custom colors; brightness 4 is the maximum. Speed, direction and tint stay as they were.
        (header[0], header[1], header[4]) = (CustomMode, 4, 0);
        keyboard!.Write(CherryKeyboard.WriteConfig, 1, header);
    }

    /// <summary>Waking from sleep or the keyboard's own shortcuts can switch it to another effect or profile.</summary>
    private void Check()
    {
        lastCheck = Environment.TickCount64;
        var config = keyboard!.Read(CherryKeyboard.ReadConfig, 0, 2);
        if (config[0] != 0) throw new IOException("Select the keyboard's first lighting profile.");
        if (config[1] != CustomMode) ShowCustomColors();
    }

    private static IEnumerable<int> Letters => Enumerable.Range(4, 26).Append(SemicolonUsage);

    private byte[] Frame()
    {
        var frame = new byte[CherryKeyboard.TableSize];
        if (shortcuts is { } map)
        {
            // Everything else goes dark, so only the keys that do something stand out.
            foreach (var (usage, color) in map) Light(usage, color);
            return frame;
        }
        // White everywhere, dimmer than the predictions so their colors stand out.
        for (int offset = 0; offset < frame.Length; offset += 3) Background.CopyTo(frame, offset);
        if (heart is { } picture)
            foreach (var (usage, color) in picture) Light(usage, color);
        if (bar is { } meter)
            for (int key = 0; key < BarUsages.Length; key++) Light(BarUsages[key], meter[key]);
        if (typing is { } lights)
        {
            for (int rank = 0; rank < Math.Min(lights.Keys.Length, Ranks.Length); rank++) Light(lights.Keys[rank], Ranks[rank]);
            if (lights.Tab) Light(TabUsage, TabColor);
        }
        return frame;

        void Light(int usage, byte[] color)
        {
            if (offsets.TryGetValue(usage, out int offset)) color.CopyTo(frame, offset);
        }
    }

    private void Draw()
    {
        var next = Frame();
        bool wrote = false;
        var changes = Enumerable.Range(0, next.Length / 3).Where(key => !next.AsSpan(key * 3, 3).SequenceEqual(shown.AsSpan(key * 3, 3))).ToArray();
        if (changes.Length > next.Length / CherryKeyboard.ChunkSize)
        {
            // Past this many keys, one stretch of the table takes fewer reports.
            int start = changes[0] * 3;
            keyboard!.Write(CherryKeyboard.WriteColors, start, next.AsSpan(start, changes[^1] * 3 + 3 - start));
            shown = next;
            wrote = true;
        }
        // Turn the old keys white before lighting the new ones, so a glance never sees more than one prediction.
        foreach (bool lighting in new[] { false, true })
            for (int offset = 0; offset < next.Length; offset += 3)
            {
                var color = next.AsSpan(offset, 3);
                if (color.SequenceEqual(shown.AsSpan(offset, 3)) || color.SequenceEqual(Background) == lighting) continue;
                keyboard!.Write(CherryKeyboard.WriteColors, offset, color);
                color.CopyTo(shown.AsSpan(offset));
                wrote = true;
            }
        if (!wrote)
        {
            if (Environment.TickCount64 - lastWrite < HoldInterval) return;
            int hold = offsets[4];
            keyboard!.Write(CherryKeyboard.WriteColors, hold, shown.AsSpan(hold, 3));
        }
        lastWrite = Environment.TickCount64;
        if (lastWrite - lastCheck >= CheckInterval) Check();
        SlowestReply = Math.Max(SlowestReply, keyboard!.SlowestReply);
    }

    private void Leave()
    {
        byte[] header = Convert.FromHexString(original!.Header), colors = Convert.FromHexString(original.Colors);
        keyboard!.Write(CherryKeyboard.WriteColors, 0, colors);
        keyboard.Write(CherryKeyboard.WriteConfig, 1, header);
        if (!keyboard.Read(CherryKeyboard.ReadConfig, 1, header.Length).AsSpan().SequenceEqual(header) ||
            !keyboard.Read(CherryKeyboard.ReadColors, 0, colors.Length).AsSpan().SequenceEqual(colors))
            throw new IOException("The keyboard did not take its lighting back.");
        SlowestReply = Math.Max(SlowestReply, keyboard.SlowestReply);
        File.Delete(backupPath);
        Close();
    }

    private void Close()
    {
        keyboard?.Dispose();
        keyboard = null;
        original = null;
    }

    public void Dispose()
    {
        if (stopping) return;
        stopping = true;
        changed.Set();
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
