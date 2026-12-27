using System.Windows.Forms;
using System.Windows.Input;
using SnipSlate.Models;

namespace SnipSlate.Services;

/// <summary>
/// Maps WPF key events to GlobalHotkeyService (WinForms Keys) and overlay Key names,
/// enforcing shortcut rules (Ctrl/Alt required except Function keys and Print Screen).
/// </summary>
public static class HotkeyKeyMapper
{
    public static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin
            or Key.System;
    }

    public static bool IsFunctionOrPrintScreenKey(Key key)
    {
        return (key >= Key.F1 && key <= Key.F24) || key is Key.Snapshot or Key.PrintScreen;
    }

    /// <summary>
    /// Converts a WPF Key (resolving Key.System via systemKey) into a WinForms Keys name
    /// accepted by <see cref="GlobalHotkeyService"/>.
    /// </summary>
    public static bool TryMapToGlobalKeyName(Key key, Key systemKey, out string keyName)
    {
        Key resolved = key == Key.System ? systemKey : key;
        keyName = string.Empty;

        if (resolved == Key.None || IsModifierKey(resolved) || resolved == Key.Escape || resolved == Key.Tab)
        {
            return false;
        }

        string? candidate = resolved switch
        {
            Key.Snapshot or Key.PrintScreen => nameof(Keys.PrintScreen),
            Key.Prior => nameof(Keys.PageUp),
            Key.Next => nameof(Keys.PageDown),
            Key.Oem3 => nameof(Keys.Oemtilde),
            Key.OemMinus => nameof(Keys.OemMinus),
            Key.OemPlus => nameof(Keys.Oemplus),
            Key.OemOpenBrackets => nameof(Keys.OemOpenBrackets),
            Key.OemCloseBrackets => nameof(Keys.OemCloseBrackets),
            Key.Oem5 => nameof(Keys.OemPipe),
            Key.Oem1 => nameof(Keys.OemSemicolon),
            Key.OemQuotes => nameof(Keys.OemQuotes),
            Key.OemComma => nameof(Keys.Oemcomma),
            Key.OemPeriod => nameof(Keys.OemPeriod),
            Key.OemQuestion => nameof(Keys.OemQuestion),
            _ => resolved.ToString()
        };

        if (string.IsNullOrWhiteSpace(candidate)) return false;

        // Verify GlobalHotkeyService can parse this exact name into a valid non-None WinForms Keys value
        if (!Enum.TryParse<Keys>(candidate, ignoreCase: true, out var parsed) || parsed == Keys.None)
        {
            return false;
        }

        keyName = candidate;
        return true;
    }

    /// <summary>
    /// Validates and builds a <see cref="HotkeyBinding"/> for a global shortcut (Photo or Video).
    /// Requires Ctrl or Alt unless the key is a function key (F1–F24) or Print Screen.
    /// </summary>
    public static bool TryBuildGlobalBinding(
        Key key,
        Key systemKey,
        ModifierKeys modifiers,
        out HotkeyBinding? binding,
        out string? validationError)
    {
        binding = null;
        validationError = null;

        Key resolved = key == Key.System ? systemKey : key;
        if (IsModifierKey(resolved))
        {
            return false;
        }

        if (!TryMapToGlobalKeyName(key, systemKey, out string keyName))
        {
            validationError = "That key cannot be used as a shortcut.";
            return false;
        }

        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        if (!ctrl && !alt && !IsFunctionOrPrintScreenKey(resolved))
        {
            validationError = "Include Ctrl or Alt (or use a function key or Print Screen).";
            return false;
        }

        binding = new HotkeyBinding
        {
            Ctrl = ctrl,
            Shift = shift,
            Alt = alt,
            Key = keyName
        };
        return true;
    }

    /// <summary>
    /// Maps a single key press for the overlay's all-screens shortcut (parsed by WPF Key).
    /// </summary>
    public static bool TryMapOverlaySingleKey(Key key, Key systemKey, out string keyName)
    {
        Key resolved = key == Key.System ? systemKey : key;
        keyName = string.Empty;

        if (resolved == Key.None || IsModifierKey(resolved) || resolved == Key.Escape || resolved == Key.Tab || resolved == Key.Enter)
        {
            return false;
        }

        string name = resolved.ToString();
        if (!Enum.TryParse<Key>(name, ignoreCase: true, out var parsed) || parsed == Key.None)
        {
            return false;
        }

        keyName = name;
        return true;
    }

    public static bool AreSameBinding(HotkeyBinding a, HotkeyBinding b)
    {
        return a.Ctrl == b.Ctrl
            && a.Shift == b.Shift
            && a.Alt == b.Alt
            && string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDefaultCtrlQ(HotkeyBinding binding)
    {
        return binding.Ctrl && !binding.Shift && !binding.Alt
            && string.Equals(binding.Key, "Q", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> FormatKeycaps(HotkeyBinding binding)
    {
        var caps = new List<string>(4);
        if (binding.Ctrl) caps.Add("Ctrl");
        if (binding.Shift) caps.Add("Shift");
        if (binding.Alt) caps.Add("Alt");
        caps.Add(FormatSingleKeyLabel(binding.Key));
        return caps;
    }

    public static string FormatSingleKeyLabel(string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return "Q";
        if (keyName.Length == 2 && keyName[0] == 'D' && char.IsDigit(keyName[1]))
        {
            return keyName[1].ToString();
        }
        return keyName.ToUpperInvariant() switch
        {
            "PRINTSCREEN" or "SNAPSHOT" => "PrtSc",
            "PRIOR" or "PAGEUP" => "PgUp",
            "NEXT" or "PAGEDOWN" => "PgDn",
            _ => keyName.Length == 1 ? keyName.ToUpperInvariant() : keyName
        };
    }
}
