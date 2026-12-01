using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.System;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Helpers
{
    public static class DownloadsStorageHelper
    {
        private const string DownloadsFolderToken = "KlyraDirectDownloadsFolder";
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

        /// <summary>
        /// Obtains direct read/write/launch access to the user's real Downloads folder (without creating a 'Klyra Spartan' subfolder).
        /// Uses FutureAccessList token if previously granted, tries direct path via broadFileSystemAccess,
        /// and optionally prompts once via FolderPicker so UWP brokers permanent access to Downloads.
        /// </summary>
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

            // 2. Try direct path access (succeeds automatically if broadFileSystemAccess is enabled in Windows Settings)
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

            // 3. One-time brokered FolderPicker grant so files go straight into Downloads (no 'Klyra Spartan' subfolder)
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
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    CommitButtonText = "Usar esta pasta de Downloads"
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
        /// Opens Windows File Explorer directly to the Downloads folder (and highlights the downloaded file when available).
        /// Uses Launcher.LaunchFolderAsync instead of file:/// URIs (which UWP blocks).
        /// </summary>
        public static async Task<bool> OpenDownloadsFolderInExplorerAsync(DownloadRecord record = null)
        {
            try
            {
                // First try opening the exact parent folder of the file if accessible
                if (record != null && !string.IsNullOrWhiteSpace(record.FilePath))
                {
                    string parentDir = Path.GetDirectoryName(record.FilePath);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                    {
                        try
                        {
                            StorageFolder exactFolder = await StorageFolder.GetFolderFromPathAsync(parentDir);
                            if (exactFolder != null)
                            {
                                return await LaunchFolderWithSelectionAsync(exactFolder, record.PickedStorageFile, record.FilePath);
                            }
                        }
                        catch { }
                    }
                }

                // Next use or request the brokered Downloads folder
                StorageFolder downloadsFolder = await GetOrRequestDownloadsFolderAsync(allowPickerIfBlocked: true);
                if (downloadsFolder != null)
                {
                    return await LaunchFolderWithSelectionAsync(downloadsFolder, record?.PickedStorageFile, record?.FilePath);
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

