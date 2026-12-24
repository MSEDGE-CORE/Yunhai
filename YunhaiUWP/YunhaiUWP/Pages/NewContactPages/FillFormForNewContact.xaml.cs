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
    public sealed partial class FillFormForNewContact : Page
    {
        private Class_ContactInfo _contactInfo;

        public FillFormForNewContact()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            bool inSheet = this.IsInSheet();
            FormScrollViewer.Padding = inSheet ? new Thickness(0, 52, 0, 0) : new Thickness(0, 16, 0, 0);
            // 标题交给 sheet host 显示
            if (inSheet)
                Sheet.SetTitle("添加联系人");

            _contactInfo = e.Parameter as Class_ContactInfo;
            if (_contactInfo == null) return;

            UserImage.Source = _contactInfo.ContactImage;
            UserName.Text = _contactInfo.ContactName;

            TextBox_RemarkForContact.Text = "";
            TextBox_FirstMessage.Text = "";
            Button_SendContactRequest.IsEnabled = true;
        }

        private async void Button_SendContactRequest_Click(object sender, RoutedEventArgs e)
        {
            if (_contactInfo == null) return;

            Button_SendContactRequest.IsEnabled = false;

            var firstMessage = TextBox_FirstMessage.Text ?? string.Empty;
            var keyName = _contactInfo.ContactKeyName;
            var email = _contactInfo.ContactId;

            var requestId = await SendContactRequestAsync(targetKeyName: keyName, firstMessage: firstMessage);

            if (!string.IsNullOrEmpty(requestId))
            {
                Debug.WriteLine($"[SendContactRequest] 好友申请发送成功, RequestId={requestId}");
                var remark = TextBox_RemarkForContact.Text?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(remark))
                    await SetRemarkForUserAsync(_contactInfo.ContactId, remark);
                if (this.IsInSheet())
                    await Sheet.Close();
                else
                    await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[SendContactRequest] 发送好友请求失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_SendContactRequest.IsEnabled = true;
                });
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
                    Debug.WriteLine("[SendContactRequest] CloseSheet error: " + ex);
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

        private async Task<string> SendContactRequestAsync(string targetKeyName = null, string targetEmail = null, string firstMessage = "")
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return string.Empty;
                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine("[SendContactRequest] 服务器地址无效: " + server);
                    return string.Empty;
                }

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/sendContactRequest";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetKeyName = targetKeyName, TargetEmail = targetEmail, FirstMessage = firstMessage };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[SendContactRequest] POST {url} targetKey={targetKeyName}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[SendContactRequest] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return string.Empty;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Debug.WriteLine($"[SendContactRequest] 响应内容: {respText}");
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("RequestId", out var prop))
                        return prop.GetString() ?? string.Empty;
                }
                catch (Exception ex) { Debug.WriteLine("[SendContactRequest] 解析响应错误: " + ex); }
                return string.Empty;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SendContactRequest] 异常: " + ex);
                return string.Empty;
            }
        }

        private async Task<bool> SetRemarkForUserAsync(string targetUserId, string remark)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return false;
                var storedPwd = GetStoredPassword();
                var server = GetServerAddress();
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine("[SetRemarkForUser] 服务器地址无效: " + server);
                    return false;
                }
                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/setRemarkForUser";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId, TargetUserRemark = remark };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[SetRemarkForUser] POST {url} target={targetUserId}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[SetRemarkForUser] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Debug.WriteLine($"[SetRemarkForUser] 响应内容: {respText}");
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                        return prop.GetBoolean();
                }
                catch (Exception ex) { Debug.WriteLine("[SetRemarkForUser] 解析响应错误: " + ex); }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SetRemarkForUser] 异常: " + ex);
                return false;
            }
        }
    }
}
