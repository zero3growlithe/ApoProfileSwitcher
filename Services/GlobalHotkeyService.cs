using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// A window-wide (system wide) hotkey bound to a message-only hook on a WPF window handle.
/// The window it is bound to may be hidden: the handle still exists, so the hotkey keeps working.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WindowMessageHotkey = 0x0312;
    private const int ModifierAlt = 0x0001;
    private const int ModifierControl = 0x0002;
    private const int ModifierShift = 0x0004;
    private const int ModifierWindows = 0x0008;
    private const int ModifierNoRepeat = 0x4000;
    private const int HotkeyIdentifier = 0x4150;

    private HwndSource? messageSource;
    private Window? hostWindow;
    private bool isRegistered;
    private bool disposed;

    public event EventHandler? Pressed;

    public bool IsRegistered
    {
        get { return isRegistered; }
    }

    public bool Register(Window window, HotkeyDefinition definition, out string error)
    {
        error = string.Empty;
        hostWindow = window;
        Unregister();

        if (definition == null || definition.IsEmpty)
        {
            error = "No hotkey is configured.";
            return false;
        }

        try
        {
            IntPtr windowHandle = new WindowInteropHelper(window).EnsureHandle();
            if (messageSource == null)
            {
                messageSource = HwndSource.FromHwnd(windowHandle);
                if (messageSource == null)
                {
                    error = "The window handle is not available yet.";
                    return false;
                }
                messageSource.AddHook(HandleWindowMessage);
            }

            int virtualKey = KeyInterop.VirtualKeyFromKey(definition.Key);
            if (virtualKey == 0)
            {
                error = "The configured key has no virtual key code.";
                return false;
            }

            int modifiers = BuildNativeModifiers(definition.Modifiers) | ModifierNoRepeat;
            if (!RegisterHotKey(windowHandle, HotkeyIdentifier, modifiers, virtualKey))
            {
                int errorCode = Marshal.GetLastWin32Error();
                error = "Windows refused " + definition.Describe() + " (error " + errorCode + "). Another application probably owns that combination.";
                return false;
            }

            isRegistered = true;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    public void Unregister()
    {
        if (!isRegistered || hostWindow == null)
        {
            isRegistered = false;
            return;
        }

        try
        {
            IntPtr windowHandle = new WindowInteropHelper(hostWindow).Handle;
            if (windowHandle != IntPtr.Zero)
            {
                UnregisterHotKey(windowHandle, HotkeyIdentifier);
            }
        }
        catch (Exception)
        {
            // the window may already be gone
        }
        isRegistered = false;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        Unregister();
        if (messageSource != null)
        {
            try
            {
                messageSource.RemoveHook(HandleWindowMessage);
            }
            catch (Exception)
            {
                // nothing sensible to do while shutting down
            }
            messageSource = null;
        }
    }

    private IntPtr HandleWindowMessage(IntPtr windowHandle, int message, IntPtr wordParameter, IntPtr longParameter, ref bool handled)
    {
        if (message != WindowMessageHotkey || wordParameter.ToInt64() != HotkeyIdentifier)
        {
            return IntPtr.Zero;
        }

        handled = true;
        EventHandler? handler = Pressed;
        if (handler != null)
        {
            handler(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    private static int BuildNativeModifiers(ModifierKeys modifiers)
    {
        int native = 0;
        if ((modifiers & ModifierKeys.Alt) != ModifierKeys.None)
        {
            native |= ModifierAlt;
        }
        if ((modifiers & ModifierKeys.Control) != ModifierKeys.None)
        {
            native |= ModifierControl;
        }
        if ((modifiers & ModifierKeys.Shift) != ModifierKeys.None)
        {
            native |= ModifierShift;
        }
        if ((modifiers & ModifierKeys.Windows) != ModifierKeys.None)
        {
            native |= ModifierWindows;
        }
        return native;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr windowHandle, int identifier, int modifiers, int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int identifier);
}
