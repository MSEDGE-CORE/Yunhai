 using CommunityToolkit.WinUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;
using YunhaiUWP.Pages.SharePages;

namespace YunhaiUWP.Pages
{
    public sealed partial class ChatContentView : Page
    {
        public string thisChatId = "";
        public Class_ChatGroupInfo thisChatInfo;
        private ObservableCollection<Class_ChatMessage> _messages = new ObservableCollection<Class_ChatMessage>();
        private string _currentUserId;
        private Dictionary<string, string> _userNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BitmapImage> _userImageCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _readMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _locallyDeletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _isContactType;
        private bool _isActive;
        private Class_ChatMessage _spacerItem;
        private bool _isNearBottom = true;
        private List<Class_ChatMessage> _stagedItems = new List<Class_ChatMessage>();
        private string _quoteTargetMessageId;
        private bool _isSendingBatch;
        private static readonly HttpClientHandler _httpHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };

        // 「图片」选择框与「拖入文件」判定共用同一份扩展名，避免两处类型漂移。
        private static readonly string[] PhotoExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif" };

        /// <summary>按「图片」选择框的 FileTypeFilter 判定文件是否为图片。</summary>
        private static bool IsPhotoFile(StorageFile file)
        {
            if (file == null) return false;
            var ext = file.FileType;
            if (string.IsNullOrEmpty(ext)) ext = CloudFileService.GetExtension(file.Name, string.Empty);
            if (string.IsNullOrEmpty(ext)) return false;
            if (ext[0] != '.') ext = "." + ext;
            return PhotoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
        }
        // 刚上传过的文件 Base64 缓存在本地，避免乐观消息再回服务端下载一次
        // 图片预览改为直接读取本地文件流，不再缓存整图 Base64（避免大图常驻内存）

        public ChatContentView()
        {
            this.InitializeComponent();
            _spacerItem = new Class_ChatMessage { MessageId = "__spacer__", IsSpacer = true };
            _messages.Add(_spacerItem);
            ChatContent_ListView.ItemsSource = _messages;
            SideView.Attach(SideViewHost);
        }

        public void LoadChatContent(string id)
        {
            thisChatInfo = (Application.Current as App)?.ChatGroupInfo?.FirstOrDefault(x => x.ChatId == id);
            thisChatId = id;
            _currentUserId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? "";
            _isContactType = string.Equals(thisChatInfo?.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase);

            if (thisChatInfo != null)
                TitleText.Text = thisChatInfo.ChatName ?? id;
            else
                TitleText.Text = id;

            _stagedItems = GetStagedStore(thisChatId);
            foreach (var s in _stagedItems)
            {
                s.IsStaged = true;
                if (!_messages.Contains(s))
                    _messages.Insert(GetSpacerInsertIndex(), s);
            }

            BuildUserNameCache();
            BuildUserImageCache();
            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();
            UpdateBottomSpacer();
            // 预热本地文件索引（LocalFileIndex.json），加载列表时即可判断「已下载」状态
            _ = CloudFileService.EnsureIndexLoadedAsync();
            // 预热本群角色缓存（群主/管理员判断 contextmenu 是否显示他人消息撤回）
            _ = PreloadGroupRoleAsync();
        }

        private async Task PreloadGroupRoleAsync()
        {
            try
            {
                var nav = GetNavPage();
                if (nav != null && !string.IsNullOrEmpty(thisChatId))
                    await nav.GetMyRoleInGroupAsync(thisChatId);
            }
            catch { }
        }

        private List<Class_ChatMessage> GetStagedStore(string chatId)
        {
            var app = Application.Current as App;
            if (app == null) return _stagedItems ?? new List<Class_ChatMessage>();
            var key = (_currentUserId ?? "") + "|" + (chatId ?? "");
            if (!app.StagedMessagesByChat.TryGetValue(key, out var list) || list == null)
            {
                list = new List<Class_ChatMessage>();
                app.StagedMessagesByChat[key] = list;
            }
            return list;
        }

        /// <summary>正式消息的插入位置：始终位于所有暂存项与 spacer 之前。</summary>
        private int GetNormalInsertIndex()
        {
            for (int i = 0; i < _messages.Count; i++)
            {
                if (_messages[i].IsStaged || ReferenceEquals(_messages[i], _spacerItem))
                    return i;
            }
            return _messages.Count;
        }

        /// <summary>仅对新 item 做插入定位：正式区 [0, GetNormalInsertIndex()) 内按 MessageSentUtc 稳定升序插入，已有项不动。</summary>
        private void InsertNormalMessageSorted(Class_ChatMessage msg)
        {
            if (msg == null) return;
            int end = GetNormalInsertIndex();
            int insertIdx = end;
            for (int i = 0; i < end; i++)
            {
                var cur = _messages[i];
                if (cur == null || cur.IsSpacer) continue;
                // 严格大于：同秒消息排在已有同秒消息之后，保持到达先后稳定
                if (cur.MessageSentUtc > msg.MessageSentUtc)
                {
                    insertIdx = i;
                    break;
                }
            }
            _messages.Insert(insertIdx, msg);
        }

        private int GetSpacerInsertIndex()
        {
            int idx = _messages.IndexOf(_spacerItem);
            return idx >= 0 ? idx : _messages.Count;
        }

        public void RefreshChatContent()
        {
            BuildUserNameCache();
            BuildUserImageCache();
            foreach (var msg in _messages)
            {
                if (!msg.IsSpacer)
                    UpdateMessageDisplay(msg);
            }
            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();
        }

        /// <summary>
        /// 联系人头像/备注异步加载完成后刷新聊天页标题，补上 RefreshChatContent 不覆盖的 TitleText。
        /// </summary>
        public void RefreshHeader()
        {
            if (thisChatInfo != null)
                TitleText.Text = thisChatInfo.ChatName ?? thisChatId;
            else
                TitleText.Text = thisChatId;
        }

        public void OnNewMessagesReceived(List<Class_ChatMessage> newMsgs)
        {
            if (newMsgs == null || newMsgs.Count == 0) return;

            BuildUserNameCache();
            BuildUserImageCache();
            ApplyNickNamesFromMessages(newMsgs);

            // 先建一次索引，避免全量历史/大批消息逐条 FirstOrDefault 造成 O(N*M)
            var byId = new Dictionary<string, Class_ChatMessage>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in _messages)
            {
                if (m == null || m.IsStaged || m.IsSpacer || string.IsNullOrEmpty(m.MessageId)) continue;
                if (!byId.ContainsKey(m.MessageId)) byId[m.MessageId] = m;
            }

            foreach (var msg in newMsgs)
            {
                if (msg == null || msg.MessageStatus == "deleted") continue;
                if (_locallyDeletedIds.Contains(msg.MessageId ?? "")) continue;

                Class_ChatMessage existing = null;
                if (!string.IsNullOrEmpty(msg.MessageId))
                    byId.TryGetValue(msg.MessageId, out existing);
                else
                    existing = _messages.FirstOrDefault(m => ReferenceEquals(m, msg) || (!m.IsStaged && string.Equals(m.MessageId, msg.MessageId, StringComparison.OrdinalIgnoreCase)));

                if (existing != null && existing.MessageStatus == "deleted") continue;
                if (existing != null)
                {
                    // 已有项只原位更新状态与内容，不改 MessageSentUtc、不移动位置
                    existing.MessageStatus = msg.MessageStatus;
                    existing.ReadMembers = msg.ReadMembers;
                    existing.MessageContentJson = msg.MessageContentJson;
                    existing.MessageType = msg.MessageType;
                    existing.MessageQuoteMessageId = msg.MessageQuoteMessageId ?? existing.MessageQuoteMessageId;
                    existing.FromUserNickName = msg.FromUserNickName ?? existing.FromUserNickName;
                    UpdateMessageDisplay(existing);
                }
                else
                {
                    msg.IsFailedHint = false;
                    UpdateMessageDisplay(msg);
                    InsertNormalMessageSorted(msg);
                    if (!string.IsNullOrEmpty(msg.MessageId) && !byId.ContainsKey(msg.MessageId))
                        byId[msg.MessageId] = msg;
                }
            }

            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();
            RequestScrollToBottom(smooth: true);

