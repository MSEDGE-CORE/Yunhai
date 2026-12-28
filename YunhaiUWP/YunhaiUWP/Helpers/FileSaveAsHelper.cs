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
    /// 将远端文件（或本地已有副本）写入目标文件；不写入应用 Downloads 索引，
    /// 也不改变消息的「已下载」状态。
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
                if (source == null)
                {
                    var (ok, temp, _, _, _) = await CloudFileService.DownloadToTempFileAsync(entry.FileId, null);
                    if (!ok || temp == null)
                    {
                        await ShowErrorAsync("下载失败，请检查网络连接");
                        return;
                    }
                    source = temp;
                }

                using (var dst = await target.OpenAsync(FileAccessMode.ReadWrite))
                {
                    dst.Size = 0;
                    using (var src = await source.OpenReadAsync())
                        await RandomAccessStream.CopyAsync(src, dst);
                }

                // 若刚从服务器下载到 .tmp，把内存缓存指向用户另存的真实文件，
                // 避免后续「复制 / 拖拽」带出 .tmp 文件名
                CloudFileService.RegisterLocalFile(entry.FileId, target);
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
