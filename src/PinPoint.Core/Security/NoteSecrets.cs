using System.Text;

namespace PinPoint.Core.Security;

/// <summary>
/// A note's text with secrets in it. On screen each secret is one 🔐 (<see cref="Marker"/>); on disk it's an
/// encrypted token, so the note's .txt file, its board and every copy of it never hold the secret in plain text.
/// A whole note can also be locked: then the entire stored text is one encrypted token.
/// <para>
/// Edits are tracked by diffing the on-screen text: deleting a 🔐 drops its secret, cutting and pasting
/// it (or undoing the delete) brings the secret back.
/// </para>
/// </summary>
public sealed class NoteSecrets
{
    /// <summary>What a secret looks like in the note. One character to the cursor: it's deleted or kept whole.</summary>
    public const string Marker = "🔐";

    private const string SecretOpen = "⟦pp-secret:", LockOpen = "⟦pp-locked:", Close = "⟧";
    private const int StashLimit = 32;

    /// <summary>Encrypted secrets in marker order; null for a 🔐 that was typed or pasted without one.</summary>
    private readonly List<string?> _secrets;
    /// <summary>Secrets whose 🔐 was just deleted, newest last, in case it comes back (paste, undo).</summary>
    private readonly List<string> _stash = [];

    private NoteSecrets(string display, List<string?> secrets)
    {
        Display = display;
        _secrets = secrets;
    }

    /// <summary>The note as shown: secrets as 🔐.</summary>
    public string Display { get; private set; }

    public int Count => _secrets.Count(s => s is not null);

    public static bool IsLocked(string stored) =>
        stored.StartsWith(LockOpen, StringComparison.Ordinal) && stored.EndsWith(Close, StringComparison.Ordinal);

    /// <summary>The whole note, encrypted as one token.</summary>
    public static string Lock(string stored) => LockOpen + SecretVault.ProtectString(stored) + Close;

    /// <summary>A locked note's stored text (which may still hold 🔐 secrets of its own).</summary>
    public static string Unlock(string locked) => SecretVault.UnprotectString(locked[LockOpen.Length..^Close.Length]);

    /// <summary>Safe to show anywhere (Pins list, board pictures, copies): secrets as 🔐, a locked note as just that.</summary>
    public static string Mask(string stored) => IsLocked(stored) ? Marker + " Locked note" : FromStored(stored).Display;

    public static NoteSecrets FromStored(string stored)
    {
        var display = new StringBuilder(stored.Length);
        var secrets = new List<string?>();
        int i = 0;
        while (i < stored.Length)
        {
            int token = stored.IndexOf(SecretOpen, i, StringComparison.Ordinal);
            int marker = stored.IndexOf(Marker, i, StringComparison.Ordinal);
            int close = token < 0 ? -1 : stored.IndexOf(Close, token + SecretOpen.Length, StringComparison.Ordinal);
            if (close < 0) token = -1;

            int next = token < 0 ? marker : marker < 0 ? token : Math.Min(token, marker);
            if (next < 0)
            {
                display.Append(stored, i, stored.Length - i);
                break;
            }

            display.Append(stored, i, next - i).Append(Marker);
            if (next == token)
            {
                secrets.Add(stored[(token + SecretOpen.Length)..close]);
                i = close + Close.Length;
            }
            else
            {
                secrets.Add(null); // a plain 🔐 the user typed
                i = marker + Marker.Length;
            }
        }

        return new NoteSecrets(display.ToString(), secrets);
    }

    /// <summary>The note as saved: each 🔐 back to its encrypted token.</summary>
    public string ToStored()
    {
        if (_secrets.Count == 0) return Display;
        var stored = new StringBuilder(Display.Length + _secrets.Count * 64);
        int i = 0, index = 0;
        while (true)
        {
            int marker = Display.IndexOf(Marker, i, StringComparison.Ordinal);
            if (marker < 0) break;
            stored.Append(Display, i, marker - i);
            stored.Append(index < _secrets.Count && _secrets[index] is { } secret ? SecretOpen + secret + Close : Marker);
            index++;
            i = marker + Marker.Length;
        }

        return stored.Append(Display, i, Display.Length - i).ToString();
    }

