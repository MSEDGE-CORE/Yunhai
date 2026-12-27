#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// 会话列表预览文本格式化：前台 ChatList 与前后台 Toast 共用，保证显示文本完全一致。
    /// 逻辑从 NavPage.FormatRecentMsg 原样迁移，仅把非好友用户名缓存改为可注入的 resolver。
    /// </summary>
    internal static class MessageTextFormatter
    {
        public static string FormatRecentMsg(
            string messageType,
            string messageContent,
            string fromUserId,
            string toChatGroupType,
            List<string> toChatGroupMembers,
            string currentUserId,
            IEnumerable<Class_ContactInfo> contactList,
            string currentUserName,
            IReadOnlyDictionary<string, string> cachedMyNickName,
            string toChatGroupId,
            string fromUserNickName,
            Func<string, string> cachedUserNameResolver = null)
        {
            return TruncateRecentMsgAtNewline(FormatRecentMsgCore(
                messageType, messageContent, fromUserId, toChatGroupType, toChatGroupMembers,
                currentUserId, contactList, currentUserName, cachedMyNickName,
                toChatGroupId, fromUserNickName, cachedUserNameResolver));
        }

        // 会话列表预览只展示第一行：裁掉第一个换行（含 \r \n \r\n）及其后全部内容。
        public static string TruncateRecentMsgAtNewline(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text.Substring(0, idx) : text;
        }

        private static string FormatRecentMsgCore(
            string messageType,
            string messageContent,
            string fromUserId,
            string toChatGroupType,
            List<string> toChatGroupMembers,
            string currentUserId,
            IEnumerable<Class_ContactInfo> contactList,
            string currentUserName,
            IReadOnlyDictionary<string, string> cachedMyNickName,
            string toChatGroupId,
            string fromUserNickName,
            Func<string, string> cachedUserNameResolver)
        {
            if (string.IsNullOrEmpty(messageContent) && messageType != "Tickle") return "[消息已撤回]";
            string senderName = null;
            if (toChatGroupType == "Group" && !string.IsNullOrEmpty(fromUserId))
            {
                if (string.Equals(fromUserId, currentUserId, StringComparison.OrdinalIgnoreCase))
                {
                    if (toChatGroupId != null && cachedMyNickName != null && cachedMyNickName.TryGetValue(toChatGroupId, out var nick) && !string.IsNullOrEmpty(nick))
                        senderName = nick;
                    else
                        senderName = currentUserName ?? fromUserId;
                }
                else
                {
                    var contact = contactList?.FirstOrDefault(c => c.ContactId == fromUserId);
                    if (contact != null)
                        senderName = !string.IsNullOrEmpty(contact.RemarkForContact) ? contact.RemarkForContact : (!string.IsNullOrEmpty(fromUserNickName) ? fromUserNickName : (contact.ContactName ?? fromUserId));
                    else if (!string.IsNullOrEmpty(fromUserNickName))
                        senderName = fromUserNickName;
                    else
                    {
                        var cached = cachedUserNameResolver?.Invoke(fromUserId);
                        senderName = !string.IsNullOrEmpty(cached) ? cached : fromUserId;
                    }
                }
            }
            switch (messageType)
            {
                case "system": return $"[{messageContent}]";
                case "Photo": var photoText = "[图片]"; return senderName != null ? $"{senderName}: {photoText}" : photoText;
                case "File":
                    string fileEntryName = LocalChatSearchEngine.TryExtractFileNames("File", messageContent)?.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(fileEntryName))
                        fileEntryName = fileEntryName.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    var fileText = string.IsNullOrEmpty(fileEntryName) ? "[文件]" : $"[文件] {fileEntryName}";
                    return senderName != null ? $"{senderName}: {fileText}" : fileText;
                case "Voice": var voiceText = "[语音]"; return senderName != null ? $"{senderName}: {voiceText}" : voiceText;
                case "VideoCall": var vcText = "[视频通话]"; return senderName != null ? $"{senderName}: {vcText}" : vcText;
                case "VoiceCall": var acText = "[语音通话]"; return senderName != null ? $"{senderName}: {acText}" : acText;
                case "MultiFiles": var mfText = "[多文件]"; return senderName != null ? $"{senderName}: {mfText}" : mfText;
                case "MultiPhotos": var mpText = "[多图片]"; return senderName != null ? $"{senderName}: {mpText}" : mpText;
                case "LinkCard": var lcText = "[链接卡片]"; return senderName != null ? $"{senderName}: {lcText}" : lcText;
                case "Group": var grpText = "[群组消息]"; return senderName != null ? $"{senderName}: {grpText}" : grpText;
                case "ChatHistory": var histText = ChatHistoryHelper.DisplayPlaceholder; return senderName != null ? $"{senderName}: {histText}" : histText;
                case "GroupNotice": var noticeText = "[群公告]"; return senderName != null ? $"{senderName}: {noticeText}" : noticeText;
                case "Tickle":
                    var tickledName = GetDisplayName(messageContent, contactList);
                    var isTickleSelf = string.Equals(messageContent, currentUserId, StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(fromUserId, currentUserId, StringComparison.OrdinalIgnoreCase))
                    {
                        return isTickleSelf ? "你拍了拍自己" : $"你拍了拍{tickledName ?? messageContent}";
                    }
                    if (isTickleSelf)
                    {
                        return $"{senderName ?? GetDisplayName(fromUserId, contactList)}拍了拍你";
                    }
                    return $"{senderName ?? GetDisplayName(fromUserId, contactList)}拍了拍{tickledName ?? messageContent}";
                case "DynamicFontSizeText":
                    string dynText;
                    try
                    {
                        var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(messageContent ?? "[]");
                        dynText = parts != null ? string.Join("", parts.Select(p => p.Text)) : "[动态字号文本]";
                    }
                    catch { dynText = "[动态字号文本]"; }
                    return senderName != null ? $"{senderName}: {dynText}" : dynText;
                default:
                    var text = messageContent ?? "";
                    return senderName != null ? $"{senderName}: {text}" : text;
            }
        }

        private static string GetDisplayName(string userId, IEnumerable<Class_ContactInfo> contactList)
        {
            if (string.IsNullOrEmpty(userId)) return userId;
            var contact = contactList?.FirstOrDefault(c => c.ContactId == userId);
            if (contact != null)
                return !string.IsNullOrEmpty(contact.RemarkForContact) ? contact.RemarkForContact : (contact.ContactName ?? userId);
            return userId;
        }
    }
}
