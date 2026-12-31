using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.NewContactPages
{
    public sealed partial class SearchForUser : Page
    {
        private class SearchUserResultDto
        {
            public string UserId { get; set; } = string.Empty;
            public string UserEmail { get; set; } = string.Empty;
            public string UserKeyName { get; set; } = string.Empty;
            public string UserName { get; set; } = string.Empty;
            public string UserCustomText { get; set; } = string.Empty;
            public string UserImage { get; set; } = string.Empty;
        }

        private ObservableCollection<Class_ContactInfo> _searchResults = new ObservableCollection<Class_ContactInfo>();

        public SearchForUser()
        {
            this.InitializeComponent();
            SearchForContactList_ListView.ItemsSource = _searchResults;
            this.NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        private TextBox _sheetSearchBox;
        private Grid _sheetSearchPanel;

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            bool inSheet = this.IsInSheet();
            ApplyLayoutForEnvironment(inSheet);
            //SearchForContactList_ListView.SelectedIndex = -1;

            // 新导航时清空上次残留输入与结果；Back 返回时保留搜索词和列表
            if (e.NavigationMode == NavigationMode.New)
            {
                _searchSeq++;
                SearchBox.Text = string.Empty;
                if (_sheetSearchBox != null) _sheetSearchBox.Text = string.Empty;
                _searchResults.Clear();
            }
        }

        private void ApplyLayoutForEnvironment(bool inSheet)
        {
            if (inSheet)
            {
                // 隐藏页内 86px 顶栏；搜索框与搜索按钮用代码创建后放入 Sheet 右上角工具栏区
                Grid_PageHeader.Visibility = Visibility.Collapsed;
                Sheet.SetTitle("添加");
                Sheet.SetCustomToolBar(BuildSheetSearchToolBar());
                SearchForContactList_ListView.Padding = new Thickness(0, 56, 0, 12);
            }
            else
            {
                Grid_PageHeader.Visibility = Visibility.Visible;
                SearchForContactList_ListView.Padding = new Thickness(0, 90, 0, 12);
            }
        }

        private UIElement BuildSheetSearchToolBar()
        {
            if (_sheetSearchPanel != null) return _sheetSearchPanel;

            _sheetSearchBox = new TextBox
            {
                PlaceholderText = "搜索邮箱或标识名",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                Padding = new Thickness(8),
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 64, 0),
            };
            _sheetSearchBox.KeyDown += SearchBox_KeyDown;
            _sheetSearchBox.Loaded += SearchBox_Loaded;

            var searchButton = new AppBarButton
            {
                Label = "搜索",
                LabelPosition = CommandBarLabelPosition.Collapsed,
                Width = 44,
                Height = 48,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Icon = new FontIcon
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Glyph = "\uE721"
                }
            };
            searchButton.Click += Button_SearchForContact_Click;

            _sheetSearchPanel = new Grid
            {

                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 8, 0)
            };
            
            _sheetSearchPanel.Children.Add(_sheetSearchBox);
            _sheetSearchPanel.Children.Add(searchButton);

            return _sheetSearchPanel;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {

            base.OnNavigatedFrom(e);

            //SearchForContactList_ListView.SelectedIndex = -1;
        }

        private int _searchSeq = 0;

        private async void Button_SearchForContact_Click(object sender, RoutedEventArgs e)
        {
            //this.NavigationCacheMode = NavigationCacheMode.Disabled;
            var activeBox = this.IsInSheet() ? _sheetSearchBox : SearchBox;
            var input = (activeBox?.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(input)) return;

            var seq = ++_searchSeq;

            List<SearchUserResultDto> results;
            results = await SearchUsersAsync(targetSearch: input);

            if (seq != _searchSeq) return;

            _searchResults.Clear();
            if (results == null || results.Count == 0)
            {
                Trace.WriteLine("未找到用户");
                return;
            }

            foreach (var r in results)
            {
                BitmapImage bmp = null;
                if (!string.IsNullOrEmpty(r.UserImage))
                {
                    try
                    {
                        var bytes = Convert.FromBase64String(r.UserImage);
                        var stream = new InMemoryRandomAccessStream();
                        await stream.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(true);
                        stream.Seek(0);
                        bmp = new BitmapImage();
                        await bmp.SetSourceAsync(stream);
                    }
                    catch { }
                }

                if (seq != _searchSeq) return;

                _searchResults.Add(new Class_ContactInfo
                {
                    ContactId = r.UserId,
                    ContactKeyName = r.UserKeyName,
                    ContactName = r.UserName,
                    ContactImage = bmp,
                    ContactCustomText = r.UserCustomText,
                    DisplayName = r.UserName ?? r.UserId
                });
            }
        }

        private void SearchForContactList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var info = e.ClickedItem as Class_ContactInfo;
            if (info == null) return;
            //SearchForContactList_ListView.SelectedIndex = -1;
            Frame.Navigate(typeof(ContactDetailView), info, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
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

        private async Task<List<SearchUserResultDto>> SearchUsersAsync(string targetSearch = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return new List<SearchUserResultDto>();
                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new List<SearchUserResultDto>();

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/searchUsers";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetSearch = targetSearch };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return new List<SearchUserResultDto>();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                try { return System.Text.Json.JsonSerializer.Deserialize<List<SearchUserResultDto>>(respText, opts) ?? new List<SearchUserResultDto>(); }
                catch (Exception ex) { Debug.WriteLine("SearchUsersAsync parse error: " + ex + " resp=" + respText); return new List<SearchUserResultDto>(); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SearchUsersAsync error: " + ex);
                return new List<SearchUserResultDto>();
            }
        }

        private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                Button_SearchForContact_Click(null, null);
                e.Handled = true;
            }
        }

        private void SearchBox_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox box) box.Focus(FocusState.Keyboard);
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth < 1) return;
            _sheetSearchBox.Width = ActualWidth - 240;
        }
    }
}
