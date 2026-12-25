using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Midna;

/// <summary>Turns each use of the CHERRY keyboard's lights on and off with its setting. The keys are plain white during games and on the lock screen.</summary>
internal sealed partial class DesktopShell
{
    private KeyboardLights? keyboardLights;
    private KeyboardAssistant? keyboardAssistant;
    private KeyboardShortcuts? keyboardShortcuts;
    private KeyboardBar? keyboardBar;
    private KeyboardHeart? keyboardHeart;

    private void ConfigureKeyboardLights()
    {
        bool typing = !preview && preferences.KeyboardAssistant && KeyboardModel.Available, shortcuts = !preview && preferences.KeyboardShortcutMap,
            bar = !preview && preferences.KeyboardBar, heart = !preview && preferences.KeyboardHeart;
        if (typing || shortcuts || bar || heart) keyboardLights ??= new KeyboardLights(Path.GetDirectoryName(settingsFile)!);
        if (typing)
        {
            keyboardAssistant ??= new KeyboardAssistant(keyboardLights!, KeyboardModel.DirectoryPath);
            keyboardAssistant.Configure(preferences.KeyboardCompleteWithTab, preferences.KeyboardCorrectWords);
        }
        else Release(ref keyboardAssistant);
        if (shortcuts) keyboardShortcuts ??= new KeyboardShortcuts(keyboardLights!, ActiveShortcuts);
        else Release(ref keyboardShortcuts);
        if (bar) keyboardBar ??= new KeyboardBar(keyboardLights!);
        else Release(ref keyboardBar);
        if (heart) keyboardHeart ??= new KeyboardHeart(keyboardLights!);
        else Release(ref keyboardHeart);
        if (!typing && !shortcuts && !bar && !heart) Release(ref keyboardLights);
        UpdateKeyboardLights();

        static void Release<T>(ref T? item) where T : class, IDisposable
        {
            item?.Dispose();
            item = null;
        }
    }

    private IEnumerable<KeyboardShortcut> ActiveShortcuts() =>
        (windowManager?.ActiveShortcuts ?? []).Concat(snapHotkeys?.ActiveShortcuts ?? []);

    private void UpdateKeyboardLights()
    {
        bool rest = gamingQuiet || DesktopLocked;
        if (keyboardAssistant is { } assistant) assistant.Paused = rest;
        if (keyboardShortcuts is { } map) map.Paused = rest;
        if (keyboardHeart is { } heart) heart.Paused = rest;
        if (keyboardBar is not { } bar) return;
        bar.Paused = rest;
        bar.Update(new(dock.FocusTimer, errands?.Status));
    }

    private void StopKeyboardLights()
    {
        keyboardAssistant?.Dispose();
        keyboardShortcuts?.Dispose();
        keyboardBar?.Dispose();
        keyboardHeart?.Dispose();
        // Last: this puts the keyboard's own lighting back.
        keyboardLights?.Dispose();
    }

    private bool HandleTypedKey(uint key, uint scan, bool released)
    {
        keyboardShortcuts?.HandleKey(key, released);
        keyboardHeart?.HandleKey();
        if (feedback?.HandleKey(key, released) == true) return true;
        return keyboardAssistant?.HandleKey(key, released) == true || ExpandSearchSnippet(key, scan, released);
    }
}
