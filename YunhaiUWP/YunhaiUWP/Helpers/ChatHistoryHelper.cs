using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Windows.UI.Xaml;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// ChatHistory（合并转发「聊天内容」）共享解析/序列化/摘要/搜索辅助。
    /// MessageContent 为 JsonList：{[Class_ChatMessage]}，支持多层嵌套。
    /// </summary>
    public static class ChatHistoryHelper
    {
        public const string DisplayPlaceholder = "[聊天内容]";
        public const int MaxDepth = 8;
        public const int MaxItemsPerLevel = 200;

        /// <summary>序列化为聊天内容格式：[{ MessageId, MessageSentUtc, ..., MessageContent, ... }]。</summary>
        public static string Serialize(IEnumerable<Class_ChatMessage> items)
        {
            if (items == null) return "[]";
            var list = items.Take(MaxItemsPerLevel).Select(ToEntry).ToList();
            return JsonSerializer.Serialize(list);
        }

        private static ChatHistoryEntry ToEntry(Class_ChatMessage m)
        {
            return new ChatHistoryEntry
            {
                MessageId = m.MessageId,
                MessageSentUtc = m.MessageSentUtc,
                FromUserId = m.FromUserId,
                ToChatGroupId = m.ToChatGroupId,
                MessageType = m.MessageType,
                MessageContent = m.MessageContentJson,
                MessageQuoteMessageId = m.MessageQuoteMessageId,
                MessageStatus = m.MessageStatus,
                ReadMembers = m.ReadMembers,
                ToGroupThreadId = m.ToGroupThreadId,
                FromUserNickName = m.FromUserNickName
            };
        }

        /// <summary>解析聊天内容 JSON；兼容 MessageContent 与 MessageContentJson 两种字段命名。</summary>
        public static List<Class_ChatMessage> Parse(string json)
        {
            var result = new List<Class_ChatMessage>();
            if (string.IsNullOrWhiteSpace(json)) return result;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
                int count = 0;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (++count > MaxItemsPerLevel) break;
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var m = new Class_ChatMessage
                    {
                        MessageId = GetString(el, "MessageId", "messageId"),
                        MessageSentUtc = GetLong(el, "MessageSentUtc", "messageSentUtc"),
                        FromUserId = GetString(el, "FromUserId", "fromUserId"),
                        ToChatGroupId = GetString(el, "ToChatGroupId", "toChatGroupId"),
                        MessageType = GetString(el, "MessageType", "messageType"),
                        MessageContentJson = GetString(el, "MessageContent", "messageContent", "MessageContentJson", "messageContentJson"),
                        MessageQuoteMessageId = GetString(el, "MessageQuoteMessageId", "messageQuoteMessageId"),
                        MessageStatus = GetString(el, "MessageStatus", "messageStatus"),
                        ReadMembers = GetString(el, "ReadMembers", "readMembers"),
                        ToGroupThreadId = GetString(el, "ToGroupThreadId", "toGroupThreadId"),
                        FromUserNickName = GetString(el, "FromUserNickName", "fromUserNickName")
                    };
                    result.Add(m);
                }
            }
            catch { }
            return result;
        }

        private static string GetString(JsonElement el, params string[] names)
        {
            foreach (var n in names)
                if (el.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String)
                    return p.GetString();
            return null;
        }

        private static long GetLong(JsonElement el, params string[] names)
        {
            foreach (var n in names)
                if (el.TryGetProperty(n, out var p))
                {
                    if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var v)) return v;
                    if (p.ValueKind == JsonValueKind.String && long.TryParse(p.GetString(), out var s)) return s;
                }
            return 0;
        }

        /// <summary>
        /// 气泡/内容窗标题：按来源会话生成 —— Group：「GroupName 的聊天内容」；Contact：「A 和 B 的聊天内容」。
        /// sourceChatId 为空时从消息列表的 ToChatGroupId 推断；仍无法确定时回退为参与者显示名。
        /// </summary>
        public static string BuildTitle(List<Class_ChatMessage> items, Func<string, string> resolveName, string sourceChatId = null)
        {
            var app = Application.Current as App;
            // 优先取内部消息自带的 ToChatGroupId（转发到别的会话后仍指向原始来源会话），
            // 其次用外层传入的 sourceChatId 兜底。
            var chatId = items?.FirstOrDefault(m => m != null && !string.IsNullOrEmpty(m.ToChatGroupId))?.ToChatGroupId;
            if (string.IsNullOrEmpty(chatId)) chatId = sourceChatId;
            var groupInfo = !string.IsNullOrEmpty(chatId)
                ? app?.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == chatId) : null;
            var chatItem = !string.IsNullOrEmpty(chatId)
                ? app?.ChatList?.FirstOrDefault(c => c.ChatId == chatId) : null;
            var isContact = string.Equals(groupInfo?.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase);

            if (groupInfo != null && !isContact)
            {
                // Group / Personal：GroupName 的聊天内容（ChatList.ChatName 已含群备注）
                var groupName = !string.IsNullOrWhiteSpace(chatItem?.ChatName) ? chatItem.ChatName
                    : !string.IsNullOrWhiteSpace(groupInfo.ChatName) ? groupInfo.ChatName : null;
                if (!string.IsNullOrWhiteSpace(groupName))
                    return groupName + " 的聊天内容";
            }

            if (isContact || (!string.IsNullOrEmpty(chatItem?.ContactId) && groupInfo == null))
            {
                // Contact：A 和 B 的聊天内容（成员顺序取会话 GroupMembers）
                var memberIds = (groupInfo?.GroupMembers ?? "")
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                if (memberIds.Count < 2 && !string.IsNullOrEmpty(chatItem?.ContactId) && !string.IsNullOrEmpty(app?.CurrentUserInfo?.UserId))
                    memberIds = new List<string> { app.CurrentUserInfo.UserId, chatItem.ContactId };
                if (memberIds.Count >= 2)
                {
                    var a = ResolveDisplayName(memberIds[0], resolveName, app);
                    var b = ResolveDisplayName(memberIds[1], resolveName, app);
                    return a + " 和 " + b + " 的聊天内容";
                }
            }

            if (items == null || items.Count == 0) return "聊天内容";
            var names = new List<string>();
            foreach (var m in items)
            {
                if (m == null || string.IsNullOrEmpty(m.FromUserId)) continue;
                var n = resolveName != null ? resolveName(m.FromUserId) : m.FromUserId;
                if (string.IsNullOrWhiteSpace(n)) n = m.FromUserId;
                if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
                if (names.Count >= 2) break;
            }
            if (names.Count == 0) return "聊天内容";
            return string.Join(" 和 ", names) + " 的聊天内容";
        }

        private static string ResolveDisplayName(string userId, Func<string, string> resolveName, App app)
        {
            var n = resolveName != null ? resolveName(userId) : null;
            if (string.IsNullOrWhiteSpace(n) || string.Equals(n, userId, StringComparison.Ordinal))
            {
                var contact = app?.ContactInfoList?.FirstOrDefault(c => c.ContactId == userId);
                n = !string.IsNullOrEmpty(contact?.RemarkForContact) ? contact.RemarkForContact
                    : (!string.IsNullOrEmpty(contact?.DisplayName) && !string.Equals(contact.DisplayName, userId, StringComparison.Ordinal)) ? contact.DisplayName
                    : !string.IsNullOrEmpty(contact?.ContactName) ? contact.ContactName
                    : (string.Equals(userId, app?.CurrentUserInfo?.UserId, StringComparison.OrdinalIgnoreCase) ? app.CurrentUserInfo.UserName : null);
            }
            return !string.IsNullOrWhiteSpace(n) ? n : userId;
        }

        /// <summary>气泡两行预览：最多取前几条可读文本/文件占位。</summary>
        public static string BuildPreview(List<Class_ChatMessage> items, Func<string, string> resolveName, int maxItems = 6)
        {
            if (items == null || items.Count == 0) return string.Empty;
            var lines = new List<string>();
            foreach (var m in items)
            {
                if (lines.Count >= maxItems) break;
                if (m == null || m.MessageStatus == "recalled" || m.MessageStatus == "deleted") continue;
                var name = !string.IsNullOrEmpty(m.FromUserId)
                    ? (resolveName != null ? resolveName(m.FromUserId) : m.FromUserId)
                    : null;
                string body = null;
                switch (m.MessageType)
                {
                    case "Text":
                        body = m.MessageContentJson;
                        break;
                    case "DynamicFontSizeText":
                        try
                        {
                            var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(m.MessageContentJson ?? "[]");
                            body = parts != null ? string.Join("", parts.Select(p => p.Text)) : null;
                        }
                        catch { }
                        break;
                    case "Photo":
                    case "MultiPhotos":
                        body = "[图片]";
                        break;
                    case "File":
                    case "Voice":
                    case "MultiFiles":
                        var files = CloudFileService.ParseEntries(m.MessageContentJson);
                        var first = files?.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.FileName));
                        body = first == null ? "[文件]" : $"[文件] {first.FileName}";
                        break;
                    case "ChatHistory":
                        body = DisplayPlaceholder;
                        break;
                    default:
                        body = !string.IsNullOrEmpty(m.MessageContentJson) ? m.MessageContentJson : "[消息]";
                        break;
                }
                if (string.IsNullOrWhiteSpace(body)) continue;
                body = body.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
                lines.Add(string.IsNullOrEmpty(name) ? body : $"{name}: {body}");
            }
            return string.Join("\n", lines);
        }

        /// <summary>递归收集聊天内容中的文本与文件名，供全局/单群搜索共用。</summary>
        public static void CollectSearchableContent(
            string messageType, string contentJson,
            List<string> texts, List<string> fileNames,
            int depth = 0)
        {
            if (depth > MaxDepth || string.IsNullOrEmpty(contentJson)) return;
            switch (messageType)
            {
                case "Text":
                    texts?.Add(contentJson);
                    break;
                case "DynamicFontSizeText":
                    try
                    {
                        var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(contentJson);
                        if (parts != null)
                        {
                            var joined = string.Join(" ", parts.Where(p => p != null).Select(p => p.Text));
                            if (!string.IsNullOrEmpty(joined)) texts?.Add(joined);
                        }
                    }
                    catch { }
                    break;
                case "File":
                case "Voice":
                case "MultiFiles":
                    var entries = CloudFileService.ParseEntries(contentJson);
                    if (entries != null && fileNames != null)
                        foreach (var e in entries)
                            if (!string.IsNullOrWhiteSpace(e.FileName)) fileNames.Add(e.FileName);
                    break;
                case "Photo":
                case "MultiPhotos":
                    // 图片类型不参与搜索：文件名不作为可搜索内容（不匹配、也不计入搜索结果）
                    break;
                case "ChatHistory":
                    var nested = Parse(contentJson);
                    foreach (var n in nested)
                        CollectSearchableContent(n.MessageType, n.MessageContentJson, texts, fileNames, depth + 1);
                    break;
            }
        }

        private sealed class ChatHistoryEntry
        {
            public string MessageId { get; set; }
            public long MessageSentUtc { get; set; }
            public string FromUserId { get; set; }
            public string ToChatGroupId { get; set; }
            public string MessageType { get; set; }
            public string MessageContent { get; set; }
            public string MessageQuoteMessageId { get; set; }
            public string MessageStatus { get; set; }
            public string ReadMembers { get; set; }
            public string ToGroupThreadId { get; set; }
            public string FromUserNickName { get; set; }
        }
    }
}
