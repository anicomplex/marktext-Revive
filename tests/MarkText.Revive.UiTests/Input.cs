using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MarkText.Revive.UiTests;

/// <summary>A real keyboard and mouse: the events go through Windows like those of a person.</summary>
internal static partial class Input
{
    [LibraryImport("user32.dll")] private static partial void keybd_event(byte key, byte scan, uint flags, nint extra);
    [LibraryImport("user32.dll")] private static partial void mouse_event(uint flags, int x, int y, int data, nint extra);
    [LibraryImport("user32.dll")] private static partial int SetCursorPos(int x, int y);
    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static partial uint MapVirtualKey(uint code, uint type);
    [LibraryImport("user32.dll", EntryPoint = "VkKeyScanW")] private static partial short VkKeyScan(ushort character);

    private static void Send(int key, bool isUp) => keybd_event((byte)key, (byte)MapVirtualKey((uint)key, 0), (key is >= 0x21 and <= 0x2E ? 1u : 0u) | (isUp ? 2u : 0u), 0);

    /// <summary>Presses a key together with modifier keys.</summary>
    public static void Press(Key key, params ReadOnlySpan<Key> modifiers)
    {
        foreach (var modifier in modifiers) Send(KeyInterop.VirtualKeyFromKey(modifier), false);
        Send(KeyInterop.VirtualKeyFromKey(key), false);
        Send(KeyInterop.VirtualKeyFromKey(key), true);
        for (int i = modifiers.Length - 1; i >= 0; i--) Send(KeyInterop.VirtualKeyFromKey(modifiers[i]), true);
        Desk.Pause(30);
    }

    public static void Type(string text)
    {
        foreach (char c in text)
        {
            if (c == '\n') { Press(Key.Enter); continue; }
            short code = VkKeyScan((ushort)c);
            Check.That(code != -1, $"no key for “{c}”");
            if ((code & 0x100) != 0) Send(0x10, false);
            Send(code & 0xFF, false);
            Send(code & 0xFF, true);
            if ((code & 0x100) != 0) Send(0x10, true);
            Desk.Pause(12);
        }
        Desk.Pause(60);
    }

    public static void Move(UIElement element, Point point)
    {
        var at = element.PointToScreen(point);
        SetCursorPos((int)at.X, (int)at.Y);
        Desk.Pause(60);
    }

    public static void Click(UIElement element, Point point, bool isRight = false, int times = 1)
    {
        Move(element, point);
        for (int i = 0; i < times; i++)
        {
            mouse_event(isRight ? 8u : 2u, 0, 0, 0, 0);
            mouse_event(isRight ? 16u : 4u, 0, 0, 0, 0);
        }
        Desk.Pause(80);
    }

    public static void Click(FrameworkElement element) => Click(element, new Point(element.ActualWidth / 2, element.ActualHeight / 2));

    public static void Drag(UIElement element, Point from, Point to)
    {
        Move(element, from);
        mouse_event(2, 0, 0, 0, 0);
        Desk.Pause(40);
        for (int i = 1; i <= 8; i++) Move(element, from + (to - from) * (i / 8.0));
        mouse_event(4, 0, 0, 0, 0);
        Desk.Pause(80);
    }

    /// <summary>Drags a window at its caption or its edge. The system does that in a loop of its own, so the mouse has its own thread.</summary>
    public static void DragWindow(UIElement element, Point from, Vector by)
    {
        Point start = element.PointToScreen(from), end = element.PointToScreen(from + by);
        var mouse = Task.Run(() =>
        {
            SetCursorPos((int)start.X, (int)start.Y);
            Thread.Sleep(100);
            mouse_event(2, 0, 0, 0, 0);
            for (int i = 1; i <= 8; i++)
            {
                Thread.Sleep(40);
                var at = start + (end - start) * (i / 8.0);
                SetCursorPos((int)at.X, (int)at.Y);
            }
            Thread.Sleep(100);
            mouse_event(4, 0, 0, 0, 0);
        });
        Desk.Wait(() => mouse.IsCompleted, "the mouse");
        Desk.Pause(200);
    }

    public static void Wheel(UIElement element, Point point, int notches)
    {
        Move(element, point);
        mouse_event(0x800, 0, 0, notches * 120, 0);
        Desk.Pause(50);
    }
}
