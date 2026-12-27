#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media.Imaging;

namespace YunhaiUWP.Helpers
{
    public abstract class SearchResultBase { }

    public class SearchContactResult : SearchResultBase
    {
        public string ContactId { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool ShowSubtitle { get; set; }
        public BitmapImage Image { get; set; }
        public string DisplayName => Title;
    }

    public class SearchGroupResult : SearchResultBase
    {
        public string GroupId { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool ShowSubtitle { get; set; }
        public BitmapImage Image { get; set; }
        public long RecentUtc { get; set; }
        public string DisplayName => Title;
    }

    public class SearchMessageGroupResult : SearchResultBase
    {
        public string GroupId { get; set; }
        public string Title { get; set; }
        public string Preview { get; set; }
        public string TimeText { get; set; }
        public string CountText { get; set; }
        public int Count { get; set; }
        public long LatestUtc { get; set; }
        public BitmapImage Image { get; set; }
        public string DisplayName => Title;
    }

    // 与 GroupInfoList 同样的分组结构：配合 CollectionViewSource(IsSourceGrouped=True) 使用
    public class SearchResultGroup : List<SearchResultBase>
    {
        public SearchResultGroup(IEnumerable<SearchResultBase> items) : base(items) { }
        public object Key { get; set; }
    }

    public class SearchResultTemplateSelector : DataTemplateSelector
    {
        public DataTemplate ContactTemplate { get; set; }
        public DataTemplate GroupTemplate { get; set; }
        public DataTemplate MessageTemplate { get; set; }

        protected override DataTemplate SelectTemplateCore(object item)
        {
            if (item is SearchContactResult) return ContactTemplate;
            if (item is SearchGroupResult) return GroupTemplate;
            if (item is SearchMessageGroupResult) return MessageTemplate;
            return ContactTemplate;
        }

        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
        {
            return SelectTemplateCore(item);
        }
    }

    // ---- 纯数据快照输入：避免后台线程直接读 UI 集合 / 页面可变模型 ----

    public class LocalContactSearchItem
    {
        public string ContactId;
        public string ContactName;
        public string ContactKeyName;
        public string Remark;
        public BitmapImage Image;
    }

    public class LocalGroupSearchItem
    {
        public string GroupId;
        public string GroupName;
        public string Remark;
        public long RecentUtc;
        public BitmapImage Image;
    }

    public class LocalGroupMetaItem
    {
        public string GroupId;
        public string Title;
        public BitmapImage Image;
    }

    public class LocalMessageSearchItem
    {
        public string GroupId;
        public string MessageId;
        public long Utc;
        public string MessageStatus;
        public string MessageType;
        public string ContentJson;
        public string FromUserId;
        public string FromUserNickName;
    }

    public class LocalChatSearchResult
    {
        public List<SearchContactResult> Contacts = new List<SearchContactResult>();
        public List<SearchGroupResult> Groups = new List<SearchGroupResult>();
        public List<SearchMessageGroupResult> Messages = new List<SearchMessageGroupResult>();
    }

    /// <summary>
    /// 本地搜索核心（无 UI 依赖，可在 Task.Run 后台线程运行）。
    /// 目前供 NavPage 全局搜索使用；后续 SearchChatHistoryView 的「搜文本&amp;文件 / 所有图片 / 所有文件」
    /// 直接复用 TryExtractTextBody / TryExtractFileNames 和 IsMessageVisible 同一套规则。
    /// </summary>
    public static class LocalChatSearchEngine
    {
        private static readonly StringComparer ZhComparer =
            StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), false);

        public static bool IsMessageVisible(string status, string messageId, string groupId, HashSet<string> locallyDeletedIds)
        {
            if (status == "recalled" || status == "deleted") return false;
            if (!string.IsNullOrEmpty(messageId) && locallyDeletedIds != null && locallyDeletedIds.Contains(messageId)) return false;
            return true;
        }

        /// <summary>
        /// 收集会话里的单张图片消息（口径同聊天页 IsPhotoType：Photo 且未撤回/未删除），
        /// 保持传入顺序。供「所有图片」列表与聊天页图片预览共用。
        /// </summary>
        public static List<Class_ChatMessage> CollectPhotoMessages(
            IEnumerable<Class_ChatMessage> messages,
            string groupId,
            HashSet<string> locallyDeletedIds)
        {
            var result = new List<Class_ChatMessage>();
            if (messages == null) return result;
            foreach (var m in messages)
            {
                if (m == null || m.IsSpacer || m.IsFailedHint) continue;
                if (m.MessageType != "Photo") continue;
                if (!IsMessageVisible(m.MessageStatus, m.MessageId, groupId, locallyDeletedIds)) continue;
                result.Add(m);
            }
            return result;
        }

