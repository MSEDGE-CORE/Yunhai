using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages
{
    public sealed partial class ContactSettingsView : Page
    {
        private AppBarButton Button_SaveChanges;

        private string _targetUserId;

        public ContactSettingsView()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("编辑联系人");

            // XAML 按钮带内部关联标记无法 reparent；改用代码创建的新按钮接管工具栏
            // （字段重新指向新按钮，页面里所有 Button_SaveChanges.IsEnabled/Visibility 代码无需改动）
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);

            _targetUserId = e.Parameter as string;
            if (string.IsNullOrEmpty(_targetUserId)) return;

            var app = Application.Current as App;
            if (app?.ContactInfoList == null) return;

            var contact = app.ContactInfoList.FirstOrDefault(c => c.ContactId == _targetUserId);
            if (contact != null)
            {
                UserImage.Source = contact.ContactImage;
                UserName.Text = contact.ContactName;
                if (!string.IsNullOrEmpty(contact.ContactKeyName))
                {
                    UserKeyName.Text = "标识名：" + contact.ContactKeyName;
                    UserKeyName.Visibility = Visibility.Visible;
                }
                else UserKeyName.Visibility = Visibility.Collapsed;

                if (!string.IsNullOrEmpty(contact.ContactCustomText))
                {
                    UserCustomText.Text = "个性签名：" + contact.ContactCustomText;
                    UserCustomText.Visibility = Visibility.Visible;
                }
                else UserCustomText.Visibility = Visibility.Collapsed;

                TextBox_RemarkForUser.Text = contact.RemarkForContact ?? string.Empty;
                Button_DeleteContact.Visibility = Visibility.Visible;

                if (!string.IsNullOrEmpty(contact.RemarkForContact))
                {
                    RemarkForUser.Text = contact.RemarkForContact;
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
            else
            {
                Button_DeleteContact.Visibility = Visibility.Collapsed;
                var userInfoJson = await FetchUserInfoAsync(_targetUserId);
                if (!string.IsNullOrEmpty(userInfoJson))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(userInfoJson);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("UserName", out var nameProp))
                            UserName.Text = nameProp.GetString() ?? _targetUserId;
                        if (root.TryGetProperty("UserKeyName", out var keyProp))
                        {
                            var kn = keyProp.GetString();
                            if (!string.IsNullOrEmpty(kn)) { UserKeyName.Text = "标识名：" + kn; UserKeyName.Visibility = Visibility.Visible; }
                            else UserKeyName.Visibility = Visibility.Collapsed;
                        }
                        if (root.TryGetProperty("UserCustomText", out var customProp))
                        {
                            var ct = customProp.GetString();
                            if (!string.IsNullOrEmpty(ct)) { UserCustomText.Text = "个性签名：" + ct; UserCustomText.Visibility = Visibility.Visible; }
                            else UserCustomText.Visibility = Visibility.Collapsed;
                        }
                        if (root.TryGetProperty("UserImage", out var imgProp))
                        {
                            var b64 = imgProp.GetString();
                            if (!string.IsNullOrEmpty(b64))
                            {
                                try
                                {
                                    var bytes = Convert.FromBase64String(b64);
                                    var stream = new InMemoryRandomAccessStream();
                                    await stream.WriteAsync(bytes.AsBuffer());
                                    stream.Seek(0);
                                    var bmp = new BitmapImage();
                                    await bmp.SetSourceAsync(stream);
                                    UserImage.Source = bmp;
                                }
                                catch { }
                            }
                        }
                    }
                    catch (Exception ex) { Debug.WriteLine("Parse userInfo error: " + ex); }
                }
                else
                {
                    UserName.Text = _targetUserId;
                }
                RemarkForUser.Visibility = Visibility.Collapsed;
                UserName.FontSize = 24;
                UserName.FontWeight = Windows.UI.Text.FontWeights.Bold;
            }
        }

        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_targetUserId)) return;
            Button_SaveChanges.IsEnabled = false;

            var remark = TextBox_RemarkForUser.Text?.Trim() ?? string.Empty;
            var ok = await SetRemarkForUserAsync(_targetUserId, remark);

            if (ok)
            {
                var app = Application.Current as App;
                if (app?.ContactInfoList != null)
                {
                    var contact = app.ContactInfoList.FirstOrDefault(c => c.ContactId == _targetUserId);
                    if (contact != null)
                    {
                        contact.RemarkForContact = remark;
                        contact.DisplayName = !string.IsNullOrEmpty(remark) ? remark : (contact.ContactName ?? contact.ContactId);
                    }
                }
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[ContactSettings] 保存备注失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_SaveChanges.IsEnabled = true;
                });
            }
        }

        private async void Button_DeleteContact_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_targetUserId)) return;

            var dlg = new ContentDialog
            {
                Title = "删除 " + (UserName.Text ?? _targetUserId),
                Content = "将无法发送消息",
                CloseButtonText = "取消",
                SecondaryButtonText = "删除"
            };
            var result = await dlg.ShowAsync();
            if (result != ContentDialogResult.Secondary) return;

            Button_DeleteContact.IsEnabled = false;
            var ok = await DeleteContactAsync(_targetUserId);

            if (ok)
            {
                var app = Application.Current as App;
                if (app?.ContactInfoList != null)
                {
                    for (int i = app.ContactInfoList.Count - 1; i >= 0; i--)
                    {
                        if (app.ContactInfoList[i].ContactId == _targetUserId)
                        {
                            app.ContactInfoList.RemoveAt(i);
                            break;
                        }
                    }
                }
                await CloseSheetOnUIThreadAsync();
            }
            else
            {
                Debug.WriteLine("[ContactSettings] 删除联系人失败");
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    Button_DeleteContact.IsEnabled = true;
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
                    var navPage = mainFrame?.Content as NavPage;
                    navPage?.CloseSheet();
                    tcs.TrySetResult(true);
                    navPage?.RefreshContactGroups();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ContactSettings] CloseSheet error: " + ex);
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

        private async Task<string> FetchUserInfoAsync(string targetUserId)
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
                var url = server.TrimEnd('/') + "/api/getUserInfo";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[FetchUserInfo] POST {url} target={targetUserId}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[FetchUserInfo] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return string.Empty;
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch (Exception ex) { Debug.WriteLine("FetchUserInfoAsync error: " + ex); return string.Empty; }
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
            catch (Exception ex) { Debug.WriteLine("SetRemarkForUserAsync error: " + ex); return false; }
        }

        private async Task<bool> DeleteContactAsync(string targetUserId)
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
                var url = server.TrimEnd('/') + "/api/deleteContact";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd, TargetUserId = targetUserId };
                var json = System.Text.Json.JsonSerializer.Serialize(req, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                Debug.WriteLine($"[DeleteContact] POST {url} target={targetUserId}");
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                Debug.WriteLine($"[DeleteContact] 响应状态: {resp.StatusCode}");
                if (!resp.IsSuccessStatusCode) return false;
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Success", out var prop))
                        return prop.GetBoolean();
                }
                catch (Exception ex) { Debug.WriteLine("DeleteContactAsync parse error: " + ex); }
                return false;
            }
            catch (Exception ex) { Debug.WriteLine("DeleteContactAsync error: " + ex); return false; }
        }
    }
}
