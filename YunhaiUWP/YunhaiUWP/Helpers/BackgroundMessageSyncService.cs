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
    /// 后台游标独立存 LocalSettings，每轮与前台 MessageSync.dpapi 游标取大值，避免与前台重复通知或互相覆盖。
    /// </summary>
    public static class BackgroundMessageSyncService
    {
        public const string TaskName = "YunhaiMessageSync";
        private const int TriggerFreshnessMinutes = 15;
        private const string LastUtcKeyPrefix = "bgMessageSyncLastUtc_";
        private const string LastServerUtcKeyPrefix = "bgMessageSyncLastServerUtc_";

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

                // 游标：后台独立游标与前台游标取大值
                var foregroundState = await App.LoadMessageSyncFullStateAsync(user.UserId).ConfigureAwait(false);
                var (bgLastUtc, bgLastServerUtc) = LoadBackgroundCursor(user.UserId);
                long lastUtc = Math.Max(bgLastUtc, foregroundState.lastMessageUtc);
                long fgLastServerUtc = foregroundState.lastServerUtc < 0 ? -1 : foregroundState.lastServerUtc;
                long currentUtc = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Math.Max(lastUtc, Math.Max(bgLastServerUtc, fgLastServerUtc)));
                long lastServerUtc = bgLastServerUtc;

                // 同一接口完成「连接探测 + 鉴权 + 新消息拉取」；ok=false 时不推进任何游标
                var (ok, thisServerUtc, messages) = await FetchNewChatMessagesAsync(
                    server, user.UserId, password, lastUtc, currentUtc, lastServerUtc).ConfigureAwait(false);
                if (!ok) return;

                var context = await BuildToastContextAsync(user).ConfigureAwait(false);
                await MessageToastService.ShowForMessagesAsync(user.UserId, messages, context).ConfigureAwait(false);

                // 仅写 LocalSettings 后台游标；绝不写 MessageSync.dpapi / ChatList.dpapi / ChatContent
                long newLastUtc = Math.Max(lastUtc, thisServerUtc ?? currentUtc);
                long newLastServerUtc = thisServerUtc ?? bgLastServerUtc;
                SaveBackgroundCursor(user.UserId, newLastUtc, newLastServerUtc);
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

        private static (long lastUtc, long lastServerUtc) LoadBackgroundCursor(string userId)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                long lastUtc = values.ContainsKey(LastUtcKeyPrefix + userId) && values[LastUtcKeyPrefix + userId] is long u ? u : 0;
                long lastServerUtc = values.ContainsKey(LastServerUtcKeyPrefix + userId) && values[LastServerUtcKeyPrefix + userId] is long s ? s : -1;
                return (lastUtc > 0 ? lastUtc : 0, lastServerUtc < 0 ? -1 : lastServerUtc);
            }
            catch { return (0, -1); }
        }

        private static void SaveBackgroundCursor(string userId, long lastUtc, long lastServerUtc)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                values[LastUtcKeyPrefix + userId] = lastUtc;
                values[LastServerUtcKeyPrefix + userId] = lastServerUtc < 0 ? -1 : lastServerUtc;
            }
            catch (Exception ex) { Debug.WriteLine("SaveBackgroundCursor error: " + ex); }
        }

        // ===== 请求与显示上下文 =====

        private static async Task<(bool ok, long? thisServerUtc, List<MessageToastItem> messages)> FetchNewChatMessagesAsync(
            string server, string userId, string password, long lastUtc, long currentUtc, long lastServerUtc)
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
                    LastUtc = lastUtc,
                    CurrentUtc = currentUtc,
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
                // 鉴权失败时服务端返回 []（Program.cs:370），不推进游标
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                    return (false, null, null);

                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                if (root[0].ValueKind == JsonValueKind.Number)
                {
                    long ts = root[0].GetInt64();
                    var list = new List<MessageToastItem>();
                    for (int i = 1; i < root.GetArrayLength(); i++)
                    {
                        if (root[i].ValueKind != JsonValueKind.Object) continue;
                        var item = JsonSerializer.Deserialize<MessageToastItem>(root[i].GetRawText(), opts);
                        if (item != null) list.Add(item);
                    }
                    return (true, ts, list);
                }

                var legacy = JsonSerializer.Deserialize<List<MessageToastItem>>(respText, opts) ?? new List<MessageToastItem>();
                return (true, null, legacy);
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
