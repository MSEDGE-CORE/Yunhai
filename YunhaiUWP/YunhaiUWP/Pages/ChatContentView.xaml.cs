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
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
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
        private Dictionary<string, BitmapImage> _userImageCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _readMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _locallyDeletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _isContactType;
        private bool _isActive;
        private Class_ChatMessage _spacerItem;
        private bool _isNearBottom = true;
        private static readonly HttpClientHandler _httpHandler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };

        public ChatContentView()
        {
            this.InitializeComponent();
            _spacerItem = new Class_ChatMessage { MessageId = "__spacer__", IsSpacer = true };
            _messages.Add(_spacerItem);
            ChatContent_ListView.ItemsSource = _messages;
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

            BuildUserNameCache();
            BuildUserImageCache();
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
        }

        public void OnNewMessagesReceived(List<Class_ChatMessage> newMsgs)
        {
            if (newMsgs == null || newMsgs.Count == 0) return;

            ApplyNickNamesFromMessages(newMsgs);

            foreach (var msg in newMsgs)
            {
                if (msg.MessageStatus == "deleted") continue;
                if (_locallyDeletedIds.Contains(msg.MessageId ?? "")) continue;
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
                    int spacerIdx = _messages.IndexOf(_spacerItem);
                    if (spacerIdx >= 0)
                        _messages.Insert(spacerIdx, msg);
                    else
                        _messages.Add(msg);
                }
            }

            ScrollToSpacer();

            _ = MarkVisibleMessagesAsReadAsync();
        }

        public void LoadInitialMessages(List<Class_ChatMessage> msgs)
        {
            if (msgs == null || msgs.Count == 0) return;
            _isNearBottom = true;
            _messages.Clear();
            ApplyNickNamesFromMessages(msgs);
            foreach (var msg in msgs)
            {
                if (msg.MessageStatus == "deleted") continue;
                if (_locallyDeletedIds.Contains(msg.MessageId ?? "")) continue;
                UpdateMessageDisplay(msg);
                _messages.Add(msg);
            }
            _messages.Add(_spacerItem);
            ScrollToSpacer();

            _ = MarkVisibleMessagesAsReadAsync();
        }

        public int TryGoBack() => 1;

        public void SetActive(bool active)
        {
            _isActive = active;
            if (active)
                _ = MarkVisibleMessagesAsReadAsync();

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
            foreach (var msg in _messages)
            {
                if (msg == null || string.IsNullOrEmpty(msg.FromUserId) || msg.IsSpacer || msg.IsFailedHint) continue;
                if (!string.IsNullOrEmpty(msg.FromUserNickName) && _userNameCache.ContainsKey(msg.FromUserId))
                {
                    var existing = _userNameCache[msg.FromUserId];
                    if (string.IsNullOrEmpty(existing) || existing == msg.FromUserId)
                        _userNameCache[msg.FromUserId] = msg.FromUserNickName;
                }
            }
        }

        internal void ApplyNickNamesFromMessages(List<Class_ChatMessage> msgs)
        {
            foreach (var msg in msgs)
            {
                if (msg == null || string.IsNullOrEmpty(msg.FromUserId) || string.IsNullOrEmpty(msg.FromUserNickName)) continue;
                if (!_userNameCache.ContainsKey(msg.FromUserId) || string.IsNullOrEmpty(_userNameCache[msg.FromUserId]) || _userNameCache[msg.FromUserId] == msg.FromUserId)
                    _userNameCache[msg.FromUserId] = msg.FromUserNickName;
                var hasRemark = false;
                var app = Application.Current as App;
                if (app?.ContactInfoList != null)
                {
                    var contact = app.ContactInfoList.FirstOrDefault(c => c.ContactId == msg.FromUserId);
                    hasRemark = contact != null && !string.IsNullOrEmpty(contact.RemarkForContact);
                }
                if (!hasRemark)
                    _userNameCache[msg.FromUserId] = msg.FromUserNickName;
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
            msg.ShowSenderName = !_isContactType;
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
                        _ = LoadPhotoImageAsync(msg);
                        break;
                    case "File":
                    case "Voice":
                    case "VideoCall":
                    case "VoiceCall":
                        msg.DisplayContent = $"[{msg.MessageType}]";
                        msg.PhotoImage = null;
                        break;
                    case "MultiFiles":
                        msg.DisplayContent = "[多文件]";
                        msg.PhotoImage = null;
                        break;
                    case "Group":
                        msg.DisplayContent = "[群组消息]";
                        msg.PhotoImage = null;
                        break;
                    case "ChatHistory":
                        msg.DisplayContent = "[聊天记录]";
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

            msg.DisplayTime = FormatMessageTime(msg.MessageSentUtc);
        }

        private static async Task LoadPhotoImageAsync(Class_ChatMessage msg)
        {
            try
            {
                if (string.IsNullOrEmpty(msg.MessageContentJson)) return;
                var bytes = Convert.FromBase64String(msg.MessageContentJson);
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(stream);
                msg.PhotoImage = bmp;
            }
            catch { msg.PhotoImage = null; }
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
            if (msg.IsSpacer || msg.IsFailedHint || msg.MessageStatus == "recalled" || msg.MessageStatus == "deleted") return false;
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
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:68101";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:68101";
            if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return server;
        }

        private async Task MarkVisibleMessagesAsReadAsync()
        {
            if (!_isActive || ((FindScrollViewer(ChatContent_ListView) != null && FindScrollViewer(ChatContent_ListView).VerticalOffset <= FindScrollViewer(ChatContent_ListView).ScrollableHeight - 160))) return;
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

        private async Task<(bool success, string messageId)> SendMessageAsync(string messageType, string messageContent, string optimisticId, long optimisticUtc)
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

        private async Task<bool> RecallMessageAsync(string messageId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;

                string storedPwd = await GetStoredPasswordAsync();
                var server = GetServerUrl();
                if (server == null) return false;

                using var http = new HttpClient(_httpHandler, disposeHandler: false);
                var url = server.TrimEnd('/') + "/api/recallChatMessage";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? "", Password = storedPwd, MessageId = messageId };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(respText);
                return doc.RootElement.TryGetProperty("Success", out var succ) && succ.GetBoolean();
            }
            catch (Exception) { return false; }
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

        private void ScrollToSpacer()
        {
            if (_isNearBottom)
                ChatContent_ListView.ScrollIntoView(_spacerItem);
        }

        private Class_ChatMessage FindMessageById(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return null;
            return _messages.FirstOrDefault(m => string.Equals(m.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
        }

        private void UpdateCachedMessageStatus(string messageId, string newStatus)
        {
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as NavPage;
            navPage?.UpdateCachedMessageStatus(thisChatId, messageId, newStatus);
        }

        private async void MenuFlyout_RecallSelf_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;
            var success = await RecallMessageAsync(msg.MessageId);
            if (success)
            {
                msg.MessageStatus = "recalled";
                msg.DisplayContent = "";
                msg.PhotoImage = null;
                UpdateCachedMessageStatus(msg.MessageId, "recalled");
            }
            else
            {
                var dlg = new ContentDialog
                {
                    Title = "撤回失败",
                    Content = "已发送超过2分钟",
                    CloseButtonText = "关闭"
                };
                await dlg.ShowAsync();
            }
        }

        private void Avatar_Click(object sender, RoutedEventArgs e)
        {
            var userId = (sender as Button)?.Tag as string;
            if (string.IsNullOrEmpty(userId) || userId == "system") return;
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as NavPage;
            navPage?.ContentContainerNavigator(typeof(ContactDetailView), userId);
        }

        private void MenuFlyout_Copy_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;
            var text = msg.DisplayContent;
            if (string.IsNullOrEmpty(text)) return;
            var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dataPackage.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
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
            var spacerIdx = _messages.IndexOf(_spacerItem);
            if (spacerIdx >= 0)
                _messages.Insert(spacerIdx, msg);
            else
                _messages.Add(msg);
            if (!success)
            {
                var hint = new Class_ChatMessage
                {
                    MessageId = "__failed__" + optimisticId,
                    MessageSentUtc = optimisticUtc,
                    FromUserId = _currentUserId,
                    ToChatGroupId = thisChatId,
                    MessageType = "Tickle",
                    MessageContentJson = "",
                    MessageStatus = "failed",
                    IsFailedHint = true
                };
                var hintIdx = _messages.IndexOf(msg);
                if (hintIdx >= 0) _messages.Insert(hintIdx + 1, hint);
                else { var si = _messages.IndexOf(_spacerItem); if (si >= 0) _messages.Insert(si, hint); else _messages.Add(hint); }
            }
            ScrollToSpacer();
        }

        private async void MenuFlyout_RecallOther_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;
            var success = await RecallMessageAsync(msg.MessageId);
            if (success)
            {
                msg.MessageStatus = "recalled";
                msg.DisplayContent = "";
                msg.PhotoImage = null;
                UpdateCachedMessageStatus(msg.MessageId, "recalled");
            }
        }

        private async void MenuFlyout_Delete_Click(object sender, RoutedEventArgs e)
        {
            var msgId = (sender as MenuFlyoutItem)?.Tag as string;
            var msg = FindMessageById(msgId);
            if (msg == null || msg.IsSpacer) return;

            var dlg = new ContentDialog
            {
                Title = "删除消息",
                Content = "",
                CloseButtonText = "取消",
                SecondaryButtonText = "删除"
            };
            var result = await dlg.ShowAsync();
            if (result != ContentDialogResult.Secondary) return;

            _locallyDeletedIds.Add(msg.MessageId ?? "");
            _messages.Remove(msg);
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
            int spacerIdx = _messages.IndexOf(_spacerItem);
            if (spacerIdx >= 0)
                _messages.Insert(spacerIdx, optimisticMsg);
            else
                _messages.Add(optimisticMsg);
            _isNearBottom = true;
            ScrollToSpacer();

            var (success, serverMsgId) = await SendMessageAsync("Text", text, optimisticMsg.MessageId, optimisticMsg.MessageSentUtc);
            if (success && !string.IsNullOrEmpty(serverMsgId))
            {
                optimisticMsg.MessageId = serverMsgId;
            }
            else if (!success)
            {
                optimisticMsg.MessageStatus = "failed";
                var hint = new Class_ChatMessage
                {
                    MessageId = "__failed__" + optimisticMsg.MessageId,
                    MessageSentUtc = optimisticMsg.MessageSentUtc,
                    FromUserId = _currentUserId,
                    ToChatGroupId = thisChatId,
                    MessageType = "Text",
                    MessageContentJson = "",
                    MessageStatus = "failed",
                    IsFailedHint = true
                };
                var hintIdx = _messages.IndexOf(optimisticMsg);
                if (hintIdx >= 0)
                {
                    _messages.Insert(hintIdx + 1, hint);
                }
                else
                {
                    var si = _messages.IndexOf(_spacerItem);
                    if (si >= 0) _messages.Insert(si, hint);
                    else _messages.Add(hint);
                }
            }
        }

        private async void Button_SendPhoto_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            picker.ViewMode = PickerViewMode.Thumbnail;
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".gif");

            StorageFile file = null;
            try { file = await picker.PickSingleFileAsync(); } catch { return; }
            if (file == null) return;

            string base64;
            try
            {
                using var stream = await file.OpenReadAsync();
                var buffer = new Windows.Storage.Streams.Buffer((uint)stream.Size);
                await stream.ReadAsync(buffer, (uint)stream.Size, InputStreamOptions.None);
                base64 = Convert.ToBase64String(buffer.ToArray());
            }
            catch { return; }

            var readMembers = JsonSerializer.Serialize(new List<string> { _currentUserId });
            var optimisticMsg = new Class_ChatMessage
            {
                MessageId = Guid.NewGuid().ToString("D"),
                MessageSentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                FromUserId = _currentUserId,
                ToChatGroupId = thisChatId,
                MessageType = "Photo",
                MessageContentJson = base64,
                MessageStatus = "sent",
                ReadMembers = readMembers
            };
            UpdateMessageDisplay(optimisticMsg);
            int spacerIdx = _messages.IndexOf(_spacerItem);
            if (spacerIdx >= 0)
                _messages.Insert(spacerIdx, optimisticMsg);
            else
                _messages.Add(optimisticMsg);
            _isNearBottom = true;
            ScrollToSpacer();

            var (success, serverMsgId) = await SendMessageAsync("Photo", base64, optimisticMsg.MessageId, optimisticMsg.MessageSentUtc);
            if (success && !string.IsNullOrEmpty(serverMsgId))
            {
                optimisticMsg.MessageId = serverMsgId;
            }
            else if (!success)
            {
                optimisticMsg.MessageStatus = "failed";
                var hint = new Class_ChatMessage
                {
                    MessageId = "__failed__" + optimisticMsg.MessageId,
                    MessageSentUtc = optimisticMsg.MessageSentUtc,
                    FromUserId = _currentUserId,
                    ToChatGroupId = thisChatId,
                    MessageType = "Photo",
                    MessageContentJson = "",
                    MessageStatus = "failed",
                    IsFailedHint = true
                };
                var hintIdx = _messages.IndexOf(optimisticMsg);
                if (hintIdx >= 0)
                {
                    _messages.Insert(hintIdx + 1, hint);
                }
                else
                {
                    var si = _messages.IndexOf(_spacerItem);
                    if (si >= 0) _messages.Insert(si, hint);
                    else _messages.Add(hint);
                }
            }
        }

        private void TextBox_InputMessage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                var ControlDown = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (!ControlDown)
                {
                    e.Handled = true;
                    _ = DoSendTextAsync();
                }
                else
                {
                    TextBox_InputMessage.Text += "\n";
                    TextBox_InputMessage.Select(TextBox_InputMessage.Text.Length,0);
                }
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
            var sv = sender as ScrollViewer;
            if (sv == null) return;
            //Trace.WriteLine(sv.VerticalOffset);
            _isNearBottom = sv.VerticalOffset >= sv.ScrollableHeight - 160;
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
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(EditPages.ChatGroupSettingsView), thisChatId);
        }
        private void Button_SendFile_Click(object sender, RoutedEventArgs e) { }
        private void Button_DelaySend_Click(object sender, RoutedEventArgs e) { }
        private void Button_DynamicFontSize_Click(object sender, RoutedEventArgs e) { }

        private void ChatContent_ListView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var scrollViewer = FindScrollViewer(ChatContent_ListView);
            if (scrollViewer != null)
            {
                scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double WindowWidth = Window.Current.Bounds.Width;
        }
    }

    internal class Class_ChatMessageDtoToSend
    {
        public string MessageId { get; set; }
        public long MessageSentUtc { get; set; }
        public string ToChatGroupId { get; set; }
        public string MessageType { get; set; }
        public string MessageContent { get; set; }
        public string MessageStatus { get; set; }
        public string ReadMembers { get; set; }
    }
}
