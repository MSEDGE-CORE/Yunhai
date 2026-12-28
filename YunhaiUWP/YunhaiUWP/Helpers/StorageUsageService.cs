using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.UI.Xaml;

namespace YunhaiUWP.Helpers
{
    /// <summary>「其他用户的数据」列表中的单个账号条目。</summary>
    public sealed class StorageUserEntry
    {
        public string UserId { get; set; }
        public string UserEmail { get; set; }
        public string UserName { get; set; }
        public long SizeBytes { get; set; }
    }

    /// <summary>「存储」页各项本地占用统计。</summary>
    public sealed class StorageStats
    {
        public long TotalBytes { get; set; }
        public long TempBytes { get; set; }
        public long DownloadsBytes { get; set; }
        public long ChatContentBytes { get; set; }
        public long OtherUsersBytes { get; set; }
        public List<StorageUserEntry> OtherUsers { get; set; } = new List<StorageUserEntry>();
    }

    /// <summary>
    /// 存储页与其他用户数据管理页共用的本地统计、清理、删除、重置逻辑。
    /// 全部只读/操作 LocalFolder、TemporaryFolder、LocalSettings 与 PasswordVault，不访问服务器。
    /// </summary>
    public static class StorageUsageService
    {
        private const string UpdateRoot = "CloudUpdate";
        private const string DownloadsFolderName = "Downloads";
        private const string ChatContentFolderName = "ChatContent";
        private const string VaultResource = "YunhaiUWP";

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return unit == 0 ? $"{bytes}B" : $"{value:F2}{units[unit]}";
        }

