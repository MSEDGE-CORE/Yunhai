using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;

namespace YunhaiUWP.Helpers
{
    /// <summary>图片加载策略：区分仅读缓存、常规展示、点击打开/预览横滑（缺失则下载）、强制重下。</summary>
    public enum PhotoLoadMode
    {
        /// <summary>只读本地缓存/暂存/旧内联 Base64，不触发下载（返回动画目标解析用）。</summary>
        CacheOnly,
        /// <summary>聊天/列表常规展示：有缓存用缓存；首次未下载过仍自动下载；曾下载后被手动删除则保持空白不自动重下。</summary>
        AutoDisplay,
        /// <summary>点击打开 / 预览横滑：无论之前是否下载过，只要本地缺失就下载并等待完成，恢复缓存后解码。</summary>
        EnsureForOpen,
        /// <summary>右键「重新下载」：强制删除旧缓存副本后重新下载并落盘。</summary>
        ForceRedownload
    }

    /// <summary>
    /// 图片本地缓存统一入口：按 FileId 单飞下载、落盘到 Photos 并写索引，
    /// 同时维护「曾经下载」历史以区分“从未下载”与“下载后被手动删除”。
    /// </summary>
    public static class PhotoCacheHelper
    {
        private static readonly object InflightLock = new object();
        private static readonly Dictionary<string, Task<StorageFile>> Inflight = new Dictionary<string, Task<StorageFile>>(StringComparer.OrdinalIgnoreCase);

        public static string GetFileId(Class_ChatMessage msg)
        {
            if (msg == null || string.IsNullOrEmpty(msg.MessageContentJson)) return string.Empty;
            try
            {
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                return entries != null && entries.Count > 0 ? entries[0]?.FileId ?? string.Empty : string.Empty;
            }
            catch { return string.Empty; }
        }

        public static Class_FileInMessage GetFileEntry(Class_ChatMessage msg)
        {
            if (msg == null || string.IsNullOrEmpty(msg.MessageContentJson)) return null;
            try
            {
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                return entries != null && entries.Count > 0 ? entries[0] : null;
            }
            catch { return null; }
        }

        /// <summary>同步判断消息对应的本地图片当前是否可用（暂存文件 / 内联 Base64 / 真实存在的缓存文件）。</summary>
        public static bool IsPhotoAvailableLocally(Class_ChatMessage msg)
        {
            if (msg == null) return false;
            if (msg.StagedLocalFile != null)
                return IsStorageFilePresent(msg.StagedLocalFile);
            if (string.IsNullOrEmpty(msg.MessageContentJson)) return false;
            try
            {
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                if (entries != null && entries.Count > 0 && !string.IsNullOrEmpty(entries[0]?.FileId))
                {
                    var fileId = entries[0].FileId;
                    if (CloudFileService.HasExistingLocalCopy(fileId)) return true;
                    // 索引尚未加载完成时暂不判定缺失，避免打开页面瞬间误清空仍然存在的缓存
                    if (!CloudFileService.IsIndexLoaded && CloudFileService.GetLocalFile(fileId) == null) return true;
                    return false;
                }
                return CloudFileService.IsLegacyBase64(msg.MessageContentJson);
            }
            catch { return false; }
        }

        /// <summary>校验 StorageFile 是否真实存在：应用本地缓存目录内的文件必须实际存在，外部原始文件不做强校验。</summary>
        public static bool IsStorageFilePresent(StorageFile file)
        {
            if (file == null) return false;
            try
            {
                var path = file.Path;
                if (string.IsNullOrEmpty(path)) return true;
                var localRoot = ApplicationData.Current.LocalFolder?.Path;
                if (string.IsNullOrEmpty(localRoot)) return true;
                if (!path.StartsWith(localRoot, StringComparison.OrdinalIgnoreCase)) return true;
                return File.Exists(path);
            }
            catch { return true; }
        }

