using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;

namespace Klyra_Remastered.Helpers
{
    public static class AvatarImageHelper
    {
        public static async Task<StorageFile> PickAvatarImageFileAsync()
        {
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.Thumbnail,
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".webp");

            return await picker.PickSingleFileAsync();
        }

        /// <summary>
        /// Resizes and center-crops the selected image natively via UWP BitmapDecoder/BitmapEncoder
        /// to a 128x128 JPEG (quality 0.80, &lt; 150 KB) and returns a Base64 Data URL.
        /// </summary>
        public static async Task<string> EncodeStorageFileToAvatarDataUrlAsync(StorageFile file)
        {
            if (file == null) return null;

            using (IRandomAccessStream inputStream = await file.OpenReadAsync())
            {
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(inputStream);
                uint origW = decoder.OrientedPixelWidth;
                uint origH = decoder.OrientedPixelHeight;
                if (origW == 0 || origH == 0)
                {
                    throw new InvalidOperationException("Imagem inválida.");
                }

                const uint targetSide = 128;
                double scale = (double)targetSide / Math.Min(origW, origH);
                uint scaledW = Math.Max(targetSide, (uint)Math.Round(origW * scale));
                uint scaledH = Math.Max(targetSide, (uint)Math.Round(origH * scale));
                uint cropX = (scaledW - targetSide) / 2;
                uint cropY = (scaledH - targetSide) / 2;

                var transform = new BitmapTransform
                {
                    ScaledWidth = scaledW,
                    ScaledHeight = scaledH,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds
                    {
                        X = cropX,
                        Y = cropY,
                        Width = targetSide,
                        Height = targetSide
                    }
                };

                PixelDataProvider pixelProvider = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                byte[] pixels = pixelProvider.DetachPixelData();

                // Composite any transparent pixels over #0078D7 so transparent PNGs/WebPs look clean in JPEG
                const byte bgB = 0xD7, bgG = 0x78, bgR = 0x00;
                for (int i = 0; i + 3 < pixels.Length; i += 4)
                {
                    byte a = pixels[i + 3];
                    if (a < 255)
                    {
                        int invA = 255 - a;
                        // pixels are premultiplied BGRA
                        pixels[i + 0] = (byte)Math.Min(255, pixels[i + 0] + ((bgB * invA) / 255));
                        pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + ((bgG * invA) / 255));
                        pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + ((bgR * invA) / 255));
                        pixels[i + 3] = 255;
                    }
                }

                byte[] jpegBytes = await EncodeJpegBytesAsync(pixels, targetSide, targetSide, 0.80f);
                if (jpegBytes.Length > 148 * 1024)
                {
                    jpegBytes = await EncodeJpegBytesAsync(pixels, targetSide, targetSide, 0.62f);
                }

                return "data:image/jpeg;base64," + Convert.ToBase64String(jpegBytes);
            }
        }

        private static async Task<byte[]> EncodeJpegBytesAsync(byte[] bgraPixels, uint width, uint height, float quality)
        {
            using (var outStream = new InMemoryRandomAccessStream())
            {
                var propSet = new BitmapPropertySet
                {
                    { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) }
                };

                BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, propSet);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Ignore,
                    width,
                    height,
                    96.0,
                    96.0,
                    bgraPixels);
                await encoder.FlushAsync();

                outStream.Seek(0);
                byte[] buffer = new byte[outStream.Size];
                await outStream.ReadAsync(buffer.AsBuffer(), (uint)buffer.Length, InputStreamOptions.None);
                return buffer;
            }
        }

        public static async Task<BitmapImage> DecodeAvatarDataUrlAsync(string dataUrl)
        {
            if (string.IsNullOrWhiteSpace(dataUrl)) return null;
            try
            {
                int commaIdx = dataUrl.IndexOf(',');
                string base64 = commaIdx >= 0 ? dataUrl.Substring(commaIdx + 1) : dataUrl;
                if (string.IsNullOrWhiteSpace(base64)) return null;

                byte[] bytes = Convert.FromBase64String(base64.Trim());
                using (var memStream = new InMemoryRandomAccessStream())
                {
                    await memStream.WriteAsync(bytes.AsBuffer());
                    memStream.Seek(0);

                    var bmp = new BitmapImage
                    {
                        DecodePixelWidth = 128,
                        DecodePixelHeight = 128
                    };
                    await bmp.SetSourceAsync(memStream);
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}

