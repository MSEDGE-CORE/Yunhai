using System;
using System.Collections.Generic;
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
using System.Diagnostics;
using Windows.ApplicationModel.Core;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class EditMyDetailKeyName : Page
    {
        private AppBarButton Button_SaveChanges;

        private const string UniversalServerAddress = "https://127.0.0.1:6101";

        private record EditUserImportantRequest(string UserId, string Password, string? UserKeyName, string? UserPassword);
        private record EditUserImportantResult
        {
            public bool Success { get; init; }
            public bool KeyNameExists { get; init; }
            public bool KeyNameInCoolDown { get; init; }
            public DateTimeOffset KeyNameCoolDownUtc { get; init; }
        }

        public EditMyDetailKeyName()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("更改标识名");

            // XAML 按钮带内部关联标记无法 reparent；改用代码创建的新按钮接管工具栏
            // （字段重新指向新按钮，页面里所有 Button_SaveChanges.IsEnabled/Visibility 代码无需改动）
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);
            _ = CheckKeyNameChangeableAsync();
        }

        private async Task CheckKeyNameChangeableAsync()
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    return;
                }

                // 获取本地存储密码（PasswordVault 优先）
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
                        catch { }
                    }
                }
                catch { }

                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getUserKeyNameChangeableTick";
                var req = new { UserId = app.CurrentUserInfo.UserId ?? string.Empty, Password = storedPwd };
                var json = JsonSerializer.Serialize(req);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Trace.WriteLine(respText);

                try
                {
                    using var doc = JsonDocument.Parse(respText);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("KeyNameCoolDownUtc", out var prop))
                    {
                        long ticks;
                        if ((prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out ticks)) || (prop.ValueKind == JsonValueKind.String && long.TryParse(prop.GetString(), out ticks)))
                        {
                            // 服务端返回的是 Unix 时间（秒）
                            try
                            {
                                var changeUtc = DateTimeOffset.FromUnixTimeSeconds(ticks).UtcDateTime;
                                Trace.WriteLine(changeUtc);
                                if (changeUtc > DateTime.UtcNow)
                                {
                                    var coolDownLocal = changeUtc.ToLocalTime();
                                    SetErrorTip($"* {coolDownLocal:yyyy/M/d H:mm}", 0);
                                }
                            }
                            catch (Exception exConv)
                            {
                                Trace.WriteLine("CheckKeyNameChangeableAsync time conversion error: " + exConv + " ticks=" + ticks);
                            }
                        }

                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("CheckKeyNameChangeableAsync parse error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CheckKeyNameChangeableAsync error: " + ex);
            }
        }

        public async void SetErrorTip(string Text, int DurationTime = 5)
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
                    if(DurationTime!=0)
                    {
                        await Task.Delay(5000);
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                        {
                            try { if (ErrorTip.Text == Text) ErrorTip.Text = string.Empty; } catch { }
                        });
                    }
                }
                else
                {
                    try { Button_SaveChanges.IsEnabled = true; ErrorTip.Text = Text ?? string.Empty; } catch { }
                    if(DurationTime != 0)
                    {
                        await Task.Delay(DurationTime * 1000);
                        try { if (ErrorTip.Text == Text) ErrorTip.Text = string.Empty; } catch { }
                    }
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
                    Trace.WriteLine("EditMyDetailKeyName: no current user");
                    return;
                }

                var effectiveKeyName = (TextBox_NewKeyName.Text ?? string.Empty).Trim();
                                if (string.IsNullOrWhiteSpace(effectiveKeyName))
                                {
                                    SetErrorTip("输入格式有误");
                                    Trace.WriteLine("EditMyDetailKeyName: empty keyname");
                                    return;
                                }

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
                            Trace.WriteLine($"EditMyDetailKeyName: retrieve vault password error: {exVault}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"EditMyDetailKeyName: PasswordVault error: {ex}");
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

                if (AnyHasSpace(effectiveKeyName, storedPwd))
                {
                    SetErrorTip("输入格式有误");
                    Trace.WriteLine("EditMyDetailKeyName: 格式错误：空格");
                    return;
                }

                var reqObj = new EditUserImportantRequest(
                    app.CurrentUserInfo.UserId ?? string.Empty,
                    storedPwd,
                    string.IsNullOrWhiteSpace(effectiveKeyName) ? null : effectiveKeyName,
                    null
                );

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    SetErrorTip("无法连接服务");
                    Trace.WriteLine("EditMyDetailKeyName: invalid server address");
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
                    Trace.WriteLine($"EditMyDetailKeyName: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var parsed = JsonSerializer.Deserialize<EditUserImportantResult>(respText, opts);
                    if (parsed != null)
                    {
                        if (parsed.Success)
                        {
                            Trace.WriteLine("EditMyDetailKeyName: editUserImportantInfos (KeyName) success");
                            try
                            {
                                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                                    {
                                        try { if (Frame != null && Frame.CanGoBack) Frame.GoBack(); } catch { }
                                    });
                                }
                                else
                                {
                                    try { if (Frame != null && Frame.CanGoBack) Frame.GoBack(); } catch { }
                                }
                            }
                            catch (Exception exNav)
                            {
                                Trace.WriteLine("EditMyDetailKeyName: navigate-back error: " + exNav);
                            }
                        }
                        if (parsed.KeyNameExists)
                        {
                            SetErrorTip("标识名被占用");
                            Trace.WriteLine("EditMyDetailKeyName: KeyNameExists");
                        }
                        if (parsed.KeyNameInCoolDown)
                        {
                            try
                            {
                                var coolDownLocal = parsed.KeyNameCoolDownUtc.ToLocalTime();
                                SetErrorTip($"* {coolDownLocal:yyyy/M/d H:mm}", 0);
                            }
                            catch
                            {
                                SetErrorTip("* 标识名处于冷却期");
                            }
                            Trace.WriteLine("EditMyDetailKeyName: KeyNameInCoolDown");
                        }
                    }
                }
                catch (Exception ex)
                {
                    SetErrorTip("保存失败");
                    Trace.WriteLine("EditMyDetailKeyName parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                SetErrorTip("保存失败");
                Trace.WriteLine("EditMyDetailKeyName Button_SaveChanges_Click error: " + ex);
            }
        }
    }
}
