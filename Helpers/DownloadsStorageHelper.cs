using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.System;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Helpers
{
    public static class DownloadsStorageHelper
    {
        private const string DownloadsFolderToken = "KlyraDirectDownloadsFolder";
        private const string DownloadedFileTokenPrefix = "KlyraDlFile_";
        private static StorageFolder _cachedDownloadsFolder;
        private static bool _pickerDeclinedThisSession;

        public static string GetSystemDownloadsPath()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                return Path.Combine(profile, "Downloads");
            }
            return null;
        }

        public static string SanitizeDownloadFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "download.bin";

            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }

            // Windows forbids trailing spaces or trailing dots on filenames
            name = name.Trim().TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(name))
            {
                return "download.bin";
            }

            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name) ?? string.Empty;

            if (IsReservedDosDeviceName(stem))
            {
                stem = "_" + stem;
            }

            if (stem.Length > 160)
            {
                stem = stem.Substring(0, 160).TrimEnd('.', ' ');
            }

            string rebuilt = stem + ext;
            return string.IsNullOrWhiteSpace(rebuilt) ? "download.bin" : rebuilt;
        }

        private static bool IsReservedDosDeviceName(string stem)
        {
            if (string.IsNullOrWhiteSpace(stem)) return false;
            string upper = stem.Trim().ToUpperInvariant();
            if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
            if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
            {
                char digit = upper[3];
                return digit >= '1' && digit <= '9';
            }
            return false;
        }

        /// <summary>
        /// Moves/copies a completed WebView2 temporary download from ApplicationData.Current.TemporaryFolder
        /// to the final UWP brokered destination:
        /// - If explicitSaveAsFile is provided ("Salvar como"), copies into explicitSaveAsFile.
        /// - Otherwise ("Salvar" / "Executar"), creates destination strictly via DownloadsFolder.CreateFileAsync
        ///   with CreationCollisionOption.GenerateUniqueName (zero UnauthorizedAccessException in UWP sandbox).
        /// Includes up to 6 retry attempts with backoff (150ms+) in case Chromium/Defender is still flushing the file handle.
        /// </summary>
        public static async Task<StorageFile> FinalizeTempDownloadAsync(
            string recordId,
            string desiredFileName,
            string tempFilePath,
            string tempFileNameOnly,
            StorageFile explicitSaveAsFile)
        {
            string safeFileName = SanitizeDownloadFileName(desiredFileName);
            StorageFile destFile = explicitSaveAsFile;
            Exception lastException = null;

            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(150 * attempt);
                }

                try
                {
                    StorageFile tempFile = await ResolveTempStagingFileAsync(tempFilePath, tempFileNameOnly);
                    if (tempFile == null)
                    {
                        throw new FileNotFoundException("Temporary download file not ready yet.", tempFilePath ?? tempFileNameOnly);
                    }

                    // Create destination once via official UWP DownloadsFolder broker if not already chosen via FileSavePicker
                    if (destFile == null)
                    {
                        destFile = await DownloadsFolder.CreateFileAsync(
                            safeFileName,
                            CreationCollisionOption.GenerateUniqueName);
                    }

                    try
                    {
                        await tempFile.CopyAndReplaceAsync(destFile);
                    }
                    catch (Exception copyEx)
                    {
                        // If tempFile is locked by Chromium/Defender, rethrow so outer loop backs off & retries;
                        // otherwise try direct WinRT/NET stream copy across brokered StorageFile handles.
                        int hr = copyEx.HResult;
                        bool isSharingViolation = (hr == unchecked((int)0x80070020)) || (hr == unchecked((int)0x80070021));
                        if (isSharingViolation && attempt < 5)
                        {
                            throw;
                        }

                        using (Stream srcStream = await tempFile.OpenStreamForReadAsync())
                        using (Stream dstStream = await destFile.OpenStreamForWriteAsync())
                        {
                            if (dstStream.CanSeek)
                            {
                                dstStream.SetLength(0);
                                dstStream.Position = 0;
                            }
                            await srcStream.CopyToAsync(dstStream, 81920);
                            await dstStream.FlushAsync();
                        }
                    }

                    // Clean up temporary staging file without ever failing a completed download if antivirus still holds a read handle
                    _ = DeleteStorageFileWithRetryQuietlyAsync(tempFile);

                    RememberDownloadedFileToken(recordId, destFile);
                    return destFile;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                }
            }

            throw lastException ?? new IOException("Could not finalize downloaded file from temporary storage.");
        }

        private static async Task<StorageFile> ResolveTempStagingFileAsync(string tempFilePath, string tempFileNameOnly)
        {
            StorageFolder tempRoot = ApplicationData.Current.TemporaryFolder;

            string candidateName = !string.IsNullOrWhiteSpace(tempFileNameOnly)
                ? tempFileNameOnly
                : (!string.IsNullOrWhiteSpace(tempFilePath) ? Path.GetFileName(tempFilePath) : null);

            if (!string.IsNullOrWhiteSpace(candidateName))
            {
                try
                {
                    IStorageItem item = await tempRoot.TryGetItemAsync(candidateName);
                    StorageFile fromTempFolder = item as StorageFile;
                    if (fromTempFolder != null)
                    {
                        return fromTempFolder;
                    }
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(tempFilePath))
            {
                try
                {
                    return await StorageFile.GetFileFromPathAsync(tempFilePath);
                }
                catch { }
            }

            return null;
        }

        private static async Task DeleteStorageFileWithRetryQuietlyAsync(StorageFile tempFile)
        {
            if (tempFile == null) return;

            for (int i = 0; i < 4; i++)
            {
                try
                {
                    await tempFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    return;
                }
                catch
                {
                    if (i < 3)
                    {
                        await Task.Delay(200 * (i + 1));
                    }
                }
            }
        }

        public static async Task DeleteTempStagingQuietlyAsync(string tempFilePath, string tempFileNameOnly)
        {
            try
            {
                StorageFile tempFile = await ResolveTempStagingFileAsync(tempFilePath, tempFileNameOnly);
                if (tempFile != null)
                {
                    await DeleteStorageFileWithRetryQuietlyAsync(tempFile);
                }
            }
            catch { }
        }

        private static void RememberDownloadedFileToken(string recordId, StorageFile file)
        {
            if (string.IsNullOrWhiteSpace(recordId) || file == null) return;
            try
            {
                var fal = StorageApplicationPermissions.FutureAccessList;
                if (fal.Entries.Count > 200)
                {
                    foreach (AccessListEntry entry in fal.Entries)
                    {
                        if (entry.Token != null && entry.Token.StartsWith(DownloadedFileTokenPrefix, StringComparison.Ordinal))
                        {
                            fal.Remove(entry.Token);
                            break;
                        }
                    }
                }
                fal.AddOrReplace(DownloadedFileTokenPrefix + recordId, file);
            }
            catch { }
        }

        public static async Task<StorageFile> TryResolveDownloadedFileAsync(DownloadRecord record)
        {
            if (record == null) return null;

            if (record.PickedStorageFile != null)
            {
                return record.PickedStorageFile;
            }

            if (!string.IsNullOrWhiteSpace(record.Id))
            {
                string token = DownloadedFileTokenPrefix + record.Id;
                try
                {
                    if (StorageApplicationPermissions.FutureAccessList.ContainsItem(token))
                    {
                        StorageFile brokered = await StorageApplicationPermissions.FutureAccessList.GetFileAsync(token);
                        if (brokered != null)
                        {
                            record.PickedStorageFile = brokered;
                            return brokered;
                        }
                    }
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(record.FilePath))
            {
                try
                {
                    StorageFile direct = await StorageFile.GetFileFromPathAsync(record.FilePath);
                    if (direct != null)
                    {
                        record.PickedStorageFile = direct;
                        return direct;
                    }
                }
                catch { }
            }

            return null;
        }

        public static async Task<StorageFolder> GetOrRequestDownloadsFolderAsync(bool allowPickerIfBlocked)
        {
            if (_cachedDownloadsFolder != null)
            {
                return _cachedDownloadsFolder;
            }

            // 1. Check persisted FutureAccessList token
            try
            {
                if (StorageApplicationPermissions.FutureAccessList.ContainsItem(DownloadsFolderToken))
                {
                    _cachedDownloadsFolder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(DownloadsFolderToken);
                    if (_cachedDownloadsFolder != null)
                    {
                        return _cachedDownloadsFolder;
                    }
                }
            }
            catch { }

            // 2. Try direct path access (succeeds if broadFileSystemAccess is enabled in Windows Settings)
            string sysDownloads = GetSystemDownloadsPath();
            if (!string.IsNullOrWhiteSpace(sysDownloads))
            {
                try
                {
                    StorageFolder direct = await StorageFolder.GetFolderFromPathAsync(sysDownloads);
                    if (direct != null)
                    {
                        _cachedDownloadsFolder = direct;
                        try
                        {
                            StorageApplicationPermissions.FutureAccessList.AddOrReplace(DownloadsFolderToken, direct);
                        }
                        catch { }
                        return direct;
                    }
                }
                catch { }
            }

            // 3. Optional FolderPicker when user explicitly clicked "Abrir pasta" and UWP needs folder-level launch permission
            if (allowPickerIfBlocked && !_pickerDeclinedThisSession)
            {
                StorageFolder picked = await PickDownloadsFolderInteractiveAsync();
                if (picked != null)
                {
                    return picked;
                }
                _pickerDeclinedThisSession = true;
            }

            return null;
        }

        public static async Task<StorageFolder> PickDownloadsFolderInteractiveAsync()
        {
            try
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads
                };
                picker.FileTypeFilter.Add("*");

                StorageFolder folder = await picker.PickSingleFolderAsync();
                if (folder != null)
                {
                    _cachedDownloadsFolder = folder;
                    _pickerDeclinedThisSession = false;
                    StorageApplicationPermissions.FutureAccessList.AddOrReplace(DownloadsFolderToken, folder);
                    return folder;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Opens Windows File Explorer directly to the downloaded file's parent folder (highlighting the file when accessible).
        /// </summary>
        public static async Task<bool> OpenDownloadsFolderInExplorerAsync(DownloadRecord record = null)
        {
            try
            {
                StorageFile resolvedFile = record != null ? await TryResolveDownloadedFileAsync(record) : null;

                // 1. Try brokered parent folder directly from the StorageFile
                if (resolvedFile != null)
                {
                    try
                    {
                        StorageFolder parentFolder = await resolvedFile.GetParentAsync();
                        if (parentFolder != null)
                        {
                            return await LaunchFolderWithSelectionAsync(parentFolder, resolvedFile, record?.FilePath);
                        }
                    }
                    catch { }
                }

                // 2. Try opening exact parent path via StorageFolder or Launcher.LaunchFolderPathAsync
                string targetDir = null;
                if (resolvedFile != null && !string.IsNullOrWhiteSpace(resolvedFile.Path))
                {
                    targetDir = Path.GetDirectoryName(resolvedFile.Path);
                }
                else if (record != null && !string.IsNullOrWhiteSpace(record.FilePath))
                {
                    targetDir = Path.GetDirectoryName(record.FilePath);
                }

                if (!string.IsNullOrWhiteSpace(targetDir))
                {
                    try
                    {
                        StorageFolder exactFolder = await StorageFolder.GetFolderFromPathAsync(targetDir);
                        if (exactFolder != null)
                        {
                            return await LaunchFolderWithSelectionAsync(exactFolder, resolvedFile, record?.FilePath);
                        }
                    }
                    catch { }

                    if (ApiInformation.IsMethodPresent("Windows.System.Launcher", "LaunchFolderPathAsync"))
                    {
                        try
                        {
                            if (resolvedFile != null)
                            {
                                var opts = new FolderLauncherOptions();
                                opts.ItemsToSelect.Add(resolvedFile);
                                if (await Launcher.LaunchFolderPathAsync(targetDir, opts))
                                {
                                    return true;
                                }
                            }
                            if (await Launcher.LaunchFolderPathAsync(targetDir))
                            {
                                return true;
                            }
                        }
                        catch { }
                    }
                }

                // 3. Try system Downloads path directly via LaunchFolderPathAsync before falling back to FolderPicker
                string sysDl = GetSystemDownloadsPath();
                if (!string.IsNullOrWhiteSpace(sysDl) &&
                    ApiInformation.IsMethodPresent("Windows.System.Launcher", "LaunchFolderPathAsync"))
                {
                    try
                    {
                        if (await Launcher.LaunchFolderPathAsync(sysDl))
                        {
                            return true;
                        }
                    }
                    catch { }
                }

                // 4. Brokered Downloads folder fallback
                StorageFolder downloadsFolder = await GetOrRequestDownloadsFolderAsync(allowPickerIfBlocked: true);
                if (downloadsFolder != null)
                {
                    return await LaunchFolderWithSelectionAsync(downloadsFolder, resolvedFile, record?.FilePath);
                }
            }
            catch { }

            return false;
        }

        private static async Task<bool> LaunchFolderWithSelectionAsync(StorageFolder folder, StorageFile knownFile, string filePath)
        {
            if (folder == null) return false;

            try
            {
                StorageFile itemToSelect = knownFile;
                if (itemToSelect == null && !string.IsNullOrWhiteSpace(filePath))
                {
                    try
                    {
                        string name = Path.GetFileName(filePath);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            itemToSelect = await folder.TryGetItemAsync(name) as StorageFile;
                        }
                    }
                    catch { }
                }

                if (itemToSelect != null)
                {
                    var options = new FolderLauncherOptions();
                    options.ItemsToSelect.Add(itemToSelect);
                    if (await Launcher.LaunchFolderAsync(folder, options))
                    {
                        return true;
                    }
                }

                return await Launcher.LaunchFolderAsync(folder);
            }
            catch
            {
                try { return await Launcher.LaunchFolderAsync(folder); } catch { return false; }
            }
        }
    }
}
