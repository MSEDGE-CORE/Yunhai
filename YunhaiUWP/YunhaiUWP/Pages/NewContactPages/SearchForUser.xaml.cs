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
            Button_SearchForContact.Click += Button_SearchForContact_Click;
            this.NavigationCacheMode = NavigationCacheMode.Enabled;
        }
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            SearchForContactList_ListView.SelectedIndex = -1;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {

            base.OnNavigatedFrom(e);

            SearchForContactList_ListView.SelectedIndex = -1;
        }

        private int _searchSeq = 0;

        private async void Button_SearchForContact_Click(object sender, RoutedEventArgs e)
        {
            var input = (SearchBox.Text ?? string.Empty).Trim();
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
            Frame.Navigate(typeof(ContactDetailView), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });
            (Frame.Content as ContactDetailView).LoadContact((e.ClickedItem as Class_ContactInfo).ContactId, e.ClickedItem as Class_ContactInfo);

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
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:68101";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:68101";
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
            SearchBox.Focus(FocusState.Keyboard);
        }
    }
}