    /// <summary>The user changed the text: keep each secret with its 🔐.</summary>
    public void Edit(string display)
    {
        string old = Display;
        if (old == display) return;

        int prefix = 0, max = Math.Min(old.Length, display.Length);
        while (prefix < max && old[prefix] == display[prefix]) prefix++;
        if (prefix > 0 && char.IsHighSurrogate(old[prefix - 1])) prefix--; // never split a 🔐

        int suffix = 0;
        while (suffix < max - prefix && old[^(suffix + 1)] == display[^(suffix + 1)]) suffix++;
        if (suffix > 0 && char.IsLowSurrogate(old[^suffix])) suffix--;

        int before = CountMarkers(old, 0, prefix);
        int removed = CountMarkers(old, prefix, old.Length - suffix - prefix);
        int inserted = CountMarkers(display, prefix, display.Length - suffix - prefix);

        var taken = _secrets.GetRange(before, Math.Min(removed, _secrets.Count - before));
        _secrets.RemoveRange(before, taken.Count);
        var restored = new List<string?>();
        for (int k = 0; k < inserted; k++)
        {
            if (k < taken.Count) restored.Add(taken[k]); // retyped over in place (e.g. replaced around it)
            else if (_stash.Count > 0)
            {
                restored.Add(_stash[^1]);
                _stash.RemoveAt(_stash.Count - 1);
            }
            else restored.Add(null);
        }

        foreach (var secret in taken.Skip(inserted)) if (secret is not null) _stash.Add(secret);
        if (_stash.Count > StashLimit) _stash.RemoveRange(0, _stash.Count - StashLimit);
        _secrets.InsertRange(before, restored);
        Display = display;
    }

    /// <summary>
    /// Turns the selected text into a secret. Returns false if there's nothing to hide, or it already
    /// holds a 🔐 (secrets can't nest).
    /// </summary>
    public bool MakeSecret(int start, int length, out int caret)
    {
        caret = start;
        if (length <= 0 || start < 0 || start + length > Display.Length) return false;
        string secret = Display.Substring(start, length);
        if (secret.Contains(Marker, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(secret)) return false;

        int index = CountMarkers(Display, 0, start);
        _secrets.Insert(index, SecretVault.ProtectString(secret));
        Display = string.Concat(Display.AsSpan(0, start), Marker, Display.AsSpan(start + length));
        caret = start + Marker.Length;
        return true;
    }

    /// <summary>
    /// The secret the user means: the one inside the selection, else the 🔐 just before or after the cursor.
    /// Null if there isn't exactly one, or that 🔐 has no secret.
    /// </summary>
    public int? SecretAt(int selectionStart, int selectionLength)
    {
        int start = Math.Clamp(selectionStart, 0, Display.Length);
        int end = Math.Clamp(selectionStart + selectionLength, start, Display.Length);
        int marker;
        if (end > start)
        {
            if (CountMarkers(Display, start, end - start) != 1) return null;
            marker = Display.IndexOf(Marker, start, StringComparison.Ordinal);
        }
        else if (start >= Marker.Length && Display.AsSpan(start - Marker.Length, Marker.Length).SequenceEqual(Marker)) marker = start - Marker.Length;
        else if (Display.AsSpan(start).StartsWith(Marker)) marker = start;
        else return null;

        int index = CountMarkers(Display, 0, marker);
        return index < _secrets.Count && _secrets[index] is not null ? index : null;
    }

    public string Reveal(int index) => SecretVault.UnprotectString(_secrets[index]!);

    /// <summary>The whole note with every secret in plain text (to show it while unlocked).</summary>
    public string RevealAll()
    {
        var text = new StringBuilder(Display.Length);
        int i = 0, index = 0;
        while (true)
        {
            int marker = Display.IndexOf(Marker, i, StringComparison.Ordinal);
            if (marker < 0) break;
            text.Append(Display, i, marker - i);
            text.Append(index < _secrets.Count && _secrets[index] is { } secret ? SecretVault.UnprotectString(secret) : Marker);
            index++;
            i = marker + Marker.Length;
        }

        return text.Append(Display, i, Display.Length - i).ToString();
    }

    private static int CountMarkers(string text, int start, int length)
    {
        int count = 0, end = start + length;
        for (int i = text.IndexOf(Marker, start, StringComparison.Ordinal);
             i >= 0 && i + Marker.Length <= end;
             i = text.IndexOf(Marker, i + Marker.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