        /// <summary>递归收集正文文本与文件名（含嵌套 ChatHistory），全局/单群搜索共用同一规则。</summary>
        private static void CollectSearchParts(string messageType, string contentJson, out string textBody, out List<string> fileNames)
        {
            var texts = new List<string>();
            var files = new List<string>();
            ChatHistoryHelper.CollectSearchableContent(messageType, contentJson, texts, files);
            textBody = texts.Count > 0 ? string.Join(" ", texts) : null;
            fileNames = files.Count > 0 ? files : null;
        }

        public static string TryExtractTextBody(string messageType, string contentJson)
        {
            CollectSearchParts(messageType, contentJson, out var textBody, out _);
            return textBody;
        }

        public static List<string> TryExtractFileNames(string messageType, string contentJson)
        {
            CollectSearchParts(messageType, contentJson, out _, out var fileNames);
            return fileNames;
        }

        private static string NormalizeSingleLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static bool ContainsKeyword(string text, string keyword)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static LocalChatSearchResult Search(
            string keyword,
            List<LocalContactSearchItem> contacts,
            List<LocalGroupSearchItem> groups,
            List<LocalMessageSearchItem> messages,
            Dictionary<string, LocalGroupMetaItem> groupMetas,
            string currentUserId,
            string currentUserName,
            HashSet<string> locallyDeletedIds,
            Func<string, string> getCachedUserName,
            CancellationToken ct)
        {
            var result = new LocalChatSearchResult();
            keyword = keyword?.Trim() ?? string.Empty;
            if (keyword.Length == 0) return result;

            // 1) 联系人：搜索字段 Remark / ContactName(UserName) / ContactKeyName(UserKeyName)
            if (contacts != null)
            {
                foreach (var c in contacts)
                {
                    ct.ThrowIfCancellationRequested();
                    if (c == null || string.IsNullOrEmpty(c.ContactId)) continue;
                    bool matchRemark = ContainsKeyword(c.Remark, keyword);
                    bool matchName = ContainsKeyword(c.ContactName, keyword);
                    bool matchKey = ContainsKeyword(c.ContactKeyName, keyword);
                    if (!matchRemark && !matchName && !matchKey) continue;

                    string title = !string.IsNullOrEmpty(c.Remark) ? c.Remark
                        : (!string.IsNullOrEmpty(c.ContactName) ? c.ContactName : c.ContactId);

                    // 显示格式：主标题 Remark（无 Remark 时为 UserName）；副标题只显示命中的项（UserName / 标识名: UserKeyName）
                    var subParts = new List<string>();
                    if (matchName && !string.IsNullOrEmpty(c.ContactName) && c.ContactName != title)
                        subParts.Add(c.ContactName);
                    if (matchKey && !string.IsNullOrEmpty(c.ContactKeyName))
                        subParts.Add($"标识名: {c.ContactKeyName}");
                    string subtitle = subParts.Count > 0 ? string.Join("  ", subParts) : null;

                    result.Contacts.Add(new SearchContactResult
                    {
                        ContactId = c.ContactId,
                        Title = title,
                        Subtitle = subtitle,
                        ShowSubtitle = !string.IsNullOrEmpty(subtitle) && subtitle != title,
                        Image = c.Image
                    });
                }
            }

            // 2) 群组：搜索字段 群备注 / GroupName（不含 ChatGroupKeyName）
            if (groups != null)
            {
                foreach (var g in groups)
                {
                    ct.ThrowIfCancellationRequested();
                    if (g == null || string.IsNullOrEmpty(g.GroupId)) continue;
                    bool matchRemark = ContainsKeyword(g.Remark, keyword);
                    bool matchName = ContainsKeyword(g.GroupName, keyword);
                    if (!matchRemark && !matchName) continue;

                    string title = !string.IsNullOrEmpty(g.Remark) ? g.Remark
                        : (!string.IsNullOrEmpty(g.GroupName) ? g.GroupName : g.GroupId);

                    // 副标题 GroupName 在关键词命中 GroupName 且与主标题不同时显示
                    string subtitle = (matchName && !string.IsNullOrEmpty(g.GroupName) && g.GroupName != title)
                        ? g.GroupName : null;

                    result.Groups.Add(new SearchGroupResult
                    {
                        GroupId = g.GroupId,
                        Title = title,
                        Subtitle = subtitle,
                        ShowSubtitle = !string.IsNullOrEmpty(subtitle),
                        Image = g.Image,
                        RecentUtc = g.RecentUtc
                    });
                }
            }

            // 3) 聊天内容：只按正文 Text 或文件名 FileName 匹配（不含发送者名字），预览仍显示 "DisplayName: ..."，按会话聚合
            // 发送者 DisplayName 懒加载缓存：备注 > 群昵称 > 好友名 > 缓存用户名 > UserId
            var senderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var contactById = new Dictionary<string, LocalContactSearchItem>(StringComparer.OrdinalIgnoreCase);
            if (contacts != null)
                foreach (var c in contacts)
                    if (c != null && !string.IsNullOrEmpty(c.ContactId) && !contactById.ContainsKey(c.ContactId))
                        contactById[c.ContactId] = c;

            string ResolveSenderName(string fromUserId, string fromUserNickName)
            {
                if (string.IsNullOrEmpty(fromUserId)) return string.Empty;
                bool cached = senderNames.TryGetValue(fromUserId, out var cachedName);
                bool hasNick = !string.IsNullOrEmpty(fromUserNickName);
                // 同一个人不同群/不同消息可能带不同群昵称；无群昵称时优先用已缓存的公共名
                if (cached && !hasNick && !cachedName.Equals(fromUserId, StringComparison.OrdinalIgnoreCase))
                    return cachedName;

                string name;
                if (string.Equals(fromUserId, currentUserId, StringComparison.OrdinalIgnoreCase))
                    name = !string.IsNullOrEmpty(currentUserName) ? currentUserName : fromUserId;
                else if (contactById.TryGetValue(fromUserId, out var contact) && !string.IsNullOrEmpty(contact.Remark))
                    name = contact.Remark;
                else if (hasNick)
                    name = fromUserNickName;
                else if (contactById.TryGetValue(fromUserId, out var contact2) && !string.IsNullOrEmpty(contact2.ContactName))
                    name = contact2.ContactName;
                else
                {
                    string sharedName = null;
                    try { sharedName = getCachedUserName?.Invoke(fromUserId); } catch { }
                    name = !string.IsNullOrEmpty(sharedName) ? sharedName : fromUserId;
                }
                senderNames[fromUserId] = name;
                return name;
            }

            var agg = new Dictionary<string, SearchMessageGroupResult>(StringComparer.OrdinalIgnoreCase);
            if (messages != null)
            {
                int processed = 0;
                foreach (var m in messages)
                {
                    if ((++processed & 511) == 0) ct.ThrowIfCancellationRequested();
                    if (m == null || string.IsNullOrEmpty(m.GroupId)) continue;
                    if (!IsMessageVisible(m.MessageStatus, m.MessageId, m.GroupId, locallyDeletedIds)) continue;

                    CollectSearchParts(m.MessageType, m.ContentJson, out var textBody, out var fileNames);
                    string normalizedText = string.IsNullOrEmpty(textBody) ? null : NormalizeSingleLine(textBody);
                    string joinedNames = fileNames != null && fileNames.Count > 0
                        ? NormalizeSingleLine(string.Join(" ", fileNames)) : null;

                    string matchTarget;
                    string previewBody;
                    if (normalizedText != null && normalizedText.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matchTarget = normalizedText;
                        previewBody = normalizedText;
                    }
                    else if (joinedNames != null && joinedNames.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matchTarget = joinedNames;
                        previewBody = $"[文件]{joinedNames}";
                    }
                    else continue;

                    if (!agg.TryGetValue(m.GroupId, out var item))
                    {
                        string groupTitle = m.GroupId;
                        BitmapImage image = null;
                        if (groupMetas != null && groupMetas.TryGetValue(m.GroupId, out var meta) && meta != null)
                        {
                            if (!string.IsNullOrEmpty(meta.Title)) groupTitle = meta.Title;
                            image = meta.Image;
                        }
                        item = new SearchMessageGroupResult
                        {
                            GroupId = m.GroupId,
                            Title = groupTitle,
                            Image = image,
                            Count = 0,
                            LatestUtc = long.MinValue
                        };
                        agg[m.GroupId] = item;
                    }

                    item.Count++;
                    if (m.Utc >= item.LatestUtc)
                    {
                        item.LatestUtc = m.Utc;
                        string sender = ResolveSenderName(m.FromUserId, m.FromUserNickName);
                        item.Preview = $"{sender}: {previewBody}";
                    }
                }
            }

            foreach (var kv in agg)
            {
                kv.Value.TimeText = Pages.NavPage.FormatChatTime(kv.Value.LatestUtc);
                kv.Value.CountText = $"{kv.Value.Count} 条";
            }

            // 排序：组内先 DisplayName（拼音）；聊天内容按最近命中时间倒序、同时间按 DisplayName
            result.Contacts = result.Contacts.OrderBy(x => x.Title ?? string.Empty, ZhComparer).ToList();
            result.Groups = result.Groups
                .OrderByDescending(x => x.RecentUtc)
                .ThenBy(x => x.Title ?? string.Empty, ZhComparer)
                .ToList();
            result.Messages = agg.Values
                .OrderByDescending(x => x.LatestUtc)
                .ThenBy(x => x.Title ?? string.Empty, ZhComparer)
                .ToList();

            return result;
        }

