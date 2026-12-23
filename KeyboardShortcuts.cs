using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Midna;

/// <summary>One of Midna's shortcuts that Windows accepted, with RegisterHotKey's modifiers.</summary>
internal readonly record struct KeyboardShortcut(uint Modifiers, uint Key, string Command);

/// <summary>While Alt or Ctrl+Alt is held, lights the keys that do something in Midna and darkens the rest.</summary>
internal sealed class KeyboardShortcuts : IDisposable
{
    internal const uint Alt = 1, Control = 2, Shift = 4;
    // A quick Alt+Tab or menu shortcut should not flash the whole keyboard.
    private const int ShowDelay = 220, CheckDelay = 120;
    private static readonly byte[] Arrange = [0, 110, 255], Space = [140, 50, 255], CurrentSpace = [255, 255, 255], Resize = [255, 110, 0],
        Window = [0, 255, 90], Close = [255, 0, 0];

    private readonly KeyboardLights lights;
    private readonly Func<IEnumerable<KeyboardShortcut>> shortcuts;
    private readonly Timer timer;
    private readonly object gate = new();
    private uint modifiers;
    private bool shown, dismissed, disposed;
    private volatile bool paused;

    internal KeyboardShortcuts(KeyboardLights lights, Func<IEnumerable<KeyboardShortcut>> shortcuts)
    {
        (this.lights, this.shortcuts) = (lights, shortcuts);
        timer = new Timer(_ => Check());
    }

    internal bool Paused
    {
        set
        {
            if (paused == value) return;
            paused = value;
            if (value) lock (gate) Hide();
        }
    }

    /// <summary>Called by the keyboard hook for every key, before Windows updates the key's state.</summary>
    internal void HandleKey(uint key, bool released)
    {
        if (key is not (>= 0xA0 and <= 0xA5 or 0x5B or 0x5C))
        {
            if (released || modifiers == 0) return;
            lock (gate)
            {
                // Someone using another app's shortcut is not looking for one of Midna's.
                if (modifiers == 0 || dismissed || shortcuts().Any(shortcut => shortcut.Modifiers == modifiers && shortcut.Key == key)) return;
                dismissed = true;
                Hide();
            }
            return;
        }
        lock (gate)
        {
            if (disposed || paused) return;
            uint now = Modifiers(code => code == key ? !released : Held(code));
            if (now == modifiers) return;
            if (modifiers == 0 || now == 0) dismissed = false;
            modifiers = now;
            if (now == 0 || dismissed) Hide();
            else timer.Change(shown ? 0 : ShowDelay, CheckDelay);
        }
    }

    // AltGr types characters, although Windows reports it as Ctrl+Alt.
    private static uint Modifiers(Func<int, bool> held) => held(0xA5) || held(0x5B) || held(0x5C) || !held(0xA4) ? 0 :
        Alt | (held(0xA2) || held(0xA3) ? Control : 0) | (held(0xA0) || held(0xA1) ? Shift : 0);

    private static bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    private void Check()
    {
        lock (gate)
        {
            if (disposed || paused || dismissed || modifiers == 0) return;
            // The lock screen and elevated apps can swallow the release.
            if (Modifiers(Held) != modifiers)
            {
                modifiers = 0;
                Hide();
                return;
            }
            nint layout = GetKeyboardLayout(Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _));
            var colors = Colors(shortcuts().Where(shortcut => shortcut.Modifiers == modifiers), KeyboardBar.ReadSpaces(), layout);
            shown = colors.Count > 0;
            lights.ShowShortcuts(shown ? colors : null);
        }
    }

    private void Hide()
    {
        timer.Change(Timeout.Infinite, Timeout.Infinite);
        shown = false;
        lights.ShowShortcuts(null);
    }

    internal static Dictionary<int, byte[]> Colors(IEnumerable<KeyboardShortcut> shortcuts, (int Current, int Count) spaces, nint layout)
    {
        var colors = new Dictionary<int, byte[]>();
        foreach (var (_, key, command) in shortcuts)
            if (Usage(key, layout) is { } usage && Color(command) is { } color) colors[usage] = color;
        return colors;

        byte[]? Color(string command) => command.Split(' ') switch
        {
            [_, "--space", var number] => int.Parse(number) is var space && space > spaces.Count ? null : space == spaces.Current ? CurrentSpace : Space,
            [_, "--next-space" or "--previous-space" or "--recent-space"] => spaces.Count > 1 ? Space : null,
            ["focus" or "move" or "snap", ..] => Arrange,
            ["resize", ..] => Resize,
            ["close"] => Close,
            _ => Window
        };
    }

    /// <summary>The USB usage of the key with this virtual key code. Letters move with the layout; the rest do not.</summary>
    internal static int? Usage(uint key, nint layout) => key switch
    {
        >= 'A' and <= 'Z' => KeyboardAssistant.Usage((char)(key + 32), layout),
        >= '1' and <= '9' => 0x1E + (int)(key - '1'),
        0x08 => 0x2A, 0x0D => 0x28, 0x20 => 0x2C,
        0x21 => 0x4B, 0x22 => 0x4E, 0x23 => 0x4D, 0x24 => 0x4A,
        0x25 => 0x50, 0x26 => 0x52, 0x27 => 0x4F, 0x28 => 0x51,
        0x2D => 0x49, 0x2E => 0x4C,
        _ => null
    };

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            Hide();
            disposed = true;
        }
        timer.Dispose();
    }

    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
}
