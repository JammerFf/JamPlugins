using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JTweaks.Housing;

public enum GuestButton
{
    Brightness,
    ChamberLock, ChamberUnlock,
    FcLock, FcUnlock,
    PrivateLock, PrivateUnlock,
    ApartmentLock, ApartmentUnlock,
    Brightness1, Brightness2, Brightness3, Brightness4, Brightness5,
    Brightness0, // Appended to preserve saved button IDs.
}

public sealed record GuestTell
{
    public string Recipient { get; init; } = "";
    public string Trigger { get; init; } = "";
}

internal static class GuestTellCommand
{
    internal const int MaxRecipientLength = 64;
    internal const int MaxTriggerLength = 120;

    private static readonly Regex RecipientPattern = new(
        @"\A\p{L}[\p{L}'-]{0,14} \p{L}[\p{L}'-]{0,14}@[A-Za-z][A-Za-z0-9]{0,23}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static GuestButton BrightnessButton(int level) => level switch
    {
        0 => GuestButton.Brightness0,
        1 => GuestButton.Brightness1,
        2 => GuestButton.Brightness2,
        3 => GuestButton.Brightness3,
        4 => GuestButton.Brightness4,
        5 => GuestButton.Brightness5,
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    internal static bool IsBrightnessPreset(GuestButton button) =>
        button is >= GuestButton.Brightness1 and <= GuestButton.Brightness0;

    internal static (GuestButton Lock, GuestButton Unlock) AccessButtons(Property property) => property switch
    {
        Property.Chamber => (GuestButton.ChamberLock, GuestButton.ChamberUnlock),
        Property.Fc => (GuestButton.FcLock, GuestButton.FcUnlock),
        Property.Private => (GuestButton.PrivateLock, GuestButton.PrivateUnlock),
        Property.Apartment => (GuestButton.ApartmentLock, GuestButton.ApartmentUnlock),
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    internal static GuestTell? SharedTell(GuestTell? setting, int level) =>
        setting is not null && TriggerFamily.ForLevel(setting.Trigger, level) is { } trigger
            ? setting with { Trigger = trigger } : null;

    internal static bool TryBuild(GuestTell? setting, out string command, out string error)
    {
        command = "";
        var recipient = setting?.Recipient;
        var trigger = setting?.Trigger;
        if (recipient is null || recipient.Length > MaxRecipientLength || !RecipientPattern.IsMatch(recipient.Trim(' ')))
        {
            error = "Enter the recipient as First Last@World.";
            return false;
        }
        if (trigger is null || trigger.Length > MaxTriggerLength ||
            string.IsNullOrWhiteSpace(trigger) || trigger.Trim(' ').StartsWith('/') ||
            trigger.Any(c => c is '<' or '>' || char.GetUnicodeCategory(c) is UnicodeCategory.Control
                or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
        {
            error = "Enter plain tell text on one line, without a leading slash or angle brackets.";
            return false;
        }

        var text = $"/tell {recipient.Trim(' ')} {trigger.Trim(' ')}";
        try
        {
            if (StrictUtf8.GetByteCount(text) > 480)
            {
                error = "The tell is too long.";
                return false;
            }
        }
        catch (EncoderFallbackException)
        {
            error = "The tell contains invalid text.";
            return false;
        }
        command = text;
        error = "";
        return true;
    }
}
