#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;

namespace YunhaiUWP.Helpers
{
    /// <summary>单条待通知消息（字段与 /api/getNewChatMessages 返回的 DTO 对齐）。</summary>
    public sealed class MessageToastItem
    {
        public string MessageId { get; set; }
        public long MessageSentUtc { get; set; }
        public string FromUserId { get; set; }
        public string ToChatGroupId { get; set; }
        public string MessageType { get; set; }
        public string MessageContent { get; set; }
        public string MessageStatus { get; set; }
        public string ReadMembers { get; set; }
        public string ToChatGroupName { get; set; }
        public string ToChatGroupType { get; set; }
        public List<string> ToChatGroupMembers { get; set; }
        public string FromUserNickName { get; set; }
    }

    /// <summary>生成与 ChatList 一致显示文本所需的上下文；前台传内存态，后台传持久化态。</summary>
    public sealed class MessageToastContext
    {
        public string CurrentUserId { get; set; }
        public string CurrentUserName { get; set; }
        public List<Class_ContactInfo> Contacts { get; set; }
        public Dictionary<string, string> MyNickNames { get; set; }
        public Dictionary<string, string> CachedUserNames { get; set; }
        /// <summary>groupId -> ChatList.ChatName（含备注/联系人显示名，Toast Title 优先取此值）。</summary>
        public Dictionary<string, string> ChatNames { get; set; }
        /// <summary>groupId -> ChatList.DoNotDisturb（>=1 为免打扰，不弹 Toast）。</summary>
        public Dictionary<string, int> DoNotDisturb { get; set; }
    }

    /// <summary>
    /// 前台实时 Toast 与 TimeTrigger 后台 Toast 共用的通知服务。
    /// 只弹系统通知，不写任何消息缓存或同步游标文件。
    /// </summary>
    public static class MessageToastService
    {
        // ===== 预留开关（设置页 UI 后续再写） =====

        /// <summary>「前台后台消息通知开关」：关闭后前台与后台均不弹消息 Toast。</summary>
        private const string ForegroundBackgroundNotificationKey = "enableForegroundBackgroundMessageNotification";

        /// <summary>「后台消息开关」：关闭后不注册/不执行 TimeTrigger 后台轮次，前台实时通知不受影响。</summary>
        private const string BackgroundMessageKey = "enableBackgroundMessageSync";

        public static bool ForegroundBackgroundMessageNotificationEnabled
        {
            get => GetBoolSetting(ForegroundBackgroundNotificationKey, true);
            set => SetBoolSetting(ForegroundBackgroundNotificationKey, value);
        }

        public static bool BackgroundMessageEnabled
        {
            get => GetBoolSetting(BackgroundMessageKey, true);
            set => SetBoolSetting(BackgroundMessageKey, value);
        }

