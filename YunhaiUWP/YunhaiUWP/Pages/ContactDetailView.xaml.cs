using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Storage.Streams;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages
{
    public sealed partial class ContactDetailView : Page
    {
        private string UserIdOnDisplay = "";
        private Class_ContactInfo _ToAddContactInfo = null;
        private AppBarButton _sheetEditButton;
        private AppBarButton _sheetMoreButton;

        private class UserInfoDto
        {
            public string UserId { get; set; } = string.Empty;
            public string UserEmail { get; set; } = string.Empty;
            public string UserKeyName { get; set; } = string.Empty;
            public string UserName { get; set; } = string.Empty;
            public string UserCustomText { get; set; } = string.Empty;
            public string UserImage { get; set; } = string.Empty;
        }

        public ContactDetailView()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            bool inSheet = this.IsInSheet();
            ApplyLayoutForEnvironment(inSheet);

            if (e.Parameter is Class_ContactInfo info)
            {
                _ToAddContactInfo = info;
                LoadContact(info.ContactId, info);
            }
            else if (e.Parameter is string userId && !string.IsNullOrEmpty(userId))
            {
                LoadContact(userId);
            }
        }

        private void ApplyLayoutForEnvironment(bool inSheet)
        {
            // Sheet 顶部已有 52px 工具栏，页内不再重复绘制 86px 标题栏
            MainScrollViewer.Padding = inSheet ? new Thickness(0, 52, 0, 4) : new Thickness(0, 86, 0, 4);
            Grid_PageHeader.Visibility = inSheet ? Visibility.Collapsed : Visibility.Visible;

            if (inSheet)
            {
                Sheet.SetTitle(null);
                SetupSheetToolBar();
            }
        }

        private void SetupSheetToolBar()
        {
            var toolBar = new CommandBar
            {
                Height = 48,
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
                IsOpen = false,
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed
            };

            AppBarButton MakeToolButton(string label, string glyph, RoutedEventHandler click)
            {
                var btn = new AppBarButton
                {
                    Label = label,
                    Width = 44,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                    BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent)
                };
                btn.Icon = new FontIcon
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Glyph = glyph
                };
                btn.Click += click;
                return btn;
            }

            _sheetEditButton = MakeToolButton("编辑", "\uE70F", EditButtonForCurrentUser_Click);
            _sheetEditButton.Visibility = EditButtonForCurrentUser.Visibility;
            _sheetMoreButton = MakeToolButton("更多", "\uE712", MoreButtonForAllUsers_Click);
            _sheetMoreButton.Visibility = MoreButtonForAllUsers.Visibility;
            var returnToWindowButton = MakeToolButton("返回窗口", "\uE944", ReturnToWindowButton_Click);

            toolBar.PrimaryCommands.Add(_sheetEditButton);
            toolBar.PrimaryCommands.Add(_sheetMoreButton);
            toolBar.PrimaryCommands.Add(returnToWindowButton);
            Sheet.SetCustomToolBar(toolBar);
        }

        private bool IsSelf()
        {
            return UserIdOnDisplay == (Application.Current as App)?.CurrentUserInfo?.UserId;
        }

        private bool IsContact()
        {
            var app = Application.Current as App;
            if (app?.ContactInfoList == null) return false;
            return app.ContactInfoList.Any(c => c.ContactId == UserIdOnDisplay);
        }

        private bool _isRefreshingContactAvatar;
        private string _avatarBase64 = string.Empty;

        // 进入联系人详情页时拉取服务端最新头像，写回 ContactInfoList 并落盘到 Contacts.dpapi
        private async Task RefreshContactAvatarFromServerAsync(string targetUserId)
        {
            if (string.IsNullOrEmpty(targetUserId) || _isRefreshingContactAvatar) return;
            _isRefreshingContactAvatar = true;
            try
            {
                var userInfo = await FetchUserInfoAsync(targetUserId);
                if (userInfo == null) return;

                var app = Application.Current as App;
                var contact = app?.ContactInfoList?.FirstOrDefault(c => c.ContactId == targetUserId);
                if (contact == null) return;

                string newBase64 = userInfo.UserImage ?? string.Empty;
                if (string.Equals(newBase64, contact.ContactImageBase64 ?? string.Empty, StringComparison.Ordinal)) return;

                BitmapImage bmp = null;
                if (!string.IsNullOrEmpty(newBase64))
                {
                    bmp = await App.Base64ToBitmapImageAsync(newBase64);
                    if (bmp == null) return; // 解码失败时不覆盖本地已有头像
                }

                contact.ContactImage = bmp;
                contact.ContactImageBase64 = newBase64;
                if (_ToAddContactInfo != null && _ToAddContactInfo.ContactId == targetUserId)
                {
                    _ToAddContactInfo.ContactImage = bmp;
                    _ToAddContactInfo.ContactImageBase64 = newBase64;
                }
                if (UserIdOnDisplay == targetUserId)
                {
                    _avatarBase64 = newBase64;
                    UserImage.Source = bmp;
                }

                await App.SaveContactsLocallyAsync(app.CurrentUserInfo?.UserId, app.ContactInfoList);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ContactDetailView.RefreshContactAvatarFromServerAsync error: " + ex);
            }
            finally
            {
                _isRefreshingContactAvatar = false;
            }
        }

        public async void LoadContact(string UserId = "", Class_ContactInfo contactInfo = null, int repetition = 0)
        {
            UserIdOnDisplay = UserId;

            if (IsSelf())
            {
                _avatarBase64 = (Application.Current as App).CurrentUserInfo.UserImageBase64 ?? string.Empty;
                UserImage.Source = (Application.Current as App).CurrentUserInfo.UserImage;
                UserName.Text = (Application.Current as App).CurrentUserInfo.UserName;
                UserCustomText.Text = "个性签名：" + (Application.Current as App).CurrentUserInfo.UserCustomText;
                UserCustomText.Visibility = !string.IsNullOrEmpty((Application.Current as App).CurrentUserInfo.UserCustomText) ? Visibility.Visible : Visibility.Collapsed;
                UserKeyName.Text = "标识名：" + (Application.Current as App).CurrentUserInfo.UserKeyName;
                UserKeyName.Visibility = Visibility.Visible;

                EditButtonForCurrentUser.Visibility = Visibility.Visible;
                MoreButtonForAllUsers.Visibility = Visibility.Collapsed;

                Button_GoToChat.Visibility = Visibility.Visible;
                Button_GoToAddContact.Visibility = Visibility.Collapsed;
            }
            else if (IsContact())
            {
                int contactIndex = (Application.Current as App).ContactInfoList.Select((x, i) => new { x.ContactId, Index = i }).FirstOrDefault(item => item.ContactId == UserId)?.Index ?? -1;

                RemarkForUser.Text = (Application.Current as App).ContactInfoList[contactIndex].RemarkForContact;
                _avatarBase64 = (Application.Current as App).ContactInfoList[contactIndex].ContactImageBase64 ?? string.Empty;
                UserImage.Source = (Application.Current as App).ContactInfoList[contactIndex].ContactImage;
                UserName.Text = (Application.Current as App).ContactInfoList[contactIndex].ContactName;
                UserCustomText.Text = "个性签名：" + (Application.Current as App).ContactInfoList[contactIndex].ContactCustomText;
                UserCustomText.Visibility = !string.IsNullOrEmpty((Application.Current as App).ContactInfoList[contactIndex].ContactCustomText) ? Visibility.Visible : Visibility.Collapsed;
                UserKeyName.Text = "标识名：" + (Application.Current as App).ContactInfoList[contactIndex].ContactKeyName;
                UserKeyName.Visibility = Visibility.Visible;

                EditButtonForCurrentUser.Visibility = Visibility.Collapsed;
                MoreButtonForAllUsers.Visibility = Visibility.Visible;

                Button_GoToChat.Visibility = Visibility.Visible;
                Button_GoToAddContact.Visibility = Visibility.Collapsed;
            }
            else
            {
                EditButtonForCurrentUser.Visibility = Visibility.Collapsed;
                MoreButtonForAllUsers.Visibility = Visibility.Visible;

                Button_GoToChat.Visibility = Visibility.Collapsed;
                Button_GoToAddContact.Visibility = Visibility.Visible;

                if (contactInfo != null)
                {
                    _ToAddContactInfo = contactInfo;
                    _avatarBase64 = contactInfo.ContactImageBase64 ?? string.Empty;
                    UserImage.Source = contactInfo.ContactImage;
                    UserName.Text = contactInfo.ContactName;
                    UserCustomText.Text = "个性签名：" + (contactInfo.ContactCustomText ?? string.Empty);
                    UserCustomText.Visibility = !string.IsNullOrEmpty(contactInfo.ContactCustomText) ? Visibility.Visible : Visibility.Collapsed;
                    UserKeyName.Text = "标识名：" + (contactInfo.ContactKeyName ?? string.Empty);
                    UserKeyName.Visibility = !string.IsNullOrEmpty(contactInfo.ContactKeyName) ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    var userInfo = await FetchUserInfoAsync(UserId);
                    if (userInfo == null)
                        return;
                    _ToAddContactInfo = new Class_ContactInfo() { ContactId = userInfo.UserId, ContactName = userInfo.UserName, ContactCustomText = userInfo.UserCustomText, RemarkForContact = "" , ContactKeyName = userInfo.UserKeyName,  ContactImage = null, ContactImageBase64 = userInfo.UserImage ?? string.Empty };
                    _avatarBase64 = userInfo.UserImage ?? string.Empty;
                    if (userInfo != null)
                    {
                        UserName.Text = userInfo.UserName ?? UserId;
                        UserCustomText.Text = "个性签名：" + (userInfo.UserCustomText ?? string.Empty);
                        UserCustomText.Visibility = !string.IsNullOrEmpty(userInfo.UserCustomText) ? Visibility.Visible : Visibility.Collapsed;
                        UserKeyName.Text = "标识名：" + (userInfo.UserKeyName ?? string.Empty);
                        UserKeyName.Visibility = !string.IsNullOrEmpty(userInfo.UserKeyName) ? Visibility.Visible : Visibility.Collapsed;

                        if (!string.IsNullOrEmpty(userInfo.UserImage))
                        {
                            try
                            {
                                var bytes = Convert.FromBase64String(userInfo.UserImage);
                                var stream = new InMemoryRandomAccessStream();
                                await stream.WriteAsync(bytes.AsBuffer()).AsTask();
                                stream.Seek(0);
                                var bmp = new BitmapImage();
                                await bmp.SetSourceAsync(stream);
                                UserImage.Source = bmp;
                                _ToAddContactInfo.ContactImage = bmp;
                            }
                            catch { }
                        }
                    }
                    else
                    {
                        UserName.Text = UserId;
                        UserCustomText.Text = "";
                        UserCustomText.Visibility = Visibility.Collapsed;
                        UserKeyName.Visibility = Visibility.Collapsed;
                    }
                }
            }

            if (!IsSelf() && !string.IsNullOrEmpty(RemarkForUser.Text))
            {
                RemarkForUser.Visibility = Visibility.Visible;
                UserName.Visibility = Visibility.Visible;
                UserName.FontSize = 16;
                UserName.FontWeight = FontWeights.Medium;
            }
            else
            {
                RemarkForUser.Visibility = Visibility.Collapsed;
                UserName.Visibility = Visibility.Visible;
                UserName.FontSize = 24;
                UserName.FontWeight = FontWeights.Bold;
            }

            if (_sheetEditButton != null) _sheetEditButton.Visibility = EditButtonForCurrentUser.Visibility;
            if (_sheetMoreButton != null) _sheetMoreButton.Visibility = MoreButtonForAllUsers.Visibility;

            if((IsSelf()) && repetition < 1)
            {
                var mainPage = (Window.Current.Content as Frame)?.Content as MainPage;
                if (mainPage != null)
                {
                    await mainPage.FetchAndUpdateUserInfoAsync(UserId, null, null);

                }
                LoadContact(UserId, null, repetition + 1);
            }
            else if ((IsContact()) && repetition < 1)
            {
                await RefreshContactAvatarFromServerAsync(UserId);
            }
        }

        private string GetStoredPassword()
        {
            var app = Application.Current as App;
            if (app?.CurrentUserInfo == null) return string.Empty;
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
            return storedPwd;
        }

        private string GetServerAddress()
        {
            var local = Windows.Storage.ApplicationData.Current.LocalSettings;
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
            return server;
        }

        private async Task<UserInfoDto> FetchUserInfoAsync(string targetUserId)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return null;
                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getUserInfo";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                return System.Text.Json.JsonSerializer.Deserialize<UserInfoDto>(respText, opts);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ContactDetailView.FetchUserInfoAsync error: " + ex);
                return null;
            }
        }

        private async void MoreButtonForAllUsers_Click(object sender, RoutedEventArgs e)
        {
            if (UserIdOnDisplay == (Application.Current as App).CurrentUserInfo.UserId)
                return;

            // 已在 Sheet 内时页内 SlideFromRight 压栈导航（返回键/ESC 可回到本页）；普通页面则调用 Sheet 打开
            if (this.IsInSheet())
            {
                Frame.Navigate(typeof(ContactSettingsView), UserIdOnDisplay,
                    new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
                return;
            }

            await Sheet.ShowSheetAsync(typeof(ContactSettingsView), UserIdOnDisplay);
            LoadContact(UserIdOnDisplay);
        }

        private async void EditButtonForCurrentUser_Click(object sender, RoutedEventArgs e)
        {
            if (UserIdOnDisplay != (Application.Current as App).CurrentUserInfo.UserId)
                return;

            // 已在 Sheet 内时页内 SlideFromRight 压栈导航；普通页面则调用 Sheet 打开
            if (this.IsInSheet())
            {
                Frame.Navigate(typeof(EditMyDetail), null,
                    new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
                return;
            }

            await Sheet.ShowSheetAsync(typeof(EditMyDetail));
            LoadContact((Application.Current as App).CurrentUserInfo.UserId);
        }

        private async void ReturnToWindowButton_Click(object sender, RoutedEventArgs e)
        {
            var userId = UserIdOnDisplay;
            if (string.IsNullOrEmpty(userId)) return;

            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as NavPage;
            if (navPage == null) return;

            bool inSheet = this.IsInSheet();
            if (inSheet) await Sheet.Close();
            if (SideView.IsInSideView()) await SideView.Close();
            navPage.ContentContainerNavigator(typeof(ContactDetailView), userId);
        }

        private void Button_Avatar_Click(object sender, RoutedEventArgs e)
        {
            var source = UserImage.Source;
            if (source == null) return;

            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as NavPage;
            if (navPage == null) return;

            _ = navPage.ShowSinglePhotoPreviewAsync(source, _avatarBase64, UserImage);
        }

        private async void Button_GoToChat_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(UserIdOnDisplay)) return;
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as NavPage;
            if (navPage == null) return;

            var groupId = await navPage.FindOrFetchContactChatGroupIdAsync(UserIdOnDisplay);
            if (!string.IsNullOrEmpty(groupId))
            {
                bool inSheet = this.IsInSheet();
                if (inSheet) await Sheet.Close();
                navPage.ContentContainerNavigator(typeof(ChatContentView), groupId);
            }
        }

        private void Button_GoToCall_Click(object sender, RoutedEventArgs e)
        {

        }

        private void Button_GoToDynamic_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void Button_GoToAddContact_Click(object sender, RoutedEventArgs e)
        {
            if (this.IsInSheet())
            {
                Frame.Navigate(typeof(NewContactPages.FillFormForNewContact), _ToAddContactInfo,
                    new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
                return;
            }

            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(NewContactPages.FillFormForNewContact), _ToAddContactInfo);
        }
    }
}
