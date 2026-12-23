using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Midna;

/// <summary>
/// Follows typing on the CHERRY keyboard, lights the likely next keys, and can finish or fix words.
/// Keystrokes arrive through Raw Input, which runs beside normal input, so nothing here can hold a key up.
/// The text stays in memory, is never written anywhere, and is dropped when the focus, the caret or the app changes.
/// </summary>
internal sealed class KeyboardAssistant : IDisposable
{
    private const int LongestContext = 160, KeptContext = 80, IdleDelay = 10_000, CompletionPause = 350, RecheckDelay = 1500;
    private readonly KeyboardLights lights;
    private readonly BlockingCollection<Stroke> strokes = [];
    private readonly Thread worker, listener;
    private readonly string modelDirectory;
    private Dispatcher? listenerDispatcher;
    private volatile bool disposed, paused, complete, correct;
    // Written by the worker, read by the keyboard hook.
    private volatile Offer? offer;
    private int hookKeys;
    private volatile bool consumedTab;
    private long ownInputUntil;

    private sealed record Offer(string Text, nint Window);
    internal enum StrokeKind { Reset, Character, Backspace, Accept, Refresh }
    internal readonly record struct Stroke(StrokeKind Kind, char Character = '\0', nint Window = 0, nint Focus = 0, nint Layout = 0,
        int HookKeys = 0, string? Text = null);

    internal KeyboardAssistant(KeyboardLights lights, string modelDirectory)
    {
        this.modelDirectory = modelDirectory;
        this.lights = lights;
        worker = new Thread(Work) { IsBackground = true, Name = "Midna keyboard predictions", Priority = ThreadPriority.BelowNormal };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        listener = new Thread(Listen) { IsBackground = true, Name = "Midna keyboard assistant" };
        listener.SetApartmentState(ApartmentState.STA);
        listener.Start();
    }

    internal void Configure(bool completeWithTab, bool correctWords)
    {
        (complete, correct) = (completeWithTab, correctWords);
        if (!completeWithTab) offer = null;
        Post(new(StrokeKind.Refresh));
    }

    /// <summary>Forgets the text and turns the keys white, for games and the lock screen.</summary>
    internal bool Paused
    {
        get => paused;
        set
        {
            if (paused == value) return;
            paused = value;
            offer = null;
            Post(new(StrokeKind.Reset));
        }
    }

    internal void Post(Stroke stroke)
    {
        try { if (!disposed) strokes.Add(stroke); }
        catch (InvalidOperationException) { }
    }

