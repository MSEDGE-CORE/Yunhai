using System;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.NewContactPages
{
    public sealed partial class FillFormForHandleGroupInvitation : Page
    {
        private Class_NewGroupInvitationInfo _invitationInfo;

        public FillFormForHandleGroupInvitation()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("群组邀请");

            _invitationInfo = e.Parameter as Class_NewGroupInvitationInfo;
            if (_invitationInfo == null) return;

            GroupImage.Source = _invitationInfo.GroupImage;
            GroupName.Text = _invitationInfo.GroupName ?? "群组";

            if (!string.IsNullOrEmpty(_invitationInfo.GroupDescription))
            {
                GroupDescription.Text = _invitationInfo.GroupDescription;
                GroupDescription.Visibility = Visibility.Visible;
            }
            else
            {
                GroupDescription.Visibility = Visibility.Collapsed;
            }

            ContactImage.Source = _invitationInfo.ContactImage;
            ContactDisplayName.Text = _invitationInfo.ContactDisplayName ?? _invitationInfo.ContactId ?? "邀请人";

            if (_invitationInfo.HandledStatus != 0)
            {
                Button_AcceptRequest.IsEnabled = false;
                Button_DeclineRequest.IsEnabled = false;
            }
        }

        private async void Button_AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if (_invitationInfo == null) return;
            Button_AcceptRequest.IsEnabled = false;
            Button_DeclineRequest.IsEnabled = false;

            var handled = await HandleGroupInvitationAsync(_invitationInfo.InvitationId, true);
            if (handled)
            {
                RemoveFromInvitationList();
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[HandleGroupInvitation] 接受群组邀请失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_AcceptRequest.IsEnabled = true;
                    Button_DeclineRequest.IsEnabled = true;
                });
            }
        }

        private async void Button_DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if (_invitationInfo == null) return;
            Button_AcceptRequest.IsEnabled = false;
            Button_DeclineRequest.IsEnabled = false;

            var handled = await HandleGroupInvitationAsync(_invitationInfo.InvitationId, false);
            if (handled)
            {
                RemoveFromInvitationList();
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[HandleGroupInvitation] 拒绝群组邀请失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_AcceptRequest.IsEnabled = true;
                    Button_DeclineRequest.IsEnabled = true;
                });
            }
        }

        private void RemoveFromInvitationList()
        {
            var app = Application.Current as App;
            if (app == null) return;
            for (int i = app.NewGroupInvitationInfoList.Count - 1; i >= 0; i--)
            {
                if (app.NewGroupInvitationInfoList[i].InvitationId == _invitationInfo.InvitationId)
                {
                    app.NewGroupInvitationInfoList.RemoveAt(i);
                    break;
                }
            }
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
                    Debug.WriteLine("[HandleGroupInvitation] CloseSheet error: " + ex);
                    tcs.TrySetResult(false);
                }
            });
            await tcs.Task.ConfigureAwait(false);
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

        private async Task<bool> HandleGroupInvitationAsync(string invitationId, bool invitationResponse)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine("[HandleGroupInvitation] 服务器地址无效: " + server);
                    return false;
                }

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/handleGroupInvitation";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, InvitationId = invitationId, InvitationResponse = invitationResponse };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[HandleGroupInvitation] POST {url} invId={invitationId} response={invitationResponse}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[HandleGroupInvitation] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Debug.WriteLine($"[HandleGroupInvitation] 响应内容: {respText}");
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                        return prop.GetBoolean();
                }
                catch (Exception ex) { Debug.WriteLine("[HandleGroupInvitation] 解析响应错误: " + ex); }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HandleGroupInvitation] 异常: " + ex);
                return false;
            }
        }
    }
}
