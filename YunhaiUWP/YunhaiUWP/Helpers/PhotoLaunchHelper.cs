using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using YunhaiUWP.FluentSheet;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// 图片预览「新窗口 / 系统」两种打开方式的公共构造与启动逻辑，
    /// 供 NavPage 的统一预览入口使用。
    /// </summary>
    public static class PhotoLaunchHelper
    {
        public static async Task<PhotoWindowLaunchArgs> BuildWindowArgsAsync(
            IReadOnlyList<Class_ChatMessage>? messages, int startIndex)
        {
            var args = new PhotoWindowLaunchArgs();
            if (messages == null || messages.Count == 0) return args;

            int startSeedIndex = 0;
            for (int i = 0; i < messages.Count; i++)
            {
                var msg = messages[i];
                if (msg == null) continue;

                var localFile = await ResolvePhotoLocalFileAsync(msg);
                args.Items.Add(new PhotoWindowSeed
                {
                    MessageId = msg.MessageId ?? string.Empty,
                    MessageContentJson = msg.MessageContentJson ?? string.Empty,
                    StagedLocalFile = msg.StagedLocalFile,
                    LocalFile = localFile
                });

                if (i == startIndex) startSeedIndex = args.Items.Count - 1;
            }

            if (args.Items.Count == 0) return args;
            args.StartIndex = Math.Clamp(startSeedIndex, 0, args.Items.Count - 1);

            // 当前图片先带字节过去，避免新 UI 线程重新解析失败导致空白。
            var startSeed = args.Items[args.StartIndex];
            if (startSeed.ImageBytes == null && startSeed.LocalFile != null)
                startSeed.ImageBytes = await ReadFileBytesAsync(startSeed.LocalFile);

            return args;
        }

        public static async Task<PhotoWindowLaunchArgs> BuildSingleImageWindowArgsAsync(
            ImageSource? source, string? imageBase64)
        {
            var args = new PhotoWindowLaunchArgs();
            byte[]? bytes = await DecodeBase64Async(imageBase64);
            if (bytes == null && source is BitmapImage bitmap && bitmap.UriSource != null)
            {
                bytes = await ReadBitmapSourceBytesAsync(bitmap.UriSource);
            }
            if (bytes == null || bytes.Length == 0) return args;

            args.Items.Add(new PhotoWindowSeed { ImageBytes = bytes });
            args.StartIndex = 0;
            return args;
        }

        public static async Task<bool> LaunchSystemViewerAsync(
            IReadOnlyList<Class_ChatMessage>? messages, int startIndex)
        {
            if (messages == null || messages.Count == 0) return false;
            if (startIndex < 0 || startIndex >= messages.Count) startIndex = 0;
            var msg = messages[startIndex];
            if (msg == null) return false;

            var file = await ResolvePhotoLocalFileAsync(msg, allowDownload: true);
            if (file == null) return false;
            try { return await Launcher.LaunchFileAsync(file); }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoLaunchHelper.LaunchSystemViewerAsync error: " + ex);
                return false;
            }
        }

        public static async Task<bool> LaunchSystemViewerForSingleImageAsync(string? imageBase64)
        {
            var bytes = await DecodeBase64Async(imageBase64);
            if (bytes == null || bytes.Length == 0) return false;
            try
            {
                var folder = ApplicationData.Current.TemporaryFolder;
                var name = "YunhaiPreview_" + Guid.NewGuid().ToString("N") + "." + DetectImageExtension(bytes);
                var file = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(file, bytes);
                return await Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoLaunchHelper.LaunchSystemViewerForSingleImageAsync error: " + ex);
                return false;
            }
        }

        private static async Task<StorageFile?> ResolvePhotoLocalFileAsync(
            Class_ChatMessage msg, bool allowDownload = false)
        {
            try
            {
                if (msg.StagedLocalFile != null) return msg.StagedLocalFile;
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var entry = entries?.FirstOrDefault();
                var fileId = entry?.FileId;
                if (string.IsNullOrEmpty(fileId)) return null;

                var existing = CloudFileService.GetLocalFile(fileId)
                    ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                if (existing != null) return existing;

                if (allowDownload)
                {
                    // 系统查看器路径：同样先下载并恢复缓存，再交给系统打开
                    return await PhotoCacheHelper.EnsureCachedFileAsync(fileId, entry, forceRedownload: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoLaunchHelper.ResolvePhotoLocalFileAsync error: " + ex);
            }
            return null;
        }

        private static async Task<byte[]?> ReadFileBytesAsync(StorageFile file)
        {
            try
            {
                var buffer = await FileIO.ReadBufferAsync(file);
                if (buffer == null || buffer.Length == 0 || buffer.Length > int.MaxValue) return null;
                var bytes = new byte[(int)buffer.Length];
                using var reader = DataReader.FromBuffer(buffer);
                reader.ReadBytes(bytes);
                return bytes;
            }
            catch { return null; }
        }

        private static async Task<byte[]?> ReadBitmapSourceBytesAsync(Uri uri)
        {
            try
            {
                if (!uri.IsAbsoluteUri || uri.Scheme != "file") return null;
                var file = await StorageFile.GetFileFromPathAsync(uri.LocalPath);
                return await ReadFileBytesAsync(file);
            }
            catch { return null; }
        }

        private static async Task<byte[]?> DecodeBase64Async(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64)) return null;
            try { return await Task.Run(() => Convert.FromBase64String(base64)); }
            catch { return null; }
        }

        private static string DetectImageExtension(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 4) return "png";
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "png";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "jpg";
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return "gif";
            if (bytes[0] == 0x42 && bytes[1] == 0x4D) return "bmp";
            if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
                && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return "webp";
            return "png";
        }
    }
}
