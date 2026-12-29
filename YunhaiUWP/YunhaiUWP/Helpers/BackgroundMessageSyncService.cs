#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Security.Credentials;
using Windows.Storage;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// TimeTrigger 进程内后台任务：
    /// 每轮直接用 /api/getNewChatMessages 探测当前用户连接状态并拉取新消息，只弹 Toast，不落盘消息缓存。
    /// 后台游标独立存 LocalSettings（新服务端游标），每轮与前台 MessageSync.dpapi 的服务端游标取大值，避免重复通知或互相覆盖。
    /// </summary>
    public static class BackgroundMessageSyncService
    {
        public const string TaskName = "YunhaiMessageSync";
        private const int TriggerFreshnessMinutes = 15;
        private const string ServerMessageCursorKeyPrefix = "bgServerMessageCursorUtc_";

        private static bool _registrationInFlight;

        // ===== 注册 / 注销 =====

        public static async Task RegisterBackgroundTaskAsync()
        {
            if (!MessageToastService.BackgroundMessageEnabled ||
                !MessageToastService.ForegroundBackgroundMessageNotificationEnabled)
            {
                UnregisterBackgroundTask();
                return;
            }
            if (_registrationInFlight) return;
            _registrationInFlight = true;
            try
            {
                var access = await BackgroundExecutionManager.RequestAccessAsync();
                if (access == BackgroundAccessStatus.DeniedByUser ||
                    access == BackgroundAccessStatus.DeniedBySystemPolicy) return;

                foreach (var task in BackgroundTaskRegistration.AllTasks)
                    if (task.Value.Name == TaskName) return;

                var builder = new BackgroundTaskBuilder
                {
                    Name = TaskName,
                    IsNetworkRequested = true
                };
                builder.SetTrigger(new TimeTrigger(TriggerFreshnessMinutes, false));
                builder.AddCondition(new SystemCondition(SystemConditionType.InternetAvailable));
                builder.Register();
            }
            catch (Exception ex) { Debug.WriteLine("RegisterBackgroundTaskAsync error: " + ex); }
            finally { _registrationInFlight = false; }
        }

        public static void UnregisterBackgroundTask()
        {
            try
            {
                foreach (var task in BackgroundTaskRegistration.AllTasks)
                    if (task.Value.Name == TaskName) task.Value.Unregister(true);
            }
            catch (Exception ex) { Debug.WriteLine("UnregisterBackgroundTask error: " + ex); }
        }

        // ===== 单轮后台同步 =====

        public static async Task RunBackgroundRoundAsync()
        {
            if (!MessageToastService.BackgroundMessageEnabled ||
                !MessageToastService.ForegroundBackgroundMessageNotificationEnabled) return;

            // 前台活跃时由 NavPage 的 1s 循环实时弹 Toast，后台轮次直接跳过
            if (App.IsForegroundMessageLoopActive) return;
            // 总开关关闭时，确保后台任务不会残留
            if (!MessageToastService.BackgroundMessageEnabled) { UnregisterBackgroundTask(); return; }

            try
            {
                var login = await LoadLoginStateAsync().ConfigureAwait(false);
                if (login == null || login.IsLogined != 1) return;
                var server = login.ServerAddress;
                if (string.IsNullOrWhiteSpace(server) ||
                    !server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;

                var user = await FindCurrentUserByEmailAsync(login.UserEmail).ConfigureAwait(false);
                if (user == null || string.IsNullOrEmpty(user.UserId)) return;

                var password = ReadPassword(login.UserEmail);
                if (string.IsNullOrEmpty(password)) return;

                // 游标：后台新服务端游标与前台服务端游标取大值（-1 表示尚未同步）
                var foregroundState = await App.LoadMessageSyncFullStateAsync(user.UserId).ConfigureAwait(false);
                long bgCursor = LoadBackgroundCursor(user.UserId);
                long fgCursor = foregroundState.serverMessageCursorUtc < 0 ? -1 : foregroundState.serverMessageCursorUtc;
                long cursor = Math.Max(bgCursor, fgCursor);

                // 同一接口完成「连接探测 + 鉴权 + 新消息拉取」；ok=false 时不推进任何游标
                var (ok, thisServerUtc, messages) = await FetchNewChatMessagesAsync(
                    server, user.UserId, password, cursor).ConfigureAwait(false);
                if (!ok) return;

                var context = await BuildToastContextAsync(user).ConfigureAwait(false);
                await MessageToastService.ShowForMessagesAsync(user.UserId, messages, context).ConfigureAwait(false);

                // 仅写 LocalSettings 后台游标（Toast 成功之后）；绝不写 MessageSync.dpapi / ChatList.dpapi / ChatContent
                if (thisServerUtc.HasValue && !SaveBackgroundCursor(user.UserId, thisServerUtc.Value))
                    Debug.WriteLine("RunBackgroundRoundAsync: SaveBackgroundCursor failed, keep old cursor");
            }
            catch (Exception ex) { Debug.WriteLine("RunBackgroundRoundAsync error: " + ex); }
        }

        // ===== 当前用户与凭据（只读） =====

        private sealed class LoginStateDto
        {
            public int IsLogined { get; set; }
            public string ServerAddress { get; set; }
            public string UserEmail { get; set; }
        }

        private static async Task<LoginStateDto> LoadLoginStateAsync()
        {
            try
            {
                var json = await DpapiStorage.TryReadTextAsync(ApplicationData.Current.LocalFolder, "LoginState.dpapi").ConfigureAwait(false);
                if (string.IsNullOrEmpty(json)) return null;
                return JsonSerializer.Deserialize<LoginStateDto>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (Exception ex) { Debug.WriteLine("Bg LoadLoginStateAsync error: " + ex); return null; }
        }

        private static async Task<Class_UserInfo> FindCurrentUserByEmailAsync(string userEmail)
        {
            if (string.IsNullOrEmpty(userEmail)) return null;
            try
            {
                var subfolders = await ApplicationData.Current.LocalFolder.GetFoldersAsync();
                foreach (var sub in subfolders)
                {
                    try
                    {
                        var user = await App.LoadCurrentUserLocallyAsync(sub.Name).ConfigureAwait(false);
                        if (user != null && string.Equals(user.UserEmail, userEmail, StringComparison.OrdinalIgnoreCase))
                            return user;
                    }
                    catch (Exception exSub) { Debug.WriteLine("Bg scan user folder error: " + exSub); }
                }
            }
            catch (Exception ex) { Debug.WriteLine("Bg FindCurrentUserByEmailAsync error: " + ex); }
            return null;
        }

        private static string ReadPassword(string userEmail)
        {
            if (string.IsNullOrEmpty(userEmail)) return string.Empty;
            try
            {
                var vault = new PasswordVault();
                var cred = vault.Retrieve("YunhaiUWP", userEmail);
                cred?.RetrievePassword();
                return cred?.Password ?? string.Empty;
            }
            catch { return string.Empty; }
        }

        // ===== 后台游标（LocalSettings） =====

        private static long LoadBackgroundCursor(string userId)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                var key = ServerMessageCursorKeyPrefix + userId;
                return values.ContainsKey(key) && values[key] is long s && s >= 0 ? s : -1;
            }
            catch { return -1; }
        }

        private static bool SaveBackgroundCursor(string userId, long cursor)
        {
            if (StorageUsageService.IsClearingMyChatContent) return false;
            try
            {
                var key = ServerMessageCursorKeyPrefix + userId;
                var values = ApplicationData.Current.LocalSettings.Values;
                var current = values.ContainsKey(key) && values[key] is long s && s >= 0 ? s : -1;
                values[key] = Math.Max(current, cursor < 0 ? -1 : cursor);
                return true;
            }
            catch (Exception ex) { Debug.WriteLine("SaveBackgroundCursor error: " + ex); return false; }
        }

        // ===== 请求与显示上下文 =====

        private static async Task<(bool ok, long? thisServerUtc, List<MessageToastItem> messages)> FetchNewChatMessagesAsync(
            string server, string userId, string password, long lastServerUtc)
        {
            try
            {
                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
                var url = server.TrimEnd('/') + "/api/getNewChatMessages";
                var req = new
                {
                    UserId = userId,
                    Password = password,
                    LastServerUtc = lastServerUtc,
                    ContainAlreadyReadUpdates = false
                };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, null, null);
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                using var doc = JsonDocument.Parse(respText);
                var root = doc.RootElement;
                // 鉴权失败时服务端返回 []（不带游标）；旧版纯对象数组也不推进服务端游标
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 ||
                    root[0].ValueKind != JsonValueKind.Number)
                    return (false, null, null);

                long ts = root[0].GetInt64();
                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var list = new List<MessageToastItem>();
                for (int i = 1; i < root.GetArrayLength(); i++)
                {
                    if (root[i].ValueKind != JsonValueKind.Object) continue;
                    var item = JsonSerializer.Deserialize<MessageToastItem>(root[i].GetRawText(), opts);
                    if (item != null) list.Add(item);
                }
                return (true, ts, list);
            }
            catch (Exception ex) { Debug.WriteLine("Bg FetchNewChatMessagesAsync error: " + ex); return (false, null, null); }
        }

        private static async Task<MessageToastContext> BuildToastContextAsync(Class_UserInfo user)
        {
            var context = new MessageToastContext
            {
                CurrentUserId = user.UserId ?? string.Empty,
                CurrentUserName = user.UserName ?? string.Empty,
                Contacts = await App.LoadContactsLocallyAsync(user.UserId).ConfigureAwait(false) ?? new List<Class_ContactInfo>(),
                MyNickNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                CachedUserNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                ChatNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                DoNotDisturb = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            };
            var (chatList, _) = await App.LoadChatListLocallyAsync(user.UserId).ConfigureAwait(false);
            if (chatList != null)
            {
                foreach (var c in chatList)
                {
                    if (string.IsNullOrEmpty(c.ChatId)) continue;
                    if (!string.IsNullOrEmpty(c.ChatName)) context.ChatNames[c.ChatId] = c.ChatName;
                    context.DoNotDisturb[c.ChatId] = c.DoNotDisturb;
                }
            }
            return context;
        }
    }
}