        /// <summary>
        /// 与全局搜索“聊天内容”完全一致的单条匹配规则：只匹配正文文本或文件名本身（不含发送者名字和 [文件] 前缀）。
        /// keyword 为空时视为命中（用于调用方已判空的分支），previewBody 形如 Text 或 [文件]FileName。
        /// </summary>
        public static bool TryMatchTextOrFile(
            string messageType, string contentJson, string keyword,
            out string normalizedTextBody, out string previewBody)
        {
            normalizedTextBody = null;
            previewBody = null;

            CollectSearchParts(messageType, contentJson, out var textBody, out var fileNames);
            string normalizedText = string.IsNullOrEmpty(textBody) ? null : NormalizeSingleLine(textBody);
            string joinedNames = fileNames != null && fileNames.Count > 0
                ? NormalizeSingleLine(string.Join(" ", fileNames)) : null;

            string kw = keyword?.Trim() ?? string.Empty;
            if (normalizedText != null && (kw.Length == 0 || normalizedText.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                normalizedTextBody = normalizedText;
                previewBody = normalizedText;
                return true;
            }
            if (joinedNames != null && (kw.Length == 0 || joinedNames.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                normalizedTextBody = joinedNames;
                previewBody = $"[文件]{joinedNames}";
                return true;
            }
            return false;
        }

        /// <summary>
        /// 构造与全局搜索一致的 DisplayName 解析器：自己(用户名) → 联系人备注 → 群昵称 → 好友名 → 共享缓存用户名 → UserId。
        /// 返回委托内部用字典做缓存，可在后台线程使用。
        /// </summary>
        public static Func<string, string, string> CreateSenderNameResolver(
            string currentUserId, string currentUserName,
            List<LocalContactSearchItem> contacts,
            Func<string, string> getCachedUserName)
        {
            var senderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var contactById = new Dictionary<string, LocalContactSearchItem>(StringComparer.OrdinalIgnoreCase);
            if (contacts != null)
                foreach (var c in contacts)
                    if (c != null && !string.IsNullOrEmpty(c.ContactId) && !contactById.ContainsKey(c.ContactId))
                        contactById[c.ContactId] = c;

            return (fromUserId, fromUserNickName) =>
            {
                if (string.IsNullOrEmpty(fromUserId)) return string.Empty;
                bool cached = senderNames.TryGetValue(fromUserId, out var cachedName);
                bool hasNick = !string.IsNullOrEmpty(fromUserNickName);
                if (cached && !hasNick && !cachedName.Equals(fromUserId, StringComparison.OrdinalIgnoreCase))
                    return cachedName;

                string name;
                if (string.Equals(fromUserId, currentUserId, StringComparison.OrdinalIgnoreCase))
                    name = !string.IsNullOrEmpty(currentUserName) ? currentUserName : fromUserId;
                else if (contactById.TryGetValue(fromUserId, out var contact) && !string.IsNullOrEmpty(contact.Remark))
                    name = contact.Remark;
                else if (hasNick)
                    name = fromUserNickName;
                else if (contactById.TryGetValue(fromUserId, out var contact2) && !string.IsNullOrEmpty(contact2.ContactName))
                    name = contact2.ContactName;
                else
                {
                    string sharedName = null;
                    try { sharedName = getCachedUserName?.Invoke(fromUserId); } catch { }
                    name = !string.IsNullOrEmpty(sharedName) ? sharedName : fromUserId;
                }
                senderNames[fromUserId] = name;
                return name;
            };
        }
    }
}