        /// <summary>
        /// 统一图片加载：按 mode 决定是否下载/强制重下，并更新 msg.PhotoImage / HasPhotoDownloadHistory。
        /// 返回是否成功得到可用图片。
        /// </summary>
        public static async Task<bool> LoadPhotoAsync(Class_ChatMessage msg, PhotoLoadMode mode)
        {
            if (msg == null) return false;
            try
            {
                // 暂存区本地文件：直接在选中文件上加载，无需下载
                if (msg.StagedLocalFile != null)
                {
                    if (msg.PhotoImage != null && IsStorageFilePresent(msg.StagedLocalFile)) return true;
                    if (!IsStorageFilePresent(msg.StagedLocalFile)) { msg.PhotoImage = null; return false; }
                    await SetPhotoFromFileAsync(msg, msg.StagedLocalFile);
                    return msg.PhotoImage != null;
                }

                if (string.IsNullOrEmpty(msg.MessageContentJson)) { msg.PhotoImage = null; return false; }

                var entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                if (entries != null && entries.Count > 0 && !string.IsNullOrEmpty(entries[0]?.FileId))
                {
                    var entry = entries[0];
                    var fileId = entry.FileId;
                    await CloudFileService.EnsureIndexLoadedAsync();
                    bool ever = CloudFileService.HasEverDownloaded(fileId);
                    msg.HasPhotoDownloadHistory = ever;

                    if (mode == PhotoLoadMode.ForceRedownload)
                    {
                        msg.PhotoImage = null;
                        var forced = await EnsureCachedFileAsync(fileId, entry, forceRedownload: true);
                        if (forced == null) return false;
                        await SetPhotoFromFileAsync(msg, forced);
                        msg.HasPhotoDownloadHistory = CloudFileService.HasEverDownloaded(fileId);
                        return msg.PhotoImage != null;
                    }

                    // GetLocalFile 会校验 Photos 内文件是否仍真实存在并清掉失效引用；
                    // GetDownloadedFileAsync 发现路径/token 均失效时会移除索引条目，但下载历史仍保留。
                    var cached = CloudFileService.GetLocalFile(fileId)
                        ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                    if (cached != null)
                    {
                        if (!ever)
                        {
                            CloudFileService.RememberDownloaded(fileId);
                            msg.HasPhotoDownloadHistory = true;
                        }
                        if (msg.PhotoImage != null) return true;
                        await SetPhotoFromFileAsync(msg, cached);
                        return msg.PhotoImage != null;
                    }

                    // 本地缓存缺失：软件发现文件已被删除（内存位图/引用一并清空，保持空白）
                    // GetDownloadedFileAsync 失败时会把旧索引记录迁移进下载历史，这里重读一次
                    ever = CloudFileService.HasEverDownloaded(fileId);
                    msg.PhotoImage = null;
                    msg.HasPhotoDownloadHistory = ever;

                    if (mode == PhotoLoadMode.CacheOnly) return false;
                    if (mode == PhotoLoadMode.AutoDisplay && ever)
                    {
                        // 曾下载成功但被手动删除：展示阶段不自动重下，等点击打开/右键重新下载/预览横滑
                        return false;
                    }

                    // 从未下载过（首次自动下载）或点击打开/预览横滑：下载并落盘恢复缓存
                    var downloaded = await EnsureCachedFileAsync(fileId, entry, forceRedownload: false);
                    if (downloaded == null) { msg.PhotoImage = null; return false; }
                    await SetPhotoFromFileAsync(msg, downloaded);
                    msg.HasPhotoDownloadHistory = CloudFileService.HasEverDownloaded(fileId);
                    return msg.PhotoImage != null;
                }

                if (CloudFileService.IsLegacyBase64(msg.MessageContentJson))
                {
                    if (msg.PhotoImage != null) return true;
                    var bytes = await Task.Run(() => Convert.FromBase64String(msg.MessageContentJson));
                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(stream);
                    msg.PhotoImage = bmp;
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoCacheHelper.LoadPhotoAsync error: " + ex);
                if (mode == PhotoLoadMode.ForceRedownload || mode == PhotoLoadMode.EnsureForOpen)
                    msg.PhotoImage = null;
                return false;
            }
        }

        /// <summary>
        /// 确保 FileId 对应文件已落盘缓存；缺失时下载并用服务端返回的名字保存到 Photos/Downloads 写索引。
        /// 同一 FileId 并发调用共享同一下载任务，避免固定临时文件名互相覆盖。
        /// </summary>
        public static Task<StorageFile> EnsureCachedFileAsync(string fileId, Class_FileInMessage entry, bool forceRedownload = false)
        {
            if (string.IsNullOrEmpty(fileId)) return Task.FromResult<StorageFile>(null);
            if (!forceRedownload)
            {
                var quick = CloudFileService.GetLocalFile(fileId);
                if (quick != null) return Task.FromResult(quick);
            }
            return DownloadSingleFlightAsync(fileId, entry, forceRedownload);
        }

        private static async Task<StorageFile> DownloadSingleFlightAsync(string fileId, Class_FileInMessage entry, bool force)
        {
            Task<StorageFile> task;
            bool owner = false;
            lock (InflightLock)
            {
                if (!Inflight.TryGetValue(fileId, out task) || task.IsCompleted)
                {
                    task = DownloadCoreAsync(fileId, entry, force);
                    Inflight[fileId] = task;
                    owner = true;
                }
            }
            try
            {
                return await task;
            }
            finally
            {
                if (owner)
                {
                    lock (InflightLock)
                    {
                        if (Inflight.TryGetValue(fileId, out var cur) && ReferenceEquals(cur, task))
                            Inflight.Remove(fileId);
                    }
                }
            }
        }

        private static async Task<StorageFile> DownloadCoreAsync(string fileId, Class_FileInMessage entry, bool force)
        {
            try
            {
                await CloudFileService.EnsureIndexLoadedAsync();
                if (force)
                {
                    await CloudFileService.DeleteIndexedFileAsync(fileId);
                }
                else
                {
                    var existing = CloudFileService.GetLocalFile(fileId)
                        ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                    if (existing != null) return existing;
                }

                var (ok, temp, serverName, serverType, serverSize) =
                    await CloudFileService.DownloadToTempFileAsync(fileId, null);
                if (!ok || temp == null) return null;

                var displayName = !string.IsNullOrEmpty(serverName)
                    ? serverName
                    : (!string.IsNullOrEmpty(entry?.FileName) ? entry.FileName : "image");
                var saved = await CloudFileService.SaveDownloadedFileAsync(
                    temp, fileId, displayName, serverType,
                    serverSize > 0 ? serverSize : (entry?.FileSize ?? 0));
                // 落位失败退回临时文件，至少本次可预览；缓存下次仍会尝试重下
                return saved ?? temp;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PhotoCacheHelper.DownloadCoreAsync error: " + ex);
                return null;
            }
        }

        private static async Task SetPhotoFromFileAsync(Class_ChatMessage msg, StorageFile file)
        {
            using var stream = await file.OpenReadAsync();
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);
            msg.PhotoImage = bmp;
        }
    }
}
