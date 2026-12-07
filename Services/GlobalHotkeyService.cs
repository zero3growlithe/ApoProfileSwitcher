using System;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// A system wide hotkey bound to a message-only window owned by this service, so no WPF window has to
/// exist (or be created at startup) for the hotkey to work. A message-only window still receives
/// posted messages, which is exactly what WM_HOTKEY is.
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
    private const int HwndMessageParent = -3;
    private const string HostWindowName = "ApoProfileSwitcherHotkeyHost";

    private HwndSource? messageSource;
    private bool isRegistered;
    private bool disposed;

    public event EventHandler? Pressed;

    public bool IsRegistered
    {
        get { return isRegistered; }
    }

    public bool Register(HotkeyDefinition definition, out string error)
    {
        error = string.Empty;
        Unregister();

        if (definition == null || definition.IsEmpty)
        {
            error = "No hotkey is configured.";
            return false;
        }

        try
        {
            if (messageSource == null || messageSource.Handle == IntPtr.Zero)
            {
                messageSource = CreateMessageSource();
                messageSource.AddHook(HandleWindowMessage);
            }
            IntPtr windowHandle = messageSource.Handle;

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
        if (!isRegistered || messageSource == null)
        {
            isRegistered = false;
            return;
        }

        try
        {
            IntPtr windowHandle = messageSource.Handle;
            if (windowHandle != IntPtr.Zero)
            {
                UnregisterHotKey(windowHandle, HotkeyIdentifier);
            }
        }
        catch (Exception)
        {
            // the host window may already be gone
        }
        isRegistered = false;
    }

    /// <summary>Creates the hidden message-only window that owns the hotkey registration.</summary>
    private static HwndSource CreateMessageSource()
    {
        HwndSourceParameters parameters = new HwndSourceParameters(HostWindowName);
        parameters.Width = 0;
        parameters.Height = 0;
        parameters.WindowStyle = 0;
        parameters.ExtendedWindowStyle = 0;
        parameters.ParentWindow = new IntPtr(HwndMessageParent);
        parameters.UsesPerPixelOpacity = false;
        return new HwndSource(parameters);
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
            messageSource.Dispose();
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
