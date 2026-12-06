using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Contacts;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Globalization.Collation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is int count && count > 0) return Visibility.Visible;
            return Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, string language) { throw new NotImplementedException(); }
    }

    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is bool b && b) return Visibility.Visible;
            return Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, string language) { throw new NotImplementedException(); }
    }

    public class InvertBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is bool b && b) return Visibility.Collapsed;
            return Visibility.Visible;
        }
        public object ConvertBack(object value, Type targetType, object parameter, string language) { throw new NotImplementedException(); }
    }

    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class NavPage : Page
    {
        // Public API to close the sheet frame from child pages
        public void CloseSheet()
        {
            try
            {
                // mirror behavior of CloseSheetFrameButton_Click
                HideSheetKeyFrameY.Value = ActualHeight - GridForSheet.ActualOffset.Y;
                HideSheetStory.Begin();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("NavPage.CloseSheet error: " + ex);
            }
        }

        // Cancellation token for message receive loop
        private CancellationTokenSource _messageLoopCts;
        private long _lastMessageUtc = 0;
        private DispatcherTimer _timeRefreshTimer;
        private HashSet<string> _seenMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, (string ChatName, string ChatGroupType, List<string> MemberIds)> _cachedGroupInfo = new Dictionary<string, (string, string, List<string>)>();

        private HashSet<string> _knownContactIds = new HashSet<string>();
        private ObservableCollection<GroupInfoList> _contactGroups = new ObservableCollection<GroupInfoList>();
        private static CharacterGroupings _groupings = new CharacterGroupings();

        public static ObservableCollection<GroupInfoList> GetContactsGrouped(ObservableCollection<Class_ContactInfo> contacts)
        {
            foreach (var c in contacts)
            {
                var name = c.DisplayName;
                if (string.IsNullOrEmpty(name)) name = "#";
                c.GroupName = _groupings.Lookup(name.Substring(0, 1).ToUpper()) ?? "#";
                if (string.IsNullOrEmpty(c.GroupName) || c.GroupName == "\uFFFD") c.GroupName = "#";
            }

            var query = from item in contacts
                        orderby item.DisplayName
                        group item by item.GroupName into g
                        orderby g.Key
                        select new GroupInfoList(g) { Key = g.Key };

            return new ObservableCollection<GroupInfoList>(query);
        }

        public async void RefreshContactGroups()
        {
            var app = Application.Current as App;
            var _lastContactGroups = _contactGroups;
            if (app?.ContactInfoList == null) return;
            _contactGroups = GetContactsGrouped(app.ContactInfoList);
            if (app.ContactInfoList.Count != 0) app.ContactInfoList.Move(0, 0);
            //ContactList_ListView.UpdateLayout();RefreshContactGroups()
            ContactGroupedView.Source = _contactGroups;
            int s = ContactList_ListView.SelectedIndex;
            ContactList_ListView.ItemsSource = ContactGroupedView.View;
            await Task.Delay(1);
            ContactList_ListView.SelectedIndex = s >= app.ContactInfoList.Count ? app.ContactInfoList.Count : s;

            return;
        }

        // Refresh the contact list UI by fetching latest contacts from server and updating the global ObservableCollection.
        // This method mirrors the logic used in the background message loop, allowing immediate UI update after actions such as accepting a friend request.
        private async Task RefreshContactListAsync()
        {
            try
            {
                var contactJson = await FetchContactListJsonAsync().ConfigureAwait(false);
                if (string.IsNullOrEmpty(contactJson)) return;
                Trace.WriteLine(contactJson);

                List<ContactJsonDto> list = null;
                try
                {
                    list = System.Text.Json.JsonSerializer.Deserialize<List<ContactJsonDto>>(contactJson);
                }
                catch (Exception exParse)
                {
                    Debug.WriteLine($"RefreshContactListAsync parse error: {exParse} json={contactJson}");
                    return;
                }

                if (list == null) return;

                var app = Application.Current as App;
                if (app == null) return;

                var fetched = new List<(string Id, string Name, string KeyName, string Remark, string CustomText, byte[] ImageBytes, string ImageBase64)>();
                foreach (var c in list)
                {
                    var contactId = c.UserId ?? string.Empty;
                    string displayName = contactId;
                    string keyName = string.Empty;
                    string remark = string.Empty;
                    string customText = string.Empty;
                    byte[] imageBytes = null;
                    string imageBase64 = string.Empty;

                    try
                    {
                        var detailJson = await FetchUserInfoAsync(targetUserId: contactId).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(detailJson))
                        {
                            var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                            var parsed = System.Text.Json.JsonSerializer.Deserialize<Class_UserInfoDto>(detailJson, opts);
                            if (parsed != null)
                            {
                                displayName = parsed.UserName ?? contactId;
                                keyName = parsed.UserKeyName ?? string.Empty;
                                remark = parsed.RemarkForContact ?? string.Empty;
                                customText = parsed.UserCustomText ?? string.Empty;
                                if (!string.IsNullOrEmpty(parsed.UserImage))
                                {
                                    imageBase64 = parsed.UserImage;
                                    try { imageBytes = Convert.FromBase64String(parsed.UserImage); } catch { }
                                }
                            }
                        }
                    }
                    catch { }

                    fetched.Add((contactId, displayName, keyName, remark, customText, imageBytes, imageBase64));
                }

                var tcs = new TaskCompletionSource<bool>();
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        app.ContactInfoList.Clear();
                        foreach (var f in fetched)
                        {
                            BitmapImage bmp = null;
                            if (f.ImageBytes != null)
                            {
                                try
                                {
                                    var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                    await stream.WriteAsync(f.ImageBytes.AsBuffer()).AsTask().ConfigureAwait(true);
                                    stream.Seek(0);
                                    bmp = new BitmapImage();
                                    await bmp.SetSourceAsync(stream);
                                }
                                catch { }
                            }
                            app.ContactInfoList.Add(new Class_ContactInfo
                            {
                                ContactId = f.Id,
                                ContactKeyName = f.KeyName,
                                RemarkForContact = f.Remark,
                                ContactName = f.Name,
                                ContactImage = bmp,
                                ContactImageBase64 = f.ImageBase64,
                                ContactCustomText = f.CustomText,
                                DisplayName = !string.IsNullOrEmpty(f.Remark) ? f.Remark : f.Name
                            });
                        }
                        RefreshContactGroups();
                        tcs.SetResult(true);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"RefreshContactListAsync UI error: {ex}");
                        tcs.TrySetResult(false);
                    }
                });
                await tcs.Task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RefreshContactListAsync error: {ex}");
            }
        }

        // Compare newly fetched contact list with previous one, handle additions and removals.
        // For added contacts, fetch detailed user info via GetUserInfo and add to the ObservableCollection.
        // For removed contacts, remove them from the collection.
        private async Task ProcessContactDiffAsync(List<ContactJsonDto> currentList)
        {
            try
            {
                var currentIds = new HashSet<string>(currentList.Select(c => c.UserId ?? string.Empty));
                var added = currentIds.Except(_knownContactIds).ToList();
                var removed = _knownContactIds.Except(currentIds).ToList();

                _knownContactIds = currentIds;

                var app = Application.Current as App;
                if (app == null) return;

                var newContacts = new List<(string id, string display, string key, string remark, string custom, byte[] bytes, string imageBase64)>();
                foreach (var addId in added)
                {
                    string displayName = addId;
                    string keyName = string.Empty;
                    string remark = string.Empty;
                    string customText = string.Empty;
                    byte[] imageBytes = null;
                    string imageBase64 = string.Empty;

                    try
                    {
                        string detailJson = await FetchUserInfoAsync(targetUserId: addId).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(detailJson))
                        {
                            var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                            var parsed = System.Text.Json.JsonSerializer.Deserialize<Class_UserInfoDto>(detailJson, opts);
                            if (parsed != null)
                            {
                                displayName = parsed.UserName ?? addId;
                                keyName = parsed.UserKeyName ?? string.Empty;
                                remark = parsed.RemarkForContact ?? string.Empty;
                                customText = parsed.UserCustomText ?? string.Empty;
                                if (!string.IsNullOrEmpty(parsed.UserImage))
                                {
                                    imageBase64 = parsed.UserImage;
                                    try { imageBytes = Convert.FromBase64String(parsed.UserImage); } catch { }
                                }
                            }
                        }
                    }
                    catch { }

                    newContacts.Add((addId, displayName, keyName, remark, customText, imageBytes, imageBase64));
                }

                if (newContacts.Count > 0 || removed.Count > 0)
                {
                    var tcs = new TaskCompletionSource<bool>();
                    var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                    {
                        try
                        {
                            foreach (var remId in removed)
                            {
                                var toRemove = app.ContactInfoList.FirstOrDefault(c => c.ContactId == remId);
                                if (toRemove != null)
                                {
                                    app.ContactInfoList.Remove(toRemove);
                                }
                            }

                            foreach (var c in newContacts)
                            {
                                BitmapImage bmp = null;
                                if (c.bytes != null)
                                {
                                    try
                                    {
                                        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                        await stream.WriteAsync(c.bytes.AsBuffer()).AsTask().ConfigureAwait(true);
                                        stream.Seek(0);
                                        bmp = new BitmapImage();
                                        await bmp.SetSourceAsync(stream);
                                    }
                                    catch { }
                                }
                                app.ContactInfoList.Add(new Class_ContactInfo
                                {
                                    ContactId = c.id,
                                    ContactKeyName = c.key,
                                    RemarkForContact = c.remark,
                                    ContactName = c.display,
                                    ContactImage = bmp,
                                    ContactImageBase64 = c.imageBase64,
                                    ContactCustomText = c.custom,
                                    DisplayName = !string.IsNullOrEmpty(c.remark) ? c.remark : c.display
                                });
                            }

                            RefreshContactGroups();
                            FillContactGroupImages();
                            tcs.SetResult(true);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"ProcessContactDiffAsync UI update error: {ex}");
                            tcs.TrySetResult(false);
                        }
                    });
                    await tcs.Task.ConfigureAwait(false);

                    try
                    {
                        await App.SaveContactsLocallyAsync(app.CurrentUserInfo?.UserId, app.ContactInfoList).ConfigureAwait(false);
                    }
                    catch (Exception exSave)
                    {
                        Debug.WriteLine($"ProcessContactDiffAsync save contacts error: {exSave}");
                    }
                }

                //if ((Application.Current as App).ContactInfoList.Count != 0) (Application.Current as App).ContactInfoList.Move(0, 0);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ProcessContactDiffAsync error: {ex}");
            }
        }

        public record ContactJsonDto { public string UserId { get; set; } } // ContactJson contains array of {UserId}

        private class Class_UserInfoDto
        {
            public string UserId { get; set; }
            public string UserEmail { get; set; }
            public string UserKeyName { get; set; }
            public string UserName { get; set; }
            public string UserPassword { get; set; }
            public string UserImage { get; set; }
            public string UserCustomText { get; set; }
            public string UserContacts { get; set; }
            public string RemarkForContact { get; set; }
        }

        private async Task<string> FetchContactListJsonAsync()
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return string.Empty;

                // retrieve stored password from PasswordVault if available
                string storedPwd = string.Empty;
                try
                {
                    if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail))
                    {
                        var vault = new Windows.Security.Credentials.PasswordVault();
                        try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; }
                        catch { }
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return string.Empty;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getContactListJson";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                //Debug.WriteLine($"[FetchContactList] POST {url}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                //Debug.WriteLine($"[FetchContactList] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return string.Empty;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("ContactJson", out var prop))
                    {
                        return prop.GetString() ?? string.Empty;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("FetchContactListJsonAsync parse error: " + ex + " resp=" + respText);
                }
                return string.Empty;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchContactListJsonAsync error: " + ex);
                return string.Empty;
            }
        }

        private record ContactRequestDto { public string RequestId { get; set; } public string FromUser { get; set; } public string ToUser { get; set; } public string FirstMessage { get; set; } public long RequestUtc { get; set; } public int HandledStatus { get; set; } public string Direction { get; set; } }

        private record GroupInvitationDto { public string InvitationId { get; set; } public string ChatGroupId { get; set; } public string FromUser { get; set; } public long InvitationUtc { get; set; } public int HandledStatus { get; set; } public string ChatGroupName { get; set; } public string ChatGroupDescription { get; set; } public string GroupImageBase64 { get; set; } }

        private record ChatMessageDto { public string MessageId { get; set; } public long MessageSentUtc { get; set; } public string FromUserId { get; set; } public string ToChatGroupId { get; set; } public string MessageType { get; set; } public string MessageContent { get; set; } public string MessageStatus { get; set; } public string ReadMembers { get; set; } public string ToChatGroupName { get; set; } public string ToChatGroupType { get; set; } public List<string> ToChatGroupMembers { get; set; } public string FromUserNickName { get; set; } }

        private record JoinedChatGroupDto { public string ChatGroupId { get; set; } public string ChatGroupName { get; set; } public string ChatGroupType { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } public List<string> GroupMembers { get; set; } }

        internal record CustomizedChatGroupDto { public bool ShowOnTop { get; set; } public int DoNotDisturb { get; set; } public string RemarkForGroup { get; set; } public string MyNickName { get; set; } public string MemberRole { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } }

        internal record ChatGroupDetailDto { public string ChatGroupId { get; set; } public string ChatGroupName { get; set; } public string ChatGroupType { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } public string GroupImageBase64 { get; set; } public List<string> GroupMembers { get; set; } }

        private Dictionary<string, int> _cachedDoNotDisturb = new Dictionary<string, int>();
        private Dictionary<string, string> _cachedMyNickName = new Dictionary<string, string>();
        private Dictionary<string, string> _cachedRemarkForGroup = new Dictionary<string, string>();
        private Dictionary<string, List<Class_ChatMessage>> _cachedMessagesPerGroup = new Dictionary<string, List<Class_ChatMessage>>();

        internal static async Task<CustomizedChatGroupDto> FetchCustomizedChatGroupAsync(string targetGroupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return null;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getCustomizedChatGroupForUser";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return System.Text.Json.JsonSerializer.Deserialize<CustomizedChatGroupDto>(respText); }
                catch (Exception ex) { Debug.WriteLine("FetchCustomizedChatGroupAsync parse error: " + ex); return null; }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchCustomizedChatGroupAsync error: " + ex);
                return null;
            }
        }

        internal static async Task<ChatGroupDetailDto> FetchChatGroupDetailAsync(string targetGroupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return null;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getChatGroupDetail";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return System.Text.Json.JsonSerializer.Deserialize<ChatGroupDetailDto>(respText); }
                catch (Exception ex) { Debug.WriteLine("FetchChatGroupDetailAsync parse error: " + ex); return null; }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchChatGroupDetailAsync error: " + ex);
                return null;
            }
        }

        internal static async Task<bool> SetChatGroupDetailAsync(string targetGroupId, string chatGroupName, string chatGroupDescription)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/setChatGroupDetail";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId, ChatGroupName = chatGroupName, ChatGroupDescription = chatGroupDescription };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    return doc.RootElement.TryGetProperty("Success", out var prop) && prop.GetBoolean();
                }
                catch { return false; }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SetChatGroupDetailAsync error: " + ex);
                return false;
            }
        }

        private static string FormatRecentMsg(string messageType, string messageContent, string fromUserId, string toChatGroupType, List<string> toChatGroupMembers, string currentUserId, ObservableCollection<Class_ContactInfo> contactList, string currentUserName, Dictionary<string, string> cachedMyNickName, string toChatGroupId, string fromUserNickName)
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
                        senderName = fromUserId;
                }
            }
            switch (messageType)
            {
                case "system": return $"[{messageContent}]";
                case "Photo": var photoText = "[图片]"; return senderName != null ? $"{senderName}: {photoText}" : photoText;
                case "File": var fileText = "[文件]"; return senderName != null ? $"{senderName}: {fileText}" : fileText;
                case "Voice": var voiceText = "[语音]"; return senderName != null ? $"{senderName}: {voiceText}" : voiceText;
                case "VideoCall": var vcText = "[视频通话]"; return senderName != null ? $"{senderName}: {vcText}" : vcText;
                case "VoiceCall": var acText = "[语音通话]"; return senderName != null ? $"{senderName}: {acText}" : acText;
                case "MultiFiles": var mfText = "[多文件]"; return senderName != null ? $"{senderName}: {mfText}" : mfText;
                case "MultiPhotos": var mpText = "[多图片]"; return senderName != null ? $"{senderName}: {mpText}" : mpText;
                case "LinkCard": var lcText = "[链接卡片]"; return senderName != null ? $"{senderName}: {lcText}" : lcText;
                case "Group": var grpText = "[群组消息]"; return senderName != null ? $"{senderName}: {grpText}" : grpText;
                case "ChatHistory": var histText = "[聊天记录]"; return senderName != null ? $"{senderName}: {histText}" : histText;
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
                        var parts = System.Text.Json.JsonSerializer.Deserialize<List<Class_DynamicFontSizeText>>(messageContent ?? "[]");
                        dynText = parts != null ? string.Join("", parts.Select(p => p.Text)) : "[动态字号文本]";
                    }
                    catch { dynText = "[动态字号文本]"; }
                    return senderName != null ? $"{senderName}: {dynText}" : dynText;
                default:
                    var text = messageContent ?? "";
                    return senderName != null ? $"{senderName}: {text}" : text;
            }
        }

        private static string GetDisplayName(string userId, ObservableCollection<Class_ContactInfo> contactList)
        {
            if (string.IsNullOrEmpty(userId)) return userId;
            var contact = contactList?.FirstOrDefault(c => c.ContactId == userId);
            if (contact != null)
                return !string.IsNullOrEmpty(contact.RemarkForContact) ? contact.RemarkForContact : (contact.ContactName ?? userId);
            return userId;
        }

        internal static string FormatRequestTime(long requestUtc, int handledStatus = 0, string direction = "received")
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(requestUtc).ToLocalTime().DateTime;
                var now = DateTime.Now;
                var diff = now - dt;
                string time;
                if (diff.TotalMinutes < 1) time = "刚刚";
                else if (diff.TotalMinutes <= 10) time = $"{(int)diff.TotalMinutes}分钟前";
                else if (diff.TotalDays < 1) time = dt.ToString("H:mm");
                else
                {
                    var days = (int)(now.Date - dt.Date).TotalDays;
                    time = days <= 5 ? $"{days}天前" : dt.ToString("yyyy/M/d");
                }

                var isSent = string.Equals(direction, "sent", StringComparison.OrdinalIgnoreCase);
                if (handledStatus == 0)
                {
                    time += isSent ? "  已发送" : "";
                }
                else if (handledStatus == 1)
                {
                    time += isSent ? "  已接受" : "  已接受";
                }
                else if (handledStatus == -1)
                {
                    time += isSent ? "  被拒绝" : "  已拒绝";
                }
                return time;
            }
            catch { return string.Empty; }
        }

        internal static string FormatChatTime(long utc)
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(utc).ToLocalTime().DateTime;
                var now = DateTime.Now;
                var diff = now - dt;
                if (diff.TotalMinutes < 1) return "刚刚";
                if (diff.TotalMinutes <= 10) return $"{(int)diff.TotalMinutes}分钟前";
                if (diff.TotalDays < 1) return dt.ToString("H:mm");
                var days = (int)(now.Date - dt.Date).TotalDays;
                if (days <= 5) return $"{days}天前";
                return dt.ToString("yyyy/M/d");
            }
            catch { return ""; }
        }
        internal static async Task<string> FetchUserInfoAsync(string targetUserId = null, string targetKeyName = null, string targetEmail = null, string targetQRCodeId = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return string.Empty;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return string.Empty;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getUserInfo";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId, TargetUserKeyName = targetKeyName, TargetUserEmail = targetEmail, TargetQRCodeId = targetQRCodeId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                //Debug.WriteLine($"[FetchUserInfo] POST {url} target={targetUserId}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                //Debug.WriteLine($"[FetchUserInfo] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return string.Empty;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                return respText;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchUserInfoAsync error: " + ex);
                return string.Empty;
            }
        }

        private async Task<List<ContactRequestDto>> FetchContactRequestsAsync(long lastUtc, long currentUtc)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return new List<ContactRequestDto>();
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<ContactRequestDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getContactRequests";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, LastUtc = lastUtc, CurrentUtc = currentUtc };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                //Debug.WriteLine($"[FetchContactRequests] POST {url}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                //Debug.WriteLine($"[FetchContactRequests] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return new List<ContactRequestDto>();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                //Debug.WriteLine($"[FetchContactRequests] 响应内容: {respText}");
                try { return System.Text.Json.JsonSerializer.Deserialize<List<ContactRequestDto>>(respText) ?? new List<ContactRequestDto>(); }
                catch (Exception ex) { Debug.WriteLine("FetchContactRequestsAsync parse error: " + ex + " resp=" + respText); return new List<ContactRequestDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchContactRequestsAsync error: " + ex);
                return new List<ContactRequestDto>();
            }
        }
        private async Task<List<GroupInvitationDto>> FetchGroupInvitationsAsync(long lastUtc, long currentUtc)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return new List<GroupInvitationDto>();
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<GroupInvitationDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getNewChatGroupInvitations";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, LastUtc = lastUtc, CurrentUtc = currentUtc };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");

                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    var errBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return new List<GroupInvitationDto>();
                }
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                //Trace.WriteLine(respText);
                try { return System.Text.Json.JsonSerializer.Deserialize<List<GroupInvitationDto>>(respText) ?? new List<GroupInvitationDto>(); }
                catch (Exception ex) { Debug.WriteLine("FetchGroupInvitationsAsync parse error: " + ex); return new List<GroupInvitationDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchGroupInvitationsAsync error: " + ex);
                return new List<GroupInvitationDto>();
            }
        }

        private async Task<List<ChatMessageDto>> FetchNewChatMessagesAsync(long lastUtc, long currentUtc)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return new List<ChatMessageDto>();
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<ChatMessageDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getNewChatMessages";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, LastUtc = lastUtc, CurrentUtc = currentUtc };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return new List<ChatMessageDto>();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return System.Text.Json.JsonSerializer.Deserialize<List<ChatMessageDto>>(respText) ?? new List<ChatMessageDto>(); }
                catch (Exception ex) { Debug.WriteLine("FetchNewChatMessagesAsync parse error: " + ex); return new List<ChatMessageDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchNewChatMessagesAsync error: " + ex);
                return new List<ChatMessageDto>();
            }
        }

        private async Task<List<JoinedChatGroupDto>> FetchJoinedChatGroupsAsync()
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return new List<JoinedChatGroupDto>();
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<JoinedChatGroupDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getJoinedChatGroups";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return new List<JoinedChatGroupDto>();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return System.Text.Json.JsonSerializer.Deserialize<List<JoinedChatGroupDto>>(respText) ?? new List<JoinedChatGroupDto>(); }
                catch (Exception ex) { Debug.WriteLine("FetchJoinedChatGroupsAsync parse error: " + ex); return new List<JoinedChatGroupDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchJoinedChatGroupsAsync error: " + ex);
                return new List<JoinedChatGroupDto>();
            }
        }

        // Personal 群只含本人、库里群名为空，需主动加入会话列表（平时列表由消息拉取驱动）
        private async Task EnsurePersonalChatEntryAsync()
        {
            try
            {
                var groups = await FetchJoinedChatGroupsAsync().ConfigureAwait(false);
                var personal = groups?.FirstOrDefault(g => string.Equals(g.ChatGroupType, "Personal", StringComparison.OrdinalIgnoreCase));
                if (personal == null) return;

                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        var app = Application.Current as App;
                        if (app?.ChatList == null || app.ChatGroupInfo == null || app.CurrentUserInfo == null) return;
                        var user = app.CurrentUserInfo;
                        var displayName = user.UserName ?? "";
                        var members = personal.GroupMembers ?? new List<string>();

                        _cachedGroupInfo[personal.ChatGroupId] = (displayName, "Personal", members);

                        var groupInfo = app.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == personal.ChatGroupId);
                        if (groupInfo == null)
                        {
                            app.ChatGroupInfo.Add(new Class_ChatGroupInfo
                            {
                                ChatId = personal.ChatGroupId,
                                ChatName = displayName,
                                ChatImage = user.UserImage,
                                GroupMembers = "",
                                ChatGroupType = "Personal",
                                ChatGroupKeyName = personal.ChatGroupKeyName ?? "",
                                ChatGroupDescription = personal.ChatGroupDescription ?? ""
                            });
                        }
                        else
                        {
                            groupInfo.ChatGroupType = "Personal";
                            groupInfo.ChatName = displayName;
                            if (groupInfo.ChatImage == null && user.UserImage != null) groupInfo.ChatImage = user.UserImage;
                        }

                        var chatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == personal.ChatGroupId);
                        if (chatItem == null)
                        {
                            app.ChatList.Add(new Class_ChatList
                            {
                                ChatId = personal.ChatGroupId,
                                ContactId = user.UserId ?? "",
                                ChatName = displayName,
                                ChatImage = user.UserImage,
                                RecentMsg = "",
                                RecentTime = ""
                            });
                        }
                        else
                        {
                            chatItem.ChatName = displayName;
                            if (chatItem.ChatImage == null && user.UserImage != null) chatItem.ChatImage = user.UserImage;
                        }

                        try { await App.SaveChatListLocallyAsync(user.UserId, app.ChatList, app.ChatGroupInfo); } catch (Exception exSave) { Debug.WriteLine("EnsurePersonalChatEntryAsync save error: " + exSave); }
                    }
                    catch (Exception exUi) { Debug.WriteLine("EnsurePersonalChatEntryAsync UI error: " + exUi); }
                });
            }
            catch (Exception ex) { Debug.WriteLine("EnsurePersonalChatEntryAsync error: " + ex); }
        }

        internal static async Task<bool> CustomizeChatGroupForUserAsync(string targetGroupId, bool? showOnTop = null, int? doNotDisturb = null, string remarkForGroup = null, string myNickName = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/customizeChatGroupForUser";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId, ShowOnTop = showOnTop, DoNotDisturb = doNotDisturb, RemarkForGroup = remarkForGroup, MyNickName = myNickName };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, object>>(respText);
                Debug.WriteLine("[CustomizeChatGroup] " + respText);
                return result != null && result.TryGetValue("Success", out var val) && val?.ToString() == "True";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("CustomizeChatGroupForUserAsync error: " + ex);
                return false;
            }
        }

        internal static async Task<bool> LeaveChatGroupAsync(string targetGroupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/leaveChatGroup";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, object>>(respText);
                Debug.WriteLine("[LeaveChatGroup] " + respText);
                return result != null && result.TryGetValue("Success", out var val) && val?.ToString() == "True";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("LeaveChatGroupAsync error: " + ex);
                return false;
            }
        }

        internal static async Task<bool> DismissChatGroupAsync(string targetGroupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/dismissChatGroup";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, object>>(respText);
                return result != null && result.TryGetValue("Success", out var val) && val?.ToString() == "True";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DismissChatGroupAsync error: " + ex);
                return false;
            }
        }

        internal static async Task<bool> InviteChatGroupMemberAsync(string targetGroupId, List<string> targetUserIds)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/inviteChatGroupMember";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId, TargetUserId = targetUserIds };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    return doc.RootElement.TryGetProperty("Success", out var prop) && prop.GetBoolean();
                }
                catch { return false; }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("InviteChatGroupMemberAsync error: " + ex);
                return false;
            }
        }

        internal static async Task<bool> RemoveChatGroupMemberAsync(string targetGroupId, List<string> targetUserIds)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/removeChatGroupMember";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId, TargetUserId = targetUserIds };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    return doc.RootElement.TryGetProperty("Success", out var prop) && prop.GetBoolean();
                }
                catch { return false; }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("RemoveChatGroupMemberAsync error: " + ex);
                return false;
            }
        }

        private Class_ChatList GetChatListFromContextFlyout(object sender)
        {
            var menuItem = sender as MenuFlyoutItem;
            if (menuItem == null) return null;
            try
            {
                var flyout = menuItem.Parent as MenuFlyout;
                if (flyout?.Target is FrameworkElement fe && fe.DataContext is Class_ChatList item) return item;
            }
            catch { }
            try
            {
                if (menuItem.DataContext is Class_ChatList item2) return item2;
            }
            catch { }
            return null;
        }

        private async void Menu_MarkChatListAsRead_Click(object sender, RoutedEventArgs e)
        {
            var item = GetChatListFromContextFlyout(sender);
            if (item == null) return;
            var app = Application.Current as App;
            if (app?.CurrentUserInfo == null) return;

            var groupId = item.ChatId;
            if (_cachedMessagesPerGroup.TryGetValue(groupId, out var msgs))
            {
                var unreadMsgs = msgs.Where(m =>
                    m.MessageStatus != "recalled" && m.MessageStatus != "deleted" &&
                    m.FromUserId != app.CurrentUserInfo.UserId &&
                    (m.ReadMembers == null || !m.ReadMembers.Contains(app.CurrentUserInfo.UserId))).ToList();

                if (unreadMsgs.Count > 0)
                {
                    string storedPwd = string.Empty;
                    try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                    catch { }
                    if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                    var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                    var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                    if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";

                    var handler = new System.Net.Http.HttpClientHandler();
                    handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                    using var http = new System.Net.Http.HttpClient(handler);
                    var url = server.TrimEnd('/') + "/api/setMessageRead";
                    var camelCase = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

                    foreach (var msg in unreadMsgs)
                    {
                        try
                        {
                            var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, MessageId = msg.MessageId };
                            var json = System.Text.Json.JsonSerializer.Serialize(req, camelCase);
                            using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                            await http.PostAsync(url, content);
                        }
                        catch { }
                    }
                }
            }

            item.UnreadMsgCount = 0;
            try { await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo); }
            catch (Exception ex) { Debug.WriteLine("MarkChatListAsRead save error: " + ex); }
        }

        private async void Menu_DeleteChatListItem_Click(object sender, RoutedEventArgs e)
        {
            var item = GetChatListFromContextFlyout(sender);
            if (item == null) return;
            var app = Application.Current as App;
            if (app?.CurrentUserInfo == null) return;

            var dlg = new ContentDialog
            {
                Title = "删除 " + (item.ChatName ?? item.ChatId),
                Content = "聊天记录将从本地删除",
                CloseButtonText = "取消",
                SecondaryButtonText = "删除"
            };
            var result = await dlg.ShowAsync();
            if (result != ContentDialogResult.Secondary) return;

            var groupId = item.ChatId;

            var bkgList = (Application.Current as App).BkgChatList;
            for (int i = bkgList.Count - 1; i >= 0; i--)
            {
                var item2 = bkgList[i];
                if (item2.ChatId == groupId)
                {
                    if (ContentContainer.Children.Count != 0 &&
                        ((ContentContainer.Children[0] as Frame)?.Content as ChatContentView)?.thisChatId == groupId)
                    {
                        ContentContainer.Children.RemoveAt(0);
                        bkgList[i] = null;
                        bkgList.RemoveAt(i);
                    }
                }
            }

            app.ChatList.Remove(item);
            var groupInfo = app.ChatGroupInfo.FirstOrDefault(g => g.ChatId == groupId);
            if (groupInfo != null) app.ChatGroupInfo.Remove(groupInfo);
            _cachedMessagesPerGroup.Remove(groupId);
            _cachedGroupInfo.Remove(groupId);
            _cachedDoNotDisturb.Remove(groupId);
            _cachedMyNickName.Remove(groupId);
            _cachedRemarkForGroup.Remove(groupId);

            try { await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo); }
            catch (Exception ex) { Debug.WriteLine("DeleteChatListItem save error: " + ex); }

            try
            {
                var userFolder = await Windows.Storage.ApplicationData.Current.LocalFolder.GetFolderAsync(app.CurrentUserInfo.UserId);
                var contentFolder = await userFolder.GetFolderAsync("ChatContent");
                try
                {
                    var file = await contentFolder.GetFileAsync(groupId + ".dpapi");
                    await file.DeleteAsync();
                }
                catch (FileNotFoundException) { }

                try
                {
                    var legacyFile = await contentFolder.GetFileAsync(groupId + ".json");
                    await legacyFile.DeleteAsync();
                }
                catch (FileNotFoundException) { }
            }
            catch { }
        }

        public string FindOtherUserIdInGroup(string chatGroupId)
        {
            if (string.IsNullOrEmpty(chatGroupId)) return null;
            var app = Application.Current as App;
            var chatItem = app?.ChatList?.FirstOrDefault(cl => cl.ChatId == chatGroupId);
            if (!string.IsNullOrEmpty(chatItem?.ContactId)) return chatItem.ContactId;
            var currentUserId = app?.CurrentUserInfo?.UserId ?? "";
            if (_cachedGroupInfo.TryGetValue(chatGroupId, out var cached) && cached.Item3 != null)
            {
                var otherId = cached.Item3.FirstOrDefault(m => m != currentUserId);
                if (!string.IsNullOrEmpty(otherId)) return otherId;
            }
            return null;
        }

        public async Task<string> FindOrFetchContactChatGroupIdAsync(string contactUserId)
        {
            var found = FindContactChatGroupId(contactUserId);
            if (!string.IsNullOrEmpty(found)) return found;

            try
            {
                var groups = await FetchJoinedChatGroupsAsync();
                if (groups != null && groups.Count > 0)
                {
                    var app = Application.Current as App;
                    var currentUserId = app?.CurrentUserInfo?.UserId ?? "";
                    foreach (var g in groups)
                    {
                        if (g.ChatGroupType != "Contact" || g.GroupMembers == null) continue;
                        _cachedGroupInfo[g.ChatGroupId] = (g.ChatGroupName ?? g.ChatGroupId, g.ChatGroupType, g.GroupMembers);
                        if (g.GroupMembers.Contains(currentUserId) && g.GroupMembers.Contains(contactUserId))
                            found = g.ChatGroupId;

                        if (app?.ChatGroupInfo != null && !app.ChatGroupInfo.Any(ci => ci.ChatId == g.ChatGroupId))
                        {
                            app.ChatGroupInfo.Add(new Class_ChatGroupInfo
                            {
                                ChatId = g.ChatGroupId,
                                ChatName = g.ChatGroupName ?? "",
                                ChatGroupType = g.ChatGroupType ?? "",
                                ChatGroupKeyName = g.ChatGroupKeyName ?? "",
                                ChatGroupDescription = g.ChatGroupDescription ?? "",
                                GroupMembers = ""
                            });
                        }
                    }
                    if (!string.IsNullOrEmpty(found))
                    {
                        var chatItem = app?.ChatList?.FirstOrDefault(cl => cl.ChatId == found);
                        if (chatItem != null) chatItem.ContactId = contactUserId;
                        FillContactGroupImages();
                    }
                }
            }
            catch (Exception ex) { Debug.WriteLine("FindOrFetchContactChatGroupIdAsync error: " + ex); }

            return found;
        }

        public string FindContactChatGroupId(string contactUserId)
        {
            if (string.IsNullOrEmpty(contactUserId)) return null;
            var app = Application.Current as App;
            if (app?.ChatList == null) return null;
            var chatItem = app.ChatList.FirstOrDefault(cl => cl.ContactId == contactUserId);
            if (chatItem != null) return chatItem.ChatId;
            var currentUserId = app.CurrentUserInfo?.UserId ?? "";
            if (app.ChatGroupInfo == null) return null;
            foreach (var gi in app.ChatGroupInfo)
            {
                if (gi.ChatGroupType != "Contact") continue;
                if (_cachedGroupInfo.TryGetValue(gi.ChatId, out var cached) && cached.Item3 != null)
                {
                    if (cached.Item3.Contains(currentUserId) && cached.Item3.Contains(contactUserId))
                        return gi.ChatId;
                }
            }
            return null;
        }

        public void Menu_AddFriend_Click(object sender, RoutedEventArgs e)
        {
            ContentContainerNavigator(typeof(NewContactPages.SearchForUser), "");
        }

        public NavPage()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = NavigationCacheMode.Disabled;

            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;

            ChatList_ListView.ItemsSource = (Application.Current as App).ChatList;
            SheetFrame.Navigate(typeof(BlankPage), null, new SuppressNavigationTransitionInfo());
            SheetFrame.Navigated += SheetFrame_Navigated;

            var app = Application.Current as App;
            if (app?.ContactInfoList != null && app.ContactInfoList.Count > 0)
            {
                _knownContactIds = new HashSet<string>(app.ContactInfoList.Select(c => c.ContactId ?? string.Empty));
                RefreshContactGroups();
            }

            FillContactGroupImages();
            _ = EnsurePersonalChatEntryAsync();

            _timeRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timeRefreshTimer.Tick += TimeRefreshTimer_Tick;
            _timeRefreshTimer.Start();

            StartMessageReceiveLoop();

            //
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += Dispatcher_AcceleratorKeyActivated;
        }

        public void UpdateCachedMessageStatus(string chatGroupId, string messageId, string newStatus)
        {
            if (!_cachedMessagesPerGroup.ContainsKey(chatGroupId)) return;
            var cache = _cachedMessagesPerGroup[chatGroupId];
            var idx = cache.FindIndex(c => string.Equals(c.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                cache[idx].MessageStatus = newStatus;
        }

        private void TimeRefreshTimer_Tick(object sender, object e)
        {
            var app = Application.Current as App;
            if (app?.ChatList == null) return;
            foreach (var item in app.ChatList)
            {
                if (item.RecentMsgUtc > 0)
                    item.RecentTime = FormatChatTime(item.RecentMsgUtc);
            }
        }

        private void Dispatcher_AcceleratorKeyActivated(Windows.UI.Core.CoreDispatcher sender, Windows.UI.Core.AcceleratorKeyEventArgs args)
        {
            if (args.EventType.ToString().Contains("KeyDown"))
            {
                var ctrlState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
                bool isCtrlPressed = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

                switch (args.VirtualKey)
                {
                    case VirtualKey.Escape:
                        {
                            if (_sheetTcs?.Task != Task.CompletedTask)
                            {
                                CloseSheetFrameButton_Click(null, null);
                                args.Handled = true;
                            }
                            break;
                        }


                }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _timeRefreshTimer?.Stop();
            StopMessageReceiveLoop();
            base.OnNavigatedFrom(e);
        }

        private void FillContactGroupImages()
        {
            var app = Application.Current as App;
            if (app?.ChatGroupInfo == null || app.ContactInfoList == null) return;
            var userId = app.CurrentUserInfo?.UserId ?? "";
            foreach (var gi in app.ChatGroupInfo)
            {
                if (string.Equals(gi.ChatGroupType, "Personal", StringComparison.OrdinalIgnoreCase))
                {
                    var user = app.CurrentUserInfo;
                    if (user != null)
                    {
                        gi.ChatName = user.UserName ?? "";
                        if (user.UserImage != null) gi.ChatImage = user.UserImage;
                        var personalItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == gi.ChatId);
                        if (personalItem != null)
                        {
                            personalItem.ChatName = user.UserName ?? "";
                            if (user.UserImage != null) personalItem.ChatImage = user.UserImage;
                        }
                    }
                    continue;
                }
                if (gi.ChatGroupType != "Contact") continue;
                string otherId = null;
                if (_cachedGroupInfo.ContainsKey(gi.ChatId))
                    otherId = _cachedGroupInfo[gi.ChatId].Item3.FirstOrDefault(m => m != userId);
                if (otherId == null)
                {
                    var chatItem0 = app.ChatList.FirstOrDefault(cl => cl.ChatId == gi.ChatId);
                    if (!string.IsNullOrEmpty(chatItem0?.ContactId)) otherId = chatItem0.ContactId;
                }
                if (otherId == null) continue;
                var contact = app.ContactInfoList.FirstOrDefault(c => c.ContactId == otherId);
                if (contact == null) continue;
                if (contact.ContactImage != null)
                    gi.ChatImage = contact.ContactImage;
                gi.ChatName = contact.DisplayName;
                var chatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == gi.ChatId);
                if (chatItem != null)
                {
                    if (contact.ContactImage != null)
                        chatItem.ChatImage = contact.ContactImage;
                    chatItem.ChatName = contact.DisplayName;
                    chatItem.ContactId = otherId;
                }
            }
        }

        private void StartMessageReceiveLoop()
        {
            try
            {

                _messageLoopCts?.Cancel();
                _messageLoopCts = new CancellationTokenSource();
                var token = _messageLoopCts.Token;

                // Fire-and-forget loop on thread-pool; loop waits 1s after handler completes
                _ = Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            // 每秒拉取联系人列表并使用差异处理逻辑，同时输出 JSON 到 Trace
                            try
                            {
                                var contactJson = await FetchContactListJsonAsync().ConfigureAwait(false);
                                //Trace.WriteLine($"Contact list JSON (fetched): {contactJson}");
                                if (!string.IsNullOrEmpty(contactJson))
                                {
                                    var list = System.Text.Json.JsonSerializer.Deserialize<List<ContactJsonDto>>(contactJson);
                                    if (list != null)
                                    {
                                        await ProcessContactDiffAsync(list);
                                    }
                                }
                            }
                            catch (Exception exFetch)
                            {
                                Debug.WriteLine("Fetch contact list error: " + exFetch);
                            }

                            // 拉取所有好友申请 → 更新列表和Badge
                            try
                            {
                                var recentUtc = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds();
                                var allRequests = await FetchContactRequestsAsync(recentUtc, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                                var pending = allRequests.Where(r => r.HandledStatus == 0 && !string.Equals(r.Direction, "sent", StringComparison.OrdinalIgnoreCase)).ToList();
                                var allItems = allRequests.ToList();

                                var app = Application.Current as App;
                                if (app == null) goto SkipBadgeUpdate;

                                var existingIds = new HashSet<string>(app.NewContactRequestInfoList.Select(x => x.RequestId));
                                var newIds = new HashSet<string>(allItems.Select(r => r.RequestId));

                                var newEntries = new List<Class_NewContactRequestInfo>();
                                var imageBase64Map = new Dictionary<string, string>();
                                foreach (var req in allItems)
                                {
                                    if (existingIds.Contains(req.RequestId)) continue;

                                    var isSent = string.Equals(req.Direction, "sent", StringComparison.OrdinalIgnoreCase);
                                    var targetId = isSent ? req.ToUser : req.FromUser;

                                    var info = new Class_NewContactRequestInfo
                                    {
                                        ContactId = targetId,
                                        RequestId = req.RequestId,
                                        FirstMessage = req.FirstMessage,
                                        RequestUtc = req.RequestUtc,
                                        RequestTime = FormatRequestTime(req.RequestUtc, req.HandledStatus, isSent ? "sent" : "received"),
                                        HandledStatus = req.HandledStatus,
                                        Direction = isSent ? "sent" : "received"
                                    };

                                    var userInfoJson = await FetchUserInfoAsync(targetUserId: targetId);
                                    if (!string.IsNullOrEmpty(userInfoJson))
                                    {
                                        try
                                        {
                                            using var doc = System.Text.Json.JsonDocument.Parse(userInfoJson);
                                            var root = doc.RootElement;
                                            if (root.TryGetProperty("UserName", out var nameProp))
                                                info.ContactName = nameProp.GetString() ?? req.FromUser;
                                            if (root.TryGetProperty("UserKeyName", out var keyProp))
                                                info.ContactKeyName = keyProp.GetString() ?? string.Empty;
                                            if (root.TryGetProperty("UserCustomText", out var customProp))
                                                info.ContactCustomText = customProp.GetString() ?? string.Empty;
                                            if (root.TryGetProperty("UserImage", out var imgProp))
                                            {
                                                var b64 = imgProp.GetString();
                                                if (!string.IsNullOrEmpty(b64))
                                                    imageBase64Map[req.RequestId] = b64;
                                            }
                                        }
                                        catch (Exception exParse)
                                        {
                                            Debug.WriteLine("Parse userInfo for request error: " + exParse);
                                        }
                                    }

                                    info.DisplayName = !string.IsNullOrEmpty(info.RemarkForContact) ? info.RemarkForContact : (info.ContactName ?? info.ContactId);
                                    newEntries.Add(info);
                                }

                                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                {
                                    if (pending.Count > 0)
                                    {
                                        NewContactRequestsCountBadge.Value = pending.Count;
                                        NewContactRequestsCountBadge.Visibility = Visibility.Visible;
                                    }
                                    else
                                    {
                                        NewContactRequestsCountBadge.Value = 0;
                                        NewContactRequestsCountBadge.Visibility = Visibility.Collapsed;
                                    }

                                    for (int i = app.NewContactRequestInfoList.Count - 1; i >= 0; i--)
                                    {
                                        if (!newIds.Contains(app.NewContactRequestInfoList[i].RequestId))
                                            app.NewContactRequestInfoList.RemoveAt(i);
                                    }

                                    foreach (var entry in newEntries)
                                    {
                                        if (imageBase64Map.TryGetValue(entry.RequestId, out var b64))
                                        {
                                            try
                                            {
                                                var bytes = Convert.FromBase64String(b64);
                                                var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                                await stream.WriteAsync(bytes.AsBuffer());
                                                stream.Seek(0);
                                                var bmp = new BitmapImage();
                                                await bmp.SetSourceAsync(stream);
                                                entry.ContactImage = bmp;
                                            }
                                            catch { }
                                        }
                                        app.NewContactRequestInfoList.Add(entry);
                                    }
                                });

                            SkipBadgeUpdate:;
                            }
                            catch (Exception exBadge)
                            {
                                Debug.WriteLine("Update contact requests badge error: " + exBadge);
                            }

                            // 拉取群组邀请 → 更新列表和Badge
                            try
                            {
                                var recentInvUtc = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds();
                                var allInvitations = await FetchGroupInvitationsAsync(recentInvUtc, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                                var pendingInv = allInvitations.Where(inv => inv.HandledStatus == 0).ToList();

                                var app2 = Application.Current as App;
                                if (app2 == null) goto SkipInvBadgeUpdate;

                                var existingInvIds = new HashSet<string>(app2.NewGroupInvitationInfoList.Select(x => x.InvitationId));
                                var newInvIds = new HashSet<string>(allInvitations.Select(inv => inv.InvitationId));

                                var newInvEntries = new List<Class_NewGroupInvitationInfo>();
                                var invImageBase64Map = new Dictionary<string, string>();
                                var invContactImageBase64Map = new Dictionary<string, string>();

                                foreach (var inv in allInvitations)
                                {
                                    if (existingInvIds.Contains(inv.InvitationId))
                                    {
                                        var existing = app2.NewGroupInvitationInfoList.FirstOrDefault(x => x.InvitationId == inv.InvitationId);
                                        if (existing != null)
                                        {
                                            existing.HandledStatus = inv.HandledStatus;
                                            if (!string.IsNullOrEmpty(inv.ChatGroupName) && (existing.GroupName == existing.ChatGroupId || string.IsNullOrEmpty(existing.GroupName)))
                                                existing.GroupName = inv.ChatGroupName;
                                            if (!string.IsNullOrEmpty(inv.ChatGroupDescription) && string.IsNullOrEmpty(existing.GroupDescription))
                                                existing.GroupDescription = inv.ChatGroupDescription;
                                            if (!string.IsNullOrEmpty(inv.GroupImageBase64) && existing.GroupImage == null)
                                                invImageBase64Map[inv.InvitationId] = inv.GroupImageBase64;
                                        }
                                        continue;
                                    }

                                    var info = new Class_NewGroupInvitationInfo
                                    {
                                        InvitationId = inv.InvitationId,
                                        ChatGroupId = inv.ChatGroupId,
                                        FromUser = inv.FromUser,
                                        InvitationUtc = inv.InvitationUtc,
                                        HandledStatus = inv.HandledStatus,
                                        Direction = "received",
                                        InvitationTime = FormatRequestTime(inv.InvitationUtc, inv.HandledStatus, "received")
                                    };

                                    info.GroupName = !string.IsNullOrEmpty(inv.ChatGroupName) ? inv.ChatGroupName : inv.ChatGroupId;
                                    info.GroupDescription = inv.ChatGroupDescription ?? "";
                                    if (!string.IsNullOrEmpty(inv.GroupImageBase64))
                                        invImageBase64Map[inv.InvitationId] = inv.GroupImageBase64;

                                    // fetch inviter user info
                                    try
                                    {
                                        var userInfoJson = await FetchUserInfoAsync(targetUserId: inv.FromUser);
                                        if (!string.IsNullOrEmpty(userInfoJson))
                                        {
                                            try
                                            {
                                                using var doc2 = System.Text.Json.JsonDocument.Parse(userInfoJson);
                                                var root2 = doc2.RootElement;
                                                if (root2.TryGetProperty("UserName", out var nameProp))
                                                    info.ContactName = nameProp.GetString() ?? inv.FromUser;
                                                if (root2.TryGetProperty("UserImage", out var imgProp))
                                                {
                                                    var b64 = imgProp.GetString();
                                                    if (!string.IsNullOrEmpty(b64))
                                                        invContactImageBase64Map[inv.InvitationId] = b64;
                                                }
                                            }
                                            catch (Exception exParse)
                                            {
                                                Debug.WriteLine("Parse userInfo for group invitation error: " + exParse);
                                            }
                                        }
                                    }
                                    catch { }

                                    info.ContactDisplayName = info.ContactName ?? info.FromUser;
                                    newInvEntries.Add(info);
                                }

                                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                {
                                    if (pendingInv.Count > 0)
                                    {
                                        GroupInvitationsCountBadge.Value = pendingInv.Count;
                                        GroupInvitationsCountBadge.Visibility = Visibility.Visible;
                                    }
                                    else
                                    {
                                        GroupInvitationsCountBadge.Value = 0;
                                        GroupInvitationsCountBadge.Visibility = Visibility.Collapsed;
                                    }

                                    for (int i = app2.NewGroupInvitationInfoList.Count - 1; i >= 0; i--)
                                    {
                                        if (!newInvIds.Contains(app2.NewGroupInvitationInfoList[i].InvitationId))
                                            app2.NewGroupInvitationInfoList.RemoveAt(i);
                                    }

                                    foreach (var entry in newInvEntries)
                                    {
                                        if (invContactImageBase64Map.TryGetValue(entry.InvitationId, out var cB64))
                                        {
                                            try
                                            {
                                                var bytes = Convert.FromBase64String(cB64);
                                                var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                                await stream.WriteAsync(bytes.AsBuffer());
                                                stream.Seek(0);
                                                var bmp = new BitmapImage();
                                                await bmp.SetSourceAsync(stream);
                                                entry.ContactImage = bmp;
                                            }
                                            catch { }
                                        }
                                        if (invImageBase64Map.TryGetValue(entry.InvitationId, out var gB64))
                                        {
                                            try
                                            {
                                                var bytes = Convert.FromBase64String(gB64);
                                                var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                                await stream.WriteAsync(bytes.AsBuffer());
                                                stream.Seek(0);
                                                var bmp = new BitmapImage();
                                                await bmp.SetSourceAsync(stream);
                                                entry.GroupImage = bmp;
                                            }
                                            catch { }
                                        }
                                        app2.NewGroupInvitationInfoList.Add(entry);
                                    }
                                });

                            SkipInvBadgeUpdate:;
                            }
                            catch (Exception exInvBadge)
                            {
                                Debug.WriteLine("Update group invitations badge error: " + exInvBadge);
                            }

                            // 拉取新消息 → 更新 ChatList
                            try
                            {
                                var currentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                                var isFirstFetch = _lastMessageUtc == 0;
                                var fetchFrom = isFirstFetch ? currentUtc - 86400 : _lastMessageUtc;
                                var messages = await FetchNewChatMessagesAsync(fetchFrom, currentUtc).ConfigureAwait(false);

                                // 3️⃣ 无消息时跳过整个 UI 回调，直接赋值并进入延时
                                if (messages == null || messages.Count == 0)
                                {
                                    if (isFirstFetch)
                                        _lastMessageUtc = currentUtc;
                                    // 直接跳过后面的 Dispatcher 操作
                                }
                                else
                                {
                                    var app4 = Application.Current as App;
                                    if (app4 != null)
                                    {
                                        // 按聊天组分组，取每组最新的一条消息用于 ChatList 显示
                                        // 同时检测 status/recalled 变更，更新已有条目
                                        var latestPerGroup = messages
                                            .GroupBy(m => m.ToChatGroupId)
                                            .Select(g => g.OrderByDescending(m => m.MessageSentUtc).First())
                                            .ToList();

                                        // 收集每组中最近一条非 recalled 的消息（用于 ChatList RecentMsg 显示）
                                        var latestNonRecalledPerGroup = messages
                                            .GroupBy(m => m.ToChatGroupId)
                                            .ToDictionary(
                                                g => g.Key,
                                                g => g.Where(m => m.MessageStatus != "recalled").OrderByDescending(m => m.MessageSentUtc).FirstOrDefault()
                                            );

                                        // 计算每组未读消息数（不含 recalled/deleted，不含当前用户已读的）
                                        var currentUserId = app4.CurrentUserInfo?.UserId;
                                        var unreadPerGroup = messages
                                            .GroupBy(m => m.ToChatGroupId)
                                            .ToDictionary(
                                                g => g.Key,
                                                g => g.Count(m =>
                                                    m.MessageStatus != "recalled"
                                                    && m.MessageStatus != "deleted"
                                                    && m.FromUserId != currentUserId
                                                    && (m.ReadMembers == null || !m.ReadMembers.Contains(currentUserId))
                                                    && !_seenMessageIds.Contains(m.MessageId ?? ""))
                                            );

                                        // Fetch DoNotDisturb settings for groups not yet cached
                                        foreach (var gid in messages.Select(m => m.ToChatGroupId).Distinct())
                                        {
                                            if (!_cachedDoNotDisturb.ContainsKey(gid))
                                            {
                                                try
                                                {
                                                    var settings = await FetchCustomizedChatGroupAsync(gid).ConfigureAwait(false);
                                                    _cachedDoNotDisturb[gid] = settings?.DoNotDisturb ?? 0;
                                                    if (!string.IsNullOrEmpty(settings?.MyNickName))
                                                        _cachedMyNickName[gid] = settings.MyNickName;
                                                    if (settings?.RemarkForGroup != null)
                                                        _cachedRemarkForGroup[gid] = settings.RemarkForGroup;
                                                }
                                                catch { _cachedDoNotDisturb[gid] = 0; }
                                            }
                                        }

                                        var tcs4 = new TaskCompletionSource<bool>();
                                        await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                                        {
                                            try
                                            {
                                                if (isFirstFetch)
                                                {
                                                    foreach (var item in app4.ChatList)
                                                        item.UnreadMsgCount = 0;
                                                }
                                                var updatedItems = new List<Class_ChatList>();
                                                foreach (var msg in latestPerGroup)
                                                {
                                                    var existing = app4.ChatList.FirstOrDefault(c => c.ChatId == msg.ToChatGroupId);
                                                    var displayMsg = latestNonRecalledPerGroup.ContainsKey(msg.ToChatGroupId) ? latestNonRecalledPerGroup[msg.ToChatGroupId] : msg;
                                                    if (existing != null)
                                                    {
                                                        if (_cachedDoNotDisturb.ContainsKey(msg.ToChatGroupId) && existing.DoNotDisturb != _cachedDoNotDisturb[msg.ToChatGroupId])
                                                            existing.DoNotDisturb = _cachedDoNotDisturb[msg.ToChatGroupId];

                                                        if (existing.ChatImage == null && _cachedGroupInfo.ContainsKey(msg.ToChatGroupId) && _cachedGroupInfo[msg.ToChatGroupId].Item2 == "Contact")
                                                        {
                                                            var otherId = _cachedGroupInfo[msg.ToChatGroupId].Item3.FirstOrDefault(m => m != app4.CurrentUserInfo?.UserId);
                                                            if (otherId != null)
                                                            {
                                                                var contact = app4.ContactInfoList.FirstOrDefault(c => c.ContactId == otherId);
                                                                if (contact?.ContactImage != null)
                                                                    existing.ChatImage = contact.ContactImage;
                                                                if (contact?.DisplayName != null)
                                                                    existing.ChatName = contact.DisplayName;
                                                                existing.ContactId = otherId;
                                                            }
                                                        }

                                                        if (msg.ToChatGroupType == "Group" && !string.IsNullOrEmpty(msg.ToChatGroupName))
                                                        {
                                                            var groupInfo = app4.ChatGroupInfo.FirstOrDefault(g => g.ChatId == msg.ToChatGroupId);
                                                            if (groupInfo != null && groupInfo.ChatName != msg.ToChatGroupName)
                                                                groupInfo.ChatName = msg.ToChatGroupName;
                                                            var hasRemark = _cachedRemarkForGroup.ContainsKey(msg.ToChatGroupId) && !string.IsNullOrEmpty(_cachedRemarkForGroup[msg.ToChatGroupId]);
                                                            if (!hasRemark && existing.ChatName != msg.ToChatGroupName)
                                                                existing.ChatName = msg.ToChatGroupName;
                                                        }

                                                        if (msg.MessageSentUtc > existing.RecentMsgUtc)
                                                        {
                                                            existing.RecentMsgUtc = msg.MessageSentUtc;
                                                            existing.RecentMsg = displayMsg != null ? FormatRecentMsg(displayMsg.MessageType, displayMsg.MessageContent, displayMsg.FromUserId, msg.ToChatGroupType, msg.ToChatGroupMembers, app4.CurrentUserInfo?.UserId, app4.ContactInfoList, app4.CurrentUserInfo?.UserName, _cachedMyNickName, msg.ToChatGroupId, msg.FromUserNickName) : "[消息已撤回]";
                                                            existing.RecentTime = FormatChatTime(msg.MessageSentUtc);
                                                            if (unreadPerGroup.ContainsKey(msg.ToChatGroupId))
                                                                existing.UnreadMsgCount += unreadPerGroup[msg.ToChatGroupId];
                                                            updatedItems.Add(existing);
                                                        }
                                                        else if (msg.MessageStatus == "recalled" && existing.RecentMsgUtc == msg.MessageSentUtc)
                                                        {
                                                            existing.RecentMsg = displayMsg != null ? FormatRecentMsg(displayMsg.MessageType, displayMsg.MessageContent, displayMsg.FromUserId, msg.ToChatGroupType, msg.ToChatGroupMembers, app4.CurrentUserInfo?.UserId, app4.ContactInfoList, app4.CurrentUserInfo?.UserName, _cachedMyNickName, msg.ToChatGroupId, msg.FromUserNickName) : "[消息已撤回]";
                                                            updatedItems.Add(existing);
                                                        }
                                                        else if (unreadPerGroup.ContainsKey(msg.ToChatGroupId) && unreadPerGroup[msg.ToChatGroupId] > 0)
                                                        {
                                                            existing.UnreadMsgCount += unreadPerGroup[msg.ToChatGroupId];
                                                            updatedItems.Add(existing);
                                                        }
                                                    }
                                                    else
                                                    {
                                                        if (!string.IsNullOrEmpty(msg.ToChatGroupId) && !_cachedGroupInfo.ContainsKey(msg.ToChatGroupId))
                                                        {
                                                            var gName = msg.ToChatGroupName ?? msg.ToChatGroupId;
                                                            var gType = msg.ToChatGroupType ?? "";
                                                            var gMembers = msg.ToChatGroupMembers ?? new List<string>();
                                                            _cachedGroupInfo[msg.ToChatGroupId] = (gName, gType, gMembers);
                                                        }
                                                        var cached = _cachedGroupInfo.ContainsKey(msg.ToChatGroupId) ? _cachedGroupInfo[msg.ToChatGroupId] : (msg.ToChatGroupId, "", new List<string>());
                                                        var chatName = cached.Item1;
                                                        BitmapImage chatImage = null;
                                                        if (cached.Item2 == "Contact")
                                                        {
                                                            var otherMemberId = cached.Item3.FirstOrDefault(m => m != app4.CurrentUserInfo?.UserId);
                                                            if (otherMemberId != null)
                                                            {
                                                                var contact = app4.ContactInfoList.FirstOrDefault(c => c.ContactId == otherMemberId);
                                                                chatName = contact?.DisplayName ?? chatName;
                                                                chatImage = contact?.ContactImage;
                                                            }
                                                        }
                                                        else if (string.Equals(cached.Item2, "Personal", StringComparison.OrdinalIgnoreCase))
                                                        {
                                                            chatName = app4.CurrentUserInfo?.UserName ?? "";
                                                            chatImage = app4.CurrentUserInfo?.UserImage;
                                                        }
                                                        var newItem = new Class_ChatList
                                                        {
                                                            ChatId = msg.ToChatGroupId,
                                                            ContactId = msg.ToChatGroupType == "Contact" ? msg.ToChatGroupMembers?.FirstOrDefault(m => m != app4.CurrentUserInfo?.UserId) ?? "" : "",
                                                            ChatName = chatName,
                                                            ChatImage = chatImage,
                                                            RecentMsgUtc = msg.MessageSentUtc,
                                                            RecentMsg = displayMsg != null ? FormatRecentMsg(displayMsg.MessageType, displayMsg.MessageContent, displayMsg.FromUserId, msg.ToChatGroupType, msg.ToChatGroupMembers, app4.CurrentUserInfo?.UserId, app4.ContactInfoList, app4.CurrentUserInfo?.UserName, _cachedMyNickName, msg.ToChatGroupId, msg.FromUserNickName) : "[消息已撤回]",
                                                            RecentTime = FormatChatTime(msg.MessageSentUtc),
                                                            UnreadMsgCount = unreadPerGroup.ContainsKey(msg.ToChatGroupId) ? unreadPerGroup[msg.ToChatGroupId] : 0,
                                                            DoNotDisturb = _cachedDoNotDisturb.ContainsKey(msg.ToChatGroupId) ? _cachedDoNotDisturb[msg.ToChatGroupId] : 0
                                                        };
                                                        app4.ChatList.Insert(0, newItem);
                                                        var groupInfo = app4.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == msg.ToChatGroupId);
                                                        if (groupInfo == null)
                                                        {
                                                            app4.ChatGroupInfo.Add(new Class_ChatGroupInfo
                                                            {
                                                                ChatId = msg.ToChatGroupId,
                                                                ChatName = chatName,
                                                                ChatImage = chatImage,
                                                                GroupMembers = "",
                                                                ChatGroupType = cached.Item2
                                                            });
                                                        }
                                                        else if (groupInfo.ChatImage == null && chatImage != null)
                                                        {
                                                            groupInfo.ChatImage = chatImage;
                                                        }
                                                    }
                                                }

                                                // 2️增量排序：仅在位置真正变化时才移动
                                                foreach (var item in updatedItems)
                                                {
                                                    int idx = app4.ChatList.IndexOf(item);
                                                    if (idx < 0) continue;
                                                    int insertAt = 0;
                                                    for (int k = 0; k < app4.ChatList.Count; k++)
                                                    {
                                                        if (k != idx && app4.ChatList[k].RecentMsgUtc < item.RecentMsgUtc)
                                                        {
                                                            insertAt = k;
                                                            break;
                                                        }
                                                        insertAt = k + 1;
                                                    }
                                                    if (insertAt > idx) insertAt--;
                                                    if (insertAt != idx)
                                                    {
                                                        bool isSelected = false;
                                                        if (ChatList_ListView.SelectedIndex == idx)
                                                        {
                                                            isSelected = true;
                                                        }
                                                        app4.ChatList.RemoveAt(idx);
                                                        app4.ChatList.Insert(insertAt, item);
                                                        if (isSelected)
                                                        {
                                                            ChatList_ListView.SelectedIndex = 0;
                                                        }
                                                    }
                                                }

                                                tcs4.TrySetResult(true);
                                            }
                                            catch (Exception ex4)
                                            {
                                                Debug.WriteLine("Update ChatList from messages error: " + ex4);
                                                tcs4.TrySetResult(false);
                                            }
                                        });
                                        await tcs4.Task.ConfigureAwait(false);

                                        try
                                        {
                                            var appSave = Application.Current as App;
                                            if (appSave?.CurrentUserInfo != null)
                                                await App.SaveChatListLocallyAsync(appSave.CurrentUserInfo.UserId, appSave.ChatList, appSave.ChatGroupInfo).ConfigureAwait(false);
                                        }
                                        catch (Exception exSave) { Debug.WriteLine("SaveChatListLocally error: " + exSave); }

                                        foreach (var m in messages)
                                        {
                                            if (!string.IsNullOrEmpty(m.MessageId))
                                                _seenMessageIds.Add(m.MessageId);
                                        }

                                        var allNewClassMsgs = messages.Select(m => new Class_ChatMessage
                                        {
                                            MessageId = m.MessageId ?? "",
                                            MessageSentUtc = m.MessageSentUtc,
                                            FromUserId = m.FromUserId ?? "",
                                            ToChatGroupId = m.ToChatGroupId ?? "",
                                            MessageType = m.MessageType ?? "Text",
                                            MessageContentJson = m.MessageContent ?? "",
                                            MessageQuoteMessageId = "",
                                            MessageStatus = m.MessageStatus ?? "sent",
                                            ReadMembers = m.ReadMembers ?? "[]",
                                            ToGroupThreadId = "",
                                            FromUserNickName = m.FromUserNickName ?? ""
                                        }).ToList();

                                        foreach (var msg in allNewClassMsgs)
                                        {
                                            if (msg.MessageStatus == "deleted") continue;
                                            if (!_cachedMessagesPerGroup.ContainsKey(msg.ToChatGroupId))
                                                _cachedMessagesPerGroup[msg.ToChatGroupId] = new List<Class_ChatMessage>();
                                            var cache = _cachedMessagesPerGroup[msg.ToChatGroupId];
                                            var idx = cache.FindIndex(c => string.Equals(c.MessageId, msg.MessageId, StringComparison.OrdinalIgnoreCase));
                                            if (idx >= 0)
                                                cache[idx] = msg;
                                            else
                                                cache.Add(msg);
                                        }

                                        try
                                        {
                                            var appSave2 = Application.Current as App;
                                            if (appSave2?.CurrentUserInfo != null)
                                            {
                                                foreach (var gid in allNewClassMsgs.Select(m => m.ToChatGroupId).Distinct())
                                                {
                                                    if (_cachedMessagesPerGroup.TryGetValue(gid, out var cacheMsgs))
                                                        await App.SaveChatContentLocallyAsync(appSave2.CurrentUserInfo.UserId, gid, cacheMsgs).ConfigureAwait(false);
                                                }
                                            }
                                        }
                                        catch (Exception exSave2) { Debug.WriteLine("SaveChatContentLocally error: " + exSave2); }

                                        try
                                        {
                                            var appBkg = Application.Current as App;
                                            if (appBkg?.BkgChatList != null && appBkg.BkgChatList.Count > 0 && allNewClassMsgs.Count > 0)
                                            {
                                                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                                                {
                                                    foreach (var bkg in appBkg.BkgChatList)
                                                    {
                                                        var chatView = bkg.frame?.Content as ChatContentView;
                                                        if (chatView == null || chatView.thisChatId != bkg.ChatId) continue;
                                                        var groupMsgs = allNewClassMsgs.Where(m => m.ToChatGroupId == bkg.ChatId).ToList();
                                                        if (groupMsgs.Count == 0) continue;
                                                        chatView.OnNewMessagesReceived(groupMsgs);
                                                    }
                                                });
                                            }
                                        }
                                        catch (Exception) { }
                                    }

                                    // 更新已处理的最大消息时间戳
                                    _lastMessageUtc = messages.Max(m => m.MessageSentUtc);
                                }
                            }
                            catch (Exception exMsg)
                            {
                                Debug.WriteLine("FetchNewChatMessages error: " + exMsg);
                            }

                            await Task.Delay(1000, token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Message loop error: {ex}");
                            try { await Task.Delay(1000, token); } catch { break; }
                        }
                    }
                }, token);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"StartMessageReceiveLoop error: {ex}");
            }
        }

        private void StopMessageReceiveLoop()
        {
            try
            {
                _messageLoopCts?.Cancel();
                _messageLoopCts?.Dispose();
                _messageLoopCts = null;
                _cachedGroupInfo.Clear();
                _cachedDoNotDisturb.Clear();
                _cachedMyNickName.Clear();
                _cachedRemarkForGroup.Clear();
                _cachedMessagesPerGroup.Clear();
                _seenMessageIds.Clear();
            }
            catch { }
        }

        private void RefreshNavMainListGridVisibility()
        {

            if (ActualWidth >= 700)
            {
                NavMainListGrid.Visibility = Visibility.Visible;
            }
            else if (ActualWidth > 0)
            {
                if (ContentContainer.Children.Count() == 0)
                {
                    //ContentBkg.Visibility = Visibility.Collapsed;
                    NavMainListGrid.Visibility = Visibility.Visible;
                }
                else
                {
                    //ContentBkg.Visibility = Visibility.Collapsed;
                    NavMainListGrid.Visibility = Visibility.Collapsed;
                }
            }

            if (ContentContainer.Children.Count() == 0)
            {
                Content_Back.Visibility = Visibility.Collapsed;
                ChatList_ListView.SelectedIndex = -1;
                ContactList_ListView.SelectedIndex = -1;
            }
            else
            {
                Content_Back.Visibility = Visibility.Visible;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth >= 700) // Wide Split
            {
                NavMainListGrid.Width = 350;

                NavigationButtons.HorizontalAlignment = HorizontalAlignment.Center;
                NavigationButtons.VerticalAlignment = VerticalAlignment.Bottom;
                NavigationButtons.Orientation = Orientation.Horizontal;
                NavigationButtons.Margin = new Thickness(0, 0, 0, -2);

                ContentOutline.Margin = new Thickness(350, 0, 0, 0);

                /*if (ContentContainer.Children.Count() == 0)
                {
                    ContentBkg.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ContentBkg.Visibility = Visibility.Collapsed;
                }*/



                //半模态弹窗 居中720 上下留空
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                GridForSheet.Margin = new Thickness(0, ActualHeight >= 600 ? ActualHeight * 0.15 : ActualHeight * 0.1, 0, ActualHeight >= 600 ? ActualHeight * 0.15 : 0);
            }
            else if (ActualWidth > 0) // Narrow List
            {
                NavMainListGrid.Width = ActualWidth;
                NavigationButtons.HorizontalAlignment = HorizontalAlignment.Center;
                NavigationButtons.VerticalAlignment = VerticalAlignment.Bottom;
                NavigationButtons.Orientation = Orientation.Horizontal;
                NavigationButtons.Margin = new Thickness(0, 0, 0, -2);


                //NavMyDetailGrid.Width = ActualWidth;

                ContentOutline.Margin = new Thickness(0, 0, 0, 0);



                //半模态弹窗 底部停靠，上方留空。
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                GridForSheet.Margin = new Thickness(0, ActualHeight * 0.1 < 60 ? ActualHeight * 0.1 : 60, 0, 0);

            }

            RefreshNavMainListGridVisibility();

            GridForSheetGestureBackArea.Height = GridForSheet.ActualOffset.Y + 52;
            GridForSheetGestureBackArea.MaxWidth = 500 + 96;
        }

        private void NavDynamicsTab_Click(object sender, RoutedEventArgs e)
        {
            //
            NavDynamicsTab.IsChecked = false;
        }

        private void NavContactsTab_Click(object sender, RoutedEventArgs e)
        {
            RefreshContactGroups();
            ChatListView.Visibility = Visibility.Collapsed;
            ContactListView.Visibility = Visibility.Visible;
            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = true;
            NavChatTab.IsChecked = false;

        }

        private void NavChatTab_Click(object sender, RoutedEventArgs e)
        {
            ChatListView.Visibility = Visibility.Visible;
            ContactListView.Visibility = Visibility.Collapsed;
            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;
        }

        private void Search_ChatList_Click(object sender, RoutedEventArgs e)
        {

        }

        private void More_ChatList_Click(object sender, RoutedEventArgs e)
        {

        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void Menu_MyAccount_Click(object sender, RoutedEventArgs e)
        {
            RefreshNavMainListGridVisibility();
            /*if (NavMyDetailFrame.Content == null || NavMyDetailFrame.Content.GetType() != typeof(ContactDetailView))
                NavMyDetailFrame.Navigate(typeof(ContactDetailView), null, new SuppressNavigationTransitionInfo());
            (NavMyDetailFrame.Content as ContactDetailView).LoadContact((Application.Current as App).CurrentUserInfo.UserId);*/
            ContentContainerNavigator(typeof(ContactDetailView), (Application.Current as App).CurrentUserInfo.UserId);
        }

        private async void Menu_NewChat_Click(object sender, RoutedEventArgs e)
        {
            await ShowSheetAsync(typeof(NewContactPages.CreateNewChatGroup));
        }

        private void Menu_ScanQRCode_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void Menu_Settings_Click(object sender, RoutedEventArgs e)
        {
            await ShowSheetAsync(typeof(SettingsPage));
        }

        private void ListView_ItemClick(object sender, ItemClickEventArgs e)
        {

        }

        private void ChatList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            //点击消息
            ContentContainerNavigator(typeof(ChatContentView), (e.ClickedItem as Class_ChatList).ChatId);
        }

        public void ClearContentContainer()
        {
            while (ContentContainer.Children.Count > 0)
            {
                var frame = ContentContainer.Children[0] as Frame;
                (frame?.Content as ChatContentView)?.SetActive(false);
                ContentContainer.Children.RemoveAt(0);
            }
        }

        public void ContentContainerNavigator(Type PageType = null, String str = "")
        {
            //此处实现后台管理。
            if (PageType == null || ((PageType == typeof(ChatContentView) || PageType == typeof(ContactDetailView)) && (str == "" || str == null)))
            {
                return;
            }

            foreach (var child in ContentContainer.Children.ToList())
            {
                var cv = (child as Frame)?.Content as ChatContentView;
                if (cv != null) cv.SetActive(false);
            }

            if (ContentContainer.Children.Count == 0 && ActualWidth < 700)
            {
                ContentOutline.Opacity = 1;
                ContentTranslate.X = ContentContainer.ActualWidth / 1.0;
                ShowContentStory.Begin();
            }

            while (ContentContainer.Children.Count > 0 && PageType != typeof(ChatContentView))
            {
                var currentContent = ContentContainer.Children[0] as Frame;
                if (currentContent.Content.GetType() != typeof(ChatContentView))
                {
                    ContentContainer.Children.RemoveAt(0);
                    currentContent = null;
                }
                else
                {
                    ContentContainer.Children.RemoveAt(0);
                }
            }

            if (PageType == typeof(ChatContentView))
            {
                foreach (var OnBkgChatItem in (Application.Current as App).BkgChatList)
                {
                    ContactList_ListView.SelectedIndex = -1;
                    if (OnBkgChatItem.ChatId == str)
                    {
                        if (ContentContainer.Children.Count() != 0 && ((ContentContainer.Children[0] as Frame)?.Content as ChatContentView)?.thisChatId != str)
                        {
                            while (ContentContainer.Children.Count > 0)
                            {
                                var currentContent = ContentContainer.Children[0] as Frame;
                                if (currentContent.Content.GetType() != typeof(ChatContentView))
                                {
                                    ContentContainer.Children.RemoveAt(0);
                                    currentContent = null;
                                }
                                else
                                {
                                    ContentContainer.Children.RemoveAt(0);
                                }
                            }
                            ContentContainer.Children.Add(OnBkgChatItem.frame);
                        }
                        else if (ContentContainer.Children.Count() == 0)
                        {
                            ContentContainer.Children.Add(OnBkgChatItem.frame);
                        }
                        var existingChatView = OnBkgChatItem.frame.Content as ChatContentView;
                        if (existingChatView != null && _cachedMessagesPerGroup.ContainsKey(str))
                            existingChatView.LoadInitialMessages(_cachedMessagesPerGroup[str]);
                        else if (existingChatView != null)
                            existingChatView.RefreshChatContent();
                        existingChatView?.SetActive(true);
                        //Trace.WriteLine((ContentContainer.Children.Count(), (Application.Current as App).BkgChatList.Count()));

                        Page_SizeChanged(null, null);
                        return; //已有Frame
                    }
                }

                while (ContentContainer.Children.Count > 0)
                {
                    var currentContent = ContentContainer.Children[0] as Frame;
                    if (currentContent.Content.GetType() != typeof(ChatContentView))
                    {
                        ContentContainer.Children.RemoveAt(0);
                        currentContent = null;
                    }
                    else
                    {
                        ContentContainer.Children.RemoveAt(0);
                    }
                }

                //新增Frame
                Class_BackgroundChatInfo ContentChatInfo = new Class_BackgroundChatInfo { ChatId = str, frame = new Frame() };
                //Class_ChatGroupInfo ChatGroupInfo = (Application.Current as App).ChatGroupInfo.FirstOrDefault(x => x.str == str);

                var ContentFrame = ContentChatInfo.frame;
                ContentFrame.CornerRadius = new CornerRadius(1);
                ContentFrame.Navigate(typeof(ChatContentView));
                var chatView = ContentFrame.Content as ChatContentView;
                chatView.LoadChatContent(str);
                if (_cachedMessagesPerGroup.ContainsKey(str))
                    chatView.LoadInitialMessages(_cachedMessagesPerGroup[str]);
                chatView.SetActive(true);
                //ContentFrame.Transitions.Add(new PopupThemeTransition());

                (Application.Current as App).BkgChatList.Add(ContentChatInfo);
                ContentContainer.Children.Add(ContentFrame);
                Page_SizeChanged(null, null);
            }
            else if (PageType == typeof(ContactDetailView))
            {
                ChatList_ListView.SelectedIndex = -1;
                if (str == (Application.Current as App).CurrentUserInfo.UserId)
                {
                    ContactList_ListView.SelectedIndex = -1;
                }

                var ContentFrame = new Frame();
                ContentFrame.CornerRadius = new CornerRadius(1);
                ContentFrame.Navigate(typeof(ContactDetailView));
                (ContentFrame.Content as ContactDetailView).LoadContact(str);
                ContentContainer.Children.Add(ContentFrame);
                Page_SizeChanged(null, null);
            }
            else
            {
                ChatList_ListView.SelectedIndex = -1;
                ContactList_ListView.SelectedIndex = -1;

                var ContentFrame = new Frame();
                ContentFrame.CornerRadius = new CornerRadius(1);
                ContentFrame.Navigate(PageType);
                ContentContainer.Children.Add(ContentFrame);
                Page_SizeChanged(null, null);
            }

        }

        private void ChatList_ListView_Loaded(object sender, RoutedEventArgs e)
        {
            //
            LoadChatAndContactViews();


        }

        private void Content_Back_Click(object sender, RoutedEventArgs e)
        {
            if (ContentContainer.Children.Count() != 0)
            {
                var currentContent = (ContentContainer.Children[0] as Frame);
                if (currentContent.CanGoBack)
                {
                    currentContent.GoBack();
                }
                else if (currentContent.Content.GetType() == typeof(ChatContentView) && (currentContent.Content as ChatContentView).TryGoBack() == 1)
                {
                    (currentContent.Content as ChatContentView)?.SetActive(false);
                    ContentContainer.Children.RemoveAt(0);
                }
                else
                {

                    if (currentContent.GetType() != typeof(ChatContentView))
                    {
                        (currentContent.Content as ChatContentView)?.SetActive(false);
                        ContentContainer.Children.RemoveAt(0);
                        currentContent = null;
                    }
                }
                RefreshNavMainListGridVisibility();
            }
        }

        private async void LoadChatAndContactViews()
        {
            var app = Application.Current as App;
            if (app?.CurrentUserInfo != null && app.ChatList != null)
            {
                var groupIds = app.ChatList.Select(c => c.ChatId).Where(id => !string.IsNullOrEmpty(id)).ToList();
                if (groupIds.Count > 0)
                {
                    try
                    {
                        var loaded = await App.LoadAllChatContentLocallyAsync(app.CurrentUserInfo.UserId, groupIds);
                        foreach (var kv in loaded)
                            _cachedMessagesPerGroup[kv.Key] = kv.Value;
                    }
                    catch (Exception ex) { Debug.WriteLine("LoadChatContentLocally error: " + ex); }
                }
            }

            Menu2_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Menu_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Page_SizeChanged(null, null);

        }

        private void ContactList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            ContentContainerNavigator(typeof(ContactDetailView), (e.ClickedItem as Class_ContactInfo).ContactId);
            //Trace.WriteLine(((e.ClickedItem as Class_ContactInfo).ContactId, (e.ClickedItem as Class_ContactInfo).ContactName));
        }

        private void CloseSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            HideSheetKeyFrameY.Value = ActualHeight - GridForSheet.ActualOffset.Y;
            HideSheetStory.Begin();
        }
        private void HideSheetStory_Completed(object sender, object e)
        {
            while (SheetFrame.CanGoBack)
            {
                SheetFrame.GoBack();
            }
            GridForSheetBackground.Visibility = Visibility.Collapsed;
            try
            {
                _sheetTcs?.TrySetResult(true);
            }
            catch { }
        }

        private TaskCompletionSource<bool> _sheetTcs;

        public async Task ShowSheetAsync(Type pageType = null, object target = null)
        {
            // 如果已有未完成的 sheet，先尝试取消/完成它
            if (_sheetTcs != null && !_sheetTcs.Task.IsCompleted)
            {
                try { _sheetTcs.TrySetCanceled(); } catch { }
            }

            GridForSheetBackground.Visibility = Visibility.Visible;
            SheetFrame.Navigate(pageType ?? typeof(BlankPage), target, new SuppressNavigationTransitionInfo());

            GridForSheetTranslate.Y = ActualHeight - GridForSheet.ActualOffset.Y;
            ShowSheetStory.Begin();

            GridForSheetGestureBackArea.Height = GridForSheet.ActualOffset.Y + 52;
            GridForSheetGestureBackArea.MaxWidth = 500 + 96;

            _sheetTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await _sheetTcs.Task.ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                // ignore
            }
        }

        double _sheetInitialMouseY = -1, _sheetInitialOffsetY = 0;
        private void SheetCommandBar_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {

            _sheetInitialMouseY = e.Position.Y;
            _sheetInitialOffsetY = GridForSheetTranslate.Y;
            ShowSheetStory.Begin();
            HideSheetStory.Begin();
        }
        private void SheetCommandBar_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            ShowSheetStory.Begin();
            ShowSheetStory.Stop();
            HideSheetStory.Stop();
            GridForSheetBlackBoard.Opacity = 0.4;
            double deltaY = e.Position.Y - _sheetInitialMouseY;
            //Trace.WriteLine(deltaY);
            if (deltaY > 0)
            {
                GridForSheetTranslate.Y = _sheetInitialOffsetY + deltaY;
            }
            else if (deltaY < 0)
            {
                if (ActualWidth >= 700)
                {
                    double a = ActualHeight * 0.1;
                    double mY = -(a * (-1 / (Math.Abs(deltaY - 0) / a + 1) + 1)) + 0;
                    GridForSheetTranslate.Y = mY;
                }
                else
                {
                    double a = ActualHeight * 0.01;
                    double mY = -(a * (-1 / (Math.Abs(deltaY - 0) / a + 1) + 1)) + 0;
                    GridForSheetTranslate.Y = mY;
                }
            }
        }
        private void SheetCommandBar_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double deltaY = e.Position.Y - _sheetInitialMouseY;
            //Trace.WriteLine((e.Velocities.Linear.Y, GridForSheet.ActualOffset.Y));
            if (e.Velocities.Linear.Y > 1 || deltaY > 0.4 * ActualHeight)
            {
                HideSheetKeyFrameY.Value = ActualHeight - GridForSheet.ActualOffset.Y;
                HideSheetExponentialEase.Exponent = (e.Velocities.Linear.Y) * 4;
                HideSheetStory.Begin();
                HideSheetExponentialEase.Exponent = 7;
            }
            else
            {
                ShowSheetStory.Begin();
            }
        }

        private void Button_GoToNewContactRequests_Click(object sender, RoutedEventArgs e)
        {
            ContentContainerNavigator(typeof(NewContactPages.NewContactRequests), "");
        }

        private void Button_GoToGroupInvitations_Click(object sender, RoutedEventArgs e)
        {
            ContentContainerNavigator(typeof(NewContactPages.NewGroupInvitations), "");
        }

        /*private void MyDetail_Back_Click(object sender, RoutedEventArgs e)
        {
            //NavMyDetailGrid.Visibility = Visibility.Collapsed;
            RefreshNavMainListGridVisibility();
        }*/

        private void BackSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            if (SheetFrame.CanGoBack)
            {
                SheetFrame.GoBack();
            }
        }

        private void SheetFrame_Navigated(object sender, NavigationEventArgs e)
        {
            UpdateSheetBackButtonVisibility();
        }

        private void UpdateSheetBackButtonVisibility()
        {
            var lastEntry = SheetFrame.BackStack.LastOrDefault();
            var showBack = SheetFrame.CanGoBack && lastEntry?.SourcePageType != typeof(BlankPage);
            SheetCommandBarLeft.Visibility = showBack ? Visibility.Visible : Visibility.Collapsed;
        }

    }
}

