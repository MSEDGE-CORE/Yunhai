using System;
using System.Collections.Generic;
using System.Diagnostics;
using Windows.ApplicationModel.Core;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class EditMyDetailEmail : Page
    {
        private AppBarButton Button_SaveChanges;

        private const string UniversalServerAddress = "https://127.0.0.1:6101";

        private record EditUserDetailsRequest(string UserId, string Password, string? UserEmail, string? UserName, string? UserCustomText, string? UserImageBase64);
        private record EditUserDetailsResult
        {
            public bool Success { get; init; }
            public bool EmailExists { get; init; }
        }

        public EditMyDetailEmail()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("更改绑定邮箱");

            // XAML 按钮带内部关联标记无法 reparent；改用代码创建的新按钮接管工具栏
            // （字段重新指向新按钮，页面里所有 Button_SaveChanges.IsEnabled/Visibility 代码无需改动）
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);
            // 进入页面自动填充当前绑定邮箱，便于在此基础上修改
            TextBox_NewEmail.Text = (Application.Current as App)?.CurrentUserInfo?.UserEmail ?? string.Empty;
        }

        public async void SetErrorTip(string Text)
        {
            try
            {
                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        try { Button_SaveChanges.IsEnabled = true; ErrorTip.Text = Text ?? string.Empty; } catch { }
                    });
                    await Task.Delay(5000);
                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        try { if (ErrorTip.Text == Text) ErrorTip.Text = string.Empty; } catch { }
                    });
                }
                else
                {
                    try { Button_SaveChanges.IsEnabled = true; ErrorTip.Text = Text ?? string.Empty; } catch { }
                    await Task.Delay(5000);
                    try { if (ErrorTip.Text == Text) ErrorTip.Text = string.Empty; } catch { }
                }
            }
            catch { }
        }

        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    Trace.WriteLine("EditMyDetailEmail: no current user");
                    return;
                }

                var effectiveEmail = (TextBox_NewEmail.Text ?? string.Empty).Trim();
                                if (string.IsNullOrWhiteSpace(effectiveEmail))
                                {
                                    SetErrorTip("输入格式有误");
                                    Trace.WriteLine("EditMyDetailEmail: empty email");
                                    return;
                                }

                // 使用 PasswordVault 优先获取本地凭据
                string storedPwd = string.Empty;
                try
                {
                    if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail))
                    {
                        var vault = new PasswordVault();
                        try
                        {
                            var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail);
                            cred?.RetrievePassword();
                            storedPwd = cred?.Password ?? string.Empty;
                        }
                        catch (Exception exVault)
                        {
                            Trace.WriteLine($"EditMyDetailEmail: retrieve vault password error: {exVault}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"EditMyDetailEmail: PasswordVault error: {ex}");
                }

                if (string.IsNullOrEmpty(storedPwd))
                {
                    storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;
                }

                bool AnyHasSpace(params string[] vals)
                {
                    foreach (var v in vals)
                    {
                        if (!string.IsNullOrEmpty(v) && v.Contains(' ')) return true;
                    }
                    return false;
                }

                if (AnyHasSpace(effectiveEmail, storedPwd))
                {
                    SetErrorTip("输入格式有误");
                    Trace.WriteLine("EditMyDetailEmail: 格式错误：空格");
                    return;
                }

                var reqObj = new EditUserDetailsRequest(
                    app.CurrentUserInfo.UserId ?? string.Empty,
                    storedPwd,
                    string.IsNullOrWhiteSpace(effectiveEmail) ? null : effectiveEmail,
                    null,
                    null,
                    null
                );

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    SetErrorTip("无法连接服务");
                    Trace.WriteLine("EditMyDetailEmail: invalid server address");
                    return;
                }

                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/editUserDetails";
                var json = JsonSerializer.Serialize(reqObj);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    SetErrorTip("无法连接服务");
                    Trace.WriteLine($"EditMyDetailEmail: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Trace.WriteLine($"EditMyDetailEmail: {respText}");
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var parsed = JsonSerializer.Deserialize<EditUserDetailsResult>(respText, opts);
                    if (parsed != null)
                    {
                        if (parsed.Success)
                        {
                            Trace.WriteLine("EditMyDetailEmail: editUserDetails success (email changed)");
                            try
                            {
                                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                    {
                                        try { await Sheet.TryGoBack(); } catch { }
                                    });
                                }
                                else
                                {
                                    try { await Sheet.TryGoBack(); } catch { }
                                }
                            }
                            catch (Exception exNav)
                            {
                                Trace.WriteLine("EditMyDetailEmail: navigate-back error: " + exNav);
                            }
                        }
                        else if (parsed.EmailExists)
                        {
                            SetErrorTip("邮箱被占用");
                            Trace.WriteLine("EditMyDetailEmail: EmailExists");
                        }
                    }
                }
                catch (Exception ex)
                {
                    SetErrorTip("保存失败");
                    Trace.WriteLine("EditMyDetailEmail parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                SetErrorTip("保存失败");
                Trace.WriteLine("EditMyDetailEmail Button_SaveChanges_Click error: " + ex);
            }
        }
    }
}
