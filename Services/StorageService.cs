using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;

namespace Klyra_Remastered.Services
{
    public static class StorageService
    {
        private static readonly SemaphoreSlim IoLock = new SemaphoreSlim(1, 1);
        private const string PreviewsFolderName = "SetAsidePreviews";

        public static async Task<JsonObject> ReadJsonObjectAsync(string fileName)
        {
            await IoLock.WaitAsync();
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(fileName);
                if (item is StorageFile file)
                {
                    string content = await FileIO.ReadTextAsync(file, UnicodeEncoding.Utf8);
                    if (!string.IsNullOrWhiteSpace(content) && JsonObject.TryParse(content, out JsonObject parsed))
                    {
                        return parsed;
                    }
                }
            }
            catch
            {
                // Ignore corrupted/missing file and return null
            }
            finally
            {
                IoLock.Release();
            }
            return null;
        }

        public static async Task<JsonArray> ReadJsonArrayAsync(string fileName)
        {
            await IoLock.WaitAsync();
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(fileName);
                if (item is StorageFile file)
                {
                    string content = await FileIO.ReadTextAsync(file, UnicodeEncoding.Utf8);
                    if (!string.IsNullOrWhiteSpace(content) && JsonArray.TryParse(content, out JsonArray parsed))
                    {
                        return parsed;
                    }
                }
            }
            catch
            {
                // Ignore corrupted/missing file
            }
            finally
            {
                IoLock.Release();
            }
            return null;
        }

        public static async Task WriteJsonAsync(string fileName, IJsonValue jsonValue)
        {
            if (jsonValue == null) return;
            await IoLock.WaitAsync();
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, jsonValue.Stringify(), UnicodeEncoding.Utf8);
            }
            catch
            {
                // Ignore transient IO failures
            }
            finally
            {
                IoLock.Release();
            }
        }

        public static async Task<StorageFile> CreatePreviewFileAsync(string fileName)
        {
            StorageFolder local = ApplicationData.Current.LocalFolder;
            StorageFolder previews = await local.CreateFolderAsync(PreviewsFolderName, CreationCollisionOption.OpenIfExists);
            return await previews.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
        }

        public static async Task<BitmapImage> LoadPreviewBitmapAsync(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            try
            {
                StorageFolder local = ApplicationData.Current.LocalFolder;
                IStorageItem folderItem = await local.TryGetItemAsync(PreviewsFolderName);
                if (folderItem is StorageFolder previews)
                {
                    IStorageItem fileItem = await previews.TryGetItemAsync(fileName);
                    if (fileItem is StorageFile file)
                    {
                        using (IRandomAccessStream stream = await file.OpenReadAsync())
                        {
                            var bmp = new BitmapImage();
                            bmp.DecodePixelWidth = 280;
                            await bmp.SetSourceAsync(stream);
                            return bmp;
                        }
                    }
                }
            }
            catch
            {
                // Fallback to null
            }
            return null;
        }

        public static async Task DeletePreviewFileAsync(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            try
            {
                StorageFolder local = ApplicationData.Current.LocalFolder;
                IStorageItem folderItem = await local.TryGetItemAsync(PreviewsFolderName);
                if (folderItem is StorageFolder previews)
                {
                    IStorageItem fileItem = await previews.TryGetItemAsync(fileName);
                    if (fileItem is StorageFile file)
                    {
                        await file.DeleteAsync();
                    }
                }
            }
            catch
            {
                // Ignore
            }
        }
    }
}