    /// <summary>Called by the keyboard hook for every key. Takes Tab while a completion is lit, and does no other work here.</summary>
    internal bool HandleKey(uint key, bool released)
    {
        if (key != 9)
        {
            if (released || key is >= 0xA0 and <= 0xA5 or >= 0x10 and <= 0x12 or 0x14) return false;
            Interlocked.Increment(ref hookKeys);
            offer = null;
            return false;
        }
        if (consumedTab)
        {
            if (released) consumedTab = false;
            return true;
        }
        if (released) return false;
        Interlocked.Increment(ref hookKeys);
        var ready = offer;
        offer = null;
        if (ready is null || !complete || paused || Held(0x10) || Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C) ||
            Native.GetForegroundWindow() != ready.Window) return false;
        consumedTab = true;
        Post(new(StrokeKind.Accept, Window: ready.Window, Text: ready.Text));
        return true;
    }

    private static bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    // Predictions

    private void Work()
    {
        KeyboardModel? model = null;
        var text = new StringBuilder();
        bool secret = false, skipWord = false, tryCorrection = false, tryCompletion = false;
        string? predicted = null;
        int[] likely = [];
        // A word whose fix was taken back at once is one the person meant.
        string? justFixed = null;
        var meant = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        nint window = 0, focus = 0, layout = 0;
        int spaceKeys = 0;
        long lastKey = 0;
        bool Active() => lastKey != 0;

        bool Insert(int erase, string value)
        {
            Volatile.Write(ref ownInputUntil, Environment.TickCount64 + 250);
            return Native.ReplaceTypedText(erase, value);
        }

        void Forget()
        {
            text.Clear();
            skipWord = tryCorrection = tryCompletion = false;
            justFixed = null;
            offer = null;
        }

        void Type(char value)
        {
            if (text.Length >= LongestContext)
            {
                // The model reads less than this, so the rest need not stay in memory.
                string tail = text.ToString(text.Length - KeptContext, KeptContext);
                text.Clear().Append(tail[(tail.IndexOf(' ') + 1)..]);
            }
            text.Append(value);
        }

        void Apply(Stroke stroke)
        {
            // Every key drops the offer, even one that leaves the text as it was, so work out the lights again.
            predicted = null;
            switch (stroke.Kind)
            {
                case StrokeKind.Refresh: return;
                case StrokeKind.Reset:
                    Forget();
                    if (paused) lastKey = 0;
                    return;
                case StrokeKind.Accept:
                    if (stroke.Text is not { Length: > 0 } rest || stroke.Window != window || Native.GetForegroundWindow() != window) return;
                    if (!Insert(0, rest)) { Forget(); return; }
                    foreach (char value in rest) Type(value);
                    lastKey = Environment.TickCount64;
                    return;
            }
            if (paused) return;
            long now = Environment.TickCount64;
            bool moved = stroke.Window != window || stroke.Focus != focus;
            if (moved) Forget();
            if (moved || text.Length == 0 || now - lastKey > RecheckDelay) secret = IsSecret(stroke.Window);
            (window, focus, layout, lastKey) = (stroke.Window, stroke.Focus, stroke.Layout, now);
            if (secret) { Forget(); return; }
            tryCorrection = false;
            string? fixedWord = justFixed;
            justFixed = null;
            if (stroke.Kind == StrokeKind.Backspace)
            {
                if (fixedWord is not null) meant.Add(fixedWord);
                if (text.Length == 0) return;
                text.Length--;
                return;
            }
            char character = stroke.Character;
            if (character is < ' ' or > '~')
            {
                // The model only knows English letters, so sit out the rest of an accented word.
                Forget();
                skipWord = true;
                return;
            }
            if (skipWord)
            {
                if (character == ' ') skipWord = false;
                return;
            }
            Type(character);
            tryCorrection = character == ' ';
            spaceKeys = stroke.HookKeys;
        }

        void Think()
        {
            if (text.Length == 0)
            {
                lights.Show(null);
                return;
            }
            string typed = text.ToString();
            if (tryCorrection)
            {
                tryCorrection = false;
                string word = typed[(typed.TrimEnd(' ').LastIndexOf(' ') + 1)..].TrimEnd(' ');
                if (correct && !meant.Contains(word) && model!.Correct(typed, letter => UsKey(letter, layout)) is { } edited && ReplaceWord(typed, edited))
                {
                    justFixed = word;
                    text.Clear().Append(typed = edited);
                }
            }
            if (typed != predicted)
            {
                offer = null;
                predicted = typed;
                likely = model!.NextLetters(typed).Select(letter => Usage(letter, layout)).OfType<int>().ToArray();
                tryCompletion = complete;
                lights.Show(new(likely, false));
            }
            if (!tryCompletion || Environment.TickCount64 - lastKey < CompletionPause) return;
            tryCompletion = false;
            // A key pressed since this text arrives as another stroke and makes a new offer.
            // Stop at the end of the word: a space here would double the one people type next.
            if (model!.Complete(typed).TrimEnd(' ') is not { Length: > 0 } rest || strokes.Count > 0) return;
            offer = new(rest, window);
            lights.Show(new(likely, true));
        }

        bool ReplaceWord(string typed, string edited)
        {
            int start = typed.TrimEnd(' ').LastIndexOf(' ') + 1;
            if (!edited.EndsWith(' ') || edited.Length <= start || !edited.StartsWith(typed[..start], StringComparison.Ordinal)) return false;
            string word = edited[start..];
            // Editing under someone who is already typing the next word would scramble it.
            if (word.TrimEnd(' ').Any(letter => !char.IsAsciiLetter(letter)) || strokes.Count > 0 ||
                Volatile.Read(ref hookKeys) != spaceKeys || Native.GetForegroundWindow() != window) return false;
            return Insert(typed.Length - start, word);
        }

        try
        {
            // The first run compiles the engine, so do it before anyone types.
            model = new KeyboardModel(modelDirectory);
            model.NextLetters("hello");
            while (!disposed)
            {
                long quiet = Environment.TickCount64 - lastKey;
                int wait = !Active() ? Timeout.Infinite : (int)Math.Max(1, (tryCompletion ? CompletionPause : IdleDelay) - quiet);
                if (strokes.TryTake(out var stroke, wait))
                {
                    do Apply(stroke); while (strokes.TryTake(out stroke));
                }
                if (Active() && Environment.TickCount64 - lastKey >= IdleDelay)
                {
                    lastKey = 0;
                    offer = null;
                    lights.Show(null);
                    continue;
                }
                Think();
            }
        }
        catch (InvalidOperationException) when (disposed) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The assistant is optional: without its model, leave the keyboard alone.
            offer = null;
            lights.Show(null);
        }
    }

    private static bool IsSecret(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint process);
        if (process == 0 || process == Environment.ProcessId || SearchClipboard.PrivateOwner(window)) return true;
        // When an app cannot say what has the focus, assume it might be a password.
        try { return AutomationElement.FocusedElement?.Current.IsPassword ?? true; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or TimeoutException or
            InvalidOperationException or UnauthorizedAccessException) { return true; }
    }

    // Scan codes of the letter positions on a US board, in USB usage order (A is usage 4), then the semicolon.
    private static readonly byte[] LetterScans =
    [
        0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32,
        0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C
    ];

    /// <summary>Which physical key types a letter in the app's keyboard layout, such as AZERTY.</summary>
    internal static int? Usage(char letter, nint layout)
    {
        short found = VkKeyScanEx(letter, layout);
        if (found == -1 || (found >> 8) != 0) return null;
        uint scan = MapVirtualKeyEx((uint)(found & 0xFF), 0, layout);
        int index = Array.IndexOf(LetterScans, (byte)scan);
        return index >= 0 ? 4 + index : scan == 0x27 ? 0x33 : null;
    }

    /// <summary>What the key that types a letter would type on a US board.</summary>
    internal static char UsKey(char letter, nint layout) => Usage(letter, layout) switch
    {
        null => letter,
        0x33 => ';',
        int usage => (char)('a' + usage - 4)
    };

    // Raw Input

    private readonly Dictionary<nint, bool> devices = [];
    private readonly byte[] keyState = new byte[256];
    private readonly char[] translated = new char[4];

    private void Listen()
    {
        listenerDispatcher = Dispatcher.CurrentDispatcher;
        using var source = new HwndSource(new HwndSourceParameters("Midna keyboard assistant") { ParentWindow = -3 });
        source.AddHook(Receive);
        RawDevice[] register = [new() { Page = 1, Usage = 6, Flags = 0x100, Target = source.Handle }];
        if (disposed || !RegisterRawInputDevices(register, 1, Marshal.SizeOf<RawDevice>())) return;
        try { Dispatcher.Run(); }
        finally
        {
            register[0] = new() { Page = 1, Usage = 6, Flags = 1 };
            RegisterRawInputDevices(register, 1, Marshal.SizeOf<RawDevice>());
        }
    }

    private nint Receive(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x00FF || disposed || paused) return 0;
        int size = Marshal.SizeOf<RawKeyboard>();
        if (GetRawInputData(lParam, 0x10000003, out var input, ref size, 24) is <= 0 || input.Type != 1 || (input.Flags & 1) != 0) return 0;
        uint key = input.Key;
        if (key is 0x10 or 0x11 or 0x12 or 0x14 or 0x90 or 0x91 or >= 0xFF) return 0;
        // Text from another keyboard, or typed by a program, moves the caret somewhere unknown.
        if (input.Device == 0 && Environment.TickCount64 < Volatile.Read(ref ownInputUntil)) return 0;
        if (!IsCherry(input.Device)) { Post(new(StrokeKind.Reset)); return 0; }
        if (key == 9 && consumedTab) return 0;
        bool shift = Held(0x10), control = Held(0x11), alt = Held(0x12), windows = Held(0x5B) || Held(0x5C);
        // The low bit reports a click since the last key, which may have moved the caret.
        bool clicked = Native.GetAsyncKeyState(1) != 0;
        if (clicked) Post(new(StrokeKind.Reset));
        if (windows || control != alt) { Post(new(StrokeKind.Reset)); return 0; }

        nint current = Native.GetForegroundWindow();
        uint thread = Native.GetWindowThreadProcessId(current, out _);
        var gui = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        nint focus = GetGUIThreadInfo(thread, ref gui) ? gui.Focus : 0, layout = GetKeyboardLayout(thread);
        int seen = Volatile.Read(ref hookKeys);
        if (key == 8)
        {
            Post(new(control ? StrokeKind.Reset : StrokeKind.Backspace, Window: current, Focus: focus, Layout: layout, HookKeys: seen));
            return 0;
        }
        Array.Clear(keyState);
        if (shift) keyState[0x10] = 0x80;
        if (control) keyState[0x11] = keyState[0x12] = 0x80; // AltGr
        keyState[0x14] = (byte)(GetKeyState(0x14) & 1);
        // Flag 4 leaves the app's own dead keys alone.
        int count = ToUnicodeEx(key, input.Scan, keyState, translated, translated.Length, 4, layout);
        if (count == 0 || count > 0 && translated[0] < ' ') { Post(new(StrokeKind.Reset)); return 0; }
        // A dead key starts an accented letter.
        char character = count == 1 ? translated[0] : '\u00A0';
        Post(new(StrokeKind.Character, character, current, focus, layout, seen));
        return 0;
    }

    private bool IsCherry(nint device)
    {
        if (device == 0) return false;
        if (devices.TryGetValue(device, out bool known)) return known;
        var name = new char[512];
        int length = name.Length;
        int copied = GetRawInputDeviceInfo(device, 0x20000007, name, ref length);
        return devices[device] = copied > 0 &&
            new string(name, 0, Math.Min(copied, name.Length)).Contains(CherryKeyboard.HardwareId, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        offer = null;
        strokes.CompleteAdding();
        listenerDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        worker.Join(TimeSpan.FromMilliseconds(500));
        listener.Join(TimeSpan.FromMilliseconds(500));
        lights.Show(null);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        internal uint Type, Size;
        internal nint Device, Parameter;
        internal ushort Scan, Flags, Reserved, Key;
        internal uint Message, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThread
    {
        internal int Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices([In] RawDevice[] devices, int count, int size);
    [DllImport("user32.dll")] private static extern int GetRawInputData(nint input, uint command, out RawKeyboard data, ref int size, int header);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW")]
    private static extern int GetRawInputDeviceInfo(nint device, uint command, [Out] char[] name, ref int length);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanEx(char character, nint layout);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyEx(uint code, uint type, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] value, int capacity, uint flags, nint layout);
}
