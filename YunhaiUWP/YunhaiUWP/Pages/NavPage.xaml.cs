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
using Windows.Foundation;
using Windows.Foundation.Collections;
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
using Windows.Globalization.Collation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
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

        // 保存上一次获取的联系人 ID 集合，用于对比差异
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

        private async void RefreshContactGroups()
        {
            var app = Application.Current as App;
            if (app?.ContactInfoList == null) return;
            _contactGroups = GetContactsGrouped(app.ContactInfoList);
            ContactGroupedView.Source = _contactGroups;
            ContactList_ListView.ItemsSource = ContactGroupedView.View;
            Task.Delay(1);
            ContactList_ListView.SelectedIndex = -1;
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
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:5001";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:5001";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return string.Empty;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getContactListJson";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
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

        private async Task<string> FetchUserInfoAsync(string targetUserId = null, string targetKeyName = null, string targetEmail = null, string targetQRCodeId = null)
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
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:5001";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:5001";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return string.Empty;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getUserInfo";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId, TargetUserKeyName = targetKeyName, TargetUserEmail = targetEmail, TargetQRCodeId = targetQRCodeId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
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
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:5001";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:5001";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<ContactRequestDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getContactRequests";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, LastUtc = lastUtc, CurrentUtc = currentUtc };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return new List<ContactRequestDto>();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return System.Text.Json.JsonSerializer.Deserialize<List<ContactRequestDto>>(respText) ?? new List<ContactRequestDto>(); }
                catch (Exception ex) { Debug.WriteLine("FetchContactRequestsAsync parse error: " + ex + " resp=" + respText); return new List<ContactRequestDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchContactRequestsAsync error: " + ex);
                return new List<ContactRequestDto>();
            }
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

            // 启动后台消息接收占位循环（1秒一次），保证每次循环在上次完成后再执行
            StartMessageReceiveLoop();

            //
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += Dispatcher_AcceleratorKeyActivated;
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
            // 页面离开时停止后台循环，释放资源
            StopMessageReceiveLoop();
            base.OnNavigatedFrom(e);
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

                            // 使用 Dispatcher 更新 UI 或 ObservableCollection（其他逻辑）
                            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                            {
                                // 占位：目前不做任何其它 UI 更新
                                //Debug.WriteLine("Message receive tick");
                            });

                            // 等待 1 秒，再开始下一次循环（确保上一轮完成）
                            await Task.Delay(1000, token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Message loop error: {ex}");
                            // 出错后等待短暂时间再重试，避免忙循环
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

        private void Menu_NewChat_Click(object sender, RoutedEventArgs e)
        {
            NewChatGroup("New " + DateTime.Now.ToString(), (Application.Current as App).CurrentUserInfo.UserId);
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

        public void ContentContainerNavigator(Type PageType = null, String str = "")
        {
            //此处实现后台管理。
            if (PageType == null || ((PageType == typeof(ChatContentView) || PageType == typeof(ContactDetailView)) && (str == "" || str == null)))
            {
                return;
            }

            if(ContentContainer.Children.Count == 0 && ActualWidth < 700)
            {
                ContentOutline.Opacity = 0;
                ContentTranslate.X = ContentContainer.ActualWidth / 1.0;
                ShowContentStory.Begin();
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

            if (PageType == typeof(ChatContentView))
            {
                foreach (var OnBkgChatItem in (Application.Current as App).BkgChatList)
                {
                    ContactList_ListView.SelectedIndex = -1;
                    if (OnBkgChatItem.ChatId == str)
                    {
                        if (ContentContainer.Children.Count() != 0 && ((ContentContainer.Children[0] as Frame).Content as ChatContentView).thisChatId != str)
                        {
                            while (ContentContainer.Children.Count > 0)
                            {
                                ContentContainer.Children.RemoveAt(0);
                            }
                            ContentContainer.Children.Add(OnBkgChatItem.frame);
                        }
                        else if (ContentContainer.Children.Count() == 0)
                        {
                            ContentContainer.Children.Add(OnBkgChatItem.frame);
                        }
                        (OnBkgChatItem.frame.Content as ChatContentView).RefreshChatContent();
                        //Trace.WriteLine((ContentContainer.Children.Count(), (Application.Current as App).BkgChatList.Count()));

                        Page_SizeChanged(null, null);
                        return; //已有Frame
                    }
                }



                //新增Frame
                Class_BackgroundChatInfo ContentChatInfo = new Class_BackgroundChatInfo { ChatId = str, frame = new Frame() };
                //Class_ChatGroupInfo ChatGroupInfo = (Application.Current as App).ChatGroupInfo.FirstOrDefault(x => x.str == str);

                var ContentFrame = ContentChatInfo.frame;
                ContentFrame.CornerRadius = new CornerRadius(1);
                ContentFrame.Navigate(typeof(ChatContentView));
                (ContentFrame.Content as ChatContentView).LoadChatContent(str);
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
                if(currentContent.CanGoBack)
                {
                    currentContent.GoBack();
                }
                else if (currentContent.Content.GetType() == typeof(ChatContentView) && (currentContent.Content as ChatContentView).TryGoBack() == 1)
                {

                    ContentContainer.Children.RemoveAt(0);
                }
                else
                {

                    if (currentContent.GetType() != typeof(ChatContentView))
                    {
                        ContentContainer.Children.RemoveAt(0);
                        currentContent = null;
                    }
                }
                RefreshNavMainListGridVisibility();
            }
        }

        private void LoadChatAndContactViews()
        {
            //根据新消息，整理recent时间到ChatList。
            //


            Menu2_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Menu_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Page_SizeChanged(null, null);
        }

        private void NewChatGroup(string Name, String GroupMembers)
        {
            string ChatId = "chat" + DateTime.Now.ToString();
            string ChatName = Name;

            //添加到主列表
            (Application.Current as App).ChatList.Add(new Class_ChatList { ChatId = ChatId, ChatName = ChatName, RecentTime = "Now", RecentMsg = "Hello2", ChatImage = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/111.png")) });
            //添加到聊天组记录
            (Application.Current as App).ChatGroupInfo.Add(new Class_ChatGroupInfo { ChatId = ChatId, ChatName = ChatName, GroupMembers = GroupMembers ?? string.Empty, ChatImage = null });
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