        public static async Task<long> GetFolderSizeAsync(StorageFolder folder)
        {
            if (folder == null) return 0;
            long total = 0;
            try
            {
                foreach (var item in await folder.GetItemsAsync())
                {
                    try
                    {
                        if (item is StorageFile file)
                        {
                            var props = await file.GetBasicPropertiesAsync();
                            total += (long)props.Size;
                        }
                        else if (item is StorageFolder sub)
                        {
                            total += await GetFolderSizeAsync(sub);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return total;
        }

        private static async Task<long> GetFileSizeAsync(StorageFolder folder, string fileName)
        {
            try
            {
                var file = await folder.TryGetItemAsync(fileName) as StorageFile;
                if (file == null) return 0;
                return (long)(await file.GetBasicPropertiesAsync()).Size;
            }
            catch { return 0; }
        }

        public static async Task<StorageStats> GetStatsAsync()
        {
            var stats = new StorageStats();
            var local = ApplicationData.Current.LocalFolder;
            var currentUserId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? string.Empty;

            stats.TotalBytes = await GetFolderSizeAsync(local);

            var tempFolder = await local.TryGetItemAsync(UpdateRoot) as StorageFolder;
            stats.TempBytes = await GetFolderSizeAsync(tempFolder);

            StorageFolder currentUserFolder = null;
            if (!string.IsNullOrEmpty(currentUserId))
                currentUserFolder = await local.TryGetItemAsync(currentUserId) as StorageFolder;

            if (currentUserFolder != null)
            {
                var downloads = await currentUserFolder.TryGetItemAsync(DownloadsFolderName) as StorageFolder;
                stats.DownloadsBytes = await GetFolderSizeAsync(downloads);

                var chatContent = await currentUserFolder.TryGetItemAsync(ChatContentFolderName) as StorageFolder;
                stats.ChatContentBytes = await GetFolderSizeAsync(chatContent);
                foreach (var name in new[] { "ChatList.dpapi", "ChatGroupInfo.dpapi", "MessageSync.dpapi" })
                    stats.ChatContentBytes += await GetFileSizeAsync(currentUserFolder, name);
            }

            try
            {
                var folders = await local.GetFoldersAsync();
                foreach (var folder in folders)
                {
                    if (string.Equals(folder.Name, currentUserId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(folder.Name, UpdateRoot, StringComparison.OrdinalIgnoreCase)) continue;

                    var marker = await folder.TryGetItemAsync("CurrentUser.dpapi")
                        ?? await folder.TryGetItemAsync("CurrentUser.json");
                    if (marker == null) continue;

                    var size = await GetFolderSizeAsync(folder);
                    var user = await App.LoadCurrentUserLocallyAsync(folder.Name);
                    stats.OtherUsers.Add(new StorageUserEntry
                    {
                        UserId = folder.Name,
                        UserEmail = user?.UserEmail ?? string.Empty,
                        UserName = !string.IsNullOrWhiteSpace(user?.UserName) ? user.UserName : folder.Name,
                        SizeBytes = size
                    });
                    stats.OtherUsersBytes += size;
                }
            }
            catch (Exception ex) { Debug.WriteLine("StorageUsageService.GetStatsAsync error: " + ex); }

            return stats;
        }

        /// <summary>清理临时文件：软件更新包目录 + TemporaryFolder，并重置更新服务内存状态。</summary>
        public static async Task ClearTempFilesAsync()
        {
            try
            {
                var local = ApplicationData.Current.LocalFolder;
                var updateFolder = await local.TryGetItemAsync(UpdateRoot);
                if (updateFolder != null)
                    await updateFolder.DeleteAsync(StorageDeleteOption.PermanentDelete);

                var temp = ApplicationData.Current.TemporaryFolder;
                foreach (var item in await temp.GetItemsAsync())
                {
                    try { await item.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                }
                UpdateService.Reset();
            }
            catch (Exception ex) { Debug.WriteLine("StorageUsageService.ClearTempFilesAsync error: " + ex); }
        }

        /// <summary>删除某个其他账号的本地目录、LocalSettings 残留与该账号的 PasswordVault 凭据。</summary>
        public static async Task DeleteOtherUserAsync(StorageUserEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.UserId)) return;
            try
            {
                var local = ApplicationData.Current.LocalFolder;
                var folder = await local.TryGetItemAsync(entry.UserId);
                if (folder != null)
                    await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);

                var path = Path.Combine(local.Path, entry.UserId);
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch (Exception ex) { Debug.WriteLine("StorageUsageService.DeleteOtherUserAsync folder error: " + ex); }

            RemoveUserSettings(entry.UserId);
            if (!string.IsNullOrEmpty(entry.UserEmail)) RemoveVaultCredentials(entry.UserEmail);
        }

        private static void RemoveUserSettings(string userId)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                foreach (var key in new[]
                {
                    "bgServerMessageCursorUtc_" + userId,
                    // 旧游标键仅作历史残留清理，不再读写
                    "bgMessageSyncLastUtc_" + userId,
                    "bgMessageSyncLastServerUtc_" + userId,
                    "messageToastNotified_" + userId
                })
                {
                    values.Remove(key);
                }
            }
            catch { }
        }

        private static void RemoveVaultCredentials(string userEmail)
        {
            try
            {
                var vault = new PasswordVault();
                foreach (var cred in vault.FindAllByResource(VaultResource))
                {
                    if (string.Equals(cred.UserName, userEmail, StringComparison.OrdinalIgnoreCase))
                        vault.Remove(cred);
                }
            }
            catch (Exception ex) { Debug.WriteLine("StorageUsageService.RemoveVaultCredentials error: " + ex); }
        }

        /// <summary>重置应用环境：注销后台任务、清空 LocalFolder/TemporaryFolder/LocalSettings 与全部 Vault 凭据。</summary>
        public static async Task ResetApplicationDataAsync()
        {
            try { BackgroundMessageSyncService.UnregisterBackgroundTask(); } catch { }
            try
            {
                foreach (var folder in new[] { ApplicationData.Current.LocalFolder, ApplicationData.Current.TemporaryFolder })
                {
                    foreach (var item in await folder.GetItemsAsync())
                    {
                        try { await item.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                    }
                }
                ApplicationData.Current.LocalSettings.Values.Clear();

                var vault = new PasswordVault();
                foreach (var cred in vault.FindAllByResource(VaultResource))
                {
                    try { vault.Remove(cred); } catch { }
                }
                UpdateService.Reset();
            }
            catch (Exception ex) { Debug.WriteLine("StorageUsageService.ResetApplicationDataAsync error: " + ex); }
        }
    }
}
