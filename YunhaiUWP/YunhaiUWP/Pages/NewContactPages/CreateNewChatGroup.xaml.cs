using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Globalization.Collation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.NewContactPages
{
    public sealed partial class CreateNewChatGroup : Page
    {
        private ObservableCollection<GroupInfoList> _contactGroups = new ObservableCollection<GroupInfoList>();
        private static CharacterGroupings _groupings = new CharacterGroupings();

        public CreateNewChatGroup()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("新建群组");

            LoadContacts();
        }

        private void LoadContacts()
        {
            var app = Application.Current as App;
            if (app?.ContactInfoList == null) return;

            foreach (var c in app.ContactInfoList)
            {
                var name = c.DisplayName;
                if (string.IsNullOrEmpty(name)) name = "#";
                c.GroupName = _groupings.Lookup(name.Substring(0, 1).ToUpper()) ?? "#";
                if (string.IsNullOrEmpty(c.GroupName) || c.GroupName == "\uFFFD") c.GroupName = "#";
            }

            var query = from item in app.ContactInfoList
                        orderby item.DisplayName
                        group item by item.GroupName into g
                        orderby g.Key
                        select new GroupInfoList(g) { Key = g.Key };

            _contactGroups = new ObservableCollection<GroupInfoList>(query);
            ContactSelectionGroupedView.Source = _contactGroups;
            ContactListForSelection_ListView.ItemsSource = ContactSelectionGroupedView.View;
        }

        private void ContactListForSelection_ListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }

        private async void Button_CreateGroup_Click(object sender, RoutedEventArgs e)
        {
            var groupName = TextBox_GroupName.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(groupName))
            {
                TextBox_GroupName.Focus(FocusState.Programmatic);
                return;
            }

            var selectedContacts = ContactListForSelection_ListView.SelectedItems.Cast<Class_ContactInfo>().ToList();
            if (selectedContacts.Count == 0) return;

            var groupDescription = string.Empty;
            var memberIds = selectedContacts.Select(c => c.ContactId).ToList();
            var membersJson = System.Text.Json.JsonSerializer.Serialize(memberIds);

            Button_CreateGroup.IsEnabled = false;

            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return;

                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine("[CreateChatGroup] 服务器地址无效: " + server);
                    return;
                }

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/createChatGroup";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, GroupName = groupName, GroupDescription = groupDescription, GroupMembers = membersJson };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[CreateChatGroup] POST {url} groupName={groupName} members={memberIds.Count}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[CreateChatGroup] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode)
                {
                    Debug.WriteLine("[CreateChatGroup] 请求失败: " + resp.StatusCode);
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Debug.WriteLine($"[CreateChatGroup] 响应内容: {respText}");
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                    {
                        if (prop.GetBoolean())
                        {
                            await CloseSheetOnUIThreadAsync();
                        }
                        else
                        {
                            Debug.WriteLine("[CreateChatGroup] 服务器返回 Success=false");
                        }
                    }
                }
                catch (Exception ex) { Debug.WriteLine("[CreateChatGroup] 解析响应错误: " + ex); }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[CreateChatGroup] 异常: " + ex);
            }
            finally
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_CreateGroup.IsEnabled = true;
                });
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

        private async Task CloseSheetOnUIThreadAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    var rootFrame = Window.Current.Content as Frame;
                    var mainPage = rootFrame?.Content as MainPage;
                    var mainFrame = mainPage?.FindName("MainFrame") as Frame;
                    var navPage = mainFrame?.Content as Pages.NavPage;
                    navPage?.CloseSheet();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[CreateChatGroup] CloseSheet error: " + ex);
                    tcs.TrySetResult(false);
                }
            });
            await tcs.Task.ConfigureAwait(false);
        }
    }
}
