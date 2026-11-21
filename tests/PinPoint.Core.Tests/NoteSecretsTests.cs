using PinPoint.Core.Security;

namespace PinPoint.Core.Tests;

public sealed class NoteSecretsTests
{
    private const string M = NoteSecrets.Marker;

    [Fact]
    public void Vault_round_trips_and_marks_files()
    {
        string sealedText = SecretVault.ProtectString("hunter2");
        Assert.DoesNotContain("hunter2", sealedText);
        Assert.Equal("hunter2", SecretVault.UnprotectString(sealedText));

        byte[] file = SecretVault.ProtectFile([1, 2, 3]);
        Assert.True(SecretVault.IsProtectedFile(file));
        Assert.False(SecretVault.IsProtectedFile(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        Assert.Equal(new byte[] { 1, 2, 3 }, SecretVault.UnprotectFile(file));
    }

    [Fact]
    public void Secret_is_encrypted_when_stored_and_shown_as_a_marker()
    {
        var note = NoteSecrets.FromStored("pin: 1234 ok");
        Assert.True(note.MakeSecret(5, 4, out int caret));
        Assert.Equal($"pin: {M} ok", note.Display);
        Assert.Equal(5 + M.Length, caret);

        string stored = note.ToStored();
        Assert.DoesNotContain("1234", stored);

        var loaded = NoteSecrets.FromStored(stored);
        Assert.Equal($"pin: {M} ok", loaded.Display);
        Assert.Equal("pin: 1234 ok", loaded.RevealAll());
        Assert.Equal("1234", loaded.Reveal(loaded.SecretAt(5 + M.Length, 0)!.Value));
        Assert.Equal($"pin: {M} ok", NoteSecrets.Mask(stored));
    }

    [Fact]
    public void Typed_markers_have_no_secret_and_stay_put()
    {
        var note = NoteSecrets.FromStored($"a {M} b secret");
        Assert.True(note.MakeSecret(note.Display.Length - 6, 6, out _));
        var loaded = NoteSecrets.FromStored(note.ToStored());
        Assert.Equal($"a {M} b {M}", loaded.Display);
        Assert.Null(loaded.SecretAt(2, 0));
        Assert.Equal($"a {M} b secret", loaded.RevealAll());
    }

    [Fact]
    public void Edits_keep_each_secret_with_its_marker()
    {
        var note = NoteSecrets.FromStored("one two");
        note.MakeSecret(0, 3, out _);           // 🔐 two
        note.MakeSecret(note.Display.Length - 3, 3, out _); // 🔐 🔐
        note.Edit("x " + note.Display);         // typing before both
        Assert.Equal("x one two", note.RevealAll().Replace(M, "?"));

        // Delete the first secret, then paste it back at the end: it comes back from the stash.
        string withoutFirst = note.Display.Remove(2, M.Length);
        note.Edit(withoutFirst);
        Assert.Equal("x  two", note.RevealAll());
        note.Edit(note.Display + M);
        Assert.Equal("x  twoone", note.RevealAll());
    }

    [Fact]
    public void Whole_note_lock_round_trips()
    {
        var note = NoteSecrets.FromStored("bank login");
        note.MakeSecret(5, 5, out _);
        string locked = NoteSecrets.Lock(note.ToStored());
        Assert.True(NoteSecrets.IsLocked(locked));
        Assert.DoesNotContain("bank", locked);
        Assert.Equal($"{M} Locked note", NoteSecrets.Mask(locked));
        Assert.Equal("bank login", NoteSecrets.FromStored(NoteSecrets.Unlock(locked)).RevealAll());
    }

    [Fact]
    public void Cannot_nest_or_hide_blank_text()
    {
        var note = NoteSecrets.FromStored("abc   ");
        Assert.False(note.MakeSecret(3, 3, out _));
        note.MakeSecret(0, 3, out _);
        Assert.False(note.MakeSecret(0, note.Display.Length, out _));
    }
}
