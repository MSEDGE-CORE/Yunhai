using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Concurrent;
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
using YunhaiUWP.FluentSheet;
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
        public bool IsPhotoPreviewOpen => PhotoPreviewLayer != null && PhotoPreviewLayer.IsOpen;

        /// <summary>分栏视图开启且窗口足够宽时才启用左右分栏；关闭时始终按窄屏单栏布局。</summary>
        private bool IsSplitViewActive => GeneralSettings.SplitViewEnabled && ActualWidth >= 700;

        /// <summary>设置页切换分栏开关后立即刷新当前布局；由分栏切到单栏时播放窄屏内容入场动画。</summary>
        public void RefreshSplitViewLayout(bool animate = false)
        {
            bool wasSplit = IsSplitViewActive;
            Page_SizeChanged(null, null);

            if (animate && wasSplit && !IsSplitViewActive &&
                ContentContainer.Children.Count > 0 &&
                !_isContentShowAnimating && !_isContentHideAnimating)
            {
                StartContentShowAnimation();
            }
        }

        public async Task ShowPhotoPreviewAsync(ChatContentView owner, IReadOnlyList<Class_ChatMessage> messages, int startIndex)
        {
            if (messages == null || messages.Count == 0) return;

            int mode = GeneralSettings.DefaultOpenPhoto;
            if (mode == 1) // 新窗口
            {
                var args = await PhotoLaunchHelper.BuildWindowArgsAsync(messages, startIndex);
                if (args.Items.Count > 0)
                {
                    if (await PhotoWindowPage.OpenAsync(args)) return;
                }
            }
            else if (mode == 2) // 系统默认应用
            {
                if (await PhotoLaunchHelper.LaunchSystemViewerAsync(messages, startIndex)) return;
            }

            if (PhotoPreviewLayer != null)
                await PhotoPreviewLayer.OpenAsync(owner, messages, startIndex);
        }

        /// <summary>
        /// 供非聊天气泡入口（如“查找聊天内容-图片”Tab）打开预览：
        /// 仍按设置走 主窗口(PhotoPreviewPage，含 ConnectedAnimation) / 新窗口(PhotoWindow) / 系统打开。
        /// </summary>
        public async Task ShowPhotoPreviewAsync(
            FrameworkElement animationSource,
            IReadOnlyList<Class_ChatMessage> messages,
            int startIndex,
            Func<string, Task<Windows.UI.Xaml.Controls.Image>> resolveTargetImageAsync = null)
        {
            if (messages == null || messages.Count == 0) return;

            int mode = GeneralSettings.DefaultOpenPhoto;
            if (mode == 1) // 新窗口
            {
                var args = await PhotoLaunchHelper.BuildWindowArgsAsync(messages, startIndex);
                if (args.Items.Count > 0)
                {
                    if (await PhotoWindowPage.OpenAsync(args)) return;
                }
            }
            else if (mode == 2) // 系统默认应用
            {
                if (await PhotoLaunchHelper.LaunchSystemViewerAsync(messages, startIndex)) return;
            }

            // 主窗口（或新窗口/系统打开失败回退）：走 PhotoPreviewPage 层，传入进入源与返回目标解析器
            if (PhotoPreviewLayer != null)
                await PhotoPreviewLayer.OpenFromElementAsync(animationSource, messages, startIndex, resolveTargetImageAsync);
        }

        public async Task ShowSinglePhotoPreviewAsync(ImageSource source, string imageBase64 = null, FrameworkElement animationSource = null)
        {
            if (source == null) return;

            int mode = GeneralSettings.DefaultOpenPhoto;
            if (mode == 1) // 新窗口
            {
                var args = await PhotoLaunchHelper.BuildSingleImageWindowArgsAsync(source, imageBase64);
                if (args.Items.Count > 0)
                {
                    if (await PhotoWindowPage.OpenAsync(args)) return;
                }
            }
            else if (mode == 2) // 系统默认应用
            {
                if (await PhotoLaunchHelper.LaunchSystemViewerForSingleImageAsync(imageBase64)) return;
            }

            if (PhotoPreviewLayer != null)
                await PhotoPreviewLayer.OpenSingleImageAsync(source, imageBase64, animationSource);
        }

        public Task ClosePhotoPreviewAsync(bool animated = true)
        {
            return PhotoPreviewLayer != null
                ? PhotoPreviewLayer.CloseAsync(animated)
                : Task.CompletedTask;
        }

        // Public API to close the sheet frame from child pages（程序化关闭，不弹确认）
        public void CloseSheet()
        {
            try
            {
                _ = SheetHost?.CloseSheetAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("NavPage.CloseSheet error: " + ex);
            }
        }

        // Cancellation token for message receive loop
        private CancellationTokenSource _messageLoopCts;
        // 新游标：只认服务端 thisServerUtc，-1 表示首次全量；不沿用旧的 _lastMessageUtc / _lastServerUtc
        private long _serverMessageCursorUtc = -1;
        private bool _messageSyncStateLoaded = false;
        private readonly object _syncStateLock = new object();
        private readonly SemaphoreSlim _syncStateSaveSemaphore = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> _historySyncedGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _historyInFlightGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer _timeRefreshTimer;

        // 搜索栏：1s 实时防抖 + 按钮立即搜索
        private DispatcherTimer _searchDebounceTimer;
        private CancellationTokenSource _searchCts;
        private int _searchSeq;
        private bool _isClearingSearch;
        private HashSet<string> _seenMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, (string ChatName, string ChatGroupType, List<string> MemberIds)> _cachedGroupInfo = new Dictionary<string, (string, string, List<string>)>();

        private HashSet<string> _knownContactIds = new HashSet<string>();
        // 已通过 getJoinedChatGroups 处理过（或本地缓存已存在）的群/单聊/Personal 会话 id；
        // 用于区分“新会话（当轮拉 detail）”与“旧会话（首次拉取后统一刷新一次 detail）”。
        private HashSet<string> _knownJoinedGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private ObservableCollection<GroupInfoList> _contactGroups = new ObservableCollection<GroupInfoList>();
        public static ObservableCollection<GroupInfoList> GetContactsGrouped(ObservableCollection<Class_ContactInfo> contacts)
        {
            return ContactGroupHelper.BuildGroups(contacts);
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
                        FillContactGroupImages();
                        RefreshOpenedChatViews();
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
        private async Task<HashSet<string>> ProcessContactDiffAsync(List<ContactJsonDto> currentList)
        {
            var addedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var currentIds = new HashSet<string>(currentList.Select(c => c.UserId ?? string.Empty));
                var added = currentIds.Except(_knownContactIds).ToList();
                foreach (var id in added) addedSet.Add(id);
                var removed = _knownContactIds.Except(currentIds).ToList();

                _knownContactIds = currentIds;

                var app = Application.Current as App;
                if (app == null) return addedSet;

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
                            RefreshOpenedChatViews();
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
            return addedSet;
        }

        /// <summary>
        /// 应用启动后首次 getContactListJson 成功时执行一次：全量 getUserInfo 校正备注/昵称/头像，
        /// 同步聊天列表显示名并落盘，避免本地旧缓存覆盖服务端备注。
        /// </summary>
        private async Task RefreshAllContactUserInfoAsync(List<ContactJsonDto> currentList, HashSet<string> excludeIds = null)
        {
            try
            {
                var currentIds = new HashSet<string>(currentList.Select(c => c.UserId ?? string.Empty));
                var fetched = new List<(string id, string display, string key, string remark, string custom, byte[] bytes, string imageBase64)>();
                foreach (var cid in currentIds)
                {
                    if (string.IsNullOrEmpty(cid)) continue;
                    // 本轮刚新增并已拉过 detail 的联系人不重复请求
                    if (excludeIds != null && excludeIds.Contains(cid)) continue;
                    string displayName = cid;
                    string keyName = string.Empty;
                    string remark = string.Empty;
                    string customText = string.Empty;
                    byte[] imageBytes = null;
                    string imageBase64 = string.Empty;

                    try
                    {
                        var detailJson = await FetchUserInfoAsync(targetUserId: cid).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(detailJson))
                        {
                            var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                            var parsed = System.Text.Json.JsonSerializer.Deserialize<Class_UserInfoDto>(detailJson, opts);
                            if (parsed != null)
                            {
                                displayName = parsed.UserName ?? cid;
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

                    fetched.Add((cid, displayName, keyName, remark, customText, imageBytes, imageBase64));
                }

                var app = Application.Current as App;
                if (app?.ContactInfoList == null) return;

                var tcs = new TaskCompletionSource<bool>();
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        for (int i = app.ContactInfoList.Count - 1; i >= 0; i--)
                            if (!currentIds.Contains(app.ContactInfoList[i].ContactId ?? string.Empty))
                                app.ContactInfoList.RemoveAt(i);

                        foreach (var f in fetched)
                        {
                            var existing = app.ContactInfoList.FirstOrDefault(c => c.ContactId == f.id);
                            BitmapImage bmp = null;
                            if (f.bytes != null)
                            {
                                try
                                {
                                    var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                    await stream.WriteAsync(f.bytes.AsBuffer()).AsTask().ConfigureAwait(true);
                                    stream.Seek(0);
                                    bmp = new BitmapImage();
                                    await bmp.SetSourceAsync(stream);
                                }
                                catch { }
                            }

                            var display = !string.IsNullOrEmpty(f.remark) ? f.remark : f.display;
                            if (existing == null)
                            {
                                app.ContactInfoList.Add(new Class_ContactInfo
                                {
                                    ContactId = f.id,
                                    ContactKeyName = f.key,
                                    RemarkForContact = f.remark,
                                    ContactName = f.display,
                                    ContactImage = bmp,
                                    ContactImageBase64 = f.imageBase64,
                                    ContactCustomText = f.custom,
                                    DisplayName = display
                                });
                            }
                            else
                            {
                                existing.ContactKeyName = f.key;
                                existing.RemarkForContact = f.remark;
                                existing.ContactName = f.display;
                                existing.ContactCustomText = f.custom;
                                existing.ContactImageBase64 = f.imageBase64;
                                if (bmp != null) existing.ContactImage = bmp;
                                existing.DisplayName = display;
                            }
                        }

                        _knownContactIds = currentIds;
                        RefreshContactGroups();
                        FillContactGroupImages();
                        RefreshOpenedChatViews();
                        tcs.SetResult(true);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"RefreshAllContactUserInfoAsync UI update error: {ex}");
                        tcs.TrySetResult(false);
                    }
                });
                await tcs.Task.ConfigureAwait(false);

                await App.SaveContactsLocallyAsync(app.CurrentUserInfo?.UserId, app.ContactInfoList).ConfigureAwait(false);
                await App.SaveChatListLocallyAsync(app.CurrentUserInfo?.UserId, app.ChatList, app.ChatGroupInfo).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RefreshAllContactUserInfoAsync error: {ex}");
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

        private record ChatMessageDto { public string MessageId { get; set; } public long MessageSentUtc { get; set; } public string FromUserId { get; set; } public string ToChatGroupId { get; set; } public string MessageType { get; set; } public string MessageContent { get; set; } public string MessageQuoteMessageId { get; set; } public string MessageStatus { get; set; } public string ReadMembers { get; set; } public string ToChatGroupName { get; set; } public string ToChatGroupType { get; set; } public List<string> ToChatGroupMembers { get; set; } public string FromUserNickName { get; set; } }

        private record JoinedChatGroupDto { public string ChatGroupId { get; set; } public string ChatGroupName { get; set; } public string ChatGroupType { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } public string GroupImageBase64 { get; set; } public List<string> GroupMembers { get; set; } }

        internal record CustomizedChatGroupDto { public bool ShowOnTop { get; set; } public int DoNotDisturb { get; set; } public string RemarkForGroup { get; set; } public string MyNickName { get; set; } public string MemberRole { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } }

        internal record ChatGroupDetailDto { public string ChatGroupId { get; set; } public string ChatGroupName { get; set; } public string ChatGroupType { get; set; } public string ChatGroupKeyName { get; set; } public string ChatGroupDescription { get; set; } public string GroupImageBase64 { get; set; } public List<string> GroupMembers { get; set; } }

        // 应用启动后首次 getContactListJson / getJoinedChatGroups 成功后各做一次全量服务端校正并落盘
        private bool _initialContactFullRefreshDone;
        private bool _initialGroupRemarkFullRefreshDone;

        private Dictionary<string, int> _cachedDoNotDisturb = new Dictionary<string, int>();

        internal void SetCachedDoNotDisturb(string groupId, int value)
        {
            if (!string.IsNullOrEmpty(groupId)) _cachedDoNotDisturb[groupId] = value;
        }

        internal void SetCachedRemarkForGroup(string groupId, string value)
        {
            if (!string.IsNullOrEmpty(groupId)) _cachedRemarkForGroup[groupId] = value ?? "";
        }

        internal string GetCachedRemarkForGroup(string groupId)
        {
            return (!string.IsNullOrEmpty(groupId) && _cachedRemarkForGroup.TryGetValue(groupId, out var val)) ? (val ?? "") : "";
        }

        internal void SetCachedMyNickName(string groupId, string value)
        {
            if (string.IsNullOrEmpty(groupId)) return;
            // 清空昵称时移除缓存键，避免轮询「非空才写回」导致旧昵称残留
            if (string.IsNullOrEmpty(value)) _cachedMyNickName.Remove(groupId);
            else _cachedMyNickName[groupId] = value;
        }
        private Dictionary<string, string> _cachedMyNickName = new Dictionary<string, string>();
        private ConcurrentDictionary<string, string> _cachedRemarkForGroup = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _cachedMyRole = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<Class_ChatMessage>> _cachedMessagesPerGroup = new Dictionary<string, List<Class_ChatMessage>>();
        // 本机已删除消息 id：独立于 _cachedMessagesPerGroup 的加载时序，供会话列表预览过滤使用。
        private readonly HashSet<string> _locallyDeletedMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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

        internal static async Task<bool> SetChatGroupDetailAsync(string targetGroupId, string chatGroupName, string chatGroupDescription, string groupImageBase64 = null)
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
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetGroupId = targetGroupId, ChatGroupName = chatGroupName, ChatGroupDescription = chatGroupDescription, GroupImageBase64 = groupImageBase64 };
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

        // 会话列表预览只展示第一行：与前后台 Toast 共用 MessageTextFormatter，保证显示文本完全一致。
        private static string FormatRecentMsg(string messageType, string messageContent, string fromUserId, string toChatGroupType, List<string> toChatGroupMembers, string currentUserId, ObservableCollection<Class_ContactInfo> contactList, string currentUserName, Dictionary<string, string> cachedMyNickName, string toChatGroupId, string fromUserNickName)
        {
            return MessageTextFormatter.FormatRecentMsg(
                messageType, messageContent, fromUserId, toChatGroupType, toChatGroupMembers,
                currentUserId, contactList, currentUserName, cachedMyNickName, toChatGroupId,
                fromUserNickName,
                uid => TryGetCachedUserName(uid, out var name) ? name : null);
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
                else if (handledStatus == -2)
                {
                    time += "  已过期";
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
        // 跨会话与聊天页共享的非好友用户名缓存（userId -> UserName），配合去重请求避免重复拉取
        private static readonly object _userNameCacheLock = new object();
        private static readonly Dictionary<string, string> _nonFriendUserNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _userNameFetchingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> _userNameFetchFailedTicks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        internal static bool TryGetCachedUserName(string userId, out string userName)
        {
            userName = null;
            if (string.IsNullOrEmpty(userId)) return false;
            lock (_userNameCacheLock)
            {
                if (_nonFriendUserNameCache.TryGetValue(userId, out var cached) && !string.IsNullOrEmpty(cached))
                {
                    userName = cached;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 去重拉取用户 UserName：命中缓存立即在 UI 线程回调；未命中则合并并发请求，失败设 60s 冷却防止轮询刷请求。
        /// onResolved 始终通过 UI Dispatcher 回调。
        /// </summary>
        internal static async Task RequestUserNameAsync(string userId, Action<string, string> onResolved = null)
        {
            if (string.IsNullOrEmpty(userId)) return;
            // 调用方在 UI 线程时先捕获其 Dispatcher；不能在 await 后用 ConfigureAwait(false) 的线程取 CoreWindow
            Windows.UI.Core.CoreDispatcher dispatcher = null;
            try
            {
                dispatcher = Window.Current?.Dispatcher
                    ?? Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
            }
            catch { }

            lock (_userNameCacheLock)
            {
                if (_nonFriendUserNameCache.TryGetValue(userId, out var cached) && !string.IsNullOrEmpty(cached))
                {
                    // 已缓存无需重复请求；调用方仅在缓存未命中时调用，这里直接返回
                    return;
                }
                if (_userNameFetchingIds.Contains(userId)) return;
                if (_userNameFetchFailedTicks.TryGetValue(userId, out var failTicks)
                    && DateTime.UtcNow.Ticks - failTicks < TimeSpan.FromSeconds(60).Ticks) return;
                _userNameFetchingIds.Add(userId);
            }

            string resolvedName = null;
            try
            {
                var json = await FetchUserInfoAsync(targetUserId: userId).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(json))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                        && root.TryGetProperty("UserName", out var nameProp)
                        && nameProp.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        resolvedName = nameProp.GetString();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("RequestUserNameAsync error: " + ex);
            }

            lock (_userNameCacheLock)
            {
                _userNameFetchingIds.Remove(userId);
                if (!string.IsNullOrEmpty(resolvedName))
                {
                    _nonFriendUserNameCache[userId] = resolvedName;
                    _userNameFetchFailedTicks.Remove(userId);
                }
                else
                {
                    _userNameFetchFailedTicks[userId] = DateTime.UtcNow.Ticks;
                    return;
                }
            }

            if (onResolved != null && dispatcher != null)
            {
                await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => onResolved(userId, resolvedName));
            }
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

        // 新版拉取：带 LastServerUtc 走新版混型数组 [thisServerUtc, {msg}...]。
        // success=false 表示网络/HTTP/鉴权失败或空数组（服务端鉴权失败返 []），不能推进任何游标。
        private async Task<(bool success, long? thisServerUtc, List<ChatMessageDto> messages)> FetchNewChatMessagesAsync(long lastServerUtc, bool containAlreadyReadUpdates = false)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return (false, null, null);
                string storedPwd = string.Empty;
                try { if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail)) { var vault = new Windows.Security.Credentials.PasswordVault(); try { var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail); cred?.RetrievePassword(); storedPwd = cred?.Password ?? string.Empty; } catch { } } }
                catch { }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return (false, null, null);

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getNewChatMessages";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, LastServerUtc = lastServerUtc, ContainAlreadyReadUpdates = containAlreadyReadUpdates };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, null, null);
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                using var doc = System.Text.Json.JsonDocument.Parse(respText);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Array || root.GetArrayLength() == 0)
                    return (false, null, null);

                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                if (root[0].ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    long ts = root[0].GetInt64();
                    var list = new List<ChatMessageDto>();
                    for (int i = 1; i < root.GetArrayLength(); i++)
                    {
                        if (root[i].ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var item = System.Text.Json.JsonSerializer.Deserialize<ChatMessageDto>(root[i].GetRawText(), opts);
                        if (item != null) list.Add(item);
                    }
                    return (true, ts, list);
                }

                // 兼容服务端旧版纯对象数组：不更新 LastServerUtc
                var legacy = System.Text.Json.JsonSerializer.Deserialize<List<ChatMessageDto>>(respText, opts) ?? new List<ChatMessageDto>();
                return (true, null, legacy);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchNewChatMessagesAsync error: " + ex);
                return (false, null, null);
            }
        }

        // 拉取指定 Group 的全量历史；失败/非群成员返回 null
        private async Task<List<ChatMessageDto>> FetchGroupHistoryAsync(string groupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null || string.IsNullOrEmpty(groupId)) return null;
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
                var url = server.TrimEnd('/') + "/api/getHistoryChatMessages";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, GroupId = groupId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                return System.Text.Json.JsonSerializer.Deserialize<List<ChatMessageDto>>(respText, opts);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchGroupHistoryAsync error: " + ex);
                return null;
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

        // ===== 1s 循环：拉群/联系人 id，新实体拉 detail，旧实体首次刷新 detail =====

        private sealed class ContactUserDetail
        {
            public string UserId { get; set; }
            public string UserName { get; set; }
            public string UserKeyName { get; set; }
            public string RemarkForContact { get; set; }
            public string UserCustomText { get; set; }
            public string UserImageBase64 { get; set; }
        }

        private async Task<ContactUserDetail> FetchContactUserDetailAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            try
            {
                var detailJson = await FetchUserInfoAsync(targetUserId: userId).ConfigureAwait(false);
                if (string.IsNullOrEmpty(detailJson)) return null;
                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var parsed = System.Text.Json.JsonSerializer.Deserialize<Class_UserInfoDto>(detailJson, opts);
                if (parsed == null) return null;
                return new ContactUserDetail
                {
                    UserId = userId,
                    UserName = parsed.UserName,
                    UserKeyName = parsed.UserKeyName,
                    RemarkForContact = parsed.RemarkForContact,
                    UserCustomText = parsed.UserCustomText,
                    UserImageBase64 = parsed.UserImage
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FetchContactUserDetailAsync error: " + ex);
                return null;
            }
        }

        private void CacheCustomizedChatGroupSettings(string groupId, CustomizedChatGroupDto settings)
        {
            if (string.IsNullOrEmpty(groupId) || settings == null) return;
            _cachedRemarkForGroup[groupId] = settings.RemarkForGroup ?? "";
            if (settings.DoNotDisturb >= 0) _cachedDoNotDisturb[groupId] = settings.DoNotDisturb;
            if (!string.IsNullOrEmpty(settings.MyNickName)) _cachedMyNickName[groupId] = settings.MyNickName;
            if (!string.IsNullOrEmpty(settings.MemberRole)) lock (_cachedMyRole) _cachedMyRole[groupId] = settings.MemberRole;
        }

        private static string FindOtherMember(JoinedChatGroupDto g, string currentUserId)
        {
            if (g?.GroupMembers == null) return null;
            return g.GroupMembers.FirstOrDefault(m => !string.IsNullOrEmpty(m) && !string.Equals(m, currentUserId, StringComparison.OrdinalIgnoreCase));
        }

        private async Task<string> GetContactIdFromUiAsync(string groupId)
        {
            string contactId = null;
            await RunOnUiThreadAsync(() =>
            {
                var app = Application.Current as App;
                contactId = app?.ChatList?.FirstOrDefault(cl => cl.ChatId == groupId)?.ContactId;
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            return contactId;
        }

        private bool UpdateCachedGroupInfo(string groupId, string chatName, string groupType, List<string> members)
        {
            if (string.IsNullOrEmpty(groupId)) return false;
            string name = string.IsNullOrEmpty(chatName) ? groupId : chatName;
            members = members ?? new List<string>();
            if (_cachedGroupInfo.TryGetValue(groupId, out var prev)
                && string.Equals(prev.Item1, name, StringComparison.Ordinal)
                && string.Equals(prev.Item2, groupType, StringComparison.Ordinal)
                && prev.Item3 != null && prev.Item3.SequenceEqual(members))
            {
                return false;
            }
            _cachedGroupInfo[groupId] = (name, groupType, members);
            return true;
        }

        private async Task RunOnUiThreadAsync(Func<Task> action)
        {
            if (Dispatcher.HasThreadAccess)
            {
                await action();
                return;
            }
            var tcs = new TaskCompletionSource<bool>();
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("RunOnUiThreadAsync error: " + ex);
                    tcs.TrySetResult(false);
                }
            });
            await tcs.Task.ConfigureAwait(false);
        }

        /// <summary>
        /// 循环第 1 步：处理 getJoinedChatGroups 返回的群/单聊/Personal 会话。
        /// - 新 Group：拉定制设置（备注/免打扰/角色/群昵称）作为 detail；群名/头像/成员直接用响应刷新
        /// - 新 Contact 单聊：拉对方 getUserInfo detail
        /// - 所有 Group 的基本信息直接用响应刷新；Personal 首次在此补建（幂等）
        /// 返回本轮新出现的会话 id（供第 3 步只刷新旧会话 detail）。
        /// </summary>
        private async Task<HashSet<string>> ProcessJoinedGroupsStepAsync(List<JoinedChatGroupDto> groups)
        {
            var newGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (groups == null || groups.Count == 0) return newGroupIds;
                var app = Application.Current as App;
                if (app?.ChatGroupInfo == null || app.ChatList == null) return newGroupIds;
                var currentUserId = app.CurrentUserInfo?.UserId ?? "";

                var incomingIds = new HashSet<string>(
                    groups.Where(g => g != null && !string.IsNullOrEmpty(g.ChatGroupId)).Select(g => g.ChatGroupId),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var gid in incomingIds)
                {
                    if (!_knownJoinedGroupIds.Contains(gid)) newGroupIds.Add(gid);
                }
                _knownJoinedGroupIds = incomingIds;

                // 新 Group：拉群定制设置（detail）
                foreach (var g in groups)
                {
                    if (g == null || string.IsNullOrEmpty(g.ChatGroupId)) continue;
                    if (!newGroupIds.Contains(g.ChatGroupId)) continue;
                    if (!string.Equals(g.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var settings = await FetchCustomizedChatGroupAsync(g.ChatGroupId).ConfigureAwait(false);
                        CacheCustomizedChatGroupSettings(g.ChatGroupId, settings);
                    }
                    catch (Exception ex) { Debug.WriteLine($"[JoinedGroups] new group customized fetch {g.ChatGroupId} error: {ex}"); }
                }

                // 新 Contact 单聊：拉对方用户 detail
                var newContactDetails = new Dictionary<string, ContactUserDetail>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups)
                {
                    if (g == null || string.IsNullOrEmpty(g.ChatGroupId)) continue;
                    if (!newGroupIds.Contains(g.ChatGroupId)) continue;
                    if (!string.Equals(g.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase)) continue;
                    var otherId = FindOtherMember(g, currentUserId);
                    if (string.IsNullOrEmpty(otherId))
                        otherId = await GetContactIdFromUiAsync(g.ChatGroupId).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(otherId)) continue;
                    var detail = await FetchContactUserDetailAsync(otherId).ConfigureAwait(false);
                    if (detail != null) newContactDetails[g.ChatGroupId] = detail;
                }

                await ApplyJoinedGroupsToUiAsync(groups, newContactDetails).ConfigureAwait(false);

                // Group 类型拉起一次全量历史（Queue 内部按已同步/进行中去重）
                foreach (var g in groups)
                {
                    if (g == null || string.IsNullOrEmpty(g.ChatGroupId)) continue;
                    if (string.Equals(g.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase))
                        QueueGroupHistorySync(g.ChatGroupId);
                }
            }
            catch (Exception ex) { Debug.WriteLine("ProcessJoinedGroupsStepAsync error: " + ex); }
            return newGroupIds;
        }

        /// <summary>
        /// 把 getJoinedChatGroups 响应（以及可选的新/旧 Contact 对方 detail）应用到 UI 线程的
        /// ChatGroupInfo / ChatList / _cachedGroupInfo。只在 UI 线程执行。
        /// </summary>
        private async Task ApplyJoinedGroupsToUiAsync(List<JoinedChatGroupDto> groups, Dictionary<string, ContactUserDetail> contactDetails)
        {
            if (groups == null || groups.Count == 0) return;
            await RunOnUiThreadAsync(async () =>
            {
                var app = Application.Current as App;
                if (app?.ChatList == null || app.ChatGroupInfo == null) return;
                var currentUserId = app.CurrentUserInfo?.UserId ?? "";
                bool chatListChanged = false;
                bool refreshViews = false;

                foreach (var g in groups)
                {
                    if (g == null || string.IsNullOrEmpty(g.ChatGroupId)) continue;

                    if (string.Equals(g.ChatGroupType, "Personal", StringComparison.OrdinalIgnoreCase))
                    {
                        // 首次 Personal 在此补建（每次循环幂等）
                        var user = app.CurrentUserInfo;
                        if (user == null) continue;
                        var personalDisplayName = user.UserName ?? "";
                        var members = g.GroupMembers ?? new List<string>();
                        UpdateCachedGroupInfo(g.ChatGroupId, personalDisplayName, "Personal", members);

                        var personalGroupInfo = app.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == g.ChatGroupId);
                        if (personalGroupInfo == null)
                        {
                            app.ChatGroupInfo.Add(new Class_ChatGroupInfo
                            {
                                ChatId = g.ChatGroupId,
                                ChatName = personalDisplayName,
                                ChatImage = user.UserImage,
                                GroupMembers = "",
                                ChatGroupType = "Personal",
                                ChatGroupKeyName = g.ChatGroupKeyName ?? "",
                                ChatGroupDescription = g.ChatGroupDescription ?? ""
                            });
                            chatListChanged = true;
                        }
                        else
                        {
                            if (personalGroupInfo.ChatGroupType != "Personal") { personalGroupInfo.ChatGroupType = "Personal"; chatListChanged = true; }
                            if (!string.Equals(personalGroupInfo.ChatName, personalDisplayName, StringComparison.Ordinal)) { personalGroupInfo.ChatName = personalDisplayName; chatListChanged = true; }
                            if (personalGroupInfo.ChatImage == null && user.UserImage != null) { personalGroupInfo.ChatImage = user.UserImage; chatListChanged = true; }
                        }

                        var personalChatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == g.ChatGroupId);
                        if (personalChatItem == null)
                        {
                            app.ChatList.Add(new Class_ChatList
                            {
                                ChatId = g.ChatGroupId,
                                ContactId = user.UserId ?? "",
                                ChatName = personalDisplayName,
                                ChatImage = user.UserImage,
                                RecentMsg = "",
                                RecentTime = ""
                            });
                            chatListChanged = true;
                        }
                        else
                        {
                            if (!string.Equals(personalChatItem.ChatName, personalDisplayName, StringComparison.Ordinal)) { personalChatItem.ChatName = personalDisplayName; chatListChanged = true; }
                            if (personalChatItem.ChatImage == null && user.UserImage != null) { personalChatItem.ChatImage = user.UserImage; chatListChanged = true; }
                        }
                        continue;
                    }

                    if (string.Equals(g.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase))
                    {
                        var members = g.GroupMembers ?? new List<string>();
                        var chatItemX = app.ChatList.FirstOrDefault(cl => cl.ChatId == g.ChatGroupId);
                        var otherId = FindOtherMember(g, currentUserId);
                        if (string.IsNullOrEmpty(otherId) && _cachedGroupInfo.TryGetValue(g.ChatGroupId, out var cachedContact))
                            otherId = cachedContact.Item3?.FirstOrDefault(m => !string.IsNullOrEmpty(m) && !string.Equals(m, currentUserId, StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(otherId) && !string.IsNullOrEmpty(chatItemX?.ContactId))
                            otherId = chatItemX.ContactId;

                        ContactUserDetail detail = null;
                        if (contactDetails != null) contactDetails.TryGetValue(g.ChatGroupId, out detail);
                        if (detail != null && string.IsNullOrEmpty(otherId)) otherId = detail.UserId;

                        var local = !string.IsNullOrEmpty(otherId) ? app.ContactInfoList?.FirstOrDefault(c => c.ContactId == otherId) : null;
                        var localDisplay = local?.DisplayName;
                        if (string.Equals(localDisplay, otherId, StringComparison.Ordinal)) localDisplay = null;

                        string display = null;
                        BitmapImage serverBmp = null;
                        if (detail != null)
                        {
                            if (!string.IsNullOrEmpty(detail.UserImageBase64))
                            {
                                try { serverBmp = await App.Base64ToBitmapImageAsync(detail.UserImageBase64).ConfigureAwait(true); } catch { }
                            }
                            var serverName = detail.UserName;
                            var serverKeyName = detail.UserKeyName;
                            var serverRemark = detail.RemarkForContact;
                            // 显示名优先级：备注(服务端/本地) > 昵称 > 本地显示名(排除 id) > 账号
                            display = !string.IsNullOrEmpty(serverRemark) ? serverRemark
                                    : !string.IsNullOrEmpty(local?.RemarkForContact) ? local.RemarkForContact
                                    : !string.IsNullOrEmpty(serverName) ? serverName
                                    : !string.IsNullOrEmpty(localDisplay) ? localDisplay
                                    : !string.IsNullOrEmpty(serverKeyName) ? serverKeyName : null;
                        }
                        else
                        {
                            // 旧单聊 step1 尚未刷新 detail：保留已有有效显示名，否则回退本地联系人信息
                            var existingGi = app.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == g.ChatGroupId);
                            var existingName = chatItemX?.ChatName;
                            if (!string.IsNullOrEmpty(existingName) && !string.Equals(existingName, g.ChatGroupId, StringComparison.Ordinal)) display = existingName;
                            else if (!string.IsNullOrEmpty(existingGi?.ChatName) && !string.Equals(existingGi.ChatName, g.ChatGroupId, StringComparison.Ordinal)) display = existingGi.ChatName;
                            else if (!string.IsNullOrEmpty(local?.RemarkForContact)) display = local.RemarkForContact;
                            else if (!string.IsNullOrEmpty(localDisplay)) display = localDisplay;
                            else if (!string.IsNullOrEmpty(local?.ContactName) && !string.Equals(local.ContactName, otherId, StringComparison.Ordinal)) display = local.ContactName;
                        }
                        var contactBmp = local?.ContactImage ?? serverBmp;

                        if (!string.IsNullOrEmpty(otherId))
                        {
                            UpdateCachedGroupInfo(g.ChatGroupId, display, "Contact", members);

                            var contactGroupInfo = app.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == g.ChatGroupId);
                            if (contactGroupInfo == null)
                            {
                                contactGroupInfo = new Class_ChatGroupInfo
                                {
                                    ChatId = g.ChatGroupId,
                                    ChatName = display ?? g.ChatGroupId,
                                    ChatGroupType = "Contact",
                                    GroupMembers = string.Join(",", members)
                                };
                                app.ChatGroupInfo.Add(contactGroupInfo);
                                chatListChanged = true;
                            }
                            if (contactGroupInfo.ChatGroupType != "Contact") { contactGroupInfo.ChatGroupType = "Contact"; chatListChanged = true; }
                            if (!string.IsNullOrEmpty(display) && !string.Equals(contactGroupInfo.ChatName, display, StringComparison.Ordinal))
                            {
                                contactGroupInfo.ChatName = display;
                                chatListChanged = true;
                                refreshViews = true;
                            }
                            if (contactBmp != null && !ReferenceEquals(contactGroupInfo.ChatImage, contactBmp))
                            {
                                contactGroupInfo.ChatImage = contactBmp;
                                chatListChanged = true;
                                refreshViews = true;
                            }

                            var contactChatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == g.ChatGroupId);
                            if (contactChatItem == null)
                            {
                                contactChatItem = new Class_ChatList
                                {
                                    ChatId = g.ChatGroupId,
                                    ContactId = otherId,
                                    ChatName = display ?? g.ChatGroupId,
                                    ChatImage = contactBmp,
                                    RecentMsgUtc = 0,
                                    RecentMsg = "",
                                    RecentTime = "",
                                    DoNotDisturb = _cachedDoNotDisturb.ContainsKey(g.ChatGroupId) ? _cachedDoNotDisturb[g.ChatGroupId] : 0
                                };
                                app.ChatList.Insert(0, contactChatItem);
                                chatListChanged = true;
                                refreshViews = true;
                            }
                            else
                            {
                                if (!string.Equals(contactChatItem.ContactId, otherId, StringComparison.Ordinal))
                                {
                                    contactChatItem.ContactId = otherId;
                                    chatListChanged = true;
                                }
                            }
                            if (!string.IsNullOrEmpty(display) && !string.Equals(contactChatItem.ChatName, display, StringComparison.Ordinal))
                            {
                                contactChatItem.ChatName = display;
                                chatListChanged = true;
                                refreshViews = true;
                            }
                            if (contactBmp != null && !ReferenceEquals(contactChatItem.ChatImage, contactBmp))
                            {
                                contactChatItem.ChatImage = contactBmp;
                                chatListChanged = true;
                                refreshViews = true;
                            }
                        }
                        continue;
                    }

                    // Group 类型：名称/头像/成员直接来自 getJoinedChatGroups 响应
                    var groupType = string.IsNullOrEmpty(g.ChatGroupType) ? "Group" : g.ChatGroupType;
                    var name = !string.IsNullOrEmpty(g.ChatGroupName) ? g.ChatGroupName : null;
                    var groupInfo = app.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == g.ChatGroupId);
                    var chatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == g.ChatGroupId);

                    BitmapImage bmp = null;
                    if (!string.IsNullOrEmpty(g.GroupImageBase64))
                    {
                        bool sameBase64 = groupInfo != null
                            && groupInfo.ChatImage != null
                            && string.Equals(groupInfo.ChatImageBase64, g.GroupImageBase64, StringComparison.Ordinal);
                        bool needDecode = !sameBase64 || (chatItem != null && chatItem.ChatImage == null);
                        if (needDecode)
                        {
                            try { bmp = await App.Base64ToBitmapImageAsync(g.GroupImageBase64).ConfigureAwait(true); } catch { }
                        }
                        else
                        {
                            bmp = groupInfo?.ChatImage;
                        }
                    }

                    // 群备注缓存尚未就绪（冷启动旧群在 step3 才拉取）时，不能用群名覆盖本地已保留的备注显示名；
                    // 仅在「备注已拉取」或本地没有可用显示名时才用服务端群名。
                    bool remarkKnown = _cachedRemarkForGroup.TryGetValue(g.ChatGroupId, out var cachedRemark);
                    var remark = remarkKnown ? cachedRemark : null;
                    string displayName;
                    if (remarkKnown)
                    {
                        displayName = !string.IsNullOrEmpty(remark) ? remark : name;
                    }
                    else
                    {
                        var existingName = !string.IsNullOrEmpty(groupInfo?.ChatName) && !string.Equals(groupInfo.ChatName, g.ChatGroupId, StringComparison.Ordinal)
                            ? groupInfo.ChatName
                            : (!string.IsNullOrEmpty(chatItem?.ChatName) && !string.Equals(chatItem.ChatName, g.ChatGroupId, StringComparison.Ordinal) ? chatItem.ChatName : null);
                        displayName = existingName ?? name;
                    }
                    var groupMembers = g.GroupMembers ?? new List<string>();

                    if (groupInfo == null)
                    {
                        groupInfo = new Class_ChatGroupInfo
                        {
                            ChatId = g.ChatGroupId,
                            ChatGroupType = groupType,
                            GroupMembers = string.Join(",", groupMembers)
                        };
                        app.ChatGroupInfo.Add(groupInfo);
                        chatListChanged = true;
                    }
                    else if (string.IsNullOrEmpty(groupInfo.ChatGroupType))
                    {
                        groupInfo.ChatGroupType = groupType;
                        chatListChanged = true;
                    }
                    if (displayName != null && !string.Equals(groupInfo.ChatName, displayName, StringComparison.Ordinal))
                    {
                        groupInfo.ChatName = displayName;
                        chatListChanged = true;
                        refreshViews = true;
                    }
                    UpdateCachedGroupInfo(g.ChatGroupId, !string.IsNullOrEmpty(displayName) ? displayName : groupInfo.ChatName, groupType, groupMembers);

                    if (bmp != null && (groupInfo.ChatImage == null || chatItem?.ChatImage == null || !string.Equals(groupInfo.ChatImageBase64, g.GroupImageBase64, StringComparison.Ordinal)))
                    {
                        groupInfo.ChatImage = bmp;
                        groupInfo.ChatImageBase64 = g.GroupImageBase64;
                        if (chatItem != null) chatItem.ChatImage = bmp;
                        chatListChanged = true;
                        refreshViews = true;
                    }

                    if (chatItem == null && string.Equals(groupType, "Group", StringComparison.OrdinalIgnoreCase))
                    {
                        var displayGroupName = !string.IsNullOrEmpty(displayName) ? displayName : g.ChatGroupId;
                        chatItem = new Class_ChatList
                        {
                            ChatId = g.ChatGroupId,
                            ContactId = "",
                            ChatName = displayGroupName,
                            ChatImage = bmp,
                            RecentMsgUtc = 0,
                            RecentMsg = "",
                            RecentTime = "",
                            UnreadMsgCount = ComputeUnreadCountFromCache(g.ChatGroupId, currentUserId),
                            DoNotDisturb = _cachedDoNotDisturb.ContainsKey(g.ChatGroupId) ? _cachedDoNotDisturb[g.ChatGroupId] : 0
                        };
                        app.ChatList.Add(chatItem);
                        RebuildChatListPreviewFromCache(g.ChatGroupId);
                        chatListChanged = true;
                        refreshViews = true;
                    }

                    if (chatItem != null)
                    {
                        if (displayName != null && !string.Equals(chatItem.ChatName, displayName, StringComparison.Ordinal))
                        {
                            chatItem.ChatName = displayName;
                            chatListChanged = true;
                            refreshViews = true;
                        }
                        if (bmp != null && chatItem.ChatImage == null)
                        {
                            chatItem.ChatImage = bmp;
                            chatListChanged = true;
                            refreshViews = true;
                        }
                        if (_cachedDoNotDisturb.TryGetValue(g.ChatGroupId, out var dnd) && chatItem.DoNotDisturb != dnd)
                        {
                            chatItem.DoNotDisturb = dnd;
                            chatListChanged = true;
                        }
                    }
                }

                if (chatListChanged)
                {
                    SortChatListByRecentUtc(app.ChatList);
                    try { await App.SaveChatListLocallyAsync(currentUserId, app.ChatList, app.ChatGroupInfo); } catch { }
                }
                if (chatListChanged || refreshViews)
                {
                    FillContactGroupImages();
                    RefreshOpenedChatViews();
                }
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// 循环第 3 步：仅首次刷新“旧实体”的 detail。
        /// - 旧联系人：全量 getUserInfo 校正（排除本轮新增联系人）
        /// - 旧 Group：逐个拉群定制设置（备注/免打扰/角色/群昵称）
        /// - 旧 Contact 单聊：拉对方用户 detail
        /// </summary>
        private async Task RefreshOldGroupDetailsOnceAsync(List<JoinedChatGroupDto> groups, HashSet<string> newGroupIds)
        {
            if (groups == null || groups.Count == 0) return;
            try
            {
                var app = Application.Current as App;
                var currentUserId = app?.CurrentUserInfo?.UserId ?? "";
                var oldContactDetails = new Dictionary<string, ContactUserDetail>(StringComparer.OrdinalIgnoreCase);
                bool anyOld = false;

                foreach (var g in groups)
                {
                    if (g == null || string.IsNullOrEmpty(g.ChatGroupId)) continue;
                    if (newGroupIds != null && newGroupIds.Contains(g.ChatGroupId)) continue;

                    if (string.Equals(g.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase))
                    {
                        anyOld = true;
                        try
                        {
                            var settings = await FetchCustomizedChatGroupAsync(g.ChatGroupId).ConfigureAwait(false);
                            CacheCustomizedChatGroupSettings(g.ChatGroupId, settings);
                        }
                        catch (Exception ex) { Debug.WriteLine($"[OldGroupDetail] customized fetch {g.ChatGroupId} error: {ex}"); }
                    }
                    else if (string.Equals(g.ChatGroupType, "Contact", StringComparison.OrdinalIgnoreCase))
                    {
                        var otherId = FindOtherMember(g, currentUserId);
                        if (string.IsNullOrEmpty(otherId))
                            otherId = await GetContactIdFromUiAsync(g.ChatGroupId).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(otherId))
                        {
                            anyOld = true;
                            var detail = await FetchContactUserDetailAsync(otherId).ConfigureAwait(false);
                            if (detail != null) oldContactDetails[g.ChatGroupId] = detail;
                        }
                    }
                }

                if (anyOld)
                {
                    // 重新应用一次：旧 Group 用刚拉到的备注刷新显示名，旧 Contact 单聊用刚拉到的 detail 刷新名称/头像
                    await ApplyJoinedGroupsToUiAsync(groups, oldContactDetails).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { Debug.WriteLine("RefreshOldGroupDetailsOnceAsync error: " + ex); }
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
                    // 手动标已读：同步清除对应消息 Toast
                    MessageToastService.RemoveToastsForMessages(unreadMsgs.Select(m => m.MessageId));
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
                //Content = "将删除聊天内容",
                CloseButtonText = "取消",
                SecondaryButtonText = "删除",
                DefaultButton = ContentDialogButton.Close,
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
            _cachedRemarkForGroup.TryRemove(groupId, out _);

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
                        bool isPersonalForSelf = contactUserId == currentUserId
                            && string.Equals(g.ChatGroupType, "Personal", StringComparison.OrdinalIgnoreCase);
                        if ((g.ChatGroupType != "Contact" && !isPersonalForSelf) || g.GroupMembers == null) continue;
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

        public async void Menu_AddFriend_Click(object sender, RoutedEventArgs e)
        {
            if (Sheet.IsInSheet())
                Sheet.Navigate(typeof(NewContactPages.SearchForUser));
            else
                await Sheet.ShowSheetAsync(typeof(NewContactPages.SearchForUser));
        }

        public NavPage()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = NavigationCacheMode.Disabled;

            NavSearchTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;

            ChatList_ListView.ItemsSource = (Application.Current as App).ChatList;
            Sheet.Attach(SheetHost);

            var app = Application.Current as App;
            if (app?.ContactInfoList != null && app.ContactInfoList.Count > 0)
            {
                _knownContactIds = new HashSet<string>(app.ContactInfoList.Select(c => c.ContactId ?? string.Empty));
                RefreshContactGroups();
            }

            FillContactGroupImages();
            // 本地已有缓存判定为旧会话（首轮只做一次 detail 刷新）；其余由 1s 循环拉取并作为新会话拉 detail
            _knownJoinedGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (app?.ChatGroupInfo != null)
                foreach (var gi in app.ChatGroupInfo)
                    if (!string.IsNullOrEmpty(gi.ChatId)) _knownJoinedGroupIds.Add(gi.ChatId);
            if (app?.ChatList != null)
                foreach (var ci in app.ChatList)
                    if (!string.IsNullOrEmpty(ci.ChatId)) _knownJoinedGroupIds.Add(ci.ChatId);

            _timeRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timeRefreshTimer.Tick += TimeRefreshTimer_Tick;
            // 缓存中保存的是上次退出时的相对时间文案，先按当前时间重算，避免等待首个 Tick。
            RefreshChatListTimes();
            _timeRefreshTimer.Start();

            StartMessageReceiveLoop();

            SubscribeToastLaunch();

            // 登录完成进入 Nav 后，后台检查更新（自动更新开启时）；有更新则弹 Sheet 进“关于”并直接下载
            _ = AutoCheckForUpdateAsync();

            //
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += Dispatcher_AcceleratorKeyActivated;
            SystemNavigationManager.GetForCurrentView().BackRequested += NavPage_BackRequested;
        }

        private void NavPage_BackRequested(object sender, BackRequestedEventArgs e)
        {
            if (PhotoPreviewLayer?.IsOpen == true)
            {
                e.Handled = true;
                _ = PhotoPreviewLayer.CloseAsync(animated: true);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SubscribeToastLaunch();
        }

        private void SubscribeToastLaunch()
        {
            App.ToastLaunchRequested -= OnToastLaunchRequested;
            App.ToastLaunchRequested += OnToastLaunchRequested;
            if (string.IsNullOrEmpty(App.PendingToastLaunchArguments)) return;

            var launchArgs = App.PendingToastLaunchArguments;
            App.PendingToastLaunchArguments = null;
            if (IsLoaded)
            {
                _ = DispatchToastLaunchAsync(launchArgs);
            }
            else
            {
                void OnLoaded(object sender, RoutedEventArgs e)
                {
                    Loaded -= OnLoaded;
                    _ = DispatchToastLaunchAsync(launchArgs);
                }
                Loaded += OnLoaded;
            }
        }

        private async void OnToastLaunchRequested(string args) => await DispatchToastLaunchAsync(args);

        private async Task DispatchToastLaunchAsync(string args)
        {
            try
            {
                // ToastNotification.Activated / OnActivated 回调可能不在 UI 线程，OpenChatAndLocateMessageAsync 需要 UI 线程
                if (!Dispatcher.HasThreadAccess)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => await DispatchToastLaunchAsync(args));
                    return;
                }

                MessageToastService.ParseLaunchArguments(args, out var chatId, out var msgId);
                if (string.IsNullOrEmpty(chatId) || string.IsNullOrEmpty(msgId)) return;

                // 冷启动时前台缓存可能尚未拉到该消息，等待缓存就绪再定位（最多约 3 秒）
                for (int i = 0; i < 20; i++)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
                    bool ready = false;
                    lock (_cachedMessagesPerGroup)
                        if (_cachedMessagesPerGroup.TryGetValue(chatId, out var cache) && cache != null &&
                            cache.Any(m => string.Equals(m.MessageId, msgId, StringComparison.OrdinalIgnoreCase)))
                            ready = true;
                    if (ready) break;
                    await Task.Delay(150);
                }
                await OpenChatAndLocateMessageAsync(chatId, msgId);
            }
            catch (Exception ex) { Debug.WriteLine("DispatchToastLaunchAsync error: " + ex); }
        }

        private static List<MessageToastItem> ToMessageToastItems(IEnumerable<ChatMessageDto> messages)
        {
            return (messages ?? Enumerable.Empty<ChatMessageDto>()).Select(m => new MessageToastItem
            {
                MessageId = m.MessageId,
                MessageSentUtc = m.MessageSentUtc,
                FromUserId = m.FromUserId,
                ToChatGroupId = m.ToChatGroupId,
                MessageType = m.MessageType,
                MessageContent = m.MessageContent,
                MessageStatus = m.MessageStatus,
                ReadMembers = m.ReadMembers,
                ToChatGroupName = m.ToChatGroupName,
                ToChatGroupType = m.ToChatGroupType,
                ToChatGroupMembers = m.ToChatGroupMembers,
                FromUserNickName = m.FromUserNickName
            }).ToList();
        }

        private MessageToastContext BuildMessageToastContext()
        {
            var app = Application.Current as App;
            var context = new MessageToastContext
            {
                CurrentUserId = app?.CurrentUserInfo?.UserId ?? string.Empty,
                CurrentUserName = app?.CurrentUserInfo?.UserName ?? string.Empty,
                Contacts = app?.ContactInfoList?.ToList() ?? new List<Class_ContactInfo>(),
                MyNickNames = new Dictionary<string, string>(_cachedMyNickName, StringComparer.OrdinalIgnoreCase),
                CachedUserNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                ChatNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                DoNotDisturb = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            };
            lock (_userNameCacheLock)
                foreach (var kv in _nonFriendUserNameCache)
                    context.CachedUserNames[kv.Key] = kv.Value;
            if (app?.ChatList != null)
                foreach (var c in app.ChatList)
                {
                    if (string.IsNullOrEmpty(c.ChatId)) continue;
                    if (!string.IsNullOrEmpty(c.ChatName)) context.ChatNames[c.ChatId] = c.ChatName;
                    context.DoNotDisturb[c.ChatId] = c.DoNotDisturb;
                }
            return context;
        }

        private static bool _autoUpdatePrompted;
        private async Task AutoCheckForUpdateAsync()
        {
            try
            {
                if (_autoUpdatePrompted) return;
                if (!UpdateService.AutoUpdateEnabled) return;

                // 稍等首屏稳定再检查，避免与首屏加载争抢
                await Task.Delay(1500);
                if (UpdateService.Status.State != UpdateService.UpdateState.Idle) return;

                var result = await UpdateService.CheckForUpdateAsync();
                if (result == null || !result.NewVerAvailable) return;

                UpdateService.ApplyCheckResult(result);
                _autoUpdatePrompted = true;

                // 已有 Sheet 打开（用户正在设置等）则不强行弹出，用户可自行进“关于”查看
                if (Sheet.IsInSheet()) return;

                // 打开关于页，参数 autostart 让 About 直接开始下载
                await ShowSheetAsync(typeof(SettingsPages.About), "autostart");
            }
            catch { }
        }

        internal Class_ChatMessage FindCachedMessage(string chatGroupId, string messageId)
        {
            if (string.IsNullOrEmpty(chatGroupId) || string.IsNullOrEmpty(messageId)) return null;
            if (!_cachedMessagesPerGroup.TryGetValue(chatGroupId, out var cache) || cache == null) return null;
            return cache.FirstOrDefault(c => c != null && string.Equals(c.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
        }

        public void UpdateCachedMessageStatus(string chatGroupId, string messageId, string newStatus)
        {
            if (string.IsNullOrEmpty(chatGroupId) || string.IsNullOrEmpty(messageId)) return;
            lock (_cachedMessagesPerGroup)
            {
                if (!_cachedMessagesPerGroup.ContainsKey(chatGroupId)) return;
                var cache = _cachedMessagesPerGroup[chatGroupId];
                var idx = cache.FindIndex(c => string.Equals(c.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
                if (idx < 0) return;
                cache[idx].MessageStatus = newStatus;
                if (newStatus == "recalled") cache[idx].MessageContentJson = "";
            }

            try
            {
                var app = Application.Current as App;
                var currentUserId = app?.CurrentUserInfo?.UserId ?? "";
                var chatItem = app?.ChatList?.FirstOrDefault(c => c.ChatId == chatGroupId);
                if (chatItem != null)
                {
                    RebuildChatListPreviewFromCache(chatGroupId);
                    chatItem.UnreadMsgCount = ComputeUnreadCountFromCache(chatGroupId, currentUserId);
                }
            }
            catch (Exception ex) { Debug.WriteLine("UpdateCachedMessageStatus preview error: " + ex); }

            _ = PersistGroupCacheAndChatListAsync(chatGroupId);
        }

        private async Task PersistGroupCacheAndChatListAsync(string groupId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null || string.IsNullOrEmpty(groupId)) return;
                List<Class_ChatMessage> snapshot = null;
                lock (_cachedMessagesPerGroup)
                    if (_cachedMessagesPerGroup.TryGetValue(groupId, out var cache) && cache != null)
                        snapshot = cache.ToList();
                if (snapshot != null)
                    await App.SaveChatContentLocallyAsync(app.CurrentUserInfo.UserId, groupId, snapshot);
                await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo).ConfigureAwait(false);
            }
            catch (Exception ex) { Debug.WriteLine("PersistGroupCacheAndChatListAsync error: " + ex); }
        }

        /// <summary>
        /// 服务端确认已读后，把 userId 写入 _cachedMessagesPerGroup 对应消息的 ReadMembers，
        /// 并立即把消息内容与未读角标落盘，避免重启后从本地 .dpapi 恢复出旧未读状态。
        /// </summary>
        public async Task MarkMessagesReadLocallyAsync(string chatGroupId, List<string> messageIds, string userId, List<Class_ChatMessage> fallbackMessages = null)
        {
            if (string.IsNullOrEmpty(chatGroupId) || string.IsNullOrEmpty(userId) || messageIds == null || messageIds.Count == 0) return;
            _cachedMessagesPerGroup.TryGetValue(chatGroupId, out var cache);

            var idSet = new HashSet<string>(messageIds, StringComparer.OrdinalIgnoreCase);
            foreach (var item in cache ?? fallbackMessages ?? new List<Class_ChatMessage>())
            {
                if (item.MessageId == null || !idSet.Contains(item.MessageId)) continue;
                List<string> readers;
                try { readers = System.Text.Json.JsonSerializer.Deserialize<List<string>>(item.ReadMembers ?? "[]") ?? new List<string>(); }
                catch { readers = new List<string>(); }
                if (!readers.Contains(userId)) readers.Add(userId);
                item.ReadMembers = System.Text.Json.JsonSerializer.Serialize(readers);
            }

            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo != null)
                {
                    var msgsToSave = cache ?? fallbackMessages;
                    if (msgsToSave != null)
                        await App.SaveChatContentLocallyAsync(userId, chatGroupId, msgsToSave);
                    await App.SaveChatListLocallyAsync(userId, app.ChatList, app.ChatGroupInfo);
                }
            }
            catch (Exception ex) { Debug.WriteLine("MarkMessagesReadLocallyAsync save error: " + ex); }
        }

        /// <summary>
        /// 本机删除消息（不通知服务端）：把内存缓存中的消息标记为 deleted 并立即写回本地 .dpapi，
        /// 避免重启后从本地缓存重新出现；同时维护会话列表预览。
        /// 若缓存中尚无该消息（如刚发送的乐观消息），写入一条 deleted 占位，防止服务端推送把它复活。
        /// </summary>
        public async Task MarkMessageDeletedAsync(string chatGroupId, string messageId)
        {
            if (string.IsNullOrEmpty(chatGroupId) || string.IsNullOrEmpty(messageId)) return;
            lock (_locallyDeletedMessageIds) _locallyDeletedMessageIds.Add(messageId);

            if (!_cachedMessagesPerGroup.TryGetValue(chatGroupId, out var cache))
            {
                cache = new List<Class_ChatMessage>();
                _cachedMessagesPerGroup[chatGroupId] = cache;
            }

            var idx = cache.FindIndex(c => string.Equals(c.MessageId, messageId, StringComparison.OrdinalIgnoreCase));
            long deletedUtc = 0;
            if (idx >= 0)
            {
                cache[idx].MessageStatus = "deleted";
                // 本机删除后原文置空，只保留 deleted 墓碑用于防止服务端推送复活
                cache[idx].MessageContentJson = "";
                deletedUtc = cache[idx].MessageSentUtc;
            }
            else
            {
                cache.Add(new Class_ChatMessage
                {
                    MessageId = messageId,
                    ToChatGroupId = chatGroupId,
                    MessageType = "Text",
                    MessageContentJson = "",
                    MessageStatus = "deleted",
                    ReadMembers = "[]"
                });
            }

            try
            {
                var appList = Application.Current as App;
                var chatItem = appList?.ChatList?.FirstOrDefault(c => c.ChatId == chatGroupId);
                // 删掉的正是会话列表当前预览所指的那条：预览必须跳过 deleted，
                // 回退到缓存里最近一条可显示消息（recalled/deleted 都跳过），而不是残留「已删除」占位。
                if (chatItem != null && idx >= 0 && chatItem.RecentMsgUtc == deletedUtc)
                    RebuildChatListPreviewFromCache(chatGroupId);
            }
            catch (Exception exList) { Debug.WriteLine("MarkMessageDeletedAsync chatlist error: " + exList); }

            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo != null)
                {
                    await App.SaveChatContentLocallyAsync(app.CurrentUserInfo.UserId, chatGroupId, cache);
                    await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo);
                }
            }
            catch (Exception ex) { Debug.WriteLine("MarkMessageDeletedAsync save error: " + ex); }
        }

        /// <summary>
        /// 拉取消息后把整个会话列表按 RecentMsgUtc 降序重排。
        /// 新成员首次拉取会一次新建多个会话（时间戳是历史消息），只靠 Insert(0) 会乱序；
        /// 用 Move 就地调整，避免清空重建导致列表跳动，并按对象引用保持当前选中项。
        /// </summary>
        private void SortChatListByRecentUtc(ObservableCollection<Class_ChatList> list)
        {
            if (list == null || list.Count < 2) return;
            var selected = ChatList_ListView?.SelectedItem as Class_ChatList;
            var sorted = list.OrderByDescending(c => c.RecentMsgUtc).ToList();
            bool changed = false;
            for (int i = 0; i < sorted.Count; i++)
            {
                if (!ReferenceEquals(list[i], sorted[i])) { changed = true; break; }
            }
            if (!changed) return;

            for (int i = 0; i < sorted.Count; i++)
            {
                if (ReferenceEquals(list[i], sorted[i])) continue;
                int oldIdx = list.IndexOf(sorted[i]);
                if (oldIdx >= 0) list.Move(oldIdx, i);
            }
            if (selected != null && ChatList_ListView != null)
            {
                int idx = list.IndexOf(selected);
                if (idx >= 0) ChatList_ListView.SelectedIndex = idx;
            }
        }

        // ===== 消息同步游标、未读重算、历史群同步 =====

        private async Task LoadMessageSyncStateOnceAsync(string userId)
        {
            lock (_syncStateLock)
                if (_messageSyncStateLoaded) return;
            try
            {
                var st = await App.LoadMessageSyncFullStateAsync(userId).ConfigureAwait(false);
                lock (_syncStateLock)
                {
                    if (_messageSyncStateLoaded) return;
                    _serverMessageCursorUtc = st.serverMessageCursorUtc < 0 ? -1 : st.serverMessageCursorUtc;
                    foreach (var gid in st.historySyncedGroupIds)
                        if (!string.IsNullOrEmpty(gid)) _historySyncedGroupIds.Add(gid);
                    _messageSyncStateLoaded = true;
                }
            }
            catch (Exception ex) { Debug.WriteLine("LoadMessageSyncStateOnceAsync error: " + ex); }
        }

        // 必须在消息缓存和 ChatList 都落盘成功后调用；多任务并发写 MessageSync.dpapi 用信号量串行化。
        // 只有 MessageSync.dpapi 写成功时才把新游标 / 已同步群提交到内存，保证内存游标不领先于磁盘。
        private async Task<bool> SaveSyncStateNowAsync(string userId, long? advanceCursorUtc = null, string syncedHistoryGroupId = null)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            await _syncStateSaveSemaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                long candidateCursor;
                List<string> candidateSyncedIds;
                lock (_syncStateLock)
                {
                    candidateCursor = advanceCursorUtc.HasValue
                        ? Math.Max(_serverMessageCursorUtc, advanceCursorUtc.Value)
                        : _serverMessageCursorUtc;
                    candidateSyncedIds = _historySyncedGroupIds.ToList();
                    if (!string.IsNullOrEmpty(syncedHistoryGroupId) && !candidateSyncedIds.Contains(syncedHistoryGroupId))
                        candidateSyncedIds.Add(syncedHistoryGroupId);
                }
                var saved = await App.SaveMessageSyncStateAsync(userId, candidateCursor, candidateSyncedIds).ConfigureAwait(false);
                if (!saved)
                {
                    Debug.WriteLine($"SaveSyncStateNowAsync failed, keep cursor at {_serverMessageCursorUtc}");
                    return false;
                }
                lock (_syncStateLock)
                {
                    if (candidateCursor > _serverMessageCursorUtc)
                        _serverMessageCursorUtc = candidateCursor;
                    if (!string.IsNullOrEmpty(syncedHistoryGroupId))
                        _historySyncedGroupIds.Add(syncedHistoryGroupId);
                }
                return true;
            }
            catch (Exception ex) { Debug.WriteLine("SaveSyncStateNowAsync error: " + ex); return false; }
            finally { _syncStateSaveSemaphore.Release(); }
        }

        private void MergeMessagesIntoCache(List<Class_ChatMessage> msgs)
        {
            if (msgs == null || msgs.Count == 0) return;
            lock (_cachedMessagesPerGroup)
            {
                foreach (var msg in msgs)
                {
                    if (msg == null || string.IsNullOrEmpty(msg.MessageId) || string.IsNullOrEmpty(msg.ToChatGroupId)) continue;
                    if (msg.MessageStatus == "deleted") continue;
                    bool locallyDeleted;
                    lock (_locallyDeletedMessageIds) locallyDeleted = _locallyDeletedMessageIds.Contains(msg.MessageId);
                    if (locallyDeleted) continue;

                    if (!_cachedMessagesPerGroup.TryGetValue(msg.ToChatGroupId, out var cache) || cache == null)
                    {
                        cache = new List<Class_ChatMessage>();
                        _cachedMessagesPerGroup[msg.ToChatGroupId] = cache;
                    }
                    var idx = cache.FindIndex(c => string.Equals(c.MessageId, msg.MessageId, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        // 本机已删除墓碑不被服务端推送覆盖复活
                        if (cache[idx].MessageStatus == "deleted") continue;
                        cache[idx] = msg;
                    }
                    else cache.Add(msg);
                }
            }
        }

        private int ComputeUnreadCountFromCache(string groupId, string currentUserId)
        {
            if (string.IsNullOrEmpty(groupId) || string.IsNullOrEmpty(currentUserId)) return 0;
            int count = 0;
            lock (_cachedMessagesPerGroup)
            {
                if (!_cachedMessagesPerGroup.TryGetValue(groupId, out var cache) || cache == null) return 0;
                foreach (var m in cache)
                {
                    if (m == null || string.IsNullOrEmpty(m.MessageId)) continue;
                    if (m.MessageStatus == "recalled" || m.MessageStatus == "deleted") continue;
                    if (string.Equals(m.FromUserId, currentUserId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (m.ReadMembers != null && m.ReadMembers.Contains(currentUserId)) continue;
                    bool locallyDeleted;
                    lock (_locallyDeletedMessageIds) locallyDeleted = _locallyDeletedMessageIds.Contains(m.MessageId);
                    if (locallyDeleted) continue;
                    count++;
                }
            }
            return count;
        }

        public string GetCachedMyRole(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return null;
            lock (_cachedMyRole) return _cachedMyRole.TryGetValue(groupId, out var r) ? r : null;
        }

        public async Task<string> GetMyRoleInGroupAsync(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return null;
            var cached = GetCachedMyRole(groupId);
            if (!string.IsNullOrEmpty(cached)) return cached;
            var settings = await FetchCustomizedChatGroupAsync(groupId).ConfigureAwait(false);
            if (settings != null)
            {
                lock (_cachedMyRole) _cachedMyRole[groupId] = settings.MemberRole ?? "";
                if (settings.DoNotDisturb >= 0) _cachedDoNotDisturb[groupId] = settings.DoNotDisturb;
            }
            return GetCachedMyRole(groupId);
        }

        public bool IsGroupTypeChat(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return false;
            var app = Application.Current as App;
            var gi = app?.ChatGroupInfo?.FirstOrDefault(ci => ci.ChatId == groupId);
            if (gi != null && !string.IsNullOrEmpty(gi.ChatGroupType))
                return string.Equals(gi.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase);
            if (_cachedGroupInfo.TryGetValue(groupId, out var cached) && !string.IsNullOrEmpty(cached.ChatGroupType))
                return string.Equals(cached.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private void QueueGroupHistorySync(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return;
            lock (_syncStateLock)
            {
                if (_historySyncedGroupIds.Contains(groupId) || _historyInFlightGroupIds.Contains(groupId)) return;
                _historyInFlightGroupIds.Add(groupId);
            }
            _ = Task.Run(() => SyncSingleGroupHistoryAsync(groupId));
        }

        private async Task SyncSingleGroupHistoryAsync(string groupId)
        {
            try
            {
                // 先确保本地已持久化的 HistorySyncedGroupIds 已加载，避免启动并发窗口重复拉全量
                var earlyUserId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? "";
                if (!string.IsNullOrEmpty(earlyUserId))
                    await LoadMessageSyncStateOnceAsync(earlyUserId).ConfigureAwait(false);
                lock (_syncStateLock)
                    if (_historySyncedGroupIds.Contains(groupId)) return;

                var history = await FetchGroupHistoryAsync(groupId).ConfigureAwait(false);
                if (history == null) return; // 失败不写 HistorySyncedGroupIds，下次再试

                var classMsgs = history
                    .Where(m => m != null && !string.IsNullOrEmpty(m.MessageId))
                    .Select(m => new Class_ChatMessage
                    {
                        MessageId = m.MessageId,
                        MessageSentUtc = m.MessageSentUtc,
                        FromUserId = m.FromUserId ?? "",
                        ToChatGroupId = m.ToChatGroupId ?? groupId,
                        MessageType = m.MessageType ?? "Text",
                        MessageContentJson = m.MessageStatus == "recalled" ? "" : (m.MessageContent ?? ""),
                        MessageQuoteMessageId = m.MessageQuoteMessageId ?? "",
                        MessageStatus = m.MessageStatus ?? "sent",
                        ReadMembers = m.ReadMembers ?? "[]",
                        ToGroupThreadId = "",
                        FromUserNickName = m.FromUserNickName ?? ""
                    }).ToList();

                MergeMessagesIntoCache(classMsgs);

                var meta = history.FirstOrDefault(m => m != null);
                if (meta != null && !string.IsNullOrEmpty(meta.ToChatGroupType))
                    _cachedGroupInfo[groupId] = (meta.ToChatGroupName ?? groupId, meta.ToChatGroupType, meta.ToChatGroupMembers ?? new List<string>());

                var userId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? "";
                List<Class_ChatMessage> snapshot;
                lock (_cachedMessagesPerGroup)
                    snapshot = _cachedMessagesPerGroup.TryGetValue(groupId, out var c) && c != null ? c.ToList() : new List<Class_ChatMessage>();
                if (!string.IsNullOrEmpty(userId))
                {
                    var contentSaved = await App.SaveChatContentLocallyAsync(userId, groupId, snapshot).ConfigureAwait(false);
                    if (!contentSaved)
                    {
                        Debug.WriteLine($"SyncSingleGroupHistoryAsync: ChatContent save failed, skip marking group {groupId} synced");
                        return; // 落盘失败不标记已同步，下轮重拉
                    }
                }

                // UI 线程建项/更新预览和未读并落盘 ChatList
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    var app = Application.Current as App;
                    if (app?.ChatList == null) return;
                    var chatItem = app.ChatList.FirstOrDefault(c => c.ChatId == groupId);
                    if (chatItem == null)
                    {
                        var remark = GetCachedRemarkForGroup(groupId);
                        var name = !string.IsNullOrEmpty(remark) ? remark
                            : (!string.IsNullOrEmpty(meta?.ToChatGroupName) ? meta.ToChatGroupName : groupId);
                        chatItem = new Class_ChatList
                        {
                            ChatId = groupId,
                            ChatName = name,
                            RecentMsgUtc = 0,
                            RecentMsg = "",
                            RecentTime = "",
                            UnreadMsgCount = 0,
                            DoNotDisturb = _cachedDoNotDisturb.ContainsKey(groupId) ? _cachedDoNotDisturb[groupId] : 0
                        };
                        app.ChatList.Add(chatItem);
                    }
                    RebuildChatListPreviewFromCache(groupId);
                    chatItem.UnreadMsgCount = ComputeUnreadCountFromCache(groupId, app.CurrentUserInfo?.UserId ?? "");
                    SortChatListByRecentUtc(app.ChatList);

                    // 把合并后的缓存快照推给已打开的会话页面：走 OnNewMessagesReceived 去重并按位插入，不再靠重进 Clear 重建
                    // 过滤 deleted 墓碑与本机已删 ID，防止纯客户端删除的消息被服务端历史复活
                    if (app.BkgChatList != null && snapshot.Count > 0)
                    {
                        var toPush = snapshot
                            .Where(m => m != null && !string.IsNullOrEmpty(m.MessageId) && m.MessageStatus != "deleted" && !IsMessageLocallyDeleted(groupId, m.MessageId))
                            .ToList();
                        if (toPush.Count > 0)
                        {
                            foreach (var bkg in app.BkgChatList)
                            {
                                var chatView = bkg.frame?.Content as ChatContentView;
                                if (chatView == null || bkg.ChatId != groupId || chatView.thisChatId != groupId) continue;
                                chatView.OnNewMessagesReceived(toPush);
                            }
                        }
                    }
                });

                if (!string.IsNullOrEmpty(userId))
                {
                    var chatListSaved = await App.SaveChatListLocallyAsync(userId, (Application.Current as App).ChatList, (Application.Current as App).ChatGroupInfo).ConfigureAwait(false);
                    if (!chatListSaved)
                    {
                        Debug.WriteLine($"SyncSingleGroupHistoryAsync: ChatList save failed, skip marking group {groupId} synced");
                        return; // 落盘失败不标记已同步，下轮重拉
                    }
                }

                // 消息与 ChatList 均已落盘后才记录“该群历史已同步”（且仅在 MessageSync.dpapi 成功时提交内存标记）
                await SaveSyncStateNowAsync(userId, syncedHistoryGroupId: groupId).ConfigureAwait(false);
            }
            catch (Exception ex) { Debug.WriteLine("SyncSingleGroupHistoryAsync error: " + ex); }
            finally
            {
                lock (_syncStateLock)
                    _historyInFlightGroupIds.Remove(groupId);
            }
        }

        /// <summary>
        /// 从缓存回退会话列表预览：只取最近一条可显示消息（跳过 recalled 与本机 deleted）。
        /// 当前预览所指的消息被删除/撤回后调用，避免预览残留已删除内容；无可显示消息时清空预览。
        /// </summary>
        private void RebuildChatListPreviewFromCache(string chatGroupId)
        {
            var app = Application.Current as App;
            var chatItem = app?.ChatList?.FirstOrDefault(c => c.ChatId == chatGroupId);
            if (chatItem == null || !_cachedMessagesPerGroup.TryGetValue(chatGroupId, out var cache)) return;

            var visible = cache
                .Where(m => !string.IsNullOrEmpty(m.MessageId)
                            && m.MessageStatus != "recalled"
                            && m.MessageStatus != "deleted")
                .OrderByDescending(m => m.MessageSentUtc)
                .FirstOrDefault();

            if (visible == null)
            {
                chatItem.RecentMsg = string.Empty;
                chatItem.RecentMsgUtc = 0;
                chatItem.RecentTime = string.Empty;
                return;
            }

            _cachedGroupInfo.TryGetValue(chatGroupId, out var gInfo);
            chatItem.RecentMsgUtc = visible.MessageSentUtc;
            chatItem.RecentMsg = FormatRecentMsg(visible.MessageType, visible.MessageContentJson, visible.FromUserId,
                gInfo.Item2 ?? string.Empty, gInfo.Item3 ?? new List<string>(),
                app.CurrentUserInfo?.UserId, app.ContactInfoList, app.CurrentUserInfo?.UserName,
                _cachedMyNickName, chatGroupId, visible.FromUserNickName);
            chatItem.RecentTime = FormatChatTime(visible.MessageSentUtc);

            // 非好友且无群昵称：若用户名尚未缓存则拉取一次，拿到后刷新该会话预览
            string previewGroupType = gInfo.Item2 ?? string.Empty;
            string previewFromId = visible.FromUserId;
            if (previewGroupType == "Group"
                && string.IsNullOrEmpty(visible.FromUserNickName)
                && !string.IsNullOrEmpty(previewFromId)
                && !string.Equals(previewFromId, app.CurrentUserInfo?.UserId, StringComparison.OrdinalIgnoreCase)
                && !(app.ContactInfoList?.Any(c => string.Equals(c.ContactId, previewFromId, StringComparison.OrdinalIgnoreCase)) ?? false)
                && !TryGetCachedUserName(previewFromId, out _))
            {
                RequestUserNameAsync(previewFromId, (uid, name) =>
                {
                    // 重新从缓存计算最新预览；若最新消息发送者已变，Rebuild 也会自然采用新预览的名字
                    RebuildChatListPreviewFromCache(chatGroupId);
                });
            }
        }

        /// <summary>
        /// 该消息是否已在本机被删除（用于过滤服务端推送与会话列表预览，防止复活）。
        /// 优先查删除时即时维护的 id 集合，避免本地缓存尚未加载完成的时序窗口漏过滤。
        /// </summary>
        public bool IsMessageLocallyDeleted(string chatGroupId, string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return false;
            lock (_locallyDeletedMessageIds)
                if (_locallyDeletedMessageIds.Contains(messageId)) return true;
            return _cachedMessagesPerGroup.TryGetValue(chatGroupId, out var cache)
                && cache.Any(c => string.Equals(c.MessageId, messageId, StringComparison.OrdinalIgnoreCase)
                               && c.MessageStatus == "deleted");
        }

        private void TimeRefreshTimer_Tick(object sender, object e)
        {
            RefreshChatListTimes();
        }

        private void RefreshChatListTimes()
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
            if (args.Handled) return;
            if (args.EventType.ToString().Contains("KeyDown"))
            {
                if (PhotoPreviewLayer?.IsOpen == true)
                {
                    if (PhotoPreviewLayer.HandlePreviewKey(args.VirtualKey))
                    {
                        args.Handled = true;
                        return;
                    }
                }

                var ctrlState = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
                bool isCtrlPressed = (ctrlState & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

                switch (args.VirtualKey)
                {
                    case VirtualKey.Escape:
                        {
                            // sheet 打开时由 FluentSheetHost 自行处理（返回/关闭+确认），这里只拦截，避免双关
                            if (SheetHost?.IsSheetOpen == true)
                            {
                                args.Handled = true;
                            }
                            break;
                        }


                }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (PhotoPreviewLayer?.IsOpen == true)
                _ = PhotoPreviewLayer.CloseAsync(animated: false);
            SystemNavigationManager.GetForCurrentView().BackRequested -= NavPage_BackRequested;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
            App.ToastLaunchRequested -= OnToastLaunchRequested;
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
                // 只在值有效时覆盖：避免本地 DisplayName 还是 UserId（备注/用户名未就绪）时，
                // 把群/单聊 detail 刷新用服务端权威信息填好的标题/头像覆盖回 UserId。
                var name = contact.DisplayName;
                var nameValid = !string.IsNullOrEmpty(name) && !string.Equals(name, otherId, StringComparison.Ordinal);
                if (contact.ContactImage != null)
                    gi.ChatImage = contact.ContactImage;
                if (nameValid)
                    gi.ChatName = name;
                var chatItem = app.ChatList.FirstOrDefault(cl => cl.ChatId == gi.ChatId);
                if (chatItem != null)
                {
                    if (contact.ContactImage != null)
                        chatItem.ChatImage = contact.ContactImage;
                    if (nameValid)
                        chatItem.ChatName = name;
                    chatItem.ContactId = otherId;
                }
            }
        }

        /// <summary>
        /// 联系人头像/备注异步加载完成后，刷新所有已打开的聊天页。
        /// ChatContentView 在打开时对姓名/头像做一次性快照，联系人晚到不会自愈，需显式重建。
        /// 调用方须在 UI 线程。
        /// </summary>
        private void RefreshOpenedChatViews()
        {
            var app = Application.Current as App;
            if (app?.BkgChatList == null) return;
            foreach (var bkg in app.BkgChatList.ToList())
            {
                var chatView = bkg.frame?.Content as ChatContentView;
                if (chatView == null) continue;
                chatView.RefreshChatContent();
                chatView.RefreshHeader();
            }
        }

        private void StartMessageReceiveLoop()
        {
            try
            {
                App.IsForegroundMessageLoopActive = true;

                _messageLoopCts?.Cancel();
                _messageLoopCts = new CancellationTokenSource();
                var token = _messageLoopCts.Token;
                var syncUserId = (Application.Current as App)?.CurrentUserInfo?.UserId ?? string.Empty;

                // Fire-and-forget loop on thread-pool; loop waits 1s after handler completes
                _ = Task.Run(async () =>
                {
                    // 按账号恢复同步游标（ServerMessageCursorUtc / HistorySyncedGroupIds）；无记录保持 -1 首次全量。
                    if (!string.IsNullOrEmpty(syncUserId))
                        await LoadMessageSyncStateOnceAsync(syncUserId).ConfigureAwait(false);
                    bool loggedInitialStoredCursor = false;
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            // 1) 拉取 groupid 和 contactuserid（并行）；新实体拉 detail，
                            //    Group 类型群的名称/头像/成员直接用响应刷新，首次 Personal 在此补建
                            List<ContactJsonDto> contactListThisRound = null;
                            HashSet<string> newContactIdsThisRound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            List<JoinedChatGroupDto> joinedGroupsThisRound = null;
                            HashSet<string> newGroupIdsThisRound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            try
                            {
                                var contactJsonTask = FetchContactListJsonAsync();
                                var joinedGroupsTask = FetchJoinedChatGroupsAsync();
                                await Task.WhenAll(contactJsonTask, joinedGroupsTask).ConfigureAwait(false);

                                var contactJson = contactJsonTask.Result;
                                joinedGroupsThisRound = joinedGroupsTask.Result ?? new List<JoinedChatGroupDto>();

                                if (!string.IsNullOrEmpty(contactJson))
                                {
                                    try
                                    {
                                        var list = System.Text.Json.JsonSerializer.Deserialize<List<ContactJsonDto>>(contactJson);
                                        if (list != null)
                                        {
                                            contactListThisRound = list;
                                            newContactIdsThisRound = await ProcessContactDiffAsync(list).ConfigureAwait(false);
                                        }
                                    }
                                    catch (Exception exParse)
                                    {
                                        Debug.WriteLine("Fetch contact list parse error: " + exParse);
                                    }
                                }

                                if (joinedGroupsThisRound.Count > 0)
                                    newGroupIdsThisRound = await ProcessJoinedGroupsStepAsync(joinedGroupsThisRound).ConfigureAwait(false);
                            }
                            catch (Exception exFetch)
                            {
                                Debug.WriteLine("Fetch membership step error: " + exFetch);
                            }

                            // 拉取新消息 + MDU 变更 → 合并缓存 → 落盘缓存 → 更新 ChatList → 最后落同步游标
                            try
                            {
                                long lastServerUtcSnapshot;
                                lock (_syncStateLock) lastServerUtcSnapshot = _serverMessageCursorUtc;

                                if (!loggedInitialStoredCursor)
                                {
                                    loggedInitialStoredCursor = true;
                                    Trace.WriteLine("[MessageSync] 首次前台拉取前存储游标 ServerMessageCursorUtc=" + lastServerUtcSnapshot);
                                }

                                var (ok, thisServerUtc, fetchedMessages) = await FetchNewChatMessagesAsync(lastServerUtcSnapshot, false).ConfigureAwait(false);

                                // 请求失败或鉴权失败（ok=false）时不推进任何游标，下一轮原游标重试
                                if (ok)
                                {
                                    var messages = fetchedMessages ?? new List<ChatMessageDto>();
                                    bool cachePersisted = true; // 本轮消息缓存/ChatList 是否全部落盘成功
                                    if (messages.Count > 0)
                                    {
                                        if (messages.Count > 1) messages = messages.OrderBy(m => m.MessageSentUtc).ToList();
                                        var app4 = Application.Current as App;
                                        if (app4?.CurrentUserInfo != null)
                                        {
                                            var currentUserId = app4.CurrentUserInfo.UserId;
                                            var allNewClassMsgs = messages.Select(m => new Class_ChatMessage
                                            {
                                                MessageId = m.MessageId ?? "",
                                                MessageSentUtc = m.MessageSentUtc,
                                                FromUserId = m.FromUserId ?? "",
                                                ToChatGroupId = m.ToChatGroupId ?? "",
                                                MessageType = m.MessageType ?? "Text",
                                                MessageContentJson = m.MessageStatus == "recalled" ? "" : (m.MessageContent ?? ""),
                                                MessageQuoteMessageId = m.MessageQuoteMessageId ?? "",
                                                MessageStatus = m.MessageStatus ?? "sent",
                                                ReadMembers = m.ReadMembers ?? "[]",
                                                ToGroupThreadId = "",
                                                FromUserNickName = m.FromUserNickName ?? ""
                                            }).ToList();

                                            // 1) 先合并进内存缓存（含撤回状态变更，保护本机 deleted 墓碑）
                                            MergeMessagesIntoCache(allNewClassMsgs);

                                            // 2) 落盘各受影响群的聊天内容缓存，任一失败则本轮不推进游标
                                            var affectedGroupIds = allNewClassMsgs.Select(m => m.ToChatGroupId).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                                            foreach (var gid in affectedGroupIds)
                                            {
                                                List<Class_ChatMessage> cacheSnapshot = null;
                                                lock (_cachedMessagesPerGroup)
                                                    if (_cachedMessagesPerGroup.TryGetValue(gid, out var cacheMsgs) && cacheMsgs != null)
                                                        cacheSnapshot = cacheMsgs.ToList();
                                                if (cacheSnapshot != null)
                                                {
                                                    var saved = await App.SaveChatContentLocallyAsync(app4.CurrentUserInfo.UserId, gid, cacheSnapshot).ConfigureAwait(false);
                                                    if (!saved)
                                                    {
                                                        cachePersisted = false;
                                                        Debug.WriteLine($"FetchNewChatMessages: ChatContent save failed for group {gid}, skip cursor advance");
                                                    }
                                                }
                                            }

                                            foreach (var m in messages)
                                            {
                                                if (!string.IsNullOrEmpty(m.MessageId)) _seenMessageIds.Add(m.MessageId);
                                                if (!string.IsNullOrEmpty(m.ToChatGroupId) && !string.IsNullOrEmpty(m.ToChatGroupType))
                                                    _cachedGroupInfo[m.ToChatGroupId] = (m.ToChatGroupName ?? m.ToChatGroupId, m.ToChatGroupType, m.ToChatGroupMembers ?? new List<string>());
                                            }

                                            // 拉取群定制设置（免打扰 / 群备注 / MemberRole / 群昵称）。
                                            // 备注缓存须独立于免打扰缓存：GetMyRoleInGroupAsync / SetCachedDoNotDisturb
                                            // 会先写入 _cachedDoNotDisturb 而不写备注，若仍以它作门控会导致备注永远拉不到，
                                            // 进而被服务端群名覆盖。
                                            foreach (var gid in affectedGroupIds)
                                            {
                                                bool needDnd = !_cachedDoNotDisturb.ContainsKey(gid);
                                                bool needRemark = !_cachedRemarkForGroup.ContainsKey(gid);
                                                bool needRole;
                                                lock (_cachedMyRole) needRole = !_cachedMyRole.ContainsKey(gid);
                                                if (!needDnd && !needRemark && !needRole) continue;

                                                try
                                                {
                                                    var settings = await FetchCustomizedChatGroupAsync(gid).ConfigureAwait(false);
                                                    if (settings == null)
                                                    {
                                                        if (needDnd) _cachedDoNotDisturb[gid] = 0;
                                                        continue;
                                                    }
                                                    _cachedDoNotDisturb[gid] = settings.DoNotDisturb >= 0 ? settings.DoNotDisturb : 0;
                                                    lock (_cachedMyRole) _cachedMyRole[gid] = settings.MemberRole ?? "";
                                                    if (!string.IsNullOrEmpty(settings.MyNickName))
                                                        _cachedMyNickName[gid] = settings.MyNickName;
                                                    _cachedRemarkForGroup[gid] = settings.RemarkForGroup ?? "";
                                                }
                                                catch { if (needDnd) _cachedDoNotDisturb[gid] = 0; }
                                            }

                                            // 3) UI 线程更新 ChatList：预览与未读均基于合并后的全量缓存重算（撤回未读会自动减角标）
                                            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                                            {
                                                try
                                                {
                                                    var groupsToSyncHistory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                                    foreach (var gid in affectedGroupIds)
                                                    {
                                                        var sample = messages.FirstOrDefault(m => m.ToChatGroupId == gid) ?? messages.FirstOrDefault();
                                                        if (sample == null) continue;
                                                        var gType = sample.ToChatGroupType ?? (_cachedGroupInfo.ContainsKey(gid) ? _cachedGroupInfo[gid].Item2 : "");
                                                        var isGroupType = string.Equals(gType, "Group", StringComparison.OrdinalIgnoreCase);

                                                        if (isGroupType && !_historySyncedGroupIds.Contains(gid))
                                                            groupsToSyncHistory.Add(gid);

                                                        var groupInfo = app4.ChatGroupInfo.FirstOrDefault(ci => ci.ChatId == gid);
                                                        var existing = app4.ChatList.FirstOrDefault(c => c.ChatId == gid);
                                                        if (existing == null)
                                                        {
                                                            var cached = _cachedGroupInfo.ContainsKey(gid) ? _cachedGroupInfo[gid] : (sample.ToChatGroupName ?? gid, gType, new List<string>());
                                                            var chatName = cached.Item1;
                                                            // 新建会话项时同样要「群备注优先」，否则会用消息里的服务端群名建项，
                                                            // 而后续更新分支有 !hasRemark 保护不会纠正回来。
                                                            if (isGroupType)
                                                            {
                                                                var remark = GetCachedRemarkForGroup(gid);
                                                                if (!string.IsNullOrEmpty(remark)) chatName = remark;
                                                            }
                                                            BitmapImage chatImage = null;
                                                            if (cached.Item2 == "Contact")
                                                            {
                                                                var otherMemberId = cached.Item3.FirstOrDefault(m => m != currentUserId);
                                                                if (otherMemberId != null)
                                                                {
                                                                    var contact = app4.ContactInfoList.FirstOrDefault(c => c.ContactId == otherMemberId);
                                                                    chatName = contact?.DisplayName ?? chatName;
                                                                    chatImage = contact?.ContactImage;
                                                                }
                                                            }
                                                            else if (string.Equals(cached.Item2, "Personal", StringComparison.OrdinalIgnoreCase))
                                                            {
                                                                chatName = app4.CurrentUserInfo?.UserName ?? chatName;
                                                                chatImage = app4.CurrentUserInfo?.UserImage;
                                                            }
                                                            existing = new Class_ChatList
                                                            {
                                                                ChatId = gid,
                                                                ContactId = gType == "Contact" ? (sample.ToChatGroupMembers?.FirstOrDefault(m => m != currentUserId) ?? "") : "",
                                                                ChatName = chatName,
                                                                ChatImage = chatImage,
                                                                RecentMsgUtc = 0,
                                                                RecentMsg = "",
                                                                RecentTime = "",
                                                                UnreadMsgCount = 0,
                                                                DoNotDisturb = _cachedDoNotDisturb.ContainsKey(gid) ? _cachedDoNotDisturb[gid] : 0
                                                            };
                                                            app4.ChatList.Add(existing);
                                                        }

                                                        if (groupInfo == null)
                                                        {
                                                            app4.ChatGroupInfo.Add(new Class_ChatGroupInfo
                                                            {
                                                                ChatId = gid,
                                                                ChatName = existing.ChatName,
                                                                ChatImage = existing.ChatImage,
                                                                ChatGroupType = gType,
                                                                GroupMembers = ""
                                                            });
                                                        }

                                                        if (_cachedDoNotDisturb.ContainsKey(gid) && existing.DoNotDisturb != _cachedDoNotDisturb[gid])
                                                            existing.DoNotDisturb = _cachedDoNotDisturb[gid];

                                                        if (existing.ChatImage == null && _cachedGroupInfo.ContainsKey(gid) && _cachedGroupInfo[gid].Item2 == "Contact")
                                                        {
                                                            var otherId = _cachedGroupInfo[gid].Item3.FirstOrDefault(m => m != currentUserId);
                                                            if (otherId != null)
                                                            {
                                                                var contact = app4.ContactInfoList.FirstOrDefault(c => c.ContactId == otherId);
                                                                if (contact?.ContactImage != null) existing.ChatImage = contact.ContactImage;
                                                                if (contact?.DisplayName != null) existing.ChatName = contact.DisplayName;
                                                                existing.ContactId = otherId;
                                                            }
                                                        }

                                                        if (isGroupType && !string.IsNullOrEmpty(sample.ToChatGroupName))
                                                        {
                                                            // 群备注优先；备注为空（含已清空）时回退服务端群名，
                                                            // 同时可自愈之前被群名误覆盖的显示名。
                                                            // 备注缓存尚未拉到时（冷启动首轮）不覆盖已有显示名，避免把本地备注临时刷成群名。
                                                            bool remarkKnown = _cachedRemarkForGroup.TryGetValue(gid, out var cachedRemark);
                                                            var remark = remarkKnown ? (cachedRemark ?? "") : null;
                                                            string displayName;
                                                            if (remarkKnown)
                                                            {
                                                                displayName = !string.IsNullOrEmpty(remark) ? remark : sample.ToChatGroupName;
                                                            }
                                                            else
                                                            {
                                                                var existingName = !string.IsNullOrEmpty(existing.ChatName) && !string.Equals(existing.ChatName, gid, StringComparison.Ordinal)
                                                                    ? existing.ChatName
                                                                    : (!string.IsNullOrEmpty(groupInfo?.ChatName) && !string.Equals(groupInfo.ChatName, gid, StringComparison.Ordinal) ? groupInfo.ChatName : null);
                                                                displayName = existingName ?? sample.ToChatGroupName;
                                                            }
                                                            if (groupInfo != null && !string.Equals(groupInfo.ChatName, displayName, StringComparison.Ordinal))
                                                                groupInfo.ChatName = displayName;
                                                            if (!string.Equals(existing.ChatName, displayName, StringComparison.Ordinal))
                                                                existing.ChatName = displayName;
                                                        }

                                                        RebuildChatListPreviewFromCache(gid);
                                                        existing.UnreadMsgCount = ComputeUnreadCountFromCache(gid, currentUserId);
                                                    }

                                                    SortChatListByRecentUtc(app4.ChatList);
                                                    foreach (var gid in groupsToSyncHistory) QueueGroupHistorySync(gid);
                                                }
                                                catch (Exception ex4) { Debug.WriteLine("Update ChatList from messages error: " + ex4); }
                                            });

                                            try
                                            {
                                                var chatListSaved = await App.SaveChatListLocallyAsync(app4.CurrentUserInfo.UserId, app4.ChatList, app4.ChatGroupInfo).ConfigureAwait(false);
                                                if (!chatListSaved)
                                                {
                                                    cachePersisted = false;
                                                    Debug.WriteLine("FetchNewChatMessages: ChatList save failed, skip cursor advance");
                                                }
                                            }
                                            catch (Exception exSave) { cachePersisted = false; Debug.WriteLine("SaveChatListLocally error: " + exSave); }

                                            // 4) 已打开的后台聊天窗口同步合并（含撤回清空内容）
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
                                                            var groupMsgs = allNewClassMsgs
                                                                .Where(m => m.ToChatGroupId == bkg.ChatId && !IsMessageLocallyDeleted(bkg.ChatId, m.MessageId))
                                                                .ToList();
                                                            if (groupMsgs.Count == 0) continue;
                                                            chatView.OnNewMessagesReceived(groupMsgs);
                                                        }
                                                    });
                                                }
                                            }
                                            catch (Exception) { }
                                        }
                                    }

                                    // 4.5) 前台实时 Toast：与会话列表共用显示文本和去重，不写后台游标
                                    try
                                    {
                                        await MessageToastService.ShowForMessagesAsync(syncUserId, ToMessageToastItems(messages), BuildMessageToastContext()).ConfigureAwait(false);
                                    }
                                    catch (Exception exToast) { Debug.WriteLine("Foreground message toast error: " + exToast); }

                                    // 5) 只有消息缓存、ChatList 与 MessageSync.dpapi 全部落盘成功，才用服务端 thisServerUtc 推进游标；
                                    // 任一失败则保留旧游标，下一轮以旧游标重拉（内存已合并，按 MessageId 去重）
                                    if (cachePersisted && thisServerUtc.HasValue)
                                        await SaveSyncStateNowAsync(syncUserId, advanceCursorUtc: thisServerUtc.Value).ConfigureAwait(false);
                                }
                            }
                            catch (Exception exMsg)
                            {
                                Debug.WriteLine("FetchNewChatMessages error: " + exMsg);
                            }

                            // 3) 刷新旧的 detail（仅首次）：旧联系人全量校正（排除本轮新增）、
                            //    旧 Group 群定制设置、旧 Contact 单聊对方用户信息
                            try
                            {
                                if (!_initialContactFullRefreshDone && contactListThisRound != null)
                                {
                                    _initialContactFullRefreshDone = true;
                                    await RefreshAllContactUserInfoAsync(contactListThisRound, newContactIdsThisRound).ConfigureAwait(false);
                                }
                                if (!_initialGroupRemarkFullRefreshDone && joinedGroupsThisRound != null && joinedGroupsThisRound.Count > 0)
                                {
                                    _initialGroupRemarkFullRefreshDone = true;
                                    await RefreshOldGroupDetailsOnceAsync(joinedGroupsThisRound, newGroupIdsThisRound).ConfigureAwait(false);
                                }
                            }
                            catch (Exception exOldDetail)
                            {
                                Debug.WriteLine("Refresh old details error: " + exOldDetail);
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

                                // 已缓存条目若状态被服务端更新（如过期为 -2），记录以便同步刷新显示
                                var statusUpdates = new Dictionary<string, (int status, string dir, long utc)>();
                                var newEntries = new List<Class_NewContactRequestInfo>();
                                var imageBase64Map = new Dictionary<string, string>();
                                foreach (var req in allItems)
                                {
                                    if (existingIds.Contains(req.RequestId))
                                    {
                                        var localExisting = app.NewContactRequestInfoList.FirstOrDefault(x => x.RequestId == req.RequestId);
                                        if (localExisting != null && localExisting.HandledStatus != req.HandledStatus)
                                        {
                                            var dirExisting = string.Equals(req.Direction, "sent", StringComparison.OrdinalIgnoreCase) ? "sent" : "received";
                                            statusUpdates[req.RequestId] = (req.HandledStatus, dirExisting, req.RequestUtc);
                                        }
                                        continue;
                                    }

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

                                    // 状态变化的已缓存条目：移除旧对象并按新状态重建，触发列表刷新（显示"已过期"等）
                                    foreach (var kv in statusUpdates)
                                    {
                                        for (int i = app.NewContactRequestInfoList.Count - 1; i >= 0; i--)
                                        {
                                            var old = app.NewContactRequestInfoList[i];
                                            if (old.RequestId != kv.Key) continue;
                                            var rebuilt = new Class_NewContactRequestInfo
                                            {
                                                ContactId = old.ContactId,
                                                ContactKeyName = old.ContactKeyName,
                                                RemarkForContact = old.RemarkForContact,
                                                ContactName = old.ContactName,
                                                ContactImage = old.ContactImage,
                                                ContactCustomText = old.ContactCustomText,
                                                GroupName = old.GroupName,
                                                DisplayName = old.DisplayName,
                                                FirstMessage = old.FirstMessage,
                                                RequestUtc = kv.Value.utc,
                                                RequestTime = FormatRequestTime(kv.Value.utc, kv.Value.status, kv.Value.dir),
                                                RequestId = kv.Key,
                                                HandledStatus = kv.Value.status,
                                                Direction = kv.Value.dir
                                            };
                                            app.NewContactRequestInfoList.RemoveAt(i);
                                            app.NewContactRequestInfoList.Insert(i, rebuilt);
                                            break;
                                        }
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
                                var invRebuildEntries = new List<Class_NewGroupInvitationInfo>();
                                var invImageBase64Map = new Dictionary<string, string>();
                                var invContactImageBase64Map = new Dictionary<string, string>();

                                foreach (var inv in allInvitations)
                                {
                                    if (existingInvIds.Contains(inv.InvitationId))
                                    {
                                        var existing = app2.NewGroupInvitationInfoList.FirstOrDefault(x => x.InvitationId == inv.InvitationId);
                                        if (existing != null)
                                        {
                                            if (existing.HandledStatus != inv.HandledStatus)
                                            {
                                                // 状态变化（如已过期 -2、别处已接受/拒绝）：收集重建对象，在 Dispatcher 中移除旧对象并原位插入
                                                invRebuildEntries.Add(new Class_NewGroupInvitationInfo
                                                {
                                                    InvitationId = existing.InvitationId,
                                                    ChatGroupId = existing.ChatGroupId,
                                                    FromUser = existing.FromUser,
                                                    InvitationUtc = inv.InvitationUtc,
                                                    HandledStatus = inv.HandledStatus,
                                                    Direction = existing.Direction ?? "received",
                                                    InvitationTime = FormatRequestTime(inv.InvitationUtc, inv.HandledStatus, existing.Direction ?? "received"),
                                                    GroupName = !string.IsNullOrEmpty(inv.ChatGroupName) ? inv.ChatGroupName : existing.GroupName,
                                                    GroupDescription = !string.IsNullOrEmpty(inv.ChatGroupDescription) ? inv.ChatGroupDescription : existing.GroupDescription,
                                                    GroupImage = existing.GroupImage,
                                                    ContactId = existing.ContactId,
                                                    ContactName = existing.ContactName,
                                                    ContactImage = existing.ContactImage,
                                                    ContactDisplayName = existing.ContactDisplayName
                                                });
                                            }
                                            else
                                            {
                                                if (!string.IsNullOrEmpty(inv.ChatGroupName) && (existing.GroupName == existing.ChatGroupId || string.IsNullOrEmpty(existing.GroupName)))
                                                    existing.GroupName = inv.ChatGroupName;
                                                if (!string.IsNullOrEmpty(inv.ChatGroupDescription) && string.IsNullOrEmpty(existing.GroupDescription))
                                                    existing.GroupDescription = inv.ChatGroupDescription;
                                                if (!string.IsNullOrEmpty(inv.GroupImageBase64) && existing.GroupImage == null)
                                                    invImageBase64Map[inv.InvitationId] = inv.GroupImageBase64;
                                            }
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

                                    // 状态变化的已缓存群邀请：移除旧对象并按新状态重建插入原位置，触发列表刷新（显示"已过期"等）
                                    foreach (var rebuilt in invRebuildEntries)
                                    {
                                        for (int i = app2.NewGroupInvitationInfoList.Count - 1; i >= 0; i--)
                                        {
                                            if (app2.NewGroupInvitationInfoList[i].InvitationId != rebuilt.InvitationId) continue;
                                            app2.NewGroupInvitationInfoList.RemoveAt(i);
                                            app2.NewGroupInvitationInfoList.Insert(i, rebuilt);
                                            break;
                                        }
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
            App.IsForegroundMessageLoopActive = false;
            try
            {
                _messageLoopCts?.Cancel();
                _messageLoopCts?.Dispose();
                _messageLoopCts = null;
                // 登出/切换账号后重新允许首次全量服务端校正
                _initialContactFullRefreshDone = false;
                _initialGroupRemarkFullRefreshDone = false;
                _cachedGroupInfo.Clear();
                _cachedDoNotDisturb.Clear();
                _cachedMyNickName.Clear();
                _cachedRemarkForGroup.Clear();
                _cachedMessagesPerGroup.Clear();
                _seenMessageIds.Clear();
                lock (_cachedMyRole) _cachedMyRole.Clear();
                lock (_syncStateLock)
                {
                    _messageSyncStateLoaded = false;
                    _serverMessageCursorUtc = -1;
                    _historySyncedGroupIds.Clear();
                    _historyInFlightGroupIds.Clear();
                }
            }
            catch { }
        }

        private double NavMainListParallaxX = 0;

        private bool _isContentHideAnimating;
        private Frame _contentHideFrame;
        private Storyboard _activeContentHideStoryboard;
        private int _contentHideSeq;

        private bool _isContentShowAnimating;
        private Storyboard _activeContentShowStoryboard;
        private int _contentShowSeq;

        private void RefreshNavMainListGridVisibility()
        {
            if (IsSplitViewActive)
            {
                NavMainListGrid.Visibility = Visibility.Visible;
            }
            else if (ActualWidth > 0)
            {
                if (ContentContainer.Children.Count() == 0 || _isContentHideAnimating || _isContentShowAnimating)
                {
                    // 窄屏 Show/Hide 动画期间列表保持显示，Show 播完后才 Collapse
                    NavMainListGrid.Visibility = Visibility.Visible;
                }
                else
                {
                    NavMainListGrid.Visibility = Visibility.Collapsed;
                }
            }

            if (ContentContainer.Children.Count() == 0 || _isContentHideAnimating)
            {
                Content_Back.Visibility = Visibility.Collapsed;
                if (ContentContainer.Children.Count() == 0)
                {
                    ChatList_ListView.SelectedIndex = -1;
                    ContactList_ListView.SelectedIndex = -1;
                }
            }
            else
            {
                Content_Back.Visibility = Visibility.Visible;
            }
        }

        // 窄屏打开内容页：内容页右滑入场的同时，底层 NavMainListGrid 视差左移到 -100，动画结束后再 Collapse 列表
        private void StartContentShowAnimation()
        {
            _activeContentShowStoryboard?.Stop();
            _activeContentShowStoryboard = null;
            ShowContentStory.Stop();

            _isContentShowAnimating = true;
            ContentOutline.Opacity = 1;
            ContentTranslate.X = ActualWidth > 0 ? ActualWidth : ContentContainer.ActualWidth;
            NavMainListGrid.Visibility = Visibility.Visible;
            NavMainListGrid.Opacity = 1;
            NavMainListGridTranslate.X = 0;
            ContentTranslate.X = ContentTranslate.X * 0.2;

            var storyboard = new Storyboard();

            var animX = new DoubleAnimation
            {
                From = ContentTranslate.X,
                To = 0,
                Duration = new Duration(TimeSpan.FromSeconds(0.5)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animX, ContentTranslate);
            Storyboard.SetTargetProperty(animX, "X");
            storyboard.Children.Add(animX);

            var animListX = new DoubleAnimation
            {
                From = 0,
                To = NavMainListParallaxX,
                Duration = new Duration(TimeSpan.FromSeconds(0.5)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animListX, NavMainListGridTranslate);
            Storyboard.SetTargetProperty(animListX, "X");
            storyboard.Children.Add(animListX);

            var animO = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromSeconds(0.0)),
                BeginTime = TimeSpan.FromSeconds(0.0),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animO, ContentOutline);
            Storyboard.SetTargetProperty(animO, "Opacity");
            storyboard.Children.Add(animO);

            var animListO = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = new Duration(TimeSpan.FromSeconds(0.0)),
                BeginTime = TimeSpan.FromSeconds(0.0),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animListO, NavMainListGrid);
            Storyboard.SetTargetProperty(animListO, "Opacity");
            storyboard.Children.Add(animListO);

            int seq = ++_contentShowSeq;
            storyboard.Completed += (s, e) =>
            {
                if (seq != _contentShowSeq) return; // 已被返回/布局变更取消
                FinishContentShowAnimation();
            };

            _activeContentShowStoryboard = storyboard;
            storyboard.Begin();
        }

        private void FinishContentShowAnimation()
        {
            _isContentShowAnimating = false;
            _activeContentShowStoryboard?.Stop();
            _activeContentShowStoryboard = null;

            ContentTranslate.X = 0;
            ContentOutline.Opacity = 1;
            // 列表即将 Collapse，停在视差偏移位置供下次 Hide 从这里滑回 0
            NavMainListGridTranslate.X = NavMainListParallaxX;
            NavMainListGrid.Opacity = 1;
            RefreshNavMainListGridVisibility();
        }

        private void CancelContentShowAnimation()
        {
            _contentShowSeq++;
            _activeContentShowStoryboard?.Stop();
            _activeContentShowStoryboard = null;
            _isContentShowAnimating = false;

            ContentTranslate.X = 0;
            ContentOutline.Opacity = 1;
            NavMainListGridTranslate.X = 0;
            NavMainListGrid.Opacity = 1;
        }

        // 窄屏返回：先播完右滑退场动画（同时底层列表从视差位置滑回 0）再把页面移出 ContentContainer
        private void StartContentHideAnimation(Frame frameToClose)
        {
            // 在 Stop 前读取当前（含动画中）的实际位移，若刚从右侧滑入一半就返回也能平滑衔接
            double currentX = ContentTranslate.X;
            double currentListX = NavMainListGrid.Visibility == Visibility.Visible ? NavMainListGridTranslate.X : NavMainListParallaxX;

            _contentShowSeq++;
            _activeContentShowStoryboard?.Stop();
            _activeContentShowStoryboard = null;
            _isContentShowAnimating = false;

            _activeContentHideStoryboard?.Stop();
            _activeContentHideStoryboard = null;
            ShowContentStory.Stop();

            _isContentHideAnimating = true;
            _contentHideFrame = frameToClose;
            (frameToClose?.Content as ChatContentView)?.SetActive(false);
            ContentOutline.Opacity = 1;
            NavMainListGrid.Opacity = 0;

            RefreshNavMainListGridVisibility();

            // 用代码直接对 transform 实例设置 DoubleAnimation 目标（显式 From/To），
            // 避免 Storyboard.TargetName 解析不到变换对象以及单关键帧无起始值导致不生效
            double targetX = ActualWidth > 0 ? ActualWidth : ContentContainer.ActualWidth;
            targetX = targetX * 0.2;
            var storyboard = new Storyboard();

            var animX = new DoubleAnimation
            {
                From = currentX,
                To = targetX,
                Duration = new Duration(TimeSpan.FromSeconds(0.5)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animX, ContentTranslate);
            Storyboard.SetTargetProperty(animX, "X");
            storyboard.Children.Add(animX);

            var animO = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = new Duration(TimeSpan.FromSeconds(0.0)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animO, ContentOutline);
            Storyboard.SetTargetProperty(animO, "Opacity");
            storyboard.Children.Add(animO);

            var animListX = new DoubleAnimation
            {
                From = currentListX,
                To = 0,
                Duration = new Duration(TimeSpan.FromSeconds(0.5)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animListX, NavMainListGridTranslate);
            Storyboard.SetTargetProperty(animListX, "X");
            storyboard.Children.Add(animListX);

            var animListO = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromSeconds(0.0)),
                EasingFunction = new PowerEase { EasingMode = EasingMode.EaseOut, Power = 8 },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animListO, NavMainListGrid);
            Storyboard.SetTargetProperty(animListO, "Opacity");
            storyboard.Children.Add(animListO);

            int seq = ++_contentHideSeq;
            storyboard.Completed += (s, e) =>
            {
                if (seq != _contentHideSeq) return; // 已被新导航或尺寸变化取消接管
                FinishContentHideAnimation(frameToClose);
            };

            _activeContentHideStoryboard = storyboard;
            storyboard.Begin();
        }

        private void FinishContentHideAnimation(Frame frameToClose)
        {
            _isContentHideAnimating = false;
            _contentHideFrame = null;

            (frameToClose?.Content as ChatContentView)?.SetActive(false);
            if (frameToClose != null && ContentContainer.Children.Contains(frameToClose))
            {
                ContentContainer.Children.Remove(frameToClose);
            }

            // 必须先 Stop 释放 HoldEnd 动画占用，复位 X=0 才会生效，否则 ContentOutline 会停在屏幕外右侧
            _activeContentHideStoryboard?.Stop();
            _activeContentHideStoryboard = null;
            ShowContentStory.Stop();
            ContentTranslate.X = 0;
            ContentOutline.Opacity = 1;
            NavMainListGridTranslate.X = 0;
            NavMainListGrid.Opacity = 1;
            RefreshNavMainListGridVisibility();
        }

        // 退场动画未完成时被新导航/布局变更打断：停止动画、立即收掉旧页并复位位移，避免新旧页叠在同一 ContentOutline 上被一起滑走
        private void CancelContentHideAnimation(bool removeFrame)
        {
            if (!_isContentHideAnimating) return;

            _contentHideSeq++;
            _activeContentHideStoryboard?.Stop();
            _activeContentHideStoryboard = null;

            var frame = _contentHideFrame;
            _isContentHideAnimating = false;
            _contentHideFrame = null;

            if (removeFrame && frame != null)
            {
                (frame.Content as ChatContentView)?.SetActive(false);
                if (ContentContainer.Children.Contains(frame))
                {
                    ContentContainer.Children.Remove(frame);
                }
            }

            ContentTranslate.X = 0;
            ContentOutline.Opacity = 1;
            NavMainListGridTranslate.X = 0;
            NavMainListGrid.Opacity = 1;
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsSplitViewActive) // Wide Split
            {
                // 窗口拉宽进入分栏时取消未播完的窄屏 Show/Hide 动画，保留当前页面并复位位移
                CancelContentHideAnimation(removeFrame: false);
                CancelContentShowAnimation();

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
            }
            NavMainListParallaxX = -0.2 * ActualWidth;

            RefreshNavMainListGridVisibility();
        }

        private void NavSearchTab_Click(object sender, RoutedEventArgs e)
        {
            ChatListView.Visibility = Visibility.Collapsed;
            ContactListView.Visibility = Visibility.Collapsed;
            SearchView.Visibility = Visibility.Visible;
            NavSearchTab.IsChecked = true;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = false;

            // 延后到 ToggleButton 点击焦点处理完后再聚焦搜索框，避免焦点被按钮抢回
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (SearchView.Visibility == Visibility.Visible)
                    TextBox_SearchBox.Focus(FocusState.Programmatic);
            });
        }

        private void NavContactsTab_Click(object sender, RoutedEventArgs e)
        {
            ClearSearch();
            RefreshContactGroups();
            ChatListView.Visibility = Visibility.Collapsed;
            ContactListView.Visibility = Visibility.Visible;
            SearchView.Visibility = Visibility.Collapsed;
            NavSearchTab.IsChecked = false;
            NavContactsTab.IsChecked = true;
            NavChatTab.IsChecked = false;

        }

        private void NavChatTab_Click(object sender, RoutedEventArgs e)
        {
            ClearSearch();
            ChatListView.Visibility = Visibility.Visible;
            ContactListView.Visibility = Visibility.Collapsed;
            SearchView.Visibility = Visibility.Collapsed;
            NavSearchTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;
        }

        private void More_ChatList_Click(object sender, RoutedEventArgs e)
        {

        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void Menu_MyAccount_Click(object sender, RoutedEventArgs e)
        {
            await ShowSheetAsync(typeof(ContactDetailView), (Application.Current as App).CurrentUserInfo.UserId);
        }

        private async void Menu_NewChat_Click(object sender, RoutedEventArgs e)
        {
            await ShowSheetAsync(typeof(NewContactPages.CreateNewChatGroup));
        }


        private async void Menu_Settings_Click(object sender, RoutedEventArgs e)
        {
            await ShowSheetAsync(typeof(SettingsPages.Home));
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
            CancelContentHideAnimation(removeFrame: true);
            CancelContentShowAnimation();
            while (ContentContainer.Children.Count > 0)
            {
                var frame = ContentContainer.Children[0] as Frame;
                (frame?.Content as ChatContentView)?.SetActive(false);
                ContentContainer.Children.RemoveAt(0);
            }
            ContentTranslate.X = 0;
            ContentOutline.Opacity = 1;
        }

        /// <summary>切换到 ChatContentView 时同步两个列表的选中项：ChatList 选中对应 group，ContactList 取消选中。</summary>
        private void SelectChatListForGroup(string groupId)
        {
            int idx = -1;
            var chatList = (Application.Current as App)?.ChatList;
            if (chatList != null && !string.IsNullOrEmpty(groupId))
            {
                for (int i = 0; i < chatList.Count; i++)
                {
                    if (string.Equals(chatList[i]?.ChatId, groupId, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
            }
            ChatList_ListView.SelectedIndex = idx;
            ContactList_ListView.SelectedIndex = -1;
        }

        public void ContentContainerNavigator(Type PageType = null, String str = "")
        {
            //此处实现后台管理。
            if (PageType == null || ((PageType == typeof(ChatContentView) || PageType == typeof(ContactDetailView)) && (str == "" || str == null)))
            {
                return;
            }

            // 窄屏退场动画进行中点击新页面：先停掉退场、移除正在滑出的旧页并复位位移，
            // 后续按“空容器打开新页”重新播 ShowContentStory，避免旧页残留或把新页一起滑走
            CancelContentHideAnimation(removeFrame: true);

            if (PageType == typeof(ChatContentView))
                SelectChatListForGroup(str);

            // 当前显示的已是目标会话时直接返回，避免重复 Clear 重建消息列表和连续滚动导致闪烁
            if (PageType == typeof(ChatContentView) &&
                ContentContainer.Children.Count > 0 &&
                (ContentContainer.Children[0] as Frame)?.Content is ChatContentView currentChatView &&
                currentChatView.thisChatId == str)
            {
                currentChatView.ScrollToBottomSmooth();
                return;
            }

            foreach (var child in ContentContainer.Children.ToList())
            {
                var cv = (child as Frame)?.Content as ChatContentView;
                if (cv != null) cv.SetActive(false);
            }

            if (ContentContainer.Children.Count == 0 && !IsSplitViewActive)
            {
                StartContentShowAnimation();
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
                        if (existingChatView != null)
                        {
                            // 重进不重建 list（不 Clear）：保留上传中气泡、失败气泡、滚动位置；把缓存快照增量合并补齐并刷新显示
                            List<Class_ChatMessage> cachedSnapshot;
                            lock (_cachedMessagesPerGroup)
                            {
                                cachedSnapshot = _cachedMessagesPerGroup.TryGetValue(str, out var c) && c != null
                                    ? c.Where(m => m != null && !string.IsNullOrEmpty(m.MessageId) && m.MessageStatus != "deleted" && !IsMessageLocallyDeleted(str, m.MessageId)).ToList()
                                    : new List<Class_ChatMessage>();
                            }
                            if (cachedSnapshot.Count > 0)
                                existingChatView.OnNewMessagesReceived(cachedSnapshot);
                            else
                                existingChatView.RefreshChatContent();
                            existingChatView.RefreshHeader();
                        }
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

        private void Button_Search_Click(object sender, RoutedEventArgs e)
        {
            RunSearchNow();
        }

        private void TextBox_SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                RunSearchNow();
                e.Handled = true;
            }
        }

        private void TextBox_SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isClearingSearch) return;

            TextBlock_NoSearchResults.Visibility = Visibility.Collapsed;
            _searchDebounceTimer?.Stop();
            _searchSeq++;
            try { _searchCts?.Cancel(); } catch { }

            string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
            if (keyword.Length == 0)
            {
                Search_ListView.ItemsSource = null;
                return;
            }

            EnsureSearchDebounceTimer();
            _searchDebounceTimer.Start();
        }

        private void EnsureSearchDebounceTimer()
        {
            if (_searchDebounceTimer != null) return;
            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
            _searchDebounceTimer.Tick += (s, ev) =>
            {
                _searchDebounceTimer.Stop();
                string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
                if (keyword.Length > 0) _ = RunSearchAsync(keyword);
            };
        }

        private void RunSearchNow()
        {
            _searchDebounceTimer?.Stop();
            string keyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty;
            if (keyword.Length == 0)
            {
                _searchSeq++;
                try { _searchCts?.Cancel(); } catch { }
                Search_ListView.ItemsSource = null;
                return;
            }
            _ = RunSearchAsync(keyword);
        }

        private void ClearSearch()
        {
            _isClearingSearch = true;
            try
            {
                _searchDebounceTimer?.Stop();
                _searchSeq++;
                try { _searchCts?.Cancel(); } catch { }
                TextBox_SearchBox.Text = string.Empty;
                Search_ListView.ItemsSource = null;
                TextBlock_NoSearchResults.Visibility = Visibility.Collapsed;
            }
            finally { _isClearingSearch = false; }
        }

        private async Task RunSearchAsync(string keyword)
        {
            keyword = keyword?.Trim() ?? string.Empty;
            if (keyword.Length == 0) return;

            var app = Application.Current as App;
            var currentUserId = app?.CurrentUserInfo?.UserId ?? string.Empty;
            var currentUserName = app?.CurrentUserInfo?.UserName ?? string.Empty;

            // 1) 在 UI 线程拍快照，避免后台线程读 ObservableCollection / 页面可变模型
            var contactsSnap = new List<LocalContactSearchItem>();
            if (app?.ContactInfoList != null)
            {
                foreach (var c in app.ContactInfoList)
                {
                    if (c == null || string.IsNullOrEmpty(c.ContactId)) continue;
                    contactsSnap.Add(new LocalContactSearchItem
                    {
                        ContactId = c.ContactId,
                        ContactName = c.ContactName,
                        ContactKeyName = c.ContactKeyName,
                        Remark = c.RemarkForContact,
                        Image = c.ContactImage
                    });
                }
            }

            var groupsSnap = new List<LocalGroupSearchItem>();
            var seenGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chatItemsById = new Dictionary<string, Class_ChatList>(StringComparer.OrdinalIgnoreCase);
            if (app?.ChatList != null)
                foreach (var ci in app.ChatList)
                    if (ci != null && !string.IsNullOrEmpty(ci.ChatId) && !chatItemsById.ContainsKey(ci.ChatId))
                        chatItemsById[ci.ChatId] = ci;

            var groupInfosById = new Dictionary<string, Class_ChatGroupInfo>(StringComparer.OrdinalIgnoreCase);
            if (app?.ChatGroupInfo != null)
                foreach (var gi in app.ChatGroupInfo)
                    if (gi != null && !string.IsNullOrEmpty(gi.ChatId) && !groupInfosById.ContainsKey(gi.ChatId))
                        groupInfosById[gi.ChatId] = gi;

            var allGroupIds = new List<string>();
            foreach (var kv in groupInfosById)
                if (string.Equals(kv.Value.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase))
                    allGroupIds.Add(kv.Key);
            foreach (var kv in _cachedGroupInfo)
                if (string.Equals(kv.Value.ChatGroupType, "Group", StringComparison.OrdinalIgnoreCase) && !allGroupIds.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                    allGroupIds.Add(kv.Key);

            foreach (var gid in allGroupIds)
            {
                if (!seenGroupIds.Add(gid)) continue;
                chatItemsById.TryGetValue(gid, out var chatItem);
                groupInfosById.TryGetValue(gid, out var gi);
                string remark = GetCachedRemarkForGroup(gid);
                string rawName = null;
                if (_cachedGroupInfo.TryGetValue(gid, out var meta) && !string.IsNullOrEmpty(meta.ChatName) && meta.ChatName != remark)
                    rawName = meta.ChatName;
                if (string.IsNullOrEmpty(rawName) && gi != null && !string.IsNullOrEmpty(gi.ChatName) && gi.ChatName != remark)
                    rawName = gi.ChatName;
                if (string.IsNullOrEmpty(rawName) && chatItem != null && !string.IsNullOrEmpty(chatItem.ChatName) && chatItem.ChatName != remark)
                    rawName = chatItem.ChatName;

                groupsSnap.Add(new LocalGroupSearchItem
                {
                    GroupId = gid,
                    GroupName = rawName ?? string.Empty,
                    Remark = remark,
                    RecentUtc = chatItem?.RecentMsgUtc ?? 0,
                    Image = chatItem?.ChatImage ?? gi?.ChatImage
                });
            }

            var groupMetas = new Dictionary<string, LocalGroupMetaItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in chatItemsById)
            {
                groupMetas[kv.Key] = new LocalGroupMetaItem
                {
                    GroupId = kv.Key,
                    Title = kv.Value.ChatName,
                    Image = kv.Value.ChatImage
                };
            }
            foreach (var kv in groupInfosById)
            {
                if (!groupMetas.ContainsKey(kv.Key))
                {
                    groupMetas[kv.Key] = new LocalGroupMetaItem
                    {
                        GroupId = kv.Key,
                        Title = kv.Value.ChatName,
                        Image = kv.Value.ChatImage
                    };
                }
            }

            var messagesSnap = new List<LocalMessageSearchItem>();
            lock (_cachedMessagesPerGroup)
            {
                foreach (var kv in _cachedMessagesPerGroup)
                {
                    if (kv.Value == null) continue;
                    foreach (var m in kv.Value)
                    {
                        if (m == null || m.IsSpacer || m.IsStaged || m.IsFailedHint) continue;
                        messagesSnap.Add(new LocalMessageSearchItem
                        {
                            GroupId = string.IsNullOrEmpty(m.ToChatGroupId) ? kv.Key : m.ToChatGroupId,
                            MessageId = m.MessageId,
                            Utc = m.MessageSentUtc,
                            MessageStatus = m.MessageStatus,
                            MessageType = m.MessageType,
                            ContentJson = m.MessageContentJson,
                            FromUserId = m.FromUserId,
                            FromUserNickName = m.FromUserNickName
                        });
                    }
                }
            }

            HashSet<string> locallyDeletedSnap;
            lock (_locallyDeletedMessageIds)
            {
                locallyDeletedSnap = new HashSet<string>(_locallyDeletedMessageIds, StringComparer.OrdinalIgnoreCase);
            }

            _searchCts?.Dispose();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            int seq = ++_searchSeq;

            try
            {
                Func<string, string> getCachedUserName = uid =>
                    TryGetCachedUserName(uid, out var un) ? un : null;

                var result = await Task.Run(() => LocalChatSearchEngine.Search(
                    keyword, contactsSnap, groupsSnap, messagesSnap, groupMetas,
                    currentUserId, currentUserName, locallyDeletedSnap, getCachedUserName, cts.Token), cts.Token);

                if (seq != _searchSeq || cts.IsCancellationRequested) return;
                ApplySearchResults(result);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine("RunSearchAsync error: " + ex);
            }
        }

        private void ApplySearchResults(LocalChatSearchResult result)
        {
            var groups = new ObservableCollection<SearchResultGroup>();
            if (result.Contacts.Count > 0)
                groups.Add(new SearchResultGroup(result.Contacts) { Key = "联系人" });
            if (result.Groups.Count > 0)
                groups.Add(new SearchResultGroup(result.Groups) { Key = "群组" });
            if (result.Messages.Count > 0)
                groups.Add(new SearchResultGroup(result.Messages) { Key = "聊天内容" });

            var cvs = new CollectionViewSource { IsSourceGrouped = true, Source = groups };
            Search_ListView.ItemsSource = cvs.View;
            TextBlock_NoSearchResults.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => Search_ListView.SelectedIndex = -1);
        }

        private void Search_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem;
            if (item is SearchContactResult contact)
            {
                // 等同于普通联系人列表点击
                ContentContainerNavigator(typeof(ContactDetailView), contact.ContactId);
            }
            else if (item is SearchGroupResult group)
            {
                // 等同于普通会话列表点击群
                ContentContainerNavigator(typeof(ChatContentView), group.GroupId);
            }
            else if (item is SearchMessageGroupResult msgGroup)
            {
                // 聊天内容聚合项：打开对应会话的 SearchChatHistoryView Sheet，并带入当前搜索框文本
                _ = OpenSearchMessageGroupSheetAsync(msgGroup);
            }

            // 注意：不能在 ItemClick 同步栈里直接清 SelectedIndex，延后到当前点击处理完成后执行
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                Search_ListView.SelectedIndex = -1;
            });
        }

        private async Task OpenSearchMessageGroupSheetAsync(SearchMessageGroupResult item)
        {
            if (item == null || string.IsNullOrEmpty(item.GroupId)) return;
            try
            {
                await Sheet.ShowSheetAsync(typeof(SearchChatHistoryView), new SearchChatHistoryOpenArgs
                {
                    GroupId = item.GroupId,
                    InitialKeyword = TextBox_SearchBox.Text?.Trim() ?? string.Empty
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine("OpenSearchChatHistoryView error: " + ex);
            }
        }

        /// <summary>供 SearchChatHistoryView 读取指定会话的本机消息快照（只读快照，不与聊天页共享可变列表）。</summary>
        public List<Class_ChatMessage> GetGroupMessagesSnapshotForSearch(string groupId, out HashSet<string> locallyDeletedIds)
        {
            var result = new List<Class_ChatMessage>();
            if (!string.IsNullOrEmpty(groupId))
            {
                lock (_cachedMessagesPerGroup)
                {
                    if (_cachedMessagesPerGroup.TryGetValue(groupId, out var cache) && cache != null)
                        result = cache.Where(m => m != null).ToList();
                }
            }
            lock (_locallyDeletedMessageIds)
            {
                locallyDeletedIds = new HashSet<string>(_locallyDeletedMessageIds, StringComparer.OrdinalIgnoreCase);
            }
            return result;
        }

        /// <summary>
        /// 从 SearchChatHistoryView 点击结果跳转定位：打开/复用目标会话后执行与“引用·定位”相同的定位。
        /// 避开 ContentContainerNavigator 同会话分支里会先 ScrollToBottomSmooth 的行为，防止抢滚动。
        /// </summary>
        public async Task OpenChatAndLocateMessageAsync(string groupId, string messageId)
        {
            if (string.IsNullOrEmpty(groupId) || string.IsNullOrEmpty(messageId)) return;

            SelectChatListForGroup(groupId);

            var currentFrame = ContentContainer.Children.Count > 0 ? ContentContainer.Children[0] as Frame : null;
            var currentChat = currentFrame?.Content as ChatContentView;
            ChatContentView targetView = null;

            if (currentChat != null && string.Equals(currentChat.thisChatId, groupId, StringComparison.OrdinalIgnoreCase))
            {
                targetView = currentChat;
            }
            else
            {
                ContentContainerNavigator(typeof(ChatContentView), groupId);
                targetView = ContentContainer.Children
                    .OfType<Frame>()
                    .Select(f => f.Content as ChatContentView)
                    .FirstOrDefault(cv => cv != null && string.Equals(cv.thisChatId, groupId, StringComparison.OrdinalIgnoreCase));

                if (targetView == null)
                {
                    var app = Application.Current as App;
                    var bkg = app?.BkgChatList?.FirstOrDefault(b => string.Equals(b.ChatId, groupId, StringComparison.OrdinalIgnoreCase));
                    targetView = bkg?.frame?.Content as ChatContentView;
                }
            }

            // 当前显示的聊天页若不是目标会话（例如后台复用切换前），也确保其 SideView 收起
            if (currentChat != null && !ReferenceEquals(currentChat, targetView))
                _ = currentChat.HideSideViewAsync();

            if (targetView == null) return;
            targetView.SetActive(true);
            _ = targetView.HideSideViewAsync();
            // 让新打开会话在 Low 优先级排队执行的初次滚底先跑完，避免把定位覆盖掉
            await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
            await Task.Delay(80);
            await targetView.LocateMessageAsync(messageId);
        }

        private void ChatList_ListView_Loaded(object sender, RoutedEventArgs e)
        {
            // ListView 完成加载后再校准一次，确保首屏绑定到最新计算的相对时间。
            RefreshChatListTimes();
            LoadChatAndContactViews();
        }

        private void Content_Back_Click(object sender, RoutedEventArgs e)
        {
            if (PhotoPreviewLayer?.IsOpen == true)
            {
                _ = PhotoPreviewLayer.CloseAsync(animated: true);
                return;
            }

            // 退场动画播放期间忽略重复返回点击
            if (_isContentHideAnimating) return;

            if (ContentContainer.Children.Count() != 0)
            {
                var currentContent = (ContentContainer.Children[0] as Frame);
                if (currentContent.CanGoBack)
                {
                    currentContent.GoBack();
                }
                else if (currentContent.Content is ChatContentView chatView)
                {
                    // 返回 1 才关闭聊天页；返回 0 表示已由内部（如 SideView）消费本次返回
                    if (chatView.TryGoBack() == 1)
                    {
                        if (!IsSplitViewActive)
                        {
                            StartContentHideAnimation(currentContent);
                            return;
                        }
                        else
                        {
                            chatView.SetActive(false);
                            ContentContainer.Children.RemoveAt(0);
                        }
                    }
                }
                else
                {
                    if (!IsSplitViewActive)
                    {
                        StartContentHideAnimation(currentContent);
                        return;
                    }

                    (currentContent.Content as ChatContentView)?.SetActive(false);
                    ContentContainer.Children.RemoveAt(0);
                    currentContent = null;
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
                        {
                            // 若轮询/历史同步已先写入内存更新数据，按 MessageId 合并而不是整组覆盖
                            lock (_cachedMessagesPerGroup)
                            {
                                if (!_cachedMessagesPerGroup.TryGetValue(kv.Key, out var existingCache) || existingCache == null)
                                    _cachedMessagesPerGroup[kv.Key] = kv.Value;
                                else
                                {
                                    foreach (var m in kv.Value)
                                    {
                                        if (m == null || string.IsNullOrEmpty(m.MessageId)) continue;
                                        var localIdx = existingCache.FindIndex(x => string.Equals(x.MessageId, m.MessageId, StringComparison.OrdinalIgnoreCase));
                                        if (localIdx < 0) existingCache.Add(m);
                                        else if (m.MessageStatus == "deleted" && existingCache[localIdx].MessageStatus != "deleted")
                                            existingCache[localIdx] = m; // 本机删除墓碑优先，防复活
                                    }
                                }
                            }
                            // 重启后恢复本机删除记录，供会话列表预览过滤（不依赖拉取循环与缓存加载的先后）
                            lock (_locallyDeletedMessageIds)
                                foreach (var m in kv.Value)
                                    if (m.MessageStatus == "deleted" && !string.IsNullOrEmpty(m.MessageId))
                                        _locallyDeletedMessageIds.Add(m.MessageId);
                        }
                    }
                    catch (Exception ex) { Debug.WriteLine("LoadChatContentLocally error: " + ex); }
                }
            }

            Menu2_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Menu_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Menu3_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Page_SizeChanged(null, null);

            // 本地 .dpapi 消息加载完成后，若搜索页已有关键词则补刷一次本地搜索结果
            if (SearchView.Visibility == Visibility.Visible
                && !string.IsNullOrWhiteSpace(TextBox_SearchBox.Text)
                && (_searchDebounceTimer == null || !_searchDebounceTimer.IsEnabled))
            {
                RunSearchNow();
            }
        }

        private void ContactList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            ContentContainerNavigator(typeof(ContactDetailView), (e.ClickedItem as Class_ContactInfo).ContactId);
            //Trace.WriteLine(((e.ClickedItem as Class_ContactInfo).ContactId, (e.ClickedItem as Class_ContactInfo).ContactName));
        }

        public async Task ShowSheetAsync(Type pageType = null, object target = null)
        {
            await SheetHost.ShowSheetAsync(pageType, target);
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

    }
}

