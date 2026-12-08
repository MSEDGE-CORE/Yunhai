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
    public sealed partial class FillFormForHandleNewContactRequest : Page
    {
        private Class_NewContactRequestInfo _requestInfo;

        public FillFormForHandleNewContactRequest()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("好友申请");

            _requestInfo = e.Parameter as Class_NewContactRequestInfo;
            if (_requestInfo == null) return;

            UserImage.Source = _requestInfo.ContactImage;
            UserName.Text = _requestInfo.ContactName ?? _requestInfo.ContactId;

            

            if (!string.IsNullOrEmpty(_requestInfo.ContactCustomText))
            {
                UserCustomText.Text = "个性签名：" + _requestInfo.ContactCustomText;
                UserCustomText.Visibility = Visibility.Visible;
            }
            else
            {
                UserCustomText.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(_requestInfo.FirstMessage))
            {
                TextBlock_FirstMessage.Text = "打招呼：" + _requestInfo.FirstMessage;
                TextBlock_FirstMessage.Visibility = Visibility.Visible;
            }
            else
            {
                TextBlock_FirstMessage.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(_requestInfo.RemarkForContact))
            {
                RemarkForUser.Text = _requestInfo.RemarkForContact;
                RemarkForUser.Visibility = Visibility.Visible;
                UserName.FontSize = 16;
                UserName.FontWeight = Windows.UI.Text.FontWeights.Medium;
            }
            else
            {
                RemarkForUser.Visibility = Visibility.Collapsed;
                UserName.FontSize = 24;
                UserName.FontWeight = Windows.UI.Text.FontWeights.Bold;
            }
        }

        private async void Button_AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if (_requestInfo == null) return;
            Button_AcceptRequest.IsEnabled = false;
            Button_DeclineRequest.IsEnabled = false;

            var handled = await HandleContactRequestAsync(_requestInfo.RequestId, true);
            if (handled)
            {
                var remark = TextBox_RemarkForContact.Text?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(remark))
                    await SetRemarkForUserAsync(_requestInfo.ContactId, remark);

                RemoveFromRequestList();
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[HandleContactRequest] 接受好友申请失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_AcceptRequest.IsEnabled = true;
                    Button_DeclineRequest.IsEnabled = true;
                });
            }
        }

        private async void Button_DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if (_requestInfo == null) return;
            Button_AcceptRequest.IsEnabled = false;
            Button_DeclineRequest.IsEnabled = false;

            var handled = await HandleContactRequestAsync(_requestInfo.RequestId, false);
            if (handled)
            {
                RemoveFromRequestList();
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[HandleContactRequest] 拒绝好友申请失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_AcceptRequest.IsEnabled = true;
                    Button_DeclineRequest.IsEnabled = true;
                });
            }
        }

        private void RemoveFromRequestList()
        {
            var app = Application.Current as App;
            if (app == null) return;
            for (int i = app.NewContactRequestInfoList.Count - 1; i >= 0; i--)
            {
                if (app.NewContactRequestInfoList[i].RequestId == _requestInfo.RequestId)
                {
                    app.NewContactRequestInfoList.RemoveAt(i);
                    break;
                }
            }
        }

        private async Task CloseSheetOnUIThreadAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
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
                    Debug.WriteLine("[HandleContactRequest] CloseSheet error: " + ex);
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

        private async Task<bool> HandleContactRequestAsync(string requestId, bool response)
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
                var url = server.TrimEnd('/') + "/api/handleContactRequests";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, RequestId = requestId, RequestResponse = response };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[HandleContactRequest] POST {url} requestId={requestId} response={response}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[HandleContactRequest] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Debug.WriteLine($"[HandleContactRequest] 响应内容: {respText}");
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                        return prop.GetBoolean();
                }
                catch (Exception ex) { Debug.WriteLine("HandleContactRequestAsync parse error: " + ex); }
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("HandleContactRequestAsync error: " + ex);
                return false;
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
