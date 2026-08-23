using System;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;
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
            _contactInfo = e.Parameter as Class_ContactInfo;
            if (_contactInfo == null) return;

            UserImage.Source = _contactInfo.ContactImage;
            UserName.Text = _contactInfo.ContactName;

            TextBox_FirstMessage.Text = "";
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
                Debug.WriteLine($"好友申请发送成功, RequestId={requestId}");
                var remark = TextBox_RemarkForContact.Text?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(remark))
                    await SetRemarkForUserAsync(_contactInfo.ContactId, remark);
                CloseSheet();
            }
            else
            {
                Debug.WriteLine("发送好友请求失败");
                Button_SendContactRequest.IsEnabled = true;
            }
        }

        private void CloseSheet()
        {
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            var navPage = mainFrame?.Content as Pages.NavPage;
            navPage?.CloseSheet();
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
            var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:5001";
            if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:5001";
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
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return string.Empty;

                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/sendContactRequest";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetKeyName = targetKeyName, TargetEmail = targetEmail, FirstMessage = firstMessage };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return string.Empty;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("RequestId", out var prop))
                        return prop.GetString() ?? string.Empty;
                }
                catch (Exception ex) { Debug.WriteLine("SendContactRequestAsync parse error: " + ex); }
                return string.Empty;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SendContactRequestAsync error: " + ex);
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
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
                var handler = new System.Net.Http.HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = System.Net.Http.HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new System.Net.Http.HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/setRemarkForUser";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId, TargetUserRemark = remark };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                        return prop.GetBoolean();
                }
                catch (Exception ex) { Debug.WriteLine("SetRemarkForUserAsync parse error: " + ex); }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SetRemarkForUserAsync error: " + ex);
                return false;
            }
        }
    }
}
