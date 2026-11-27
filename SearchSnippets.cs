using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Midna;

internal sealed class SearchSnippets : IDisposable
{
    private readonly FileSystemWatcher? watcher;
    private volatile Dictionary<string, string> snippets = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] keys = new byte[256];
    private readonly char[] translated = new char[4];
    private readonly char[] trigger = new char[33];
    private int length;
    private uint consumed;
    private nint foreground, focus;
    private long lastKey;
    internal string[] IgnoredApplications { get; private set; } = [];

    internal SearchSnippets()
    {
        Reload();
        try
        {
            Directory.CreateDirectory(SearchConfiguration.DirectoryPath);
            watcher = new(SearchConfiguration.DirectoryPath, "search.json");
            watcher.Changed += (_, _) => Reload();
            watcher.Created += (_, _) => Reload();
            watcher.Deleted += (_, _) => Reload();
            watcher.Renamed += (_, _) => Reload();
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void Reload()
    {
        var configuration = SearchConfiguration.Read();
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in configuration.Snippets ?? [])
        {
            var name = key.TrimStart(';');
            if (name.Length is > 0 and <= 32 && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-') &&
                value is { Length: > 0 and <= 4096 })
                next.TryAdd(";" + name, value);
        }
        IgnoredApplications = configuration.ClipboardIgnore ?? [];
        snippets = next;
    }

    internal bool Key(uint key, uint scan, bool released)
    {
        if (key == consumed)
        {
            if (released) consumed = 0;
            return true;
        }
        var catalog = snippets;
        if (released || catalog.Count == 0) return false;
        if (key is 0x10 or 0xA0 or 0xA1) return false;
        if (Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C))
        {
            length = 0;
            return false;
        }
        if (length == 0 && key < 0xBA) return false;
        nint current = Native.GetForegroundWindow();
        uint thread = Native.GetWindowThreadProcessId(current, out uint process);
        if (process == 0 || process == Environment.ProcessId) { length = 0; return false; }
        var gui = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        if (!GetGUIThreadInfo(thread, ref gui) || gui.Focus == 0) { length = 0; return false; }
        long now = Environment.TickCount64;
        if (current != foreground || gui.Focus != focus || now - lastKey > 5000) length = 0;
        foreground = current;
        focus = gui.Focus;
        lastKey = now;
        if (key is 0x20 or 0x09)
        {
            int count = length;
            length = 0;
            if (count < 2 || Held(0x10) || !catalog.TryGetValue(new string(trigger, 0, count), out var template) ||
                SearchClipboard.PrivateOwner(current, IgnoredApplications)) return false;
            string value = SearchConfiguration.Expand(template, SearchClipboard.ReadSnippetText);
            if (value.Length > 4096 || Native.GetForegroundWindow() != current ||
                !Native.ReplaceTypedText(count, key == 0x20 ? value + " " : value)) return false;
            consumed = key;
            return true;
        }
        if (key == 8) { length = Math.Max(0, length - 1); return false; }
        Array.Clear(keys);
        if (Held(0x10)) keys[0x10] = 0x80;
        keys[0x14] = (byte)(GetKeyState(0x14) & 1);
        if (ToUnicodeEx(key, scan, keys, translated, translated.Length, 4, GetKeyboardLayout(thread)) != 1)
        { length = 0; return false; }
        char character = translated[0];
        if (character == ';') { length = 1; trigger[0] = character; }
        else if (length > 0 && length < trigger.Length && (char.IsAsciiLetterOrDigit(character) || character is '_' or '-'))
            trigger[length++] = character;
        else length = 0;
        return false;
    }

    private static bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;
    public void Dispose() => watcher?.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThread
    {
        internal int Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThread info);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] value, int capacity, uint flags, nint layout);
}
