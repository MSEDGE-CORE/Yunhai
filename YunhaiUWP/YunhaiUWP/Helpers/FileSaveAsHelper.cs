using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// 图片 / 文件消息「另存为」：弹保存对话框让用户选路径与文件名，
    /// 将远端文件（或本地已有副本）写入目标文件；本地无缓存时重新下载并恢复应用缓存与索引，
    /// 不改变消息的「已下载」状态。
    /// </summary>
    public static class FileSaveAsHelper
    {
        public static async Task SaveAsync(Class_ChatMessage? msg)
        {
            if (msg == null) return;
            try
            {
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var entry = entries?.FirstOrDefault();
                if (entry == null || string.IsNullOrEmpty(entry.FileId))
                {
                    await ShowErrorAsync("文件信息不存在");
                    return;
                }

                // 必须在用户交互上下文中先弹选择器，再执行可能耗时的下载
                Window.Current?.Activate();
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = SanitizeFileName(
                        !string.IsNullOrEmpty(entry.FileName) ? entry.FileName : "download")
                };
                // UWP 要求 PickSaveFileAsync 前必须用 FileTypeChoices 设置至少一个有效扩展名，
                // 否则直接抛 COMException 0x80004005
                var ext = CloudFileService.GetExtension(picker.SuggestedFileName, entry.FileType);
                if (!string.IsNullOrEmpty(ext) && ext[0] != '.') ext = "." + ext;
                if (string.IsNullOrEmpty(ext)) ext = ".bin";
                picker.FileTypeChoices.Add(ext.TrimStart('.') + " 文件", new List<string> { ext });
                picker.DefaultFileExtension = ext;

                var target = await picker.PickSaveFileAsync();
                if (target == null) return; // 用户取消

                var source = CloudFileService.GetLocalFile(entry.FileId)
                    ?? await CloudFileService.GetDownloadedFileAsync(entry.FileId);
                bool restoredFromCache = source != null;
                if (source == null)
                {
                    // 没有缓存（未下载，或已下载后被手动删除）：重新下载并落盘恢复到 Photos/Downloads 并写索引，
                    // 再从这个缓存文件复制到用户选择的目标位置（不再把用户目标注册成缓存）。
                    source = await PhotoCacheHelper.EnsureCachedFileAsync(entry.FileId, entry, forceRedownload: false);
                    if (source == null)
                    {
                        await ShowErrorAsync("下载失败，请检查网络连接");
                        return;
                    }
                }

                using (var dst = await target.OpenAsync(FileAccessMode.ReadWrite))
                {
                    dst.Size = 0;
                    using (var src = await source.OpenReadAsync())
                        await RandomAccessStream.CopyAsync(src, dst);
                }

                // 恢复/确认「曾经下载」历史，使图片气泡右键「重新下载」从首次下载后始终显示
                await CloudFileService.EnsureIndexLoadedAsync();
                if (restoredFromCache) CloudFileService.RememberDownloaded(entry.FileId);
                if (msg != null && CloudFileService.HasEverDownloaded(entry.FileId))
                    msg.HasPhotoDownloadHistory = true;

                // 若该消息此前因缓存被删而空白，缓存恢复后用缓存重新解码刷新气泡
                if (msg != null && msg.IsPhotoType && msg.PhotoImage == null)
                {
                    try { await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.CacheOnly); } catch { }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FileSaveAsHelper.SaveAsync error: " + ex);
                await ShowErrorAsync("另存为失败：" + ex.Message);
            }
        }

        /// <summary>将内存中的图片字节通过保存对话框另存到用户选择的位置。</summary>
        public static async Task SaveBytesAsync(byte[] bytes, string suggestedFileName, string extension)
        {
            if (bytes == null || bytes.Length == 0) return;
            try
            {
                Window.Current?.Activate();
                var ext = string.IsNullOrWhiteSpace(extension) ? "png" : extension.Trim().ToLowerInvariant();
                if (ext[0] != '.') ext = "." + ext;
                var name = string.IsNullOrWhiteSpace(suggestedFileName) ? "image" : SanitizeFileName(suggestedFileName);

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = name
                };
                picker.FileTypeChoices.Add(ext.TrimStart('.').ToUpperInvariant() + " 图片", new List<string> { ext });
                picker.DefaultFileExtension = ext;

                var target = await picker.PickSaveFileAsync();
                if (target == null) return;
                await FileIO.WriteBytesAsync(target, bytes);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FileSaveAsHelper.SaveBytesAsync error: " + ex);
                await ShowErrorAsync("另存为失败：" + ex.Message);
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (var ch in new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' })
                name = name.Replace(ch, '_');
            return string.IsNullOrWhiteSpace(name) ? "download" : name;
        }

        private static async Task ShowErrorAsync(string message)
        {
            try
            {
                await new ContentDialog
                {
                    Title = "另存为",
                    //Content = message,
                    CloseButtonText = "确定"
                }.ShowAsync();
            }
            catch { }
        }
    }
}
