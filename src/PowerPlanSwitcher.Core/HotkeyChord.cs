namespace PowerPlanSwitcher.Core;

/// <summary>
/// A keyboard chord as RegisterHotKey wants it: modifier bits plus a virtual
/// key code. MOD_NOREPEAT (0x4000) is deliberately not part of the chord; the
/// app adds it at registration time. Formatted as e.g. "Ctrl+Alt+Shift+P".
/// </summary>
public sealed record HotkeyChord(uint Modifiers, uint VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    /// <summary>The only modifier bits a stored chord may carry.</summary>
    public const uint KnownModifierMask = ModAlt | ModControl | ModShift | ModWin;

    /// <summary>Ctrl+Alt+P — the historical default.</summary>
    public static HotkeyChord Default { get; } = new(ModControl | ModAlt, (uint)'P');

    /// <summary>Sanitises raw config values into a usable chord.</summary>
    public static HotkeyChord FromConfig(uint modifiers, uint virtualKey)
    {
        uint mods = modifiers & KnownModifierMask;
        if (mods == 0)
        {
            mods = Default.Modifiers;
        }

        if (virtualKey == 0)
        {
            virtualKey = Default.VirtualKey;
        }

        return new HotkeyChord(mods, virtualKey);
    }

    /// <summary>
    /// Parses strings like "Ctrl+Alt+Shift+P", "win+f5" or "alt+delete"-style
    /// chords built from A–Z, 0–9 and F1–F24 keys. At least one modifier is
    /// required, so a bare key can never hijack typing. On failure returns
    /// false with a user-readable <paramref name="error"/>.
    /// </summary>
    public static bool TryParse(string? text, out HotkeyChord? chord, out string? error)
    {
        chord = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Type a chord such as Ctrl+Alt+P.";
            return false;
        }

        uint modifiers = 0;
        uint virtualKey = 0;
        string? keyName = null;

        foreach (string rawToken in text.Split('+'))
        {
            string token = rawToken.Trim();
            if (token.Length == 0)
            {
                error = $"'{text}' has an empty part between '+' signs.";
                return false;
            }

            uint? modifier = token.ToLowerInvariant() switch
            {
                "ctrl" or "control" => ModControl,
                "alt" => ModAlt,
                "shift" => ModShift,
                "win" or "windows" or "meta" or "cmd" => ModWin,
                _ => null,
            };

            if (modifier is { } mod)
            {
                if ((modifiers & mod) != 0)
                {
                    error = $"'{token}' is listed twice.";
                    return false;
                }

                modifiers |= mod;
                continue;
            }

            if (keyName is not null)
            {
                error = $"'{text}' names two keys ('{keyName}' and '{token}'); a chord has exactly one.";
                return false;
            }

            if (!TryParseKey(token, out virtualKey))
            {
                error = $"'{token}' is not a key we can bind (use a letter, a digit, or F1–F24).";
                return false;
            }

            keyName = token;
        }

        if (keyName is null)
        {
            error = $"'{text}' has no key — add one, e.g. Ctrl+Alt+P.";
            return false;
        }

        if (modifiers == 0)
        {
            error = $"'{text}' needs at least one modifier (Ctrl, Alt, Shift, or Win).";
            return false;
        }

        chord = new HotkeyChord(modifiers, virtualKey);
        return true;
    }

    private static bool TryParseKey(string token, out uint virtualKey)
    {
        virtualKey = 0;

        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if ((c is >= 'A' and <= 'Z') || (c is >= '0' and <= '9'))
            {
                virtualKey = c;
                return true;
            }

            return false;
        }

        if (token.Length >= 2
            && (token[0] is 'F' or 'f')
            && int.TryParse(token.AsSpan(1), out int function)
            && function is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + function - 1); // VK_F1 = 0x70
            return true;
        }

        return false;
    }

    /// <summary>Renders as "Ctrl+Alt+Shift+Win+P" (only the modifiers present).</summary>
    public override string ToString()
    {
        var parts = new List<string>(5);
        if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((Modifiers & ModShift) != 0) parts.Add("Shift");
        if ((Modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(KeyDisplay(VirtualKey));
        return string.Join("+", parts);
    }

    private static string KeyDisplay(uint virtualKey)
    {
        if (virtualKey is >= (uint)'A' and <= (uint)'Z' || virtualKey is >= (uint)'0' and <= (uint)'9')
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87) // VK_F1..VK_F24
        {
            return "F" + (virtualKey - 0x70 + 1);
        }

        return "VK 0x" + virtualKey.ToString("X2");
    }
}
