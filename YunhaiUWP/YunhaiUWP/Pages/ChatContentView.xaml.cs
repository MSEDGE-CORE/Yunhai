using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages
{
    public sealed partial class ChatContentView : Page
    {
        public string thisChatId = "";
        public Class_ChatGroupInfo thisChatInfo;
        private ObservableCollection<Class_ChatMessage> _messages = new ObservableCollection<Class_ChatMessage>();
        private string _currentUserId;
        private Dictionary<string, string> _userNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _isLoadingHistory;
        private HashSet<string> _readMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HttpClientHandler _httpHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };

        public ChatContentView()
        {
            this.InitializeComponent();
            ChatContent_ListView.ItemsSource = _messages;
        }

        public async void LoadChatContent(string id)
        {
            thisChatInfo = (Application.Current as App)?.ChatGroupInfo?.FirstOrDefault(x => x.ChatId == id);
            thisChatId = id;
            _currentUserId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? "";

            if (thisChatInfo != null)
                TitleText.Text = thisChatInfo.ChatName ?? id;
            else
                TitleText.Text = id;

            BuildUserNameCache();
            await LoadMessagesAsync();
            await MarkVisibleMessagesAsReadAsync();
        }

        public void RefreshChatContent()
        {
            BuildUserNameCache();
            foreach (var msg in _messages)
                UpdateMessageDisplay(msg);
        }

        public void OnNewMessagesReceived(List<Class_ChatMessage> newMsgs)
        {
            foreach (var msg in newMsgs)
            {
                if (msg.MessageStatus == "deleted") continue;
                var existing = _messages.FirstOrDefault(m => string.Equals(m.MessageId, msg.MessageId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.MessageStatus = msg.MessageStatus;
                    existing.ReadMembers = msg.ReadMembers;
                    existing.MessageContentJson = msg.MessageContentJson;
                    existing.MessageType = msg.MessageType;
                    UpdateMessageDisplay(existing);
                }
                else
                {
                    UpdateMessageDisplay(msg);
                    _messages.Add(msg);
                }
            }
            if (_messages.Count > 0)
                ChatContent_ListView.ScrollIntoView(_messages[_messages.Count - 1]);

            _ = MarkVisibleMessagesAsReadAsync();
        }

        public int TryGoBack() => 1;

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
                        _userNameCache[c.ContactId] = c.DisplayName ?? c.ContactName ?? c.ContactId;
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
            msg.SenderName = GetSenderName(msg.FromUserId);
            msg.IsFromSelf = string.Equals(msg.FromUserId, _currentUserId, StringComparison.OrdinalIgnoreCase);

            if (msg.MessageStatus == "recalled")
            {
                msg.DisplayContent = "";
            }
            else
            {
                switch (msg.MessageType)
                {
                    case "Text":
                        msg.DisplayContent = msg.MessageContentJson ?? "";
                        break;
                    case "DynamicFontSizeText":
                        try
                        {
                            var parts = JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(msg.MessageContentJson ?? "[]");
                            msg.DisplayContent = parts != null ? string.Join("\n", parts.Select(p => p.Text)) : "[动态字号文本]";
                        }
                        catch { msg.DisplayContent = msg.MessageContentJson ?? ""; }
                        break;
                    case "Photo":
                        msg.DisplayContent = "[图片]";
                        break;
                    case "File":
                    case "Voice":
                    case "VideoCall":
                    case "VoiceCall":
                        msg.DisplayContent = $"[{msg.MessageType}]";
                        break;
                    case "MultiFiles":
                        msg.DisplayContent = "[多文件]";
                        break;
                    case "Group":
                        msg.DisplayContent = "[群组消息]";
                        break;
                    case "ChatHistory":
                        msg.DisplayContent = "[聊天记录]";
                        break;
                    case "GroupNotice":
                        msg.DisplayContent = "[群公告]";
                        break;
                    default:
                        msg.DisplayContent = msg.MessageContentJson ?? "";
                        break;
                }
            }

            msg.DisplayTime = FormatMessageTime(msg.MessageSentUtc);
        }

        private static string FormatMessageTime(long utcSeconds)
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
            if (msg.MessageStatus == "recalled" || msg.MessageStatus == "deleted") return false;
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
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:5001";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:5001";
            if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return server;
        }

        private async Task MarkVisibleMessagesAsReadAsync()
        {
            var unreadMsgs = _messages.Where(m => IsMessageUnreadForMe(m) && !_readMessageIds.Contains(m.MessageId)).ToList();
            if (unreadMsgs.Count == 0) return;

            foreach (var msg in unreadMsgs)
                _readMessageIds.Add(msg.MessageId);

            var app = Application.Current as App;
            if (app?.CurrentUserInfo == null) return;

            string storedPwd = await GetStoredPasswordAsync();
            var server = GetServerUrl();
            if (server == null) return;

            using var http = new HttpClient(_httpHandler, disposeHandler: false);
            var url = server.TrimEnd('/') + "/api/setMessageRead";
            var userId = app.CurrentUserInfo.UserId ?? "";
            var camelCase = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

            int markCount = 0;
            foreach (var msg in unreadMsgs)
            {
                try
                {
                    var req = new { UserId = userId, Password = storedPwd, MessageId = msg.MessageId };
                    var json = JsonSerializer.Serialize(req, camelCase);
                    using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                    var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode) markCount++;
                }
                catch { }
            }

            if (markCount > 0)
            {
                var chatItem = app.ChatList.FirstOrDefault(c => c.ChatId == thisChatId);
                if (chatItem != null && chatItem.UnreadMsgCount > 0)
                {
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        chatItem.UnreadMsgCount = Math.Max(0, chatItem.UnreadMsgCount - markCount);
                    });
                }
            }
        }

        private async Task LoadMessagesAsync()
        {
            if (_isLoadingHistory) return;
            _isLoadingHistory = true;
            LoadingRing.IsActive = true;

            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return;

                string storedPwd = await GetStoredPasswordAsync();
                var server = GetServerUrl();
                if (server == null) return;

                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/getChatMessagesForGroup";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? "", Password = storedPwd, ChatGroupId = thisChatId, BeforeUtc = 0, Limit = 50 };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                List<ChatMessageForGroupDto> msgs;
                try { msgs = JsonSerializer.Deserialize<List<ChatMessageForGroupDto>>(respText) ?? new List<ChatMessageForGroupDto>(); }
                catch { return; }

                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    _messages.Clear();
                    foreach (var m in msgs)
                    {
                        var msg = new Class_ChatMessage
                        {
                            MessageId = m.MessageId ?? "",
                            MessageSentUtc = m.MessageSentUtc,
                            FromUserId = m.FromUserId ?? "",
                            ToChatGroupId = m.ToChatGroupId ?? "",
                            MessageType = m.MessageType ?? "Text",
                            MessageContentJson = m.MessageContent ?? "",
                            MessageQuoteMessageId = m.MessageQuoteMessageId ?? "",
                            MessageStatus = m.MessageStatus ?? "sent",
                            ReadMembers = m.ReadMembers ?? "[]",
                            ToGroupThreadId = m.ToGroupThreadId ?? ""
                        };
                        UpdateMessageDisplay(msg);
                        _messages.Add(msg);
                    }
                    if (_messages.Count > 0)
                        ChatContent_ListView.ScrollIntoView(_messages[_messages.Count - 1]);
                });
            }
            catch { }
            finally
            {
                _isLoadingHistory = false;
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    LoadingRing.IsActive = false;
                });
            }
        }

        private async Task<bool> SendTextMessageAsync(string text)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;

                string storedPwd = await GetStoredPasswordAsync();
                var server = GetServerUrl();
                if (server == null) return false;

                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/sendChatMessage";
                var readMembers = JsonSerializer.Serialize(new List<string> { _currentUserId });
                var req = new
                {
                    UserId = app.CurrentUserInfo.UserId ?? "",
                    Password = storedPwd,
                    Message = new Class_ChatMessageDtoToSend
                    {
                        ToChatGroupId = thisChatId,
                        MessageType = "Text",
                        MessageContent = text,
                        MessageStatus = "sent",
                        ReadMembers = readMembers
                    }
                };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch { return false; }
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

        private async void Button_SendMessage_Click(Microsoft.UI.Xaml.Controls.SplitButton sender, Microsoft.UI.Xaml.Controls.SplitButtonClickEventArgs args)
        {
            await DoSendTextAsync();
        }

        private async Task DoSendTextAsync()
        {
            var text = TextBox_InputMessage.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            TextBox_InputMessage.Text = "";

            var readMembers = JsonSerializer.Serialize(new List<string> { _currentUserId });
            var optimisticMsg = new Class_ChatMessage
            {
                MessageId = Guid.NewGuid().ToString("D"),
                MessageSentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                FromUserId = _currentUserId,
                ToChatGroupId = thisChatId,
                MessageType = "Text",
                MessageContentJson = text,
                MessageStatus = "sent",
                ReadMembers = readMembers
            };
            UpdateMessageDisplay(optimisticMsg);
            _messages.Add(optimisticMsg);
            ChatContent_ListView.ScrollIntoView(optimisticMsg);

            var success = await SendTextMessageAsync(text);
            if (!success)
            {
                optimisticMsg.MessageStatus = "failed";
                optimisticMsg.DisplayContent = text + " [发送失败]";
            }
        }

        private void TextBox_InputMessage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                var shiftDown = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (!shiftDown)
                {
                    e.Handled = true;
                    _ = DoSendTextAsync();
                }
            }
        }

        private void ChatContent_ListView_Loaded(object sender, RoutedEventArgs e) { }
        private void ChatContent_ListView_ItemClick(object sender, ItemClickEventArgs e) { }
        private void MoreButton_Click(object sender, RoutedEventArgs e) { }
        private void Button_SendFile_Click(object sender, RoutedEventArgs e) { }
        private void Button_SendPhoto_Click(object sender, RoutedEventArgs e) { }
        private void Button_DelaySend_Click(object sender, RoutedEventArgs e) { }
        private void Button_DynamicFontSize_Click(object sender, RoutedEventArgs e) { }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double WindowWidth = Window.Current.Bounds.Width;
        }
    }

    internal class ChatMessageForGroupDto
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
    }

    internal class Class_ChatMessageDtoToSend
    {
        public string ToChatGroupId { get; set; }
        public string MessageType { get; set; }
        public string MessageContent { get; set; }
        public string MessageStatus { get; set; }
        public string ReadMembers { get; set; }
    }
}