            _ = MarkVisibleMessagesAsReadAsync();
        }

        public void LoadInitialMessages(List<Class_ChatMessage> msgs)
        {
            msgs = msgs ?? new List<Class_ChatMessage>();
            _stagedItems = GetStagedStore(thisChatId);
            // 防御性排序：缓存顺序取决于历次拉取，新成员一次拿到大量历史消息时可能乱序，
            // 这里统一按时间戳升序，保证气泡从旧到新排列。
            var ordered = msgs.OrderBy(m => m.MessageSentUtc).ToList();
            _isNearBottom = true;
            _messages.Clear();
            ApplyNickNamesFromMessages(ordered);
            foreach (var msg in ordered)
            {
                if (msg.IsStaged) continue; // 正式消息缓存不混放暂存项
                if (msg.MessageStatus == "deleted")
                {
                    // 本机删除过的消息：记入本实例过滤集合，防止接收循环把它重新推回来
                    if (!string.IsNullOrEmpty(msg.MessageId))
                        _locallyDeletedIds.Add(msg.MessageId);
                    continue;
                }
                if (_locallyDeletedIds.Contains(msg.MessageId ?? "")) continue;
                UpdateMessageDisplay(msg);
                _messages.Add(msg);
            }
            // 暂存区始终处于列表最新位置（正式消息之后、spacer 之前）
            foreach (var s in _stagedItems)
            {
                s.IsStaged = true;
                _messages.Add(s);
            }
            _messages.Add(_spacerItem);
            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();
            RequestScrollToBottom(smooth: false, force: true);

            _ = MarkVisibleMessagesAsReadAsync();
        }

        public int TryGoBack()
        {
            // SideView 打开时先收起 SideView 并拦截本次返回，不关闭聊天页
            if (SideViewHost.IsSideViewOpen)
            {
                _ = SideViewHost.CloseSideViewAsync();
                return 0;
            }
            return 1;
        }

        

        public void SetActive(bool active)
        {
            _isActive = active;
            if (!active)
            {
                _ = SideViewHost.CloseSideViewAsync();
            }
            if (active)
            {
                SideView.Attach(SideViewHost);
                RefreshMessageTimesAndAvatars();
                UpdateBottomStateFromScroll(FindScrollViewer(ChatContent_ListView), checkRead: false);
                _ = MarkVisibleMessagesAsReadAsync();
            }

            if (thisChatInfo != null)
                TitleText.Text = thisChatInfo.ChatName ?? thisChatId;
            else
                TitleText.Text = thisChatId;
        }

        private void BuildUserNameCache()
        {
            _userNameCache.Clear();
            var app = Application.Current as App;
            if (app?.CurrentUserInfo != null)
                _userNameCache[app.CurrentUserInfo.UserId ?? ""] = app.CurrentUserInfo.UserName ?? app.CurrentUserInfo.UserId ?? "";
            if (app?.ContactInfoList != null)
            {
                foreach (var c in app.ContactInfoList)
                {
                    if (!string.IsNullOrEmpty(c.ContactId))
                        _userNameCache[c.ContactId] = !string.IsNullOrEmpty(c.RemarkForContact) ? c.RemarkForContact : (c.ContactName ?? c.ContactId);
                }
            }
            ApplyNickNamesFromMessages(_messages.ToList());
        }

        private bool HasContactRemark(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            var app = Application.Current as App;
            var contact = app?.ContactInfoList?.FirstOrDefault(c => string.Equals(c.ContactId, userId, StringComparison.OrdinalIgnoreCase));
            return contact != null && !string.IsNullOrEmpty(contact.RemarkForContact);
        }

        private bool IsNonFriendUser(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            if (string.Equals(userId, _currentUserId, StringComparison.OrdinalIgnoreCase)) return false;
            var app = Application.Current as App;
            return !(app?.ContactInfoList?.Any(c => string.Equals(c.ContactId, userId, StringComparison.OrdinalIgnoreCase)) ?? false);
        }

        internal void ApplyNickNamesFromMessages(List<Class_ChatMessage> msgs)
        {
            if (msgs == null) return;
            // 优先级：备注（最高，不覆盖）→ 群昵称 → 共享缓存的用户名 → UserId 兜底
            foreach (var msg in msgs)
            {
                if (msg == null || msg.IsSpacer || msg.IsStaged || string.IsNullOrEmpty(msg.FromUserId)) continue;
                if (string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase)) continue;
                if (HasContactRemark(msg.FromUserId)) continue;

                if (!string.IsNullOrEmpty(msg.FromUserNickName))
                {
                    _userNameCache[msg.FromUserId] = msg.FromUserNickName;
                }
                else if (IsNonFriendUser(msg.FromUserId))
                {
                    if (NavPage.TryGetCachedUserName(msg.FromUserId, out var cachedUserName))
                        _userNameCache[msg.FromUserId] = cachedUserName;
                    else if (!_userNameCache.ContainsKey(msg.FromUserId) || string.IsNullOrEmpty(_userNameCache[msg.FromUserId]))
                        _userNameCache[msg.FromUserId] = msg.FromUserId;
                }
            }

            EnsureNonFriendUserNamesFetched(msgs);
        }

        private void EnsureNonFriendUserNamesFetched(IEnumerable<Class_ChatMessage> msgs)
        {
            var pendingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var msg in msgs ?? Enumerable.Empty<Class_ChatMessage>())
            {
                if (msg == null || msg.IsSpacer || msg.IsStaged || string.IsNullOrEmpty(msg.FromUserId)) continue;
                if (!IsNonFriendUser(msg.FromUserId)) continue;
                if (!string.IsNullOrEmpty(msg.FromUserNickName)) continue;
                if (!NavPage.TryGetCachedUserName(msg.FromUserId, out _)) pendingIds.Add(msg.FromUserId);
            }

            foreach (var uid in pendingIds)
            {
                _ = NavPage.RequestUserNameAsync(uid, OnNonFriendUserNameResolved);
            }
        }

        // 由 NavPage 在 UI Dispatcher 上回调：仅在该非好友无备注且无群昵称时写入用户名，并刷新气泡 SenderName 与引用条
        private void OnNonFriendUserNameResolved(string userId, string userName)
        {
            try
            {
                if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(userName)) return;
                if (!IsNonFriendUser(userId)) return;

                var hasNick = _messages.Any(m => !m.IsSpacer && !m.IsStaged
                    && string.Equals(m.FromUserId, userId, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(m.FromUserNickName));
                if (!hasNick)
                    _userNameCache[userId] = userName;

                foreach (var m in _messages)
                {
                    if (m.IsSpacer || m.IsStaged || !string.Equals(m.FromUserId, userId, StringComparison.OrdinalIgnoreCase)) continue;
                    m.SenderName = GetSenderName(userId);
                }
                RefreshQuoteDisplays();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("OnNonFriendUserNameResolved error: " + ex);
            }
        }

        private void BuildUserImageCache()
        {
            _userImageCache.Clear();
            var app = Application.Current as App;
            if (app?.CurrentUserInfo != null && app.CurrentUserInfo.UserImage != null)
                _userImageCache[app.CurrentUserInfo.UserId ?? ""] = app.CurrentUserInfo.UserImage;
            if (app?.ContactInfoList != null)
            {
                foreach (var c in app.ContactInfoList)
                {
                    if (!string.IsNullOrEmpty(c.ContactId) && c.ContactImage != null)
                        _userImageCache[c.ContactId] = c.ContactImage;
                }
            }
        }

        private string GetSenderName(string fromUserId)
        {
            if (_userNameCache.TryGetValue(fromUserId ?? "", out var name))
                return name;
            return fromUserId ?? "";
        }

        private void UpdateMessageDisplay(Class_ChatMessage msg)
        {
            if (msg.IsSpacer) return;
            msg.SenderName = GetSenderName(msg.FromUserId);
            msg.IsFromSelf = string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase);
            msg.ShowSenderName = !_isContactType && !msg.IsFromSelf && msg.ShowAvatar;
            _userImageCache.TryGetValue(msg.FromUserId ?? "", out var img);
            msg.SenderImage = img;

            if (msg.MessageStatus == "recalled")
            {
                msg.DisplayContent = "";
                msg.PhotoImage = null;
            }
            else
            {
                switch (msg.MessageType)
                {
                    case "Text":
                        msg.DisplayContent = msg.MessageContentJson ?? "";
                        msg.PhotoImage = null;
                        break;
                    case "DynamicFontSizeText":
                        try
                        {
                            var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(msg.MessageContentJson ?? "[]");
                            msg.DisplayContent = parts != null ? string.Join("\n", parts.Select(p => p.Text)) : "[动态字号文本]";
                        }
                        catch { msg.DisplayContent = msg.MessageContentJson ?? ""; }
                        msg.PhotoImage = null;
                        break;
                    case "Photo":
                        msg.DisplayContent = "[图片]";
                        if (!(msg.IsStaged && msg.StagedLocalFile != null))
                            _ = LoadPhotoImageAsync(msg);
                        break;
                    case "File":
                    case "Voice":
                    case "MultiFiles":
                    case "MultiPhotos":
                        SetupFileDisplay(msg);
                        msg.PhotoImage = null;
                        break;
                    case "VideoCall":
                    case "VoiceCall":
                        msg.DisplayContent = $"[{msg.MessageType}]";
                        msg.PhotoImage = null;
                        break;
                    case "Group":
                        msg.DisplayContent = "[群组消息]";
                        msg.PhotoImage = null;
                        break;
                    case "ChatHistory":
                        var historyItems = ChatHistoryHelper.Parse(msg.MessageContentJson);
                        msg.ChatHistoryTitle = ChatHistoryHelper.BuildTitle(historyItems, GetSenderName, thisChatId);
                        msg.ChatHistoryPreview = ChatHistoryHelper.BuildPreview(historyItems, GetSenderName);
                        msg.DisplayContent = ChatHistoryHelper.DisplayPlaceholder;
                        msg.PhotoImage = null;
                        break;
                    case "GroupNotice":
                        msg.DisplayContent = "[群公告]";
                        msg.PhotoImage = null;
                        break;
                    case "Tickle":
                        var tickledId = msg.MessageContentJson ?? "";
                        var senderDisp = GetSenderName(msg.FromUserId);
                        var tickledDisp = GetSenderName(tickledId);
                        var isSelfTickle = string.Equals(tickledId, _currentUserId, StringComparison.OrdinalIgnoreCase);
                        if (msg.IsFromSelf)
                        {
                            msg.TickleText = isSelfTickle ? "你拍了拍自己" : $"你拍了拍{tickledDisp}";
                        }
                        else
                        {
                            msg.TickleText = isSelfTickle ? $"{senderDisp}拍了拍你" : $"{senderDisp}拍了拍{tickledDisp}";
                        }
                        msg.DisplayContent = "";
                        msg.PhotoImage = null;
                        break;
                    default:
                        msg.DisplayContent = msg.MessageContentJson ?? "";
                        msg.PhotoImage = null;
                        break;
                }
            }

            if (!msg.IsStaged)
                msg.DisplayTime = FormatMessageTime(msg.MessageSentUtc);

            UpdateQuoteDisplay(msg);
        }

        private static bool IsNormalBubbleForTimeGrouping(Class_ChatMessage m)
        {
            return m != null && !m.IsStaged && !m.IsSpacer && !m.IsFailedHint
                   && !m.IsRecalled && !m.IsDeleted && !m.IsTickle;
        }

        private static bool IsTimeGroupingBoundary(Class_ChatMessage m)
        {
            // spacer / 暂存项 / 撤回提示 / 拍一拍 中断连续段；失败提示条不中断（遍历时跳过）
            return m == null || m.IsStaged || m.IsSpacer || m.IsRecalled || m.IsDeleted || m.IsTickle;
        }

        // 相邻两条消息发送时间间距小于 60 秒即视为同组（不要求处于同一自然分钟 / DisplayTime 一致）
        private static bool WithinOneMinute(long utcA, long utcB)
        {
            return Math.Abs(utcA - utcB) < 60;
        }

        /// <summary>
        /// 统一刷新时间栏与头像：
        /// 1) 暂存区只显示第一个头像；仅最后一条显示「暂存」，其余不显示时间；
        /// 2) 正式消息中，同一人相邻间距小于 1 分钟的连续消息段，头像只显示在第一条，时间只显示在最后一条。
        /// </summary>
        private void RefreshMessageTimesAndAvatars()
        {
            Class_ChatMessage firstStaged = null;
            Class_ChatMessage lastStaged = null;
            foreach (var m in _messages)
            {
                if (m == null || !m.IsStaged) continue;
                if (firstStaged == null) firstStaged = m;
                lastStaged = m;
            }
            foreach (var m in _messages)
            {
                if (m == null || !m.IsStaged) continue;
                m.ShowAvatar = ReferenceEquals(m, firstStaged);
                m.ShowSenderName = false;
                m.DisplayTime = ReferenceEquals(m, lastStaged) ? "暂存" : string.Empty;
                m.ShowTime = ReferenceEquals(m, lastStaged);
            }

            // 正序遍历：与前一条正常气泡同一人且间距小于 1 分钟（且中间无撤回/拍一拍/暂存等边界）则隐藏头像 -> 头像留在段首
            Class_ChatMessage prevNormal = null;
            foreach (var cur in _messages)
            {
                if (cur == null) continue;
                if (IsTimeGroupingBoundary(cur)) { prevNormal = null; continue; }
                if (cur.IsFailedHint || !IsNormalBubbleForTimeGrouping(cur)) continue;

                bool sameAsPrev = prevNormal != null
                                  && string.Equals(cur.FromUserId ?? "", prevNormal.FromUserId ?? "", StringComparison.OrdinalIgnoreCase)
                                  && WithinOneMinute(cur.MessageSentUtc, prevNormal.MessageSentUtc);
                cur.ShowAvatar = !sameAsPrev;
                // 对方昵称与头像同规则：只在连续段第一条显示（Contact 会话、自己气泡仍不显示）
                cur.ShowSenderName = !_isContactType && !cur.IsFromSelf && cur.ShowAvatar;
                prevNormal = cur;
            }

            // 倒序遍历：与后一条正常气泡同一人且间距小于 1 分钟（且中间无边界）则隐藏时间 -> 时间留在段尾
            Class_ChatMessage nextNormal = null;
            for (int i = _messages.Count - 1; i >= 0; i--)
            {
                var cur = _messages[i];
                if (cur == null) continue;
                if (IsTimeGroupingBoundary(cur)) { nextNormal = null; continue; }
                if (cur.IsFailedHint || !IsNormalBubbleForTimeGrouping(cur)) continue;

                bool sameAsNext = nextNormal != null
                                  && string.Equals(cur.FromUserId ?? "", nextNormal.FromUserId ?? "", StringComparison.OrdinalIgnoreCase)
                                  && WithinOneMinute(cur.MessageSentUtc, nextNormal.MessageSentUtc);
                cur.ShowTime = !sameAsNext;
                cur.DisplayTime = FormatMessageTime(cur.MessageSentUtc);
                nextNormal = cur;
            }
        }

        // 文件类消息：解析 JsonList、填展示属性，必要时补拉元数据
        internal static void SetupFileDisplay(Class_ChatMessage msg)
        {
            var entries = CloudFileService.ParseEntries(msg.MessageContentJson);
            msg.FileEntries = entries ?? new List<Class_FileInMessage>();
            var first = msg.FileEntries.FirstOrDefault();
            if (first == null)
            {
                msg.FileName = "[文件]";
                msg.FileSizeText = string.Empty;
                msg.FileIcon = CloudFileService.GetFileIcon(string.Empty, string.Empty);
                msg.FileId = string.Empty;
                return;
            }
            msg.FileId = first.FileId;
            msg.FileName = msg.FileEntries.Count > 1 ? $"{first.FileName} 等 {msg.FileEntries.Count} 个文件" : first.FileName;
            msg.FileSizeText = CloudFileService.FormatFileSize(first.FileSize);
            var extText = CloudFileService.GetExtension(first.FileName, first.FileType);
            msg.FileTypeText = string.IsNullOrEmpty(extText) ? string.Empty : "." + extText;
            msg.FileIcon = CloudFileService.GetFileIcon(first.FileName, first.FileType);
            msg.DisplayContent = "[" + (msg.MessageType ?? "File") + "]";
            // 是否已在本地保存过：记录按 FileId 持久化，重启后仍有效
            msg.IsFileDownloaded = !string.IsNullOrEmpty(msg.FileId) && CloudFileService.HasDownloadRecord(msg.FileId);
            // 展示时通过 getFileInfo 拿服务端权威元数据（名称/大小/类型）
            if (!string.IsNullOrEmpty(first.FileId))
                _ = RefreshFileInfoAsync(msg, first.FileId);
        }

        private static async Task RefreshFileInfoAsync(Class_ChatMessage msg, string fileId)
        {
            var info = await CloudFileService.GetFileInfoAsync(fileId);
            if (info == null) return;
            // 索引就绪后以本地索引为准刷新「已下载」状态（文件被删时自动回退未下载）
            msg.IsFileDownloaded = CloudFileService.HasDownloadRecord(fileId);
            await Windows.ApplicationModel.Core.CoreApplication.MainView.CoreWindow.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (!string.IsNullOrEmpty(info.FileName)) msg.FileName = info.FileName;
                msg.FileSizeText = CloudFileService.FormatFileSize(info.FileSize);
                var ext = CloudFileService.GetExtension(info.FileName, info.FileType);
                msg.FileTypeText = string.IsNullOrEmpty(ext) ? string.Empty : "." + ext;
                msg.FileIcon = CloudFileService.GetFileIcon(info.FileName, info.FileType);
            });
        }

        internal static Task LoadPhotoImageAsync(Class_ChatMessage msg)
        {
            // 常规展示：有缓存读缓存；从未下载过自动下载；曾下载后被手动删除则保持空白，等点击/预览横滑/重新下载
            return PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.AutoDisplay);
        }

        private static async Task SetPhotoFromFileAsync(Class_ChatMessage msg, StorageFile file)
        {
            using var stream = await file.OpenReadAsync();
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);
            msg.PhotoImage = bmp;
        }

        internal static string FormatMessageTime(long utcSeconds)
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(utcSeconds).ToLocalTime();
                var now = DateTimeOffset.Now;
                if (dt.Date == now.Date)
                    return dt.ToString("HH:mm");
                if (dt.Date == now.Date.AddDays(-1))
                    return "昨天 " + dt.ToString("HH:mm");
                return dt.ToString("MM/dd HH:mm");
            }
            catch { return ""; }
        }

        private bool IsMessageUnreadForMe(Class_ChatMessage msg)
        {
            if (msg.IsStaged || msg.IsSpacer || msg.IsFailedHint || msg.MessageStatus == "recalled" || msg.MessageStatus == "deleted") return false;
            if (string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(msg.ReadMembers ?? "[]");
                return list == null || !list.Contains(_currentUserId);
            }
            catch { return true; }
        }

        private string GetServerUrl()
        {
            var local = Windows.Storage.ApplicationData.Current.LocalSettings;
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
            if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return server;
        }

        private bool _isMarkingRead;

        private static string AddReaderToReadMembers(string readMembers, string userId)
        {
            List<string> list;
            try { list = JsonSerializer.Deserialize<List<string>>(readMembers ?? "[]") ?? new List<string>(); }
            catch { list = new List<string>(); }
            if (!list.Contains(userId)) list.Add(userId);
            return JsonSerializer.Serialize(list);
        }

        private async Task MarkVisibleMessagesAsReadAsync()
        {
            if (_isMarkingRead) return;
            if (!_isActive || ((FindScrollViewer(ChatContent_ListView) != null && FindScrollViewer(ChatContent_ListView).VerticalOffset <= FindScrollViewer(ChatContent_ListView).ScrollableHeight - 160))) return;
            var unreadMsgs = _messages.Where(m => IsMessageUnreadForMe(m) && !_readMessageIds.Contains(m.MessageId)).ToList();
            if (unreadMsgs.Count == 0) return;

            var app = Application.Current as App;
            if (app?.CurrentUserInfo == null) return;

            string storedPwd = await GetStoredPasswordAsync();
            var server = GetServerUrl();
            if (server == null) return;

            bool madeProgress = false;
            _isMarkingRead = true;
            try
            {
                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/setMessageRead";
                var userId = app.CurrentUserInfo.UserId ?? "";
                var camelCase = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

                var succeededIds = new List<string>();
                // 一 group 一读：本群当前待标记已读的消息一次性批量提交，服务端事务原子处理
                var idsToMark = unreadMsgs.Where(m => !string.IsNullOrEmpty(m.MessageId)).Select(m => m.MessageId).Distinct().ToList();
                if (idsToMark.Count > 0)
                {
                    try
                    {
                        var req = new { UserId = userId, Password = storedPwd, ChatGroupId = thisChatId, MessageIdList = idsToMark };
                        var json = JsonSerializer.Serialize(req, camelCase);
                        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                        // 不加 ConfigureAwait(false)：保持后续续体在 UI 线程执行（后续要访问 Window.Current / _messages）
                        var resp = await http.PostAsync(url, content);
                        if (resp.IsSuccessStatusCode)
                        {
                            // 服务端即使写库失败也返回 HTTP 200，需解析 body 确认 Success == true
                            var respText = await resp.Content.ReadAsStringAsync();
                            bool success = false;
                            try
                            {
                                using var doc = JsonDocument.Parse(respText);
                                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                                    (doc.RootElement.TryGetProperty("Success", out var succProp) ||
                                     doc.RootElement.TryGetProperty("success", out succProp)))
                                {
                                    success = succProp.ValueKind == JsonValueKind.True;
                                }
                            }
                            catch { }

                            if (success) succeededIds.AddRange(idsToMark);
                        }
                    }
                    catch { }
                }

                if (succeededIds.Count > 0)
                {
                    var idSet = new HashSet<string>(succeededIds, StringComparer.OrdinalIgnoreCase);
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        foreach (var id in succeededIds) _readMessageIds.Add(id);

                        // 同步更新当前列表中消息对象的 ReadMembers（与本地缓存常为同一引用，非同引用也在下面同步缓存）
                        foreach (var item in _messages)
                        {
                            if (item.MessageId != null && idSet.Contains(item.MessageId))
                                item.ReadMembers = AddReaderToReadMembers(item.ReadMembers, userId);
                        }

                        var chatItem = app.ChatList.FirstOrDefault(c => c.ChatId == thisChatId);
                        if (chatItem != null && chatItem.UnreadMsgCount > 0)
                            chatItem.UnreadMsgCount = Math.Max(0, chatItem.UnreadMsgCount - succeededIds.Count);
                    });

                    // 页面内已读成功：清除对应消息的系统 Toast
                    MessageToastService.RemoveToastsForMessages(succeededIds);

                    try
                    {
                        var fallback = _messages.Where(m => !m.IsStaged && !m.IsSpacer).ToList();
                        var navPage = GetNavPage();
                        if (navPage != null)
                            await navPage.MarkMessagesReadLocallyAsync(thisChatId, succeededIds, userId, fallback);
                        else
                        {
                            await App.SaveChatContentLocallyAsync(userId, thisChatId, fallback);
                            await App.SaveChatListLocallyAsync(userId, app.ChatList, app.ChatGroupInfo);
                        }
                    }
                    catch (Exception ex) { Debug.WriteLine("MarkVisibleMessagesAsRead save error: " + ex); }
                }
                madeProgress = succeededIds.Count > 0;
            }
            finally
            {
                _isMarkingRead = false;
            }

            // 请求期间被 _isMarkingRead 挡住的新未读：仅在确有成功推进时补一轮，避免接口持续失败时死循环
            if (madeProgress && _isActive)
            {
                var sv = FindScrollViewer(ChatContent_ListView);
                if (sv != null && sv.VerticalOffset > sv.ScrollableHeight - 160 &&
                    _messages.Any(m => IsMessageUnreadForMe(m) && !_readMessageIds.Contains(m.MessageId)))
                {
                    _ = MarkVisibleMessagesAsReadAsync();
                }
            }
        }

        private async Task<(bool success, string messageId)> SendMessageAsync(string messageType, string messageContent, string optimisticId, long optimisticUtc, string messageQuoteMessageId = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return (false, null);

                string storedPwd = await GetStoredPasswordAsync();
                var server = GetServerUrl();
                if (server == null) return (false, null);

                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/sendChatMessage";
                var readMembers = JsonSerializer.Serialize(new List<string> { _currentUserId });
                var req = new
                {
                    UserId = app.CurrentUserInfo.UserId ?? "",
                    Password = storedPwd,
                    Message = new Class_ChatMessageDtoToSend
                    {
                        MessageId = optimisticId,
                        MessageSentUtc = optimisticUtc,
                        ToChatGroupId = thisChatId,
                        MessageType = messageType,
                        MessageContent = messageContent,
                        MessageQuoteMessageId = messageQuoteMessageId ?? "",
                        MessageStatus = "sent",
                        ReadMembers = readMembers
                    }
                };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, null);
                var respText = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(respText);
                var msgId = doc.RootElement.TryGetProperty("MessageId", out var idProp) ? idProp.GetString() : null;
                var success = doc.RootElement.TryGetProperty("Success", out var succProp) && succProp.GetBoolean();
                return (success, msgId);
            }
            catch (Exception) { return (false, null); }
        }

        private async Task<(bool success, string? reason)> RecallMessageAsync(string messageId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return (false, "撤回失败");

                string storedPwd = await GetStoredPasswordAsync();
                var server = GetServerUrl();
                if (server == null) return (false, "撤回失败");

                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/recallChatMessage";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? "", Password = storedPwd, MessageId = messageId };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, "撤回失败");
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(respText);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return (false, "撤回失败");

                bool success = (doc.RootElement.TryGetProperty("Success", out var succ) || doc.RootElement.TryGetProperty("success", out succ))
                               && succ.ValueKind == JsonValueKind.True;
                string reason = null;
                if (doc.RootElement.TryGetProperty("Reason", out var rProp) || doc.RootElement.TryGetProperty("reason", out rProp))
                    if (rProp.ValueKind == JsonValueKind.String) reason = rProp.GetString();

                if (success) return (true, null);
                return (false, string.IsNullOrWhiteSpace(reason) ? "撤回失败" : reason);
            }
            catch (Exception) { return (false, "撤回失败"); }
        }

        private static bool IsAdminRole(string role) =>
            string.Equals(role, "owner", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);

        // 右键菜单打开时动态控制「撤回」：本人未撤回消息可见；他人消息仅真群(Group)的群主/管理员可见
        private async void MenuFlyout_Opening(object sender, object e)
        {
            try
            {
                if (!(sender is MenuFlyout menu)) return;
                // 多选态只保留「选择」（补选/增减选中项），禁用复制/引用/撤回/删除等气泡操作
                if (_isSelectionMode)
                {
                    foreach (var item in menu.Items)
                        if (item is MenuFlyoutItem selItem && !string.Equals(selItem.Text, "选择", StringComparison.Ordinal))
                            selItem.Visibility = Visibility.Collapsed;
                    return;
                }
                MenuFlyoutItem recallItem = null;
                string msgId = null;
                foreach (var item in menu.Items)
                {
                    if (!(item is MenuFlyoutItem mfi)) continue;
                    if (recallItem == null && string.Equals(mfi.Text, "撤回", StringComparison.Ordinal)) recallItem = mfi;
                    if (string.IsNullOrEmpty(msgId) && mfi.Tag is string tagStr && !string.IsNullOrEmpty(tagStr)) msgId = tagStr;
                }
                if (recallItem == null) return;

                var msg = !string.IsNullOrEmpty(msgId) ? FindMessageById(msgId) : null;
                if (msg == null || msg.IsSpacer || msg.IsStaged) return; // 暂存项保留原「撤回即移出暂存」行为
                if (msg.IsRecalled || msg.IsDeleted || msg.MessageStatus == "failed")
                {
                    recallItem.Visibility = Visibility.Collapsed;
                    return;
                }

                if (string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase))
                {
                    // 本人消息保留入口：超 120s 由服务端返回「已发送超过2分钟」并弹 ContentDialog
                    recallItem.Visibility = Visibility.Visible;
                    return;
                }

                var nav = GetNavPage();
                bool isGroupChat = nav?.IsGroupTypeChat(thisChatId) ?? false;
                var cachedRole = nav?.GetCachedMyRole(thisChatId);
                // 先用缓存同步设置，避免 Opening 后闪烁
                recallItem.Visibility = (isGroupChat && IsAdminRole(cachedRole)) ? Visibility.Visible : Visibility.Collapsed;
                if (string.IsNullOrEmpty(cachedRole) && nav != null)
                {
                    var role = await nav.GetMyRoleInGroupAsync(thisChatId);
                    if (isGroupChat && IsAdminRole(role)) recallItem.Visibility = Visibility.Visible;
                }
            }
            catch { }
        }

        private static async Task<string> GetStoredPasswordAsync()
        {
            var app = Application.Current as App;
            string storedPwd = "";
            try
            {
                if (!string.IsNullOrEmpty(app?.CurrentUserInfo?.UserEmail))
                {
                    var vault = new Windows.Security.Credentials.PasswordVault();
                    try
                    {
                        var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail);
                        cred?.RetrievePassword();
                        storedPwd = cred?.Password ?? "";
                    }
                    catch { }
                }
            }
            catch { }
            if (string.IsNullOrEmpty(storedPwd)) storedPwd = app?.CurrentUserInfo?.UserPassword ?? "";
            return storedPwd;
        }

        private int _bottomScrollRequestSeq;

        /// <summary>
        /// 统一的滚到底部（底部 spacer 末端）入口：同帧/连续请求通过序号合并，只有最后一次在布局完成后执行一次。
        /// smooth=true 走单次平滑 ChangeView；smooth=false 瞬时定位（初次加载、主动定位底部）。
        /// force=false 时遵循 _isNearBottom（往上翻看历史时不强拽回底部）；force=true 强制滚到底并恢复贴底状态。
        /// </summary>
        private void RequestScrollToBottom(bool smooth, bool force = false)
        {
            if (force) _isNearBottom = true;
            if (!force && !_isNearBottom) return;
            var seq = ++_bottomScrollRequestSeq;
            _ = ScrollToBottomAfterLayoutAsync(smooth, seq, force);
        }

        /// <summary>平滑动画滚到底部 spacer（供 NavPage 重复点击当前会话时回底）。</summary>
        public void ScrollToBottomSmooth()
        {
            RequestScrollToBottom(smooth: true, force: true);
        }

        private async Task ScrollToBottomAfterLayoutAsync(bool smooth, int seq, bool force)
        {
            try
            {
                // Low 优先级确保在布局计算完成后读取 ScrollableHeight（此时 SpacerHeight 已同步底栏新高度）
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (seq != _bottomScrollRequestSeq) return;
                    if (!force && !_isNearBottom) return;
                    var sv = FindScrollViewer(ChatContent_ListView);
                    if (sv == null) return;
                    double target = sv.ScrollableHeight;
                    if (Math.Abs(sv.VerticalOffset - target) < 1) return;
                    sv.ChangeView(null, target, null, !smooth);
                });
            }
            catch { }
        }

        private Class_ChatMessage FindMessageById(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            return _messages.FirstOrDefault(m => string.Equals(m.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
        }

        // ===== 图片预览入口：聚合当前会话已加载的图片消息，交给 NavPage 内的 PhotoPreviewPage 层 =====

        private async void Button_PhotoBubble_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var msgId = (sender as FrameworkElement)?.Tag as string;
                if (string.IsNullOrEmpty(msgId)) return;

                var photos = LocalChatSearchEngine.CollectPhotoMessages(_messages, thisChatId, _locallyDeletedIds);
                var clicked = photos.FirstOrDefault(m => string.Equals(m.MessageId, msgId, StringComparison.OrdinalIgnoreCase));
                if (clicked == null) return;

                int startIndex = photos.IndexOf(clicked);
                if (startIndex < 0) return;

                // 点击时重新识别本地文件是否已被手动删除；缺失则重新下载并等待完成后再打开预览
                bool ready = await PhotoCacheHelper.LoadPhotoAsync(clicked, PhotoLoadMode.EnsureForOpen);
                if (!ready || clicked.PhotoImage == null) return;
                ChatContent_ListView.UpdateLayout();

                var nav = GetNavPage();
                if (nav == null) return;
                await nav.ShowPhotoPreviewAsync(this, photos, startIndex);
            }
            catch (Exception ex) { Debug.WriteLine("Button_PhotoBubble_Click error: " + ex); }
        }

        /// <summary>查找某条图片消息在当前气泡中的可见 Image 元素（用于进入预览的 ConnectedAnimation 源）。</summary>
        internal Image FindPhotoBubbleImage(string messageId)
        {
            var msg = FindMessageById(messageId);
            if (msg == null)
            {
                // Trace.WriteLine($"[PhotoPreview] [PhotoBubble] FindPhotoBubbleImage: message not in _messages, id={messageId}");
                return null;
            }
            if (!IsElementVisibleChain(ChatContent_ListView))
            {
                // Trace.WriteLine($"[PhotoPreview] [PhotoBubble] FindPhotoBubbleImage: ChatContent_ListView not visible, id={messageId}");
                return null;
            }

            ChatContent_ListView.UpdateLayout();
            var container = ChatContent_ListView.ContainerFromItem(msg) as DependencyObject;
            if (container == null)
            {
                // Trace.WriteLine($"[PhotoPreview] [PhotoBubble] FindPhotoBubbleImage: container null, id={messageId}");
                return null;
            }

            var image = FindPhotoImageInTree(container, msg);
            // Debug.WriteLine(image != null
            //     ? $"[PhotoBubble] FindPhotoBubbleImage ok id={messageId}, size={image.ActualWidth:F1}x{image.ActualHeight:F1}, hasSource={image.Source != null}"
            //     : $"[PhotoBubble] FindPhotoImageInTree returned null for visible container, id={messageId}");
            return image;
        }

        /// <summary>
        /// 返回预览时把对应图片气泡滚入可视区域（完整落入视口且位置稳定后再返回），
        /// 并返回可用的可见 Image 目标；不可见时返回 null 以跳过动画。
        /// </summary>
        internal async Task<Image> EnsurePhotoBubbleImageVisibleAsync(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            var msg = FindMessageById(messageId);
            if (msg == null) return null;

            if (!PhotoCacheHelper.IsPhotoAvailableLocally(msg))
            {
                msg.PhotoImage = null;
                return null;
            }
            if (msg.PhotoImage == null)
            {
                // 返回动画目标只读缓存，缺失说明本地文件已被删除，不再触发下载，直接跳过动画
                try { await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.CacheOnly); } catch (Exception ex) { /* Trace.WriteLine("[PhotoPreview] [PhotoBubble] LoadPhotoImageAsync ex: " + ex.Message); */ }
            }
            if (msg.PhotoImage == null) return null;

            if (!IsElementVisibleChain(ChatContent_ListView)) return null;

            // 与 SearchChatHistoryView / CombinedChatContentView 一致：无动画 ChangeView 精确落位 + 稳定校验，
            // 避免反复 ScrollIntoView 被判“已可见”no-op 或不断重启平滑滚动动画。
            // 这里可见区按亚克力顶栏底栏的实际边界计算，保证目标完整落在两者之间。
            var sv = FindScrollViewer(ChatContent_ListView);
            Windows.Foundation.Point? lastPos = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                ChatContent_ListView.UpdateLayout();
                var container = ChatContent_ListView.ContainerFromItem(msg) as DependencyObject;
                var image = container != null ? FindPhotoImageInTree(container, msg) : null;

                double visibleTop = 0, visibleBottom = double.MaxValue;
                bool hasVisibleBounds = false;
                if (Grid_TopTitleBar != null && Grid_BottomSendMessageBar != null
                    && TryGetBoundsInWindow(Grid_TopTitleBar, out _, out double topBarY, out _, out double topBarH)
                    && TryGetBoundsInWindow(Grid_BottomSendMessageBar, out _, out double bottomBarY, out _, out _))
                {
                    visibleTop = topBarY + topBarH;
                    visibleBottom = bottomBarY;
                    hasVisibleBounds = visibleBottom - visibleTop > 20;
                }

                double svy = 0, svh = 0;
                bool hasSvBounds = sv != null && sv.ActualHeight > 10
                    && TryGetBoundsInWindow(sv, out _, out svy, out _, out svh);
                if (!hasVisibleBounds && hasSvBounds)
                {
                    // 顶栏/底栏坐标不可得时退回设计值：顶栏 86px（Margin -1）、底栏取实际高度
                    visibleTop = svy + 85;
                    visibleBottom = svy + svh - (Grid_BottomSendMessageBar?.ActualHeight ?? 0);
                    hasVisibleBounds = visibleBottom - visibleTop > 20;
                }

                if (image != null && image.Source != null && image.ActualWidth > 2 && image.ActualHeight > 2
                    && TryGetBoundsInWindow(image, out double ix, out double iy, out _, out double ih))
                {
                    double topBound = hasVisibleBounds ? visibleTop + 2 : 0;
                    double bottomBound = hasVisibleBounds ? visibleBottom - 2 : double.MaxValue;
                    double minTop = topBound + 4;
                    double maxBottom = bottomBound - 8;
                    // 目标图像本身高于可见区时，不可能完整落入；按与可见区的有效交集判定，
                    // 避免上下边界互相冲突来回滚动、或顶部被顶栏挡住且已到滚动极限时超时返回 null 变成无动画。
                    bool tallerThanViewport = hasVisibleBounds && ih > (bottomBound - topBound + 2);
                    bool fullyVisible;
                    if (!hasVisibleBounds)
                    {
                        fullyVisible = true;
                    }
                    else if (tallerThanViewport)
                    {
                        double deltaToTop = iy - minTop;
                        bool aligned = Math.Abs(deltaToTop) <= 8;
                        bool atScrollLimit = hasSvBounds && Math.Abs(
                            Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + deltaToTop)) - sv.VerticalOffset) <= 0.1;
                        double overlap = Math.Max(0, Math.Min(iy + ih, bottomBound) - Math.Max(iy, topBound));
                        fullyVisible = (aligned || atScrollLimit)
                            && overlap >= Math.Min(ih, bottomBound - topBound) * 0.5;
                    }
                    else
                    {
                        fullyVisible = iy >= topBound - 1 && iy + ih <= bottomBound + 1;
                    }

                    if (fullyVisible)
                    {
                        if (lastPos.HasValue
                            && Math.Abs(lastPos.Value.X - ix) < 0.5
                            && Math.Abs(lastPos.Value.Y - iy) < 0.5)
                        {
                            return image;
                        }
                        lastPos = new Windows.Foundation.Point(ix, iy);
                        await Task.Delay(40);
                        continue;
                    }

                    lastPos = null;
                    if (hasVisibleBounds && hasSvBounds)
                    {
                        double delta = 0;
                        if (tallerThanViewport)
                        {
                            // 无条件把顶部对齐到 minTop：既拉下被顶栏挡住的顶部，也拉上位置偏下导致交集不足的目标，
                            // 使可见交集最大化；不再尝试把底部拉进视口。
                            delta = iy - minTop;
                        }
                        else
                        {
                            if (iy < minTop)
                                delta = iy - minTop;
                            else if (iy + ih > maxBottom)
                                delta = (iy + ih) - maxBottom;
                        }

                        if (Math.Abs(delta) > 0.5)
                        {
                            double newOffset = Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + delta));
                            if (Math.Abs(newOffset - sv.VerticalOffset) > 0.1)
                            {
                                sv.ChangeView(null, newOffset, null, true);
                            }
                            else
                            {
                                // 已到滚动极限，不再重复发无效 ChangeView，下一帧确认位置稳定后返回
                                lastPos = new Windows.Foundation.Point(ix, iy);
                            }
                        }
                    }
                    else
                    {
                        ChatContent_ListView.ScrollIntoView(msg, ScrollIntoViewAlignment.Leading);
                    }
                }
                else
                {
                    lastPos = null;
                    if (container == null)
                    {
                        // 虚拟化容器尚未实例化时才用 ScrollIntoView 把它拉出来
                        ChatContent_ListView.ScrollIntoView(msg);
                    }
                }
                await Task.Delay(40);
            }
            return null;
        }

        private static bool TryGetBoundsInWindow(FrameworkElement element, out double x, out double y, out double w, out double h)
        {
            x = y = w = h = 0;
            if (element == null || Window.Current?.Content == null) return false;
            try
            {
                var p = element.TransformToVisual(Window.Current.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
                x = p.X; y = p.Y; w = element.ActualWidth; h = element.ActualHeight;
                return true;
            }
            catch { return false; }
        }

        private static bool IsElementVisibleChain(DependencyObject element)
        {
            for (var cur = element; cur != null; cur = VisualTreeHelper.GetParent(cur))
            {
                if (cur is FrameworkElement fe && fe.Visibility != Visibility.Visible) return false;
            }
            return true;
        }

        private static Image FindPhotoImageInTree(DependencyObject root, Class_ChatMessage msg)
        {
            if (root == null || msg == null) return null;
            // UWP 中 Visibility.Collapsed 的元素仍在 VisualTree 中（另一个左右气泡分支），
            // 不跳过会拿到隐藏分支里 MessageId 相同但屏幕外/尺寸为 0 的 Image，导致 PrepareToAnimate 失效或错位。
            if (root is FrameworkElement feCheck && feCheck.Visibility != Visibility.Visible) return null;

            if (root is FrameworkElement fe && fe is not Button && fe.Tag is string tag
                && string.Equals(tag, msg.MessageId, StringComparison.OrdinalIgnoreCase))
            {
                var taggedImage = FindFirstDescendantImage(fe);
                if (taggedImage != null && taggedImage.Source != null && IsElementVisibleChain(taggedImage))
                    return taggedImage;
            }

            if (root is Image image && msg.PhotoImage != null && ReferenceEquals(image.Source, msg.PhotoImage)
                && IsElementVisibleChain(image))
            {
                return image;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindPhotoImageInTree(VisualTreeHelper.GetChild(root, i), msg);
                if (found != null) return found;
            }
            return null;
        }

        private static Image FindFirstDescendantImage(DependencyObject root)
        {
            if (root == null) return null;
            if (root is FrameworkElement fe && fe.Visibility != Visibility.Visible) return null;
            if (root is Image image) return image;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindFirstDescendantImage(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        // ===== 引用（MessageQuoteMessageId 仅当前内存选择，发送结果持久化在消息上） =====
        private void MenuFlyout_Quote_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as FrameworkElement)?.Tag as string;
            var msg = FindMessageById(msgId);
            // 暂存/失败消息尚未在服务端生成有效消息，不可作为被引用目标
            if (msg == null || msg.IsSpacer || msg.IsFailedHint || msg.IsFailed || msg.IsStaged || string.IsNullOrEmpty(msg.MessageId)) return;

            _quoteTargetMessageId = msg.MessageId;
            UpdateInputQuoteBar();
            TextBox_InputMessage.Focus(FocusState.Programmatic);
        }

        private void Button_CancelInputQuoting_Click(object sender, RoutedEventArgs e)
        {
            _quoteTargetMessageId = null;
            UpdateInputQuoteBar();
            TextBox_InputMessage.Focus(FocusState.Programmatic);
        }

        private void UpdateInputQuoteBar()
        {
            if (Grid_InputQuoting == null || TextBlock_InputQuoting == null) return;
            var hasQuote = !string.IsNullOrEmpty(_quoteTargetMessageId);
            Grid_InputQuoting.Visibility = hasQuote ? Visibility.Visible : Visibility.Collapsed;
            TextBlock_InputQuoting.Text = hasQuote ? BuildQuoteDisplayText(FindQuoteTarget(_quoteTargetMessageId)) : string.Empty;
            // 显隐后底栏 SizeChanged 会再同步一次精确高度
            UpdateBottomSpacer();
        }

        private void Grid_BottomSendMessageBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateBottomSpacer();
        }

        private void UpdateBottomSpacer()
        {
            if (_spacerItem == null || Grid_BottomSendMessageBar == null) return;
            if (Grid_BottomSendMessageBar.ActualHeight > 0)
                _spacerItem.SpacerHeight = Grid_BottomSendMessageBar.ActualHeight;
            // 与消息插入等请求在同一轮布局后合并成一次平滑滚动，避免 SizeChanged 期间立即 ScrollIntoView
            RequestScrollToBottom(smooth: true);
        }

        private void UpdateQuoteDisplay(Class_ChatMessage msg)
        {
            if (msg == null || msg.IsSpacer || msg.IsFailedHint) return;
            msg.ShowQuote = !string.IsNullOrEmpty(msg.MessageQuoteMessageId);
            msg.QuoteDisplayText = msg.ShowQuote ? BuildQuoteDisplayText(FindQuoteTarget(msg.MessageQuoteMessageId)) : string.Empty;
        }

        private void RefreshQuoteDisplays()
        {
            foreach (var msg in _messages)
            {
                if (msg != null && !msg.IsSpacer && !msg.IsFailedHint)
                    UpdateQuoteDisplay(msg);
            }
            if (!string.IsNullOrEmpty(_quoteTargetMessageId))
            {
                if (TextBlock_InputQuoting != null)
                    TextBlock_InputQuoting.Text = BuildQuoteDisplayText(FindQuoteTarget(_quoteTargetMessageId));
            }
        }

        private Class_ChatMessage FindQuoteTarget(string quoteMessageId)
        {
            if (string.IsNullOrEmpty(quoteMessageId)) return null;
            var local = _messages.FirstOrDefault(m => m != null && !m.IsSpacer && !m.IsFailedHint
                && string.Equals(m.MessageId, quoteMessageId, StringComparison.OrdinalIgnoreCase));
            if (local != null) return local;
            return GetNavPage()?.FindCachedMessage(thisChatId, quoteMessageId);
        }

        private string GetQuoteSenderName(Class_ChatMessage target)
        {
            if (target == null) return string.Empty;
            var name = GetSenderName(target.FromUserId);
            if ((string.IsNullOrEmpty(name) || string.Equals(name, target.FromUserId, StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrEmpty(target.FromUserNickName))
            {
                name = target.FromUserNickName;
            }
            return name ?? string.Empty;
        }

        private static string NormalizeQuotePreview(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var parts = text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", parts).Trim();
        }

        private string BuildQuoteDisplayText(Class_ChatMessage target)
        {
            if (target == null) return "原消息不可用";
            var senderName = GetQuoteSenderName(target);
            if (target.MessageStatus == "recalled" || target.MessageStatus == "deleted")
                return $"{senderName}: [消息已撤回]";

            string preview;
            switch (target.MessageType)
            {
                case "Photo":
                case "MultiPhotos":
                    preview = "[图片]";
                    break;
                case "File":
                    var quotedFileName = LocalChatSearchEngine.TryExtractFileNames("File", target.MessageContentJson)?.FirstOrDefault();
                    preview = string.IsNullOrWhiteSpace(quotedFileName) ? "[文件]" : $"[文件] {quotedFileName}";
                    break;
                case "MultiFiles":
                case "Voice":
                    preview = "[文件]";
                    break;
                case "ChatHistory":
                    preview = ChatHistoryHelper.DisplayPlaceholder;
                    break;
                case "DynamicFontSizeText":
                    try
                    {
                        var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(target.MessageContentJson ?? "[]");
                        preview = parts != null ? string.Join(" ", parts.Select(p => p.Text)) : target.MessageContentJson ?? "";
                    }
                    catch { preview = target.MessageContentJson ?? ""; }
                    break;
                case "Text":
                    preview = target.MessageContentJson ?? "";
                    break;
                default:
                    preview = !string.IsNullOrEmpty(target.DisplayContent) ? target.DisplayContent : (target.MessageContentJson ?? "");
                    break;
            }
            return $"{senderName}: {NormalizeQuotePreview(preview)}";
        }

        private async void MenuFlyout_LocateQuote_Click(object sender, RoutedEventArgs e)
        {
            var quoteId = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(quoteId) && (sender as FrameworkElement)?.DataContext is Class_ChatMessage owner)
                quoteId = owner.MessageQuoteMessageId;
            await ScrollToQuotedMessageAsync(quoteId);
        }

        // 供搜索结果跳转复用：先收起 SideView，再执行与“引用 -> 定位”完全相同的滚动定位逻辑
        public async Task LocateMessageAsync(string messageId)
        {
            await HideSideViewAsync();
            await ScrollToQuotedMessageAsync(messageId);
        }

        public async Task HideSideViewAsync()
        {
            if (SideViewHost != null && SideViewHost.IsSideViewOpen)
                await SideViewHost.CloseSideViewAsync();
        }

        private async Task ScrollToQuotedMessageAsync(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return;
            var target = _messages.FirstOrDefault(m => m != null && !m.IsSpacer
                && string.Equals(m.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            if (target == null) return;

            var sv = FindScrollViewer(ChatContent_ListView);
            if (sv == null) return;

            // 先让列表滚动到目标并触发虚拟化容器实例化
            ChatContent_ListView.ScrollIntoView(target, ScrollIntoViewAlignment.Leading);

            // 等容器真正实例化并完成测量（跨屏跳转时仅等 Dispatcher 队列不够稳定）
            ListViewItem container = null;
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(32);
                container = ChatContent_ListView.ContainerFromItem(target) as ListViewItem;
                if (container != null && container.ActualHeight > 0) break;
            }
            if (container == null) return;

            // 定位到元素上方 90px：两次延迟校正，避免 ScrollIntoView 内部后续滚动或虚拟化高度重算把 ChangeView 覆盖
            for (int pass = 0; pass < 2; pass++)
            {
                var pos = container.TransformToVisual(sv).TransformPoint(new Windows.Foundation.Point(0, 0));
                var offset = Math.Max(0, Math.Min(sv.ScrollableHeight, sv.VerticalOffset + pos.Y - 90));
                sv.ChangeView(null, offset, null, true);
                await Task.Delay(60);
                if (ChatContent_ListView.ContainerFromItem(target) is ListViewItem refreshed)
                    container = refreshed;
            }
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }

        private void UpdateCachedMessageStatus(string messageId, string newStatus)
        {
            GetNavPage()?.UpdateCachedMessageStatus(thisChatId, messageId, newStatus);
        }

        private async void MenuFlyout_RecallSelf_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            await HandleRecallMenuClickAsync(msgId);
        }

        private async Task HandleRecallMenuClickAsync(string msgId)
        {
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;
            if (msg.IsStaged)
            {
                RestoreRecalledTextToInput(msg);
                RemoveStagedItem(msg);
                return;
            }
            if (msg.IsRecalled || msg.IsDeleted) return;

            var (success, reason) = await RecallMessageAsync(msg.MessageId);
            if (success)
            {
                // 清空消息内容前先按条件回填原文与引用
                RestoreRecalledTextToInput(msg);
                msg.MessageStatus = "recalled";
                msg.MessageContentJson = "";
                msg.DisplayContent = "";
                msg.PhotoImage = null;
                UpdateCachedMessageStatus(msg.MessageId, "recalled");
                RefreshQuoteDisplays();
                RefreshMessageTimesAndAvatars();
            }
            else
            {
                var dlg = new ContentDialog
                {
                    Title = "撤回失败",
                    //Content = string.IsNullOrWhiteSpace(reason) ? "撤回失败" : reason,
                    CloseButtonText = "关闭"
                };
                await dlg.ShowAsync();
            }
        }

        /// <summary>
        /// 本端撤回成功后的文本回填：暂存区内，或本人 2 分钟内发送的文本消息，
        /// 且输入框为空时，把原消息恢复到 TextBox_InputMessage 并恢复其原有引用。
        /// 多人群管理员不限撤回时长，但管理员撤回他人消息或撤回自己超过 2 分钟的消息不回填。
        /// </summary>
        private void RestoreRecalledTextToInput(Class_ChatMessage msg)
        {
            if (msg == null) return;
            if (!string.Equals(msg.MessageType, "Text", StringComparison.Ordinal)) return;
            if (!string.IsNullOrWhiteSpace(TextBox_InputMessage.Text)) return;

            if (!msg.IsStaged)
            {
                if (!string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase)) return;
                // 服务端普通用户撤回时限 120 秒；管理员撤回自己的超 2 分钟消息同样不回填
                if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - msg.MessageSentUtc > 120) return;
            }

            var originalText = msg.MessageContentJson ?? msg.DisplayContent ?? "";
            if (string.IsNullOrEmpty(originalText)) return;

            TextBox_InputMessage.Text = originalText;
            TextBox_InputMessage.Select(originalText.Length, 0);

            _quoteTargetMessageId = string.IsNullOrEmpty(msg.MessageQuoteMessageId) ? null : msg.MessageQuoteMessageId;
            UpdateInputQuoteBar();
            TextBox_InputMessage.Focus(FocusState.Programmatic);
        }

        private async void Avatar_Click(object sender, RoutedEventArgs e)
        {
            var userId = (sender as Button)?.Tag as string;
            if (string.IsNullOrEmpty(userId) || userId == "system") return;
            // 用 Sheet 打开成员资料，保留当前聊天页与可能打开的 SideView
            await Sheet.ShowSheetAsync(typeof(ContactDetailView), userId);
        }

        private async void MenuFlyout_Copy_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;

            if (msg.StagedLocalFile != null)
            {
                var stagedFile = msg.StagedLocalFile;
                var stagedDp = new DataPackage();
                stagedDp.SetStorageItems(new IStorageItem[] { stagedFile });
                if (IsPhotoFile(stagedFile))
                {
                    try { stagedDp.SetBitmap(RandomAccessStreamReference.CreateFromFile(stagedFile)); } catch { }
                }
                Clipboard.SetContent(stagedDp);
                return;
            }

            // 图片/文件消息：把原始文件放进剪贴板（图片再额外提供位图），
            // 而不是复制 "[图片]" / "[文件]" 这类占位文本。
            // Photo 消息未走 SetupFileDisplay，FileEntries 可能为空，这里直接从消息内容再解析一次。
            var entries = msg.FileEntries;
            if (entries == null || entries.Count == 0)
                entries = CloudFileService.ParseEntries(msg.MessageContentJson);
            var fileId = entries?.FirstOrDefault()?.FileId;
            if (!string.IsNullOrEmpty(fileId))
            {
                var file = CloudFileService.GetLocalFile(fileId) ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                if (file != null)
                {
                    var dp = new DataPackage();
                    dp.SetStorageItems(new IStorageItem[] { file });
                    if (IsPhotoFile(file))
                    {
                        // 位图格式让画图 / 其它聊天框可以直接粘贴出图片
                        try { dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file)); }
                        catch { }
                    }
                    Clipboard.SetContent(dp);
                    return;
                }
                // 本地尚无副本（未下载）：不隐式触发下载，回退为占位文本
            }

            var text = msg.DisplayContent;
            if (string.IsNullOrEmpty(text)) return;
            var dataPackage = new DataPackage();
            dataPackage.SetText(text);
            Clipboard.SetContent(dataPackage);
        }

        private async void MenuFlyout_Tickle_Click(object sender, RoutedEventArgs e)
        {
            var targetUserId = (sender as MenuFlyoutItem)?.Tag as string;
            if (string.IsNullOrEmpty(targetUserId)) return;
            var optimisticId = Guid.NewGuid().ToString();
            var optimisticUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var (success, _) = await SendMessageAsync("Tickle", targetUserId, optimisticId, optimisticUtc);
            var msg = new Class_ChatMessage
            {
                MessageId = optimisticId,
                MessageSentUtc = optimisticUtc,
                FromUserId = _currentUserId,
                ToChatGroupId = thisChatId,
                MessageType = "Tickle",
                MessageContentJson = targetUserId,
                MessageStatus = success ? "sent" : "failed"
            };
            UpdateMessageDisplay(msg);
            InsertNormalMessageSorted(msg);
            RefreshMessageTimesAndAvatars();
            RequestScrollToBottom(smooth: true);
        }

        private async void MenuFlyout_RecallOther_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer || msg.IsStaged || msg.IsRecalled || msg.IsDeleted) return;

            // 群主/管理员撤回他人消息前二次确认（不设置 accent 样式，默认焦点在取消）
            var confirmDlg = new ContentDialog
            {
                Title = "撤回消息",
                //Content = "确定撤回？",
                PrimaryButtonText = "撤回",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await confirmDlg.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            await HandleRecallMenuClickAsync(msgId);
        }

        private async void MenuFlyout_Delete_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;
            if (msg.IsStaged)
            {
                // 暂存项的撤回与删除同语义：仅本地移除，不弹框、不通知服务端、不写墓碑
                RemoveStagedItem(msg);
                return;
            }

            var dlg = new ContentDialog
            {
                Title = "删除消息",
                //Content = "将删除聊天内容",
                CloseButtonText = "取消",
                PrimaryButtonText = "删除",
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await dlg.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            _locallyDeletedIds.Add(msg.MessageId ?? "");
            _messages.Remove(msg);
            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();

            // 纯客户端删除：把内存缓存中的该消息标记为 deleted 并写回本地 .dpapi，
            // 否则重启后（或页面重建、服务端推送时）消息会重新出现。不通知服务端。
            try
            {
                var navPageDel = GetNavPage();
                if (navPageDel != null)
                    await navPageDel.MarkMessageDeletedAsync(thisChatId, msg.MessageId);
            }
            catch (Exception exDel) { Debug.WriteLine("Delete message persist error: " + exDel); }
        }

        // ===== 多选态：只负责选择，离开页面或点「取消」即关闭 =====
        private bool _isSelectionMode;

        private void MenuFlyout_Select_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as FrameworkElement)?.Tag as string;
            if (_isSelectionMode)
            {
                var msg = FindMessageById(msgId);
                if (msg != null && !msg.IsSpacer && !ChatContent_ListView.SelectedItems.Contains(msg))
                    ChatContent_ListView.SelectedItems.Add(msg);
                return;
            }
            EnterSelectionMode(msgId);
        }

        private void EnterSelectionMode(string currentMessageId)
        {
            if (_isSelectionMode) return;
            _isSelectionMode = true;
            ChatContent_ListView.SelectionMode = ListViewSelectionMode.Multiple;
            ChatContent_ListView.IsMultiSelectCheckBoxEnabled = true;
            ChatContent_ListView.IsItemClickEnabled = false;
            ChatContent_ListView.SelectedItems.Clear();
            Grid_SendMessage.Visibility = Visibility.Collapsed;
            Grid_SelectAndForward.Visibility = Visibility.Visible;

            var msg = FindMessageById(currentMessageId);
            if (msg != null && !msg.IsSpacer)
                ChatContent_ListView.SelectedItems.Add(msg);
            UpdateBottomSpacer();
        }

        private void ExitSelectionMode()
        {
            if (!_isSelectionMode && ChatContent_ListView.SelectionMode == ListViewSelectionMode.None) return;
            _isSelectionMode = false;
            ChatContent_ListView.SelectionMode = ListViewSelectionMode.None;
            ChatContent_ListView.IsMultiSelectCheckBoxEnabled = false;
            ChatContent_ListView.IsItemClickEnabled = false;
            //ChatContent_ListView.SelectedItems.Clear();
            Grid_SendMessage.Visibility = Visibility.Visible;
            Grid_SelectAndForward.Visibility = Visibility.Collapsed;
            UpdateBottomSpacer();
        }

        private void Button_CancelSelection_Click(object sender, RoutedEventArgs e) => ExitSelectionMode();

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            ExitSelectionMode();
            base.OnNavigatedFrom(e);
        }

        private List<Class_ChatMessage> GetSelectedMessages()
        {
            return ChatContent_ListView.SelectedItems
                .OfType<Class_ChatMessage>()
                .Where(m => m != null && !m.IsSpacer)
                .OrderBy(m => m.MessageSentUtc)
                .ToList();
        }

        private async void Button_DeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            var selected = GetSelectedMessages();
            if (selected.Count == 0) return;

            var dlg = new ContentDialog
            {
                Title = "删除消息",
                //Content = "将删除聊天内容",
                CloseButtonText = "取消",
                PrimaryButtonText = "删除",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            var ids = new List<string>();
            foreach (var msg in selected)
            {
                if (msg.IsStaged)
                {
                    RemoveStagedItem(msg);
                    continue;
                }
                _locallyDeletedIds.Add(msg.MessageId ?? "");
                _messages.Remove(msg);
                if (!string.IsNullOrEmpty(msg.MessageId)) ids.Add(msg.MessageId);
            }
            ExitSelectionMode();
            RefreshQuoteDisplays();
            RefreshMessageTimesAndAvatars();
            MessageToastService.RemoveToastsForMessages(ids);
            try
            {
                var navPageDel = GetNavPage();
                if (navPageDel != null)
                    foreach (var id in ids)
                        await navPageDel.MarkMessageDeletedAsync(thisChatId, id);
            }
            catch (Exception exDel) { Debug.WriteLine("Delete selected messages persist error: " + exDel); }
        }

        private async void Button_ForwardOneByOne_Click(object sender, RoutedEventArgs e) => await StartForwardAsync(false);

        private async void Button_ForwardCombined_Click(object sender, RoutedEventArgs e) => await StartForwardAsync(true);

        private async Task StartForwardAsync(bool combined)
        {
            var selected = GetSelectedMessages();
            if (selected.Count == 0) return;
            ExitSelectionMode();
            await Sheet.ShowSheetAsync(typeof(SelectShareDestination), new SelectShareDestinationArgs
            {
                Messages = selected,
                Combined = combined,
                SourceChatId = thisChatId
            });
        }

        private void Button_ChatHistory_Click(object sender, RoutedEventArgs e)
        {
            if (_isSelectionMode) return;
            var msgId = (sender as FrameworkElement)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer || msg.MessageType != "ChatHistory") return;
            var items = ChatHistoryHelper.Parse(msg.MessageContentJson);
            if (items.Count == 0) return;
            _ = Sheet.ShowSheetAsync(typeof(CombinedChatContentView), new CombinedChatContentViewArgs
            {
                Title = ChatHistoryHelper.BuildTitle(items, GetSenderName, thisChatId),
                Messages = items,
                Depth = 0
            });
        }

        // ===== 暂存区 =====
        private void AddToStagedArea(Class_ChatMessage msg)
        {
            if (msg == null) return;
            msg.IsStaged = true;
            if (!_stagedItems.Contains(msg)) _stagedItems.Add(msg);
            if (!_messages.Contains(msg))
                _messages.Insert(GetSpacerInsertIndex(), msg);
            RefreshMessageTimesAndAvatars();
            RequestScrollToBottom(smooth: true);
        }

        /// <summary>暂存项的撤回/删除共用：仅本地删除，不弹框、不发服务端请求、不改状态。</summary>
        private void RemoveStagedItem(Class_ChatMessage msg)
        {
            if (msg == null) return;
            _stagedItems.Remove(msg);
            _messages.Remove(msg);
            RefreshMessageTimesAndAvatars();
        }

        private async Task<Class_ChatMessage> BuildStagedFileItemAsync(StorageFile file, string messageType)
        {
            if (file == null) return null;
            var props = await file.GetBasicPropertiesAsync();
            var entry = new Class_FileInMessage
            {
                FileName = file.Name,
                FileType = CloudFileService.GetExtension(file.Name, file.FileType),
                FileSize = (long)props.Size,
                FileId = string.Empty
            };
            var contentJson = CloudFileService.SerializeEntries(new List<Class_FileInMessage> { entry });
            var msg = new Class_ChatMessage
            {
                MessageId = "__staged__" + Guid.NewGuid().ToString("N"),
                FromUserId = _currentUserId,
                ToChatGroupId = thisChatId,
                MessageType = messageType,
                MessageContentJson = contentJson,
                MessageStatus = "sent",
                ReadMembers = JsonSerializer.Serialize(new List<string> { _currentUserId }),
                IsStaged = true,
                StagedLocalFile = file,
                FileEntries = new List<Class_FileInMessage> { entry }
            };
            UpdateMessageDisplay(msg);
            if (string.Equals(messageType, "Photo", StringComparison.OrdinalIgnoreCase))
            {
                try { await SetPhotoFromFileAsync(msg, file); } catch { }
            }
            return msg;
        }

        private async void Button_SendMessage_Click(Microsoft.UI.Xaml.Controls.SplitButton sender, Microsoft.UI.Xaml.Controls.SplitButtonClickEventArgs args)
        {
            await FlushAndSendAsync();
        }

        /// <summary>点「发送」/ Enter：先按顺序发送暂存区（时间取发送时），最后发送输入框内的文字。</summary>
        private async Task FlushAndSendAsync()
        {
            if (_isSendingBatch) return;
            _isSendingBatch = true;
            try
            {
                // 点击瞬间捕获并清空输入框，避免暂存文件上传期间新输入的文字被误发
                var pendingText = TextBox_InputMessage.Text?.Trim();
                var pendingQuoteId = string.IsNullOrEmpty(pendingText) ? null : _quoteTargetMessageId;
                if (!string.IsNullOrEmpty(pendingText))
                {
                    TextBox_InputMessage.Text = "";
                    // 引用随本次输入框文本消费；暂存文件/图片不携带引用
                    _quoteTargetMessageId = null;
                    UpdateInputQuoteBar();
                }

                // 1. 先发送暂存区内容
                var snapshot = _stagedItems.ToList();
                foreach (var staged in snapshot)
                {
                    _stagedItems.Remove(staged);
                    try { await SendStagedItemNowAsync(staged); }
                    catch (Exception exItem)
                    {
                        Debug.WriteLine("Flush staged item error: " + exItem);
                        AddFailedHint(staged);
                    }
                }
                RefreshMessageTimesAndAvatars();

                // 2. 最后发送文本框内的文字
                if (!string.IsNullOrEmpty(pendingText))
                {
                    var textItem = new Class_ChatMessage
                    {
                        MessageType = "Text",
                        MessageContentJson = pendingText,
                        MessageQuoteMessageId = pendingQuoteId ?? ""
                    };
                    try { await SendStagedItemNowAsync(textItem); }
                    catch (Exception exText)
                    {
                        Debug.WriteLine("Flush input text error: " + exText);
                        AddFailedHint(textItem);
                    }
                }
            }
            finally
            {
                _isSendingBatch = false;
                RefreshMessageTimesAndAvatars();
                // 批发送结束后只兜底一次平滑到底（同帧合并，不重复打断动画）；仅在贴底附近时回底
                RequestScrollToBottom(smooth: true);
            }
        }

        /// <summary>把一条待发送项转成正式乐观消息发出；本地文件先上传再 send，时间戳取发送时刻。</summary>
        private async Task SendStagedItemNowAsync(Class_ChatMessage item)
        {
            if (item == null) return;
            item.MessageId = Guid.NewGuid().ToString("D");
            item.MessageSentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            item.FromUserId = _currentUserId;
            item.ToChatGroupId = thisChatId;
            item.MessageStatus = "sent";
            item.ReadMembers = JsonSerializer.Serialize(new List<string> { _currentUserId });
            item.IsStaged = false;
            var localFile = item.StagedLocalFile;
            item.StagedLocalFile = null;

            // 若该项原本作为暂存项在列表中，先从原位置移除再按时间插入正式区，避免同一引用重复出现在列表里
            _messages.Remove(item);
            UpdateMessageDisplay(item);
            InsertNormalMessageSorted(item);
            RefreshMessageTimesAndAvatars();
            // 乐观消息插入后只发一次平滑到底请求（与底栏高度变化的请求同帧合并），遵循 _isNearBottom 且不做 Leading 强拉
            RequestScrollToBottom(smooth: true);

            // 文本等非文件类消息直接发送
            if (localFile == null)
            {
                var type = string.IsNullOrEmpty(item.MessageType) ? "Text" : item.MessageType;
                var (okText, serverTextId) = await SendMessageAsync(type, item.MessageContentJson ?? "", item.MessageId, item.MessageSentUtc, item.MessageQuoteMessageId);
                if (okText && !string.IsNullOrEmpty(serverTextId))
                    item.MessageId = serverTextId;
                else
                    AddFailedHint(item);
                RefreshMessageTimesAndAvatars();
                return;
            }

            try
            {
                var props = await localFile.GetBasicPropertiesAsync();
                var entry = new Class_FileInMessage
                {
                    FileName = localFile.Name,
                    FileType = CloudFileService.GetExtension(localFile.Name, localFile.FileType),
                    FileSize = (long)props.Size,
                    FileId = string.Empty
                };

                var (prepOk, fileId) = await CloudFileService.PrepareUploadAsync(entry.FileName, entry.FileType, entry.FileSize);
                if (!prepOk || string.IsNullOrEmpty(fileId))
                {
                    AddFailedHint(item);
                    RefreshMessageTimesAndAvatars();
                    return;
                }

                entry.FileId = fileId;
                item.FileEntries = new List<Class_FileInMessage> { entry };
                item.FileId = fileId;
                CloudFileService.RegisterLocalFile(fileId, localFile);
                var contentJson = CloudFileService.SerializeEntries(new List<Class_FileInMessage> { entry });
                item.MessageContentJson = contentJson;

                // 文件类气泡有进度条，上传期间展示进度；图片气泡无进度条，仅后台上报
                if (item.IsFileType)
                {
                    item.IsUploading = true;
                    item.UploadProgress = 0;
                }

                var progress = new Progress<double>(p => item.UploadProgress = p);
                var (uploadOk, _) = await CloudFileService.UploadAsync(localFile, fileId, progress);
                item.IsUploading = false;
                if (!uploadOk)
                {
                    AddFailedHint(item);
                    RefreshMessageTimesAndAvatars();
                    return;
                }

                await CloudFileService.SetDownloadRecordAsync(fileId, localFile, entry.FileSize);
                if (item.IsFileType) item.IsFileDownloaded = true;

                var (success, serverMsgId) = await SendMessageAsync(item.MessageType, contentJson, item.MessageId, item.MessageSentUtc);
                if (success && !string.IsNullOrEmpty(serverMsgId))
                    item.MessageId = serverMsgId;
                else
                    AddFailedHint(item);
            }
            catch (OperationCanceledException)
            {
                // 用户取消上传：移除乐观消息，不标记失败
                item.IsUploading = false;
                _messages.Remove(item);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SendStagedItemNowAsync file error: " + ex);
                item.IsUploading = false;
                AddFailedHint(item);
            }
            RefreshMessageTimesAndAvatars();
        }

        private async void Button_SendPhoto_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.ViewMode = PickerViewMode.Thumbnail;
            foreach (var ext in PhotoExtensions) picker.FileTypeFilter.Add(ext);

            IReadOnlyList<StorageFile> files = null;
            try { files = await picker.PickMultipleFilesAsync(); } catch { return; }
            if (files == null || files.Count == 0) return;

            foreach (var file in files)
            {
                if (file == null) continue;
                try
                {
                    var item = await BuildStagedFileItemAsync(file, "Photo");
                    if (item != null) AddToStagedArea(item);
                }
                catch (Exception ex) { Debug.WriteLine("Stage photo error: " + ex); }
            }
            TextBox_InputMessage.Focus(FocusState.Programmatic);
        }

        private async void Button_SendFile_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.ViewMode = PickerViewMode.List;
            picker.FileTypeFilter.Add("*");

            IReadOnlyList<StorageFile> files = null;
            try { files = await picker.PickMultipleFilesAsync(); } catch { return; }
            if (files == null || files.Count == 0) return;

            foreach (var file in files)
            {
                if (file == null) continue;
                try
                {
                    var item = await BuildStagedFileItemAsync(file, "File");
                    if (item != null) AddToStagedArea(item);
                }
                catch (Exception ex) { Debug.WriteLine("Stage file error: " + ex); }
            }
            TextBox_InputMessage.Focus(FocusState.Programmatic);
        }

        /// <summary>失败提示合并到原消息气泡 item：不再插入独立 hint 行，由气泡下方 IsFailed 红字显示「发送失败」。</summary>
        private void AddFailedHint(Class_ChatMessage optimisticMsg)
        {
            if (optimisticMsg == null) return;
            optimisticMsg.IsFailedHint = false;
            optimisticMsg.MessageStatus = "failed";
            if (!_messages.Contains(optimisticMsg))
                InsertNormalMessageSorted(optimisticMsg);
            UpdateMessageDisplay(optimisticMsg);
            RefreshMessageTimesAndAvatars();
            RequestScrollToBottom(smooth: true);
        }

        // 文件气泡菜单（Button.Flyout 左键弹出）：下载 / 打开文件夹 / 重新下载。
        // 菜单项在 XAML 里直接带 Tag={x:Bind MessageId}（与「复制/删除」菜单项同一模式）。
        private async void Button_FileBubble_Click(object sender, RoutedEventArgs e)
        {
            Class_ChatMessage msg = null;
            try
            {
                string action = (sender as MenuFlyoutItem)?.Text;
                var msgId = (sender as FrameworkElement)?.Tag as string;
                msg = _messages.FirstOrDefault(m => string.Equals(m.MessageId, msgId, StringComparison.OrdinalIgnoreCase));
                // 图片消息的 FileEntries 可能为空，另存为内部直接从 MessageContentJson 解析
                if (action == "另存为")
                {
                    await FileSaveAsHelper.SaveAsync(msg);
                    return;
                }
                if (msg == null) return;

                // 图片消息未走 SetupFileDisplay，FileEntries 可能为空，统一从 MessageContentJson 兜底解析
                var entries = msg.FileEntries;
                if (entries == null || entries.Count == 0)
                    entries = CloudFileService.ParseEntries(msg.MessageContentJson);
                var entry = entries?.FirstOrDefault();
                if (entry == null || string.IsNullOrEmpty(entry.FileId)) return;
                var fileId = entry.FileId;

                // 「取消」在 IsBusy 早退之前处理：中止进行中的上传/下载，进度条由各流程自行收尾
                if (action == "取消")
                {
                    CloudFileService.CancelTransfer(fileId);
                    return;
                }
                if (msg.IsBusy) return;

                // 图片气泡右键「重新下载」：强制重新下载并恢复 Photos 缓存，成功后刷新气泡图片
                if (msg.IsPhotoType && action == "重新下载")
                {
                    msg.IsDownloading = true;
                    msg.DownloadProgress = 0;
                    try
                    {
                        await PhotoCacheHelper.LoadPhotoAsync(msg, PhotoLoadMode.ForceRedownload);
                    }
                    finally
                    {
                        msg.IsDownloading = false;
                        msg.HasPhotoDownloadHistory = CloudFileService.HasEverDownloaded(fileId);
                    }
                    return;
                }

                if (action == "打开文件夹")
                {
                    // 记录失效（本地文件被删/权限过期）则清掉状态，回退为未下载，不强行下载
                    if (await CloudFileService.OpenContainingFolderAsync(fileId)) return;
                    CloudFileService.ClearDownloadRecord(fileId);
                    msg.IsFileDownloaded = false;
                    return;
                }

                if (action == "重新下载")
                {
                    // 删除 DownloadedFiles 里的旧副本并清索引，强制重新下载
                    await CloudFileService.DeleteIndexedFileAsync(fileId);
                    msg.IsFileDownloaded = false;
                }
                else if (msg.IsFileDownloaded)
                {
                    // 「下载」但已存在本地副本：无需重复下载
                    return;
                }

                msg.IsDownloading = true;
                msg.DownloadProgress = 0;
                var progress = new Progress<double>(p => msg.DownloadProgress = p);
                var (ok, tempFile, serverName, serverType, serverSize) = await CloudFileService.DownloadToTempFileAsync(fileId, progress);
                if (!ok || tempFile == null) return;

                // 落位到 Photos（图片）或 Downloads（其他文件），重名自动改为 name(1).ext 并写索引
                var displayName = !string.IsNullOrEmpty(serverName) ? serverName : (!string.IsNullOrEmpty(entry.FileName) ? entry.FileName : "download");
                var saved = await CloudFileService.SaveDownloadedFileAsync(tempFile, fileId, displayName, serverType, serverSize > 0 ? serverSize : entry.FileSize);
                if (saved == null) return; // 落位失败，保持未下载状态，下次点击重试

                msg.IsFileDownloaded = true;
            }
            catch (Exception ex) { Debug.WriteLine("Button_FileBubble_Click error: " + ex); }
            finally { if (msg != null) msg.IsDownloading = false; }
        }

        // ===== 拖拽 =====
        // 外部文件拖入消息列表 / 输入框 / 加号按钮：多文件按顺序全部放入暂存区；
        // 扩展名命中「图片」选择框的类型暂存为图片，其余暂存为文件
        private void ChatFile_DragOver(object sender, DragEventArgs e)
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.Handled = true;
        }

        private async void ChatFile_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var items = await e.DataView.GetStorageItemsAsync();
                var files = items?.OfType<StorageFile>().ToList();
                if (files == null || files.Count == 0) return;

                foreach (var file in files)
                {
                    if (file == null) continue;
                    try
                    {
                        var item = await BuildStagedFileItemAsync(file, IsPhotoFile(file) ? "Photo" : "File");
                        if (item != null) AddToStagedArea(item);
                    }
                    catch (Exception exFile) { Debug.WriteLine("Stage dropped file error: " + exFile); }
                }
                TextBox_InputMessage.Focus(FocusState.Programmatic);
            }
            catch (Exception ex) { Debug.WriteLine("ChatFile_Drop error: " + ex); }
            finally { deferral.Complete(); }
        }

        // 文件/图片气泡按钮拖出：提供源文件（暂存本地文件 -> 内存缓存 -> 索引/FAL -> 失败则不提供）
        private async void Bubble_DragStarting(UIElement sender, DragStartingEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var msgId = (sender as FrameworkElement)?.Tag as string;
                var msg = _messages.FirstOrDefault(m => string.Equals(m.MessageId, msgId, StringComparison.OrdinalIgnoreCase));
                if (msg == null) return;
                var file = msg.StagedLocalFile;
                if (file == null)
                {
                    var fileId = msg.FileEntries?.FirstOrDefault()?.FileId;
                    if (string.IsNullOrEmpty(fileId)) return;
                    file = CloudFileService.GetLocalFile(fileId) ?? await CloudFileService.GetDownloadedFileAsync(fileId);
                }
                if (file == null) return;
                args.Data.SetStorageItems(new IStorageItem[] { file });
                args.AllowedOperations = DataPackageOperation.Copy;
            }
            catch (Exception ex) { Debug.WriteLine("Bubble_DragStarting error: " + ex); }
            finally { deferral.Complete(); }
        }

        private void TextBox_InputMessage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.V)
            {
                var ctrlForPaste = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (ctrlForPaste)
                {
                    DataPackageView view = null;
                    try { view = Clipboard.GetContent(); } catch { }
                    bool hasFiles = view?.Contains(StandardDataFormats.StorageItems) ?? false;
                    bool hasBitmap = view?.Contains(StandardDataFormats.Bitmap) ?? false;
                    // 剪贴板是文件或图片时拦截默认粘贴转去暂存；纯文本不置 Handled，走原生粘贴
                    if (hasFiles || hasBitmap)
                    {
                        e.Handled = true;
                        _ = PasteClipboardToStagingAsync(view, hasFiles, hasBitmap);
                        return;
                    }
                }
            }

            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                var ControlDown = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var ShiftDown = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (ControlDown)
                {
                    e.Handled = true;
                    ApplyInputKeyAction(GeneralSettings.ControlEnterAction);
                }
                else if (ShiftDown)
                {
                    e.Handled = true;
                    ApplyInputKeyAction(GeneralSettings.ShiftEnterAction);
                }
                else
                {
                    e.Handled = true;
                    ApplyInputKeyAction(GeneralSettings.EnterAction);
                }
            }
        }

        // 0 = 换行，1 = 发送，2 = 暂存发送
        private void ApplyInputKeyAction(int action)
        {
            switch (action)
            {
                case 0:
                    TextBox_InputMessage.Text += "\n";
                    TextBox_InputMessage.Select(TextBox_InputMessage.Text.Length, 0);
                    break;
                case 1:
                    _ = FlushAndSendAsync();
                    break;
                case 2:
                    StageInputText();
                    break;
            }
        }

        // Ctrl+V 剪贴板图片/文件暂存：StorageItems 优先，其次 Bitmap；位图落盘为 Photos 下 PNG 文件后走现有暂存链路
        private async Task PasteClipboardToStagingAsync(DataPackageView view, bool hasFiles, bool hasBitmap)
        {
            try
            {
                bool stagedAny = false;
                if (hasFiles)
                {
                    try
                    {
                        var items = await view.GetStorageItemsAsync();
                        foreach (var item in items ?? Array.Empty<IStorageItem>())
                        {
                            if (item is StorageFile file)
                            {
                                try
                                {
                                    var staged = await BuildStagedFileItemAsync(file, IsPhotoFile(file) ? "Photo" : "File");
                                    if (staged != null) { AddToStagedArea(staged); stagedAny = true; }
                                }
                                catch (Exception exFile) { Debug.WriteLine("Paste stage file error: " + exFile); }
                            }
                        }
                    }
                    catch (Exception exItems) { Debug.WriteLine("Paste GetStorageItems error: " + exItems); }
                }

                // 剪贴板只有位图，或文件列表里没有可暂存的 StorageFile 时，尝试按位图处理
                if (hasBitmap && (!hasFiles || !stagedAny))
                {
                    try
                    {
                        var bitmapRef = await view.GetBitmapAsync();
                        if (bitmapRef != null)
                        {
                            var folder = await CloudFileService.GetPhotosFolderAsync();
                            if (folder == null)
                                folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("Photos", CreationCollisionOption.OpenIfExists);
                            string fileName = $"Pasted_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                            var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName);
                            try
                            {
                                using (var input = await bitmapRef.OpenReadAsync())
                                {
                                    var decoder = await BitmapDecoder.CreateAsync(input);
                                    using (var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied))
                                    using (var output = await file.OpenAsync(FileAccessMode.ReadWrite))
                                    {
                                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                                        encoder.SetSoftwareBitmap(softwareBitmap);
                                        await encoder.FlushAsync();
                                    }
                                }

                                var staged = await BuildStagedFileItemAsync(file, "Photo");
                                if (staged != null)
                                {
                                    AddToStagedArea(staged);
                                    stagedAny = true;
                                }
                            }
                            catch
                            {
                                // 编码或暂存失败时清理刚创建的空文件，避免 Photos 留下垃圾
                                try { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                                throw;
                            }
                        }
                    }
                    catch (Exception exBitmap) { Debug.WriteLine("Paste bitmap error: " + exBitmap); }
                }
            }
            finally
            {
                TextBox_InputMessage.Focus(FocusState.Programmatic);
            }
        }

        private void ChatContent_ListView_Loaded(object sender, RoutedEventArgs e)
        {
            var scrollViewer = FindScrollViewer(ChatContent_ListView);
            if (scrollViewer != null)
            {
                scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
            }
        }

        private void ScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            UpdateBottomStateFromScroll(sender as ScrollViewer);
        }

        /// <summary>统一按离底 160px 阈值维护贴底状态、回底按钮显隐与标已读：&gt;= max-160 贴底（藏按钮并标已读），&lt; max-160 显示按钮。</summary>
        private void UpdateBottomStateFromScroll(ScrollViewer sv, bool checkRead = true)
        {
            if (sv == null) return;
            _isNearBottom = sv.VerticalOffset >= sv.ScrollableHeight - 160;
            if (ToBottomButton != null)
                ToBottomButton.Visibility = _isNearBottom ? Visibility.Collapsed : Visibility.Visible;
            if (checkRead && _isNearBottom)
                _ = MarkVisibleMessagesAsReadAsync();
        }

        private static ScrollViewer FindScrollViewer(DependencyObject parent)
        {
            if (parent == null) return null;
            var count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is ScrollViewer sv) return sv;
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }
        private void ChatContent_ListView_ItemClick(object sender, ItemClickEventArgs e) { }
        private async void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            SideView.Attach(SideViewHost);
            if (SideViewHost.IsSideViewOpen)
            {
                await SideViewHost.CloseSideViewAsync();
                return;
            }
            await SideView.ShowSideViewAsync(typeof(EditPages.ChatGroupSideDetailView), thisChatId, topMargin: 85, showCloseButton: false, goBackAfterClose: false);
        }
        private void Button_DelaySend_Click(object sender, RoutedEventArgs e)
        {
            // 「暂存发送」：把当前输入框里的消息放入暂存区，不立即发送
            StageInputText();
        }

        private void StageInputText()
        {
            var text = TextBox_InputMessage.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            TextBox_InputMessage.Text = "";

            var msg = new Class_ChatMessage
            {
                MessageId = "__staged__" + Guid.NewGuid().ToString("N"),
                FromUserId = _currentUserId,
                ToChatGroupId = thisChatId,
                MessageType = "Text",
                MessageContentJson = text,
                MessageQuoteMessageId = _quoteTargetMessageId ?? "",
                MessageStatus = "sent",
                ReadMembers = JsonSerializer.Serialize(new List<string> { _currentUserId }),
                IsStaged = true
            };
            // 暂存文本消费当前引用：之后发送该暂存文本时带上它自己的引用
            _quoteTargetMessageId = null;
            UpdateInputQuoteBar();
            UpdateMessageDisplay(msg);
            AddToStagedArea(msg);
        }
        private void Button_DynamicFontSize_Click(object sender, RoutedEventArgs e) { }

        private void ChatContent_ListView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var scrollViewer = FindScrollViewer(ChatContent_ListView);
            if (scrollViewer != null)
            {
                scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
                UpdateBottomStateFromScroll(scrollViewer, checkRead: false);
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double WindowWidth = Window.Current.Bounds.Width;
        }

        private void Button_Return_Click(object sender, RoutedEventArgs e)
        {
            TextBox_InputMessage.Text += "\n";
            TextBox_InputMessage.Select(TextBox_InputMessage.Text.Length, 0);
        }

        private async void Button_SendMessage2_Click(object sender, RoutedEventArgs e)
        {
            await FlushAndSendAsync();
        }

        private void ToBottomButton_Click(object sender, RoutedEventArgs e)
        {
            ToBottomButton.Visibility = Visibility.Collapsed;
            ScrollToBottomSmooth();
            _ = MarkReadAfterBottomClickAsync();
        }

        private async Task MarkReadAfterBottomClickAsync()
        {
            try
            {
                // 平滑回底过程中 ViewChanged 会自动藏按钮并标已读；这里兜底一次动画结束后的位置同步与标已读
                await Task.Delay(600);
                UpdateBottomStateFromScroll(FindScrollViewer(ChatContent_ListView));
            }
            catch { }
        }
    }

    internal class Class_ChatMessageDtoToSend
    {
        public string MessageId { get; set; }
        public long MessageSentUtc { get; set; }
        public string ToChatGroupId { get; set; }
        public string MessageType { get; set; }
        public string MessageContent { get; set; }
        public string MessageQuoteMessageId { get; set; }
        public string MessageStatus { get; set; }
        public string ReadMembers { get; set; }
    }
}
