using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class EditMyDetailPassword : Page
    {
        private AppBarButton Button_SaveChanges;

        private const string UniversalServerAddress = "https://127.0.0.1:6101";

        private record EditUserImportantRequest(string UserId, string Password, string? UserKeyName, string? UserPassword);
        private record EditUserImportantResult
        {
            public bool Success { get; init; }
            public bool KeyNameExists { get; init; }
            public bool KeyNameInCoolDown { get; init; }
        }

        public EditMyDetailPassword()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("更改密码");

            // XAML 按钮带内部关联标记无法 reparent；改用代码创建的新按钮接管工具栏
            // （字段重新指向新按钮，页面里所有 Button_SaveChanges.IsEnabled/Visibility 代码无需改动）
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);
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
                    Trace.WriteLine("EditMyDetailPassword: no current user");
                    return;
                }

                var originalPwd = TextBox_OldPassword?.Password;
                if (string.IsNullOrEmpty(originalPwd)) originalPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var new1 = TextBox_NewPassword?.Password;
                var new2 = TextBox_NewPassword2?.Password;
                string newPwd = null;
                if (!string.IsNullOrWhiteSpace(new1) && new1 == new2)
                {
                    newPwd = new1;
                }
                else if(new1 != new2)
                {
                    SetErrorTip("输入不一致");
                    return;
                }

                bool AnyHasSpace(params string[] vals)
                {
                    foreach (var v in vals)
                    {
                        if (!string.IsNullOrEmpty(v) && v.Contains(' ')) return true;
                    }
                    return false;
                }
            
                if (AnyHasSpace(originalPwd, newPwd))
                {
                    SetErrorTip("输入格式有误");
                    Trace.WriteLine("EditMyDetailPassword: 格式错误");
                    return;
                }

                if (string.IsNullOrWhiteSpace(newPwd))
                {
                    SetErrorTip("输入格式有误");
                    Trace.WriteLine("EditMyDetailPassword: no new password provided or mismatch");
                    return;
                }

                var reqObj = new EditUserImportantRequest(
                    app.CurrentUserInfo.UserId ?? string.Empty,
                    originalPwd,
                    null,
                    newPwd
                );

                var local = Windows.Storage.ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    SetErrorTip("无法连接服务");
                    Trace.WriteLine("EditMyDetailPassword: invalid server address");
                    return;
                }

                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/editUserImportantInfos";
                var json = JsonSerializer.Serialize(reqObj);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    SetErrorTip("无法连接服务");
                    Trace.WriteLine($"EditMyDetailPassword: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Trace.WriteLine($"EditMyDetailPassword: {respText}");
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var parsed = JsonSerializer.Deserialize<EditUserImportantResult>(respText, opts);
                    if (parsed != null)
                    {
                        if (parsed.Success)
                        {
                            Trace.WriteLine("EditMyDetailPassword: editUserImportantInfos success (password changed)");
                            try
                            {
                                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                                    {
                                        var rootFrame = Window.Current?.Content as Frame;
                                        var mainPage = rootFrame?.Content as MainPage;
                                        mainPage?.AppLogout();
                                    });
                                }
                                else
                                {
                                    var rootFrame = Window.Current?.Content as Frame;
                                    var mainPage = rootFrame?.Content as MainPage;
                                    mainPage?.AppLogout();
                                }
                            }
                            catch (Exception exLogout)
                            {
                                Trace.WriteLine("EditMyDetailPassword: AppLogout after password change error: " + exLogout);
                            }
                        }
                        else
                        {
                            SetErrorTip("密码错误");
                            Trace.WriteLine("EditMyDetailPassword: server returned success=false");
                        }
                    }
                }
                catch (Exception ex)
                {
                    SetErrorTip("保存失败");
                    Trace.WriteLine("EditMyDetailPassword parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                SetErrorTip("保存失败");
                Trace.WriteLine("EditMyDetailPassword Button_SaveChanges_Click error: " + ex);
            }
        }
    }
}