        private static bool GetBoolSetting(string key, bool defaultValue)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                return values.ContainsKey(key) ? (values[key] as bool? ?? defaultValue) : defaultValue;
            }
            catch { return defaultValue; }
        }

        private static void SetBoolSetting(string key, bool value)
        {
            try { ApplicationData.Current.LocalSettings.Values[key] = value; } catch { }
        }

        // ===== 已通知 MessageId 去重（按账号存 LocalSettings） =====

        private const string NotifiedPrefix = "messageToastNotified_";
        private const int MaxNotifiedCount = 300;
        private const int MaxToastsPerRound = 5;
        private static readonly SemaphoreSlim _notifiedLock = new SemaphoreSlim(1, 1);

        // ===== Toast 生命周期：按 MessageId 打 Tag，页面内已读后从通知中心移除 =====
        private const string ToastGroup = "YunhaiMessageToast";
        private const int MaxReadMessageIds = 1000;
        private static readonly object _readLock = new object();
        private static readonly HashSet<string> _readMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string NotifiedKey(string userId) => NotifiedPrefix + userId;

        private static string BuildToastTag(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return string.Empty;
            // UWP ToastNotification.Tag 最长 64 字符
            if (messageId.Length <= 64) return messageId;
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(messageId)));
        }

        private static HashSet<string> LoadNotified(string userId)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                if (!values.ContainsKey(NotifiedKey(userId))) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var raw = values[NotifiedKey(userId)] as string;
                if (string.IsNullOrEmpty(raw)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ids = System.Text.Json.JsonSerializer.Deserialize<List<string>>(raw);
                return new HashSet<string>(ids ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            }
            catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        }

        private static async Task SaveNotifiedAsync(string userId, HashSet<string> ids)
        {
            try
            {
                var trimmed = ids.Take(MaxNotifiedCount).ToList();
                ApplicationData.Current.LocalSettings.Values[NotifiedKey(userId)] =
                    System.Text.Json.JsonSerializer.Serialize(trimmed);
            }
            catch (Exception ex) { Debug.WriteLine("SaveNotifiedAsync error: " + ex); }
        }

        /// <summary>清理某账号的通知去重记录（登出/切换账号时调用）。</summary>
        public static void ClearNotified(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return;
            try { ApplicationData.Current.LocalSettings.Values.Remove(NotifiedKey(userId)); } catch { }
        }

        // ===== 弹通知 =====

        public static async Task ShowForMessagesAsync(string userId, IEnumerable<MessageToastItem> messages, MessageToastContext context)
        {
            if (!ForegroundBackgroundMessageNotificationEnabled) return;
            if (string.IsNullOrEmpty(userId) || messages == null || context == null) return;

            await _notifiedLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var notified = LoadNotified(userId);
                var candidates = new List<(string Title, string Content, string Launch, string MessageId)>();

                foreach (var m in messages.OrderBy(m => m.MessageSentUtc))
                {
                    if (m == null || string.IsNullOrEmpty(m.MessageId)) continue;
                    if (string.Equals(m.MessageStatus, "recalled", StringComparison.OrdinalIgnoreCase)) continue;
                    // 自己发送的消息不弹通知
                    if (!string.IsNullOrEmpty(context.CurrentUserId) &&
                        string.Equals(m.FromUserId, context.CurrentUserId, StringComparison.OrdinalIgnoreCase)) continue;
                    // 已读消息不再弹（含服务端 ReadMembers 与页面内已读记录，防止已读先于弹窗完成时补弹）
                    if (!string.IsNullOrEmpty(context.CurrentUserId) &&
                        !string.IsNullOrEmpty(m.ReadMembers) &&
                        m.ReadMembers.Contains(context.CurrentUserId)) continue;
                    lock (_readLock)
                        if (_readMessageIds.Contains(m.MessageId)) continue;
                    if (notified.Contains(m.MessageId)) continue;

                    var gid = m.ToChatGroupId ?? string.Empty;
                    if (context.DoNotDisturb != null &&
                        context.DoNotDisturb.TryGetValue(gid, out var dnd) && dnd >= 1) continue;

                    var content = MessageTextFormatter.FormatRecentMsg(
                        m.MessageType, m.MessageContent, m.FromUserId, m.ToChatGroupType,
                        m.ToChatGroupMembers, context.CurrentUserId, context.Contacts,
                        context.CurrentUserName, context.MyNickNames, gid, m.FromUserNickName,
                        uid => context.CachedUserNames != null && context.CachedUserNames.TryGetValue(uid, out var name) ? name : null);

                    if (string.IsNullOrWhiteSpace(content) || content == "[消息已撤回]") continue;

                    // Title 与 ChatList.ChatName 一致；未命中时回退服务端群名 / groupId
                    var title = (context.ChatNames != null && context.ChatNames.TryGetValue(gid, out var chatName) && !string.IsNullOrEmpty(chatName))
                        ? chatName
                        : (!string.IsNullOrEmpty(m.ToChatGroupName) ? m.ToChatGroupName : gid);

                    candidates.Add((title, content, BuildLaunch(gid, m.MessageId), m.MessageId));
                    if (candidates.Count >= MaxToastsPerRound) break;
                }

                if (candidates.Count == 0) return;

                foreach (var c in candidates)
                {
                    try
                    {
                        var xml = "<toast launch=\"" + EscapeXml(c.Launch) + "\" duration=\"short\">" +
                                  "<visual><binding template=\"ToastGeneric\">" +
                                  "<text>" + EscapeXml(c.Title) + "</text>" +
                                  "<text>" + EscapeXml(c.Content) + "</text>" +
                                  "</binding></visual></toast>";
                        var doc = new XmlDocument();
                        doc.LoadXml(xml);
                        var notification = new ToastNotification(doc)
                        {
                            Tag = BuildToastTag(c.MessageId),
                            Group = ToastGroup
                        };
                        // 应用进程存活时点击本地 Toast 的进程内快速通道；进程终止后由 App.OnActivated 接管
                        notification.Activated += (_, _) => YunhaiUWP.App.RaiseToastLaunchRequested(c.Launch);
                        ToastNotificationManager.CreateToastNotifier().Show(notification);
                        notified.Add(c.MessageId);
                    }
                    catch (Exception ex) { Debug.WriteLine("ShowMessageToast error: " + ex); }
                }

                await SaveNotifiedAsync(userId, notified).ConfigureAwait(false);
            }
            finally { _notifiedLock.Release(); }
        }

        /// <summary>页面内已读后清除对应 Toast，并记录已读 MessageId 防止竞态补弹。</summary>
        public static void RemoveToastsForMessages(IEnumerable<string> messageIds)
        {
            if (messageIds == null) return;
            var ids = messageIds.Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count == 0) return;

            lock (_readLock)
            {
                foreach (var id in ids)
                {
                    _readMessageIds.Add(id);
                    try { ToastNotificationManager.History.Remove(BuildToastTag(id), ToastGroup); }
                    catch (Exception ex) { Debug.WriteLine("RemoveMessageToast error: " + ex); }
                }
                if (_readMessageIds.Count > MaxReadMessageIds)
                {
                    int toRemove = _readMessageIds.Count - MaxReadMessageIds;
                    foreach (var old in _readMessageIds.Take(toRemove).ToList())
                        _readMessageIds.Remove(old);
                }
            }
        }

        private static string BuildLaunch(string chatGroupId, string messageId)
        {
            return "chatId=" + Uri.EscapeDataString(chatGroupId ?? string.Empty) +
                   "&msgId=" + Uri.EscapeDataString(messageId ?? string.Empty);
        }

        public static void ParseLaunchArguments(string args, out string chatGroupId, out string messageId)
        {
            chatGroupId = null;
            messageId = null;
            if (string.IsNullOrEmpty(args)) return;
            foreach (var part in args.Split('&'))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var key = part.Substring(0, eq);
                var val = Uri.UnescapeDataString(part.Substring(eq + 1));
                if (string.Equals(key, "chatId", StringComparison.OrdinalIgnoreCase)) chatGroupId = val;
                else if (string.Equals(key, "msgId", StringComparison.OrdinalIgnoreCase)) messageId = val;
            }
        }

        private static string EscapeXml(string text)
        {
            return (text ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&apos;");
        }
    }
}
