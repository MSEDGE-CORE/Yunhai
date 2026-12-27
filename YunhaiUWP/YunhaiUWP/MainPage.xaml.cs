using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using System.Diagnostics;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;
using YunhaiUWP.Pages;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class MainPage : Page
    {
        private const string UniversalServerAddress = "https://127.0.0.1:6101";
        public int isLogined = 0;

        // JSON serialization options to convert property names to lowerCamelCase
        private static readonly JsonSerializerOptions _camelCaseOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public MainPage()
        {
            this.InitializeComponent();
            var CoreTitleBar = CoreApplication.GetCurrentView().TitleBar;
            CoreTitleBar.ExtendViewIntoTitleBar = true;
            ApplicationViewTitleBar TitleBar = ApplicationView.GetForCurrentView().TitleBar;
            TitleBar.ButtonBackgroundColor = Colors.Transparent;
            TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            Window.Current.SetTitleBar(AppTitleBar);
            // 异步初始化登录状态和可能的自动登录
            _ = LoadLoginStateAsync();
        }

        private class RegisterResponse
        {
            public bool Success { get; set; }
            public bool EmailExists { get; set; }
        }

        // DTO 用于反序列化 /api/getUserInfo 的返回
        private class Class_UserInfoDto
        {
            public string UserId { get; set; }
            public string UserEmail { get; set; }
            public string UserKeyName { get; set; }
            public string UserName { get; set; }
            public string UserPassword { get; set; }
            public string UserImage { get; set; }
            public string UserCustomText { get; set; }
            public string UserContacts { get; set; }
            public string RemarkForContact { get; set; }
        }

        public async void AppRegister(string ServerAddress, string UserID, string Password)
        {
            // 尝试禁用登录/注册按钮（通过 LoginPage）
            var lpForRegister = MainFrame?.Content as Pages.LoginPage;
            var dispatcherForRegister = CoreApplication.MainView?.CoreWindow?.Dispatcher;
            if (dispatcherForRegister != null)
            {
                await dispatcherForRegister.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => lpForRegister?.SetButtonsEnabled(false));
            }
            else
            {
                lpForRegister?.SetButtonsEnabled(false);
            }

            bool startedAutoLogin = false;

            // 如果未提供服务器地址则使用通用默认地址（UniversalServerAddress）
            if (string.IsNullOrWhiteSpace(ServerAddress))
            {
                ServerAddress = UniversalServerAddress;
            }

            if (!ServerAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Trace.WriteLine($"AppRegister: invalid ServerAddress: '{ServerAddress}'");
                await SetLoginPageError("输入格式有误");
                return;
            }

            // 校验邮箱和密码不能为空
            if (string.IsNullOrWhiteSpace(UserID) || string.IsNullOrWhiteSpace(Password))
            {
                Trace.WriteLine("AppRegister: empty email or password");
                await SetLoginPageError("输入格式有误");
                return;
            }

            // 检测注册输入中不能出现空格
            if ((ServerAddress ?? string.Empty).Contains(' ') || UserID.Contains(' ') || Password.Contains(' '))
            {
                Trace.WriteLine("AppRegister: input contains spaces");
                await SetLoginPageError("输入格式有误");
                return;
            }

            var req = new { UserEmail = UserID ?? string.Empty, Password = Password ?? string.Empty };

            try
            {
                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                var url = ServerAddress.TrimEnd('/') + "/api/register";
                var json = JsonSerializer.Serialize(req, _camelCaseOptions);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Trace.WriteLine($"AppRegister: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                        await SetLoginPageError("输入格式有误");
                    else
                        await SetLoginPageError("注册失败");
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var regResp = JsonSerializer.Deserialize<RegisterResponse>(respText, opts);
                    if (regResp == null)
                    {
                        Trace.WriteLine($"AppRegister: empty parse response. Resp: {respText}");
                        await SetLoginPageError("注册失败");
                        return;
                    }

                    if (regResp.EmailExists)
                    {
                        Trace.WriteLine("AppRegister: email already exists");
                        await SetLoginPageError("邮箱已注册");
                        return;
                    }

                    if (regResp.Success)
                    {
                        // 注册成功，自动执行登录
                        Trace.WriteLine("AppRegister: registration succeeded, proceeding to login");
                        // 标记已启动自动登录，避免在本方法 finally 中恢复按钮
                        startedAutoLogin = true;
                        var uiDispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                        if (uiDispatcher != null)
                        {
                            await uiDispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                            {
                                AppLogin(ServerAddress, UserID, Password);
                            });
                        }
                        else
                        {
                            AppLogin(ServerAddress, UserID, Password);
                        }
                    }
                    else
                    {
                        Trace.WriteLine($"AppRegister: registration returned success=false. Resp: {respText}");
                        await SetLoginPageError("注册失败");
                    }
                }
                catch (Exception exParse)
                {
                    Trace.WriteLine($"AppRegister parse response error: {exParse}");
                    await SetLoginPageError("注册失败");
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"AppRegister exception: {ex}");
                await SetLoginPageError("无法连接服务");
            }
            finally
            {
                // 恢复按钮状态
                try
                {
                    if (!startedAutoLogin)
                    {
                        if (dispatcherForRegister != null)
                        {
                            await dispatcherForRegister.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => lpForRegister?.SetButtonsEnabled(true));
                        }
                        else
                        {
                            lpForRegister?.SetButtonsEnabled(true);
                        }
                    }
                }
                catch (Exception exBtn)
                {
                    Trace.WriteLine($"AppRegister restore buttons error: {exBtn}");
                }
            }
        }

        private static async Task<LoginState> LoadEncryptedLoginStateAsync()
        {
            try
            {
                var json = await DpapiStorage.TryReadTextAsync(ApplicationData.Current.LocalFolder, "LoginState.dpapi");
                return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<LoginState>(json, _camelCaseOptions);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"LoadEncryptedLoginStateAsync error: {ex}");
                return null;
            }
        }

        private static async Task SaveEncryptedLoginStateAsync(LoginState state)
        {
            var json = JsonSerializer.Serialize(state, _camelCaseOptions);
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("LoginState.dpapi", CreationCollisionOption.ReplaceExisting);
            await DpapiStorage.WriteTextAsync(file, json);
        }


        private async Task LoadLoginStateAsync()
        {
            try
            {
                var local = ApplicationData.Current.LocalSettings;
                var loginState = await LoadEncryptedLoginStateAsync();
                if (loginState == null)
                {
                    loginState = new LoginState
                    {
                        IsLogined = local.Values.ContainsKey("isLogined") && local.Values["isLogined"] is int vi ? vi : 0,
                        ServerAddress = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : string.Empty,
                        UserEmail = local.Values.ContainsKey("userEmail") ? local.Values["userEmail"] as string : string.Empty
                    };
                    if (loginState.IsLogined != 0 || !string.IsNullOrEmpty(loginState.ServerAddress) || !string.IsNullOrEmpty(loginState.UserEmail))
                    {
                        await SaveEncryptedLoginStateAsync(loginState);
                        local.Values.Remove("isLogined");
                        local.Values.Remove("userEmail");
                    }
                }

                int storedFlag = loginState.IsLogined;

                // 更新内存状态
                try { isLogined = storedFlag; } catch { }

                var server = loginState.ServerAddress ?? string.Empty;
                var email = loginState.UserEmail ?? string.Empty;

                // 尝试从 PasswordVault 检索保存的密码（若存在）
                string storedPwd = string.Empty;
                if (!string.IsNullOrEmpty(email))
                {
                    try
                    {
                        var vault = new PasswordVault();
                        var cred = vault.Retrieve("YunhaiUWP", email);
                        cred.RetrievePassword();
                        storedPwd = cred.Password;
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"LoadLoginStateAsync PasswordVault retrieve error: {ex}");
                        storedPwd = string.Empty;
                    }
                }

                if (storedFlag == 1 && !string.IsNullOrEmpty(email))
                {
                    // 在 UI 线程中调用 AppLogin（AppLogin 内部会再次切换到 Dispatcher）
                    var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                    if (dispatcher != null)
                    {
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                        {
                            AppLogin(string.IsNullOrEmpty(server) ? UniversalServerAddress : server, email, storedPwd, isAutoLogin: true);
                            // 保证内存标志为登录中（随后 AppLogin 成功会再次设置为1）
                            try { isLogined = 1; } catch { }
                        });
                    }
                    else
                    {
                        // 直接调用作为后备
                        AppLogin(string.IsNullOrEmpty(server) ? UniversalServerAddress : server, email, storedPwd, isAutoLogin: true);
                    }
                }
                else
                {
                    // 未登录或无法连接服务器：导航到登录页并填充存储的服务器地址、用户名和密码（若存在）
                    var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                    if (dispatcher != null)
                    {
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                        {
                            MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                        });
                    }
                    else
                    {
                        MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"LoadLoginStateAsync exception: {ex}");
                try
                {
                    MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                }
                catch { }
            }
        }

        private async Task<(Class_UserInfo user, List<Class_ContactInfo> contacts, List<Class_ChatList> chatList, List<Class_ChatGroupInfo> chatGroupInfo)> TryOfflineLoginAsync(string userEmail)
        {
            if (string.IsNullOrEmpty(userEmail)) return default;
            try
            {
                var folder = ApplicationData.Current.LocalFolder;
                var subfolders = await folder.GetFoldersAsync();
                foreach (var sub in subfolders)
                {
                    try
                    {
                        var user = await App.LoadCurrentUserLocallyAsync(sub.Name);
                        if (user != null && string.Equals(user.UserEmail, userEmail, StringComparison.OrdinalIgnoreCase))
                        {
                            var contacts = await App.LoadContactsLocallyAsync(user.UserId);
                            var (chatList, chatGroupInfo) = await App.LoadChatListLocallyAsync(user.UserId);
                            return (user, contacts, chatList, chatGroupInfo);
                        }
                    }
                    catch (Exception exSub)
                    {
                        Trace.WriteLine($"TryOfflineLoginAsync scan folder {sub.Name} error: {exSub}");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"TryOfflineLoginAsync error: {ex}");
            }
            return default;
        }

        private async Task SaveUserLocallyAsync(Class_UserInfo user)
        {
            try
            {
                if (user == null) return;

                // 使用 PasswordVault 存储密码（安全存储）
                try
                {
                    var vault = new PasswordVault();
                    var resource = "YunhaiUWP";
                    // 尝试移除已有相同 resource+username 的凭据，避免重复
                    try
                    {
                        var list = vault.FindAllByResource(resource);
                        foreach (var c in list)
                        {
                            if (c != null && c.UserName == user.UserEmail)
                            {
                                try { vault.Remove(c); } catch { }
                            }
                        }
                    }
                    catch { }

                    // 添加新的凭据
                    var pwd = user.UserPassword ?? string.Empty;
                    var cred = new PasswordCredential(resource, user.UserEmail ?? string.Empty, pwd);
                    vault.Add(cred);
                }
                catch (Exception exCred)
                {
                    Trace.WriteLine($"SaveUserLocallyAsync PasswordVault error: {exCred}");
                }

                // 将除密码外的用户信息保存到本地 JSON 文件
                try
                {
                    var dto = new
                    {
                        UserName = user.UserName ?? string.Empty,
                        UserId = user.UserId ?? string.Empty,
                        UserCustomText = user.UserCustomText ?? string.Empty,
                        UserEmail = user.UserEmail ?? string.Empty,
                        UserContacts = user.UserContacts ?? string.Empty,
                        UserKeyName = user.UserKeyName ?? string.Empty,
                        UserImageBase64 = user.UserImageBase64 ?? string.Empty
                    };

                    var json = JsonSerializer.Serialize(dto, _camelCaseOptions);
                    var folder = ApplicationData.Current.LocalFolder;
                    var file = await folder.CreateFileAsync("user.dpapi", CreationCollisionOption.ReplaceExisting);
                    await DpapiStorage.WriteTextAsync(file, json);
                }
                catch (Exception exFile)
                {
                    Trace.WriteLine($"SaveUserLocallyAsync file write error: {exFile}");
                }

                // 保存到用户专属目录
                try
                {
                    await App.SaveCurrentUserLocallyAsync(user).ConfigureAwait(false);
                }
                catch (Exception exAppSave)
                {
                    Trace.WriteLine($"SaveUserLocallyAsync App.SaveCurrentUserLocallyAsync error: {exAppSave}");
                }

                // 清除内存中的明文密码以减少暴露窗口（可选）
                try
                {
                    user.UserPassword = null;
                }
                catch { }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"SaveUserLocallyAsync unexpected error: {ex}");
            }
        }

        public async void AppLogin(string ServerAddress, string UserID, string Password, bool isAutoLogin = false)
        {
            if (string.IsNullOrWhiteSpace(ServerAddress))
            {
                ServerAddress = UniversalServerAddress;
            }

            // 尝试禁用登录/注册按钮（通过 LoginPage）
            var lp = MainFrame?.Content as Pages.LoginPage;
            var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
            if (dispatcher != null)
            {
                await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => lp?.SetButtonsEnabled(false));
            }
            else
            {
                lp?.SetButtonsEnabled(false);
            }

            try
            {
                // 简单校验地址必须以 https:// 开头（用户输入应包含端口，例如 https://server:6101）
                if (string.IsNullOrWhiteSpace(ServerAddress) || !ServerAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Trace.WriteLine($"AppLogin: invalid ServerAddress: '{ServerAddress}'");
                    await SetLoginPageError("输入格式有误");
                    return;
                }

                // 校验邮箱和密码不能为空
                if (string.IsNullOrWhiteSpace(UserID) || string.IsNullOrWhiteSpace(Password))
                {
                    Trace.WriteLine("AppLogin: empty email or password");
                    await SetLoginPageError("输入格式有误");
                    return;
                }

                // 检测登录输入中不能出现空格
                if ((ServerAddress ?? string.Empty).Contains(' ') || UserID.Contains(' ') || Password.Contains(' '))
                {
                    Trace.WriteLine("AppLogin: input contains spaces");
                    await SetLoginPageError("输入格式有误");
                    return;
                }

                // 构造请求 DTO
                var loginReq = new { UserEmail = UserID ?? string.Empty, Password = Password ?? string.Empty };

                // 忽略证书错误（仅用于调试/测试环境）
                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                // 确保 ServerAddress 不以 '/' 结尾，之后追加路由
                var baseAddr = ServerAddress.TrimEnd('/');
                var url = baseAddr + "/api/login";

                var json = JsonSerializer.Serialize(loginReq, _camelCaseOptions);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);

                if (!resp.IsSuccessStatusCode)
                {
                    Trace.WriteLine($"AppLogin: HTTP error {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                    {
                        await SetLoginPageError("输入格式有误");
                    }
                    else if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        await SetLoginPageError("邮箱或密码有误");
                    }
                    else if (isAutoLogin)
                    {
                        var (offlineUser2, offlineContacts2, offlineChatList2, offlineChatGroupInfo2) = await TryOfflineLoginAsync(UserID).ConfigureAwait(false);
                        if (offlineUser2 != null)
                        {
                            if (dispatcher != null)
                            {
                                await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                {
                                    if (!string.IsNullOrEmpty(offlineUser2.UserImageBase64))
                                    {
                                        try { offlineUser2.UserImage = await App.Base64ToBitmapImageAsync(offlineUser2.UserImageBase64); } catch { }
                                    }
                                    if (offlineContacts2 != null)
                                    {
                                        foreach (var c in offlineContacts2)
                                        {
                                            if (!string.IsNullOrEmpty(c.ContactImageBase64))
                                            {
                                                try { c.ContactImage = await App.Base64ToBitmapImageAsync(c.ContactImageBase64); } catch { }
                                            }
                                        }
                                    }
                                    await App.RestoreChatGroupImagesAsync(offlineChatGroupInfo2, offlineChatList2);
                                    (Application.Current as App).ChatList = offlineChatList2 != null
                                        ? new ObservableCollection<Class_ChatList>(offlineChatList2)
                                        : new ObservableCollection<Class_ChatList>();
                                    (Application.Current as App).ContactInfoList = offlineContacts2 != null
                                        ? new ObservableCollection<Class_ContactInfo>(offlineContacts2)
                                        : new ObservableCollection<Class_ContactInfo>();
                                    (Application.Current as App).ChatGroupInfo = offlineChatGroupInfo2 != null
                                        ? new ObservableCollection<Class_ChatGroupInfo>(offlineChatGroupInfo2)
                                        : new ObservableCollection<Class_ChatGroupInfo>();
                                    (Application.Current as App).NewContactRequestInfoList.Clear();
                                    (Application.Current as App).NewGroupInvitationInfoList.Clear();
                                    (Application.Current as App).CurrentUserInfo = offlineUser2;
                                    if (MainFrame != null)
                                    {
                                        MainFrame.Navigate(typeof(NavPage), null, new SuppressNavigationTransitionInfo());
                                    }
                                    if (AppIcon != null)
                                    {
                                        AppIcon.Visibility = Visibility.Collapsed;
                                    }
                                });
                            }
                            return;
                        }
                        await SetLoginPageError("无法连接服务");
                    }
                    else
                    {
                        await SetLoginPageError("无法连接服务");
                    }
                    return;
                }

                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

                // 服务器返回结构示例:
                // { LoginStatus:bool, UserName:string, UserId:string, UserCustomText:string, UserEmail:string, UserContacts:[], UserImageBase64:string, UserKeyName:string }
                var loginResp = JsonSerializer.Deserialize<LoginResponse>(respText, opts);
                if (loginResp == null || !loginResp.LoginStatus)
                {
                    Trace.WriteLine($"AppLogin: login failed or null response. ResponseText: {respText}");
                    await SetLoginPageError("邮箱或密码有误");
                    return;
                }

                // 构造用户信息
                var user = new Class_UserInfo()
                {
                    UserName = loginResp.UserName ?? string.Empty,
                    UserId = loginResp.UserId ?? string.Empty,
                    UserCustomText = loginResp.UserCustomText ?? string.Empty,
                    UserEmail = loginResp.UserEmail ?? string.Empty,
                    UserContacts = loginResp.UserContacts ?? string.Empty,
                    UserKeyName = loginResp.UserKeyName ?? string.Empty,
                    UserPassword = Password ?? string.Empty
                };

                // 如果返回了 Base64 图片，则转换为 BitmapImage
                if (!string.IsNullOrEmpty(loginResp.UserImageBase64))
                {
                    user.UserImageBase64 = loginResp.UserImageBase64;
                    try
                    {
                        var bytes = Convert.FromBase64String(loginResp.UserImageBase64);
                        var stream = new InMemoryRandomAccessStream();
                        await stream.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(false);
                        stream.Seek(0);
                        // SetSourceAsync 及 BitmapImage 的构造必须在 UI 线程上执行。
                        try
                        {
                            if (dispatcher != null)
                            {
                                await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                {
                                    try
                                    {
                                        var bmp = new BitmapImage();
                                        try
                                        {
                                            await bmp.SetSourceAsync(stream);
                                            user.UserImage = bmp; // already decoded image
                                                                  // decode and store any textual fields were handled above
                                        }
                                        catch (Exception exInner)
                                        {
                                            Trace.WriteLine($"AppLogin bmp.SetSourceAsync error: {exInner}");
                                            user.UserImage = null;
                                        }
                                    }
                                    catch (Exception exInner2)
                                    {
                                        Trace.WriteLine($"AppLogin create BitmapImage error: {exInner2}");
                                    }
                                });
                            }
                            else
                            {
                                Trace.WriteLine("AppLogin: Dispatcher is null when setting image source");
                            }
                        }
                        catch (Exception exDisp)
                        {
                            Trace.WriteLine($"AppLogin dispatcher error when setting image: {exDisp}");
                        }
                    }
                    catch (Exception ex)
                    {
                        // 图片解析错误记录到 Trace
                        Trace.WriteLine($"AppLogin image decode error: {ex}");
                        user.UserImage = null;
                    }
                }


                // 登录成功后保存登录标志和服务器/用户到本地设置
                try
                {
                    var local = ApplicationData.Current.LocalSettings;
                    local.Values["serverAddress"] = ServerAddress ?? string.Empty;
                    await SaveEncryptedLoginStateAsync(new LoginState
                    {
                        IsLogined = 1,
                        ServerAddress = ServerAddress ?? string.Empty,
                        UserEmail = user.UserEmail ?? string.Empty
                    });
                    // 更新内存状态
                    try { isLogined = 1; } catch { }
                }
                catch (Exception exSet)
                {
                    Trace.WriteLine($"AppLogin local settings save error: {exSet}");
                }

                // 在保存本地凭据/用户信息后再导航
                try
                {
                    await SaveUserLocallyAsync(user).ConfigureAwait(false);
                }
                catch (Exception exSave)
                {
                    Trace.WriteLine($"AppLogin save user locally exception: {exSave}");
                }

                try
                {
                    var (savedChatList, savedChatGroupInfo) = await App.LoadChatListLocallyAsync(user.UserId ?? string.Empty).ConfigureAwait(false);
                    // 与离线登录保持一致：先把本地缓存的联系人填充进内存。
                    // 否则进入 NavPage 时联系人仍为空，头像/备注只能等后台循环逐个拉取，
                    // 用户抢先打开聊天页就会出现「无头像 + 备注显示 UserId」。
                    var savedContacts = await App.LoadContactsLocallyAsync(user.UserId ?? string.Empty).ConfigureAwait(false);
                    if (dispatcher != null)
                    {
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                        {
                            (Application.Current as App).ChatList = savedChatList != null
                                ? new ObservableCollection<Class_ChatList>(savedChatList)
                                : new ObservableCollection<Class_ChatList>();
                            if (savedContacts != null)
                            {
                                foreach (var c in savedContacts)
                                {
                                    if (!string.IsNullOrEmpty(c.ContactImageBase64))
                                    {
                                        try { c.ContactImage = await App.Base64ToBitmapImageAsync(c.ContactImageBase64); } catch { }
                                    }
                                }
                            }
                            await App.RestoreChatGroupImagesAsync(savedChatGroupInfo, savedChatList);
                            (Application.Current as App).ContactInfoList = savedContacts != null
                                ? new ObservableCollection<Class_ContactInfo>(savedContacts)
                                : new ObservableCollection<Class_ContactInfo>();
                            (Application.Current as App).ChatGroupInfo = savedChatGroupInfo != null
                                ? new ObservableCollection<Class_ChatGroupInfo>(savedChatGroupInfo)
                                : new ObservableCollection<Class_ChatGroupInfo>();
                            (Application.Current as App).NewContactRequestInfoList.Clear();
                            (Application.Current as App).NewGroupInvitationInfoList.Clear();

                            (Application.Current as App).CurrentUserInfo = user;
                            if (MainFrame != null)
                            {
                                MainFrame.Navigate(typeof(NavPage), null, new SuppressNavigationTransitionInfo());
                            }
                            if (AppIcon != null)
                            {
                                AppIcon.Visibility = Visibility.Collapsed;
                            }
                        });
                    }
                    else
                    {
                        Trace.WriteLine("AppLogin: Dispatcher is null when navigating UI (final)");
                    }
                }
                catch (Exception exUi2)
                {
                    Trace.WriteLine($"AppLogin final UI update exception: {exUi2}");
                }
            }
            catch (Exception ex)
            {
                // 记录网络或反序列化异常到 Trace
                Trace.WriteLine($"AppLogin exception: {ex}");

                // 自动登录时尝试离线登录
                if (isAutoLogin)
                {
                    try
                    {
                        var (offlineUser, offlineContacts, offlineChatList, offlineChatGroupInfo) = await TryOfflineLoginAsync(UserID).ConfigureAwait(false);
                        if (offlineUser != null)
                        {
                            try
                            {
                                if (dispatcher != null)
                                {
                                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                    {
                                        if (!string.IsNullOrEmpty(offlineUser.UserImageBase64))
                                        {
                                            try
                                            {
                                                offlineUser.UserImage = await App.Base64ToBitmapImageAsync(offlineUser.UserImageBase64);
                                            }
                                            catch { }
                                        }
                                        if (offlineContacts != null)
                                        {
                                            foreach (var c in offlineContacts)
                                            {
                                                if (!string.IsNullOrEmpty(c.ContactImageBase64))
                                                {
                                                    try { c.ContactImage = await App.Base64ToBitmapImageAsync(c.ContactImageBase64); } catch { }
                                                }
                                            }
                                        }
                                        await App.RestoreChatGroupImagesAsync(offlineChatGroupInfo, offlineChatList);
                                        (Application.Current as App).ChatList = offlineChatList != null
                                            ? new ObservableCollection<Class_ChatList>(offlineChatList)
                                            : new ObservableCollection<Class_ChatList>();
                                        (Application.Current as App).ContactInfoList = offlineContacts != null
                                            ? new ObservableCollection<Class_ContactInfo>(offlineContacts)
                                            : new ObservableCollection<Class_ContactInfo>();
                                        (Application.Current as App).ChatGroupInfo = offlineChatGroupInfo != null
                                            ? new ObservableCollection<Class_ChatGroupInfo>(offlineChatGroupInfo)
                                            : new ObservableCollection<Class_ChatGroupInfo>();
                                        (Application.Current as App).NewContactRequestInfoList.Clear();
                                        (Application.Current as App).NewGroupInvitationInfoList.Clear();
                                        (Application.Current as App).CurrentUserInfo = offlineUser;
                                        if (MainFrame != null)
                                        {
                                            MainFrame.Navigate(typeof(NavPage), null, new SuppressNavigationTransitionInfo());
                                        }
                                        if (AppIcon != null)
                                        {
                                            AppIcon.Visibility = Visibility.Collapsed;
                                        }
                                    });
                                }
                                return;
                            }
                            catch (Exception exOfflineNav)
                            {
                                Trace.WriteLine($"AppLogin offline login navigate error: {exOfflineNav}");
                            }
                        }
                    }
                    catch (Exception exOffline)
                    {
                        Trace.WriteLine($"AppLogin TryOfflineLoginAsync error: {exOffline}");
                    }
                }

                await SetLoginPageError("无法连接服务");

                // 无法连接服务器：导航到登录页并填充已存储的 server/email/password（若有）
                try
                {
                    var local = ApplicationData.Current.LocalSettings;
                    var loginState = await LoadEncryptedLoginStateAsync();
                    var server = loginState?.ServerAddress ?? string.Empty;
                    var email = loginState?.UserEmail ?? string.Empty;
                    string storedPwd = string.Empty;
                    if (!string.IsNullOrEmpty(email))
                    {
                        try
                        {
                            var vault = new PasswordVault();
                            var cred = vault.Retrieve("YunhaiUWP", email);
                            cred.RetrievePassword();
                            storedPwd = cred.Password;
                        }
                        catch (Exception exVault)
                        {
                            Trace.WriteLine($"AppLogin retrieve vault password error: {exVault}");
                        }
                    }

                    if (dispatcher != null)
                    {
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                        {
                            try
                            {
                                if (MainFrame.Content == null || MainFrame.Content.GetType() != typeof(LoginPage))
                                {
                                    MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                                }
                            }
                            catch (Exception exNav)
                            {
                                Trace.WriteLine($"AppLogin navigate to LoginPage error: {exNav}");
                            }
                        });
                    }
                    else
                    {
                        try
                        {
                            if (MainFrame.Content == null || MainFrame.Content.GetType() != typeof(LoginPage))
                            {
                                MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                            }
                        }
                        catch (Exception exNav2)
                        {
                            Trace.WriteLine($"AppLogin navigate to LoginPage error (no dispatcher): {exNav2}");
                        }
                    }
                }
                catch (Exception exNavOuter)
                {
                    Trace.WriteLine($"AppLogin post-exception navigation error: {exNavOuter}");
                }

                return;
            }
            finally
            {
                try
                {
                    if (dispatcher != null)
                    {
                        await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => lp?.SetButtonsEnabled(true));
                    }
                    else
                    {
                        lp?.SetButtonsEnabled(true);
                    }
                }
                catch (Exception exBtn)
                {
                    Trace.WriteLine($"AppLogin restore buttons error: {exBtn}");
                }
            }
        }

        private async Task SetLoginPageError(string message)
        {
            try
            {
                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        try
                        {
                            // 确保导航到 LoginPage 并设置错误提示
                            var lp = MainFrame?.Content as LoginPage;
                            if (lp == null)
                            {
                                try
                                {
                                    MainFrame?.Navigate(typeof(Pages.LoginPage), null, new SuppressNavigationTransitionInfo());
                                }
                                catch (Exception exNav)
                                {
                                    Trace.WriteLine($"SetLoginPageError navigate to LoginPage failed: {exNav}");
                                }
                                lp = MainFrame?.Content as LoginPage;
                            }

                            if (lp != null)
                            {
                                lp.SetErrorTip(message);
                            }
                            else
                            {
                                Trace.WriteLine($"SetLoginPageError: LoginPage still not found to set message '{message}'");
                            }
                        }
                        catch (Exception exInner)
                        {
                            Trace.WriteLine($"SetLoginPageError inner exception: {exInner}");
                        }
                    });
                }
                else
                {
                    Trace.WriteLine("SetLoginPageError: dispatcher is null");
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"SetLoginPageError exception: {ex}");
            }
        }

        private class LoginResponse
        {
            public bool LoginStatus { get; set; }
            public string UserName { get; set; }
            public string UserId { get; set; }
            public string UserCustomText { get; set; }
            public string UserEmail { get; set; }
            public string UserContacts { get; set; }
            public string UserImageBase64 { get; set; }
            public string UserKeyName { get; set; }
        }

        public async Task FetchAndUpdateUserInfoAsync(string targetUserId = null, string targetUserEmail = null, string targetUserKeyName = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null)
                {
                    Trace.WriteLine("FetchUserInfo: no current user");
                    return;
                }

                // 获取凭据（PasswordVault）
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
                            Trace.WriteLine($"FetchUserInfo: retrieve vault password error: {exVault}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"FetchUserInfo: PasswordVault error: {ex}");
                }

                if (string.IsNullOrEmpty(storedPwd))
                {
                    storedPwd = app.CurrentUserInfo.UserPassword ?? string.Empty;
                }

                var req = new Dictionary<string, object>();
                req["UserId"] = app.CurrentUserInfo.UserId ?? string.Empty;
                req["Password"] = storedPwd ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(targetUserId)) req["TargetUserId"] = targetUserId;
                if (!string.IsNullOrWhiteSpace(targetUserEmail)) req["TargetUserEmail"] = targetUserEmail;
                if (!string.IsNullOrWhiteSpace(targetUserKeyName)) req["TargetUserKeyName"] = targetUserKeyName;
                //if(!string.IsNullOrWhiteSpace(targetUserId) && !string.IsNullOrWhiteSpace(targetUserEmail) && !string.IsNullOrWhiteSpace(targetUserKeyName))

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Trace.WriteLine("FetchUserInfo: invalid server address");
                    return;
                }

                var handler = new HttpClientHandler();
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                using var http = new HttpClient(handler);
                var url = server.TrimEnd('/') + "/api/getUserInfo";
                var json = JsonSerializer.Serialize(req, _camelCaseOptions);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                //Trace.WriteLine(json);
                var resp = await http.PostAsync(url, content).ConfigureAwait(false);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    Trace.WriteLine("FetchUserInfo: unauthorized (401)");
                    return;
                }
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Trace.WriteLine("FetchUserInfo: target not found (404)");
                    return;
                }

                resp.EnsureSuccessStatusCode();
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                try
                {
                    var parsed = JsonSerializer.Deserialize<Class_UserInfoDto>(respText, opts);
                    if (parsed != null)
                    {
                        var resultUser = new Class_UserInfo
                        {
                            UserId = parsed.UserId ?? string.Empty,
                            UserEmail = parsed.UserEmail ?? string.Empty,
                            UserKeyName = parsed.UserKeyName ?? string.Empty,
                            UserName = parsed.UserName ?? string.Empty,
                            UserCustomText = parsed.UserCustomText ?? string.Empty,
                            UserContacts = parsed.UserContacts,
                            UserPassword = parsed.UserPassword ?? storedPwd
                        };

                        // Decode image if present and set on UI thread
                        if (!string.IsNullOrEmpty(parsed.UserImage))
                        {
                            resultUser.UserImageBase64 = parsed.UserImage;
                            try
                            {
                                var bytes = Convert.FromBase64String(parsed.UserImage);
                                var stream = new InMemoryRandomAccessStream();
                                await stream.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(false);
                                stream.Seek(0);
                                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                                if (dispatcher != null)
                                {
                                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                                    {
                                        try
                                        {
                                            var bmp = new BitmapImage();
                                            try
                                            {
                                                await bmp.SetSourceAsync(stream);
                                                resultUser.UserImage = bmp;
                                            }
                                            catch (Exception exInner)
                                            {
                                                Trace.WriteLine($"FetchUserInfo bmp.SetSourceAsync error: {exInner}");
                                                resultUser.UserImage = null;
                                            }
                                        }
                                        catch (Exception exInner2)
                                        {
                                            Trace.WriteLine($"FetchUserInfo create BitmapImage error: {exInner2}");
                                        }
                                    });
                                }
                                else
                                {
                                    Trace.WriteLine("FetchUserInfo: Dispatcher null when setting image");
                                }
                            }
                            catch (Exception exImg)
                            {
                                Trace.WriteLine($"FetchUserInfo image decode error: {exImg}");
                                resultUser.UserImage = null;
                            }
                        }

                        // If requested target is current user, save locally and update in-memory current user
                        bool isTargetSelf = string.IsNullOrEmpty(targetUserId) && string.IsNullOrEmpty(targetUserEmail) && string.IsNullOrEmpty(targetUserKeyName);
                        if (!isTargetSelf)
                        {
                            // if any target equals current user's id/email/keyname
                            if (!string.IsNullOrWhiteSpace(targetUserId) && targetUserId == app.CurrentUserInfo.UserId) isTargetSelf = true;
                            if (!string.IsNullOrWhiteSpace(targetUserEmail) && targetUserEmail == app.CurrentUserInfo.UserEmail) isTargetSelf = true;
                            if (!string.IsNullOrWhiteSpace(targetUserKeyName) && targetUserKeyName == app.CurrentUserInfo.UserKeyName) isTargetSelf = true;
                        }

                        if (isTargetSelf)
                        {
                            // update in-memory and save locally (reuse SaveUserLocallyAsync)
                            try
                            {
                                resultUser.UserPassword = storedPwd; // ensure credential saved
                                (Application.Current as App).CurrentUserInfo = resultUser;
                                await SaveUserLocallyAsync(resultUser).ConfigureAwait(false);
                            }
                            catch (Exception exSave)
                            {
                                Trace.WriteLine($"FetchUserInfo save local error: {exSave}");
                            }
                        }

                        // Ensure app-level contact / chat structures exist

                        // Create local folders for data management
                        try
                        {
                            var folder = ApplicationData.Current.LocalFolder;
                            await folder.CreateFolderAsync("YunhaiData", CreationCollisionOption.OpenIfExists);
                            var d = await folder.GetFolderAsync("YunhaiData");
                            await d.CreateFolderAsync("users", CreationCollisionOption.OpenIfExists);
                            await d.CreateFolderAsync("friends", CreationCollisionOption.OpenIfExists);
                            await d.CreateFolderAsync("chats", CreationCollisionOption.OpenIfExists);
                            await d.CreateFolderAsync("chatlists", CreationCollisionOption.OpenIfExists);
                        }
                        catch (Exception exFolders)
                        {
                            Trace.WriteLine($"FetchUserInfo create folders error: {exFolders}");
                        }
                    }
                    else
                    {
                        Trace.WriteLine("FetchUserInfo: empty parse response");
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"FetchUserInfo parse error: {ex} resp={respText}");
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"FetchUserInfo unexpected error: {ex}");
            }
        }

        public async void AppLogout()
        {
            //上报
            //首先本地要留着。
            //清除内存前记下当前账号邮箱，供退出后登录页回填服务与邮箱
            var app = Application.Current as App;
            var lastEmail = app?.CurrentUserInfo?.UserEmail ?? string.Empty;
            var lastUserId = app?.CurrentUserInfo?.UserId ?? string.Empty;
            MessageToastService.ClearNotified(lastUserId);
            app.CurrentUserInfo = null;
            app.ChatList = null;
            app.ContactInfoList = null;
            app.ChatGroupInfo = null;
            app.BkgChatList.Clear();
            app.NewContactRequestInfoList.Clear();
            app.NewGroupInvitationInfoList.Clear();
            
            try
            {
                var local = ApplicationData.Current.LocalSettings;
                var localServer = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : string.Empty;
                var currentState = await LoadEncryptedLoginStateAsync();
                await SaveEncryptedLoginStateAsync(new LoginState
                {
                    IsLogined = 0,
                    ServerAddress = !string.IsNullOrEmpty(currentState?.ServerAddress) ? currentState.ServerAddress : (localServer ?? string.Empty),
                    UserEmail = !string.IsNullOrEmpty(currentState?.UserEmail) ? currentState.UserEmail : lastEmail
                });
                try { isLogined = 0; } catch { }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"AppLogout local settings error: {ex}");
            }

            try
            {
                // 导航到登录页（LoginPage 构造时自动读取本地记忆并填充服务、邮箱等）
                MainFrame.Navigate(typeof(LoginPage), null, new SuppressNavigationTransitionInfo());
                if (AppIcon != null) AppIcon.Visibility = Visibility.Collapsed;
            }
            catch (Exception exNav)
            {
                Trace.WriteLine($"AppLogout navigation error: {exNav}");
            }
        }
    }
}
