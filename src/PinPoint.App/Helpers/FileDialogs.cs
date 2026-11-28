using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;

namespace PinPoint.Helpers;

/// <summary>
/// Every Save / Open / folder dialog in PinPoint. Uses the Windows App SDK pickers (the old WinRT ones started
/// failing with E_FAIL on newer Windows builds), shows them in front of pins and games, and puts the cursor in
/// the file name box (see <see cref="Services.PinManager.DialogInFront"/>). Save dialogs open in the folder
/// chosen in Settings, if any; otherwise wherever Windows last saved.
/// </summary>
public static class FileDialogs
{
    /// <summary>Asks where to save. Null if cancelled.</summary>
    public static async Task<string?> SaveAsync(nint owner, string suggestedName, string typeLabel, string extension,
        PickerLocationId startIn)
    {
        var picker = new FileSavePicker(Win32Interop.GetWindowIdFromWindow(owner))
        {
            SuggestedFileName = suggestedName,
            DefaultFileExtension = extension,
            SuggestedStartLocation = startIn,
        };
        picker.FileTypeChoices.Add(typeLabel, [extension]);
        if (AppHost.Current.Settings.Current.SaveAsFolder is { Length: > 0 } folder && Directory.Exists(folder))
            picker.SuggestedFolder = folder;

        using (AppHost.Current.Pins.DialogInFront()) return (await picker.PickSaveFileAsync())?.Path;
    }

    /// <summary>Asks for one image file (starting in Pictures). Null if cancelled.</summary>
    public static async Task<string?> OpenImageAsync(nint owner)
    {
        var picker = new FileOpenPicker(Win32Interop.GetWindowIdFromWindow(owner))
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (string type in (string[])[".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"]) picker.FileTypeFilter.Add(type);
        using (AppHost.Current.Pins.DialogInFront()) return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>Asks for a folder (starting in Pictures). Null if cancelled.</summary>
    public static async Task<string?> PickFolderAsync(nint owner)
    {
        var picker = new FolderPicker(Win32Interop.GetWindowIdFromWindow(owner))
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
        };
        using (AppHost.Current.Pins.DialogInFront()) return (await picker.PickSingleFolderAsync())?.Path;
    }
}
