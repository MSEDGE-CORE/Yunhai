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
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.Graphics.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class EditMyDetail : Page
    {
        private string _selectedImageBase64 = null;
        private const string UniversalServerAddress = "https://127.0.0.1:5001";
        // 与服务端返回/请求类型对应的本地记录，用于与 MainPage 相同方式反序列化/序列化
        private record EditUserDetailsResult
        {
            public bool Success { get; init; }
            public bool EmailExists { get; init; }
        }

        private record EditUserDetailsRequest(string UserId, string Password, string? UserEmail, string? UserName, string? UserCustomText, string? UserImageBase64);

        private record EditUserImportantRequest(string UserId, string Password, string? UserKeyName, string? UserPassword);

        private record EditUserImportantResult
        {
            public bool Success { get; init; }
            public bool KeyNameExists { get; init; }
            public bool KeyNameInCoolDown { get; init; }
        }
        public EditMyDetail()
        {
            this.InitializeComponent();
            // no-op patch entry: retained for traceability
        }

        // 新增：保存键名（使用本地存储的密码作为认证）
        private async void Button3_SaveKeyName_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    Trace.WriteLine("EditMyDetail: no current user");
                    return;
                }

                // 填充空白为当前键名
                var effectiveKeyName = string.IsNullOrWhiteSpace(TextBox_KeyName.Text) ? (app.CurrentUserInfo.UserKeyName ?? string.Empty) : TextBox_KeyName.Text.Trim();

                // 从 PasswordVault 中提取本地存储密码用于 KeyName 上传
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
                            Trace.WriteLine($"EditMyDetail: retrieve vault password error: {exVault}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"EditMyDetail: PasswordVault error: {ex}");
                }

                if (string.IsNullOrEmpty(storedPwd))
                {
                    // 回退到内存中的缓存密码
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
                    Trace.WriteLine("格式错误");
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
                    Trace.WriteLine("EditMyDetail: invalid server address");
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
                    Trace.WriteLine($"EditMyDetail: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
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
                            Trace.WriteLine("EditMyDetail: editUserImportantInfos (KeyName) success");
                        }
                        if (parsed.KeyNameExists)
                        {
                            Trace.WriteLine("EditMyDetail: KeyNameExists");
                        }
                        if (parsed.KeyNameInCoolDown)
                        {
                            Trace.WriteLine("EditMyDetail: KeyNameInCoolDown");
                        }
                    }
                    else
                    {
                        Trace.WriteLine("EditMyDetail: empty parse response: " + respText);
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EditMyDetail parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EditMyDetail Button3_SaveKeyName_Click error: " + ex);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo != null)
                {
                    TextBox_Email.Text = app.CurrentUserInfo.UserEmail ?? string.Empty;
                    TextBox_UserName.Text = app.CurrentUserInfo.UserName ?? string.Empty;
                    TextBox_CustomText.Text = app.CurrentUserInfo.UserCustomText ?? string.Empty;
                    TextBox_KeyName.Text = app.CurrentUserInfo.UserKeyName ?? string.Empty;
                    if (app.CurrentUserInfo.UserImage != null)
                    {
                        Button_EditUserImage.Content = "已加载头像";
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EditMyDetail OnNavigatedTo error: " + ex);
            }
        }

        // 打开文件选择并将选中图片编码为 PNG 后转换为 Base64（存到 _selectedImageBase64）
        private async void Button_EditUserImage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.Thumbnail;
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".bmp");

                var file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    Trace.WriteLine("EditMyDetail: no file picked");
                    return;
                }

                using (var fileStream = await file.OpenAsync(FileAccessMode.Read))
                {
                    var decoder = await BitmapDecoder.CreateAsync(fileStream);
                    var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

                    using (var ms = new InMemoryRandomAccessStream())
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
                        encoder.SetSoftwareBitmap(softwareBitmap);
                        await encoder.FlushAsync();
                        ms.Seek(0);

                        byte[] bytes;
                        using (var outStream = ms.AsStreamForRead())
                        {
                            bytes = new byte[outStream.Length];
                            await outStream.ReadAsync(bytes, 0, bytes.Length);
                        }

                        _selectedImageBase64 = Convert.ToBase64String(bytes);
                        Button_EditUserImage.Content = "已选择头像";
                        Trace.WriteLine("EditMyDetail: image selected and converted to Base64, length=" + (_selectedImageBase64?.Length ?? 0));
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EditMyDetail Button_EditUserImage_Click error: " + ex);
            }
        }

        // 保存普通信息（api/editUserDetails）
        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    Trace.WriteLine("EditMyDetail: no current user");
                    return;
                }

                // 填充空白项为当前信息
                var effectiveEmail = string.IsNullOrWhiteSpace(TextBox_Email.Text) ? (app.CurrentUserInfo.UserEmail ?? string.Empty) : TextBox_Email.Text.Trim();
                var effectiveUserName = string.IsNullOrWhiteSpace(TextBox_UserName.Text) ? (app.CurrentUserInfo.UserName ?? string.Empty) : TextBox_UserName.Text.Trim();
                var effectiveCustomText = string.IsNullOrWhiteSpace(TextBox_CustomText.Text) ? (app.CurrentUserInfo.UserCustomText ?? string.Empty) : TextBox_CustomText.Text.Trim();
                var originalPwd = PasswordBox_Original?.Password;
                // 优先使用本地存储的凭据（PasswordVault），与 MainPage 的做法一致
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
                            Trace.WriteLine($"EditMyDetail: retrieve vault password error: {exVault}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"EditMyDetail: PasswordVault error: {ex}");
                }

                if (string.IsNullOrEmpty(originalPwd)) originalPwd = !string.IsNullOrEmpty(storedPwd) ? storedPwd : (app.CurrentUserInfo.UserPassword ?? string.Empty);

                bool AnyHasSpace(params string[] vals)
                {
                    foreach (var v in vals)
                    {
                        if (!string.IsNullOrEmpty(v) && v.Contains(' ')) return true;
                    }
                    return false;
                }

                if (AnyHasSpace(effectiveEmail, effectiveUserName, effectiveCustomText, originalPwd))
                {
                    Trace.WriteLine("格式错误");
                    return;
                }

                var reqObj = new EditUserDetailsRequest(
                    app.CurrentUserInfo.UserId ?? string.Empty,
                    originalPwd,
                    string.IsNullOrWhiteSpace(effectiveEmail) ? null : effectiveEmail,
                    string.IsNullOrWhiteSpace(effectiveUserName) ? null : effectiveUserName,
                    string.IsNullOrWhiteSpace(effectiveCustomText) ? null : effectiveCustomText,
                    string.IsNullOrWhiteSpace(_selectedImageBase64) ? null : _selectedImageBase64
                );

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Trace.WriteLine("EditMyDetail: invalid server address");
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
                    Trace.WriteLine($"EditMyDetail: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Trace.WriteLine($"EditMyDetail: {respText}");
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var parsed = JsonSerializer.Deserialize<EditUserDetailsResult>(respText, opts);
                    if (parsed != null)
                    {
                        if (parsed.Success)
                        {
                            
                        }
                        else if (parsed.EmailExists)
                        {

                        }
                    }
                    else
                    {

                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EditMyDetail parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EditMyDetail Button_SaveChanges_Click error: " + ex);
            }
        }

        // 保存重要信息（api/editUserImportantInfos）
        private async void Button2_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    Trace.WriteLine("EditMyDetail: no current user");
                    return;
                }

                // 仅处理密码更改：使用页面中的 PasswordBox_Original 作为当前密码（不使用 PasswordVault）
                var originalPwd = PasswordBox_Original?.Password;
                if (string.IsNullOrEmpty(originalPwd)) originalPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;

                var new1 = PasswordBox_New1?.Password;
                var new2 = PasswordBox_New2?.Password;
                string newPwd = null;
                if (!string.IsNullOrWhiteSpace(new1) && new1 == new2)
                {
                    newPwd = new1;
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
                    Trace.WriteLine("格式错误");
                    return;
                }

                if (string.IsNullOrWhiteSpace(newPwd))
                {
                    Trace.WriteLine("EditMyDetail: no new password provided or mismatch");
                    return;
                }

                var reqObj = new EditUserImportantRequest(
                    app.CurrentUserInfo.UserId ?? string.Empty,
                    originalPwd,
                    null,
                    newPwd
                );

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : UniversalServerAddress;
                if (string.IsNullOrWhiteSpace(server)) server = UniversalServerAddress;
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Trace.WriteLine("EditMyDetail: invalid server address");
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
                    Trace.WriteLine($"EditMyDetail: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Trace.WriteLine($"EditMyDetail: {respText}");
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var parsed = JsonSerializer.Deserialize<EditUserImportantResult>(respText, opts);
                    if (parsed != null)
                    {
                        if (parsed.Success)
                        {
                            Trace.WriteLine("EditMyDetail: editUserImportantInfos success (password changed)");
                            try
                            {
                                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    // 在 UI 线程内访问 Window.Current，避免 Window.Current 在非 UI 线程为 null
                                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                                    {
                                        var rootFrame = Window.Current?.Content as Frame;
                                        var mainPage = rootFrame?.Content as MainPage;
                                        mainPage?.AppLogout();
                                    });
                                }
                                else
                                {
                                    // 回退：使用安全的空检查
                                    var rootFrame = Window.Current?.Content as Frame;
                                    var mainPage = rootFrame?.Content as MainPage;
                                    mainPage?.AppLogout();
                                }
                            }
                            catch (Exception exLogout)
                            {
                                Trace.WriteLine("EditMyDetail: AppLogout after password change error: " + exLogout);
                            }
                        }
                        if (parsed.KeyNameExists)
                        {

                        }
                        if (parsed.KeyNameInCoolDown)
                        {

                        }
                        // 错误信息写在 trace 里（服务器应返回 trace 字段或消息）
                    }
                    else
                    {

                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("EditMyDetail parse response error: " + ex + " resp=" + respText);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("EditMyDetail Button2_SaveChanges_Click error: " + ex);
            }
        }
    }
}
