using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Security.Credentials;
using Windows.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using static System.Net.Mime.MediaTypeNames;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using System.Text.Json;
using YunhaiUWP.Helpers;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class LoginPage : Page
    {
        public LoginPage()
        {
            this.InitializeComponent();
            // 在页面初始化时自动从本地设置和密码保险库填充已存储的 server/email/password
            try
            {
                LoadStoredCredentials();
            }
            catch { }
        }

        public void SetButtonsEnabled(bool enabled)
        {
            try
            {
                ButtonLogin.IsEnabled = enabled;
                ButtonReg.IsEnabled = enabled;
                ButtonReg2.IsEnabled = enabled;
                Reg_Back.IsEnabled = enabled;
            }
            catch { }
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {

        }

        private void ButtonLogin_Click(object sender, RoutedEventArgs e)
        {
            SetErrorTip("");
            //Temporily
            ((Frame.Parent as Grid).Parent as MainPage).AppLogin(ServerAddress.Text,UserEmail.Text, Password.Password);
        }

        public async void SetErrorTip(string Text)
        {
            try
            {
                var dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try { SetButtonsEnabled(true); LoginErrorTip.Text = Text ?? string.Empty; RegErrorTip.Text = Text ?? string.Empty; } catch { }
                    });
                    await Task.Delay(5000);
                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try { if (LoginErrorTip.Text == Text) LoginErrorTip.Text = string.Empty; if (RegErrorTip.Text == Text) RegErrorTip.Text = string.Empty; } catch { }
                    });
                }
                else
                {
                    try { SetButtonsEnabled(true); LoginErrorTip.Text = Text ?? string.Empty; RegErrorTip.Text = Text ?? string.Empty; } catch { }
                    await Task.Delay(5000);
                    try { if (LoginErrorTip.Text == Text) LoginErrorTip.Text = string.Empty; if (RegErrorTip.Text == Text) RegErrorTip.Text = string.Empty; } catch { }
                }
            }
            catch { }
        }

        private void ButtonReg_Click(object sender, RoutedEventArgs e)
        {
            SetErrorTip("");
            RegServerAddress.Text = ServerAddress.Text;
            LoginView.Visibility = Visibility.Collapsed;
            RegView.Visibility = Visibility.Visible;
        }

        private void Password_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                ButtonLogin_Click(null, null);
                e.Handled = true;
            }
        }

        private void RegPassword_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                ButtonReg2_Click(null, null);
                e.Handled = true;
            }
        }

        public void SetStoredCredentials(string serverAddress, string userEmail, string password)
        {
            try
            {
                if (!string.IsNullOrEmpty(serverAddress))
                {
                    ServerAddress.Text = serverAddress;
                }
                if (!string.IsNullOrEmpty(userEmail))
                {
                    UserEmail.Text = userEmail;
                }
                if (!string.IsNullOrEmpty(password))
                {
                    Password.Password = password;
                }
            }
            catch { }
        }

        private async void LoadStoredCredentials()
        {
            try
            {
                var local = ApplicationData.Current.LocalSettings;
                var json = await DpapiStorage.TryReadTextAsync(ApplicationData.Current.LocalFolder, "LoginState.dpapi");
                // LoginState.dpapi 由 MainPage 以 camelCase 序列化，这里必须大小写不敏感反序列化
                var state = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<LoginState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                var server = state?.ServerAddress;
                var email = state?.UserEmail;
                if (string.IsNullOrEmpty(server))
                    server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : string.Empty;
                if (string.IsNullOrEmpty(email) && local.Values.ContainsKey("userEmail"))
                    email = local.Values["userEmail"] as string;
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
                    catch { }
                }

                SetStoredCredentials(server ?? string.Empty, email ?? string.Empty, storedPwd ?? string.Empty);
            }
            catch { }
        }

        private void ButtonReg2_Click(object sender, RoutedEventArgs e)
        {
            SetErrorTip("");
            // 调用注册（使用当前输入的服务器与账号密码）
            if(RegPassword.Password != RegPassword2.Password)
            {
                SetErrorTip("输入不一致");
                return;
            }
            try
            {
                var main = (Frame.Parent as Grid).Parent as MainPage;
                if (main != null)
                {
                    // 使用登录表单的 ServerAddress/UserID/Password 字段进行注册
                    main.AppRegister(RegServerAddress.Text, RegUserEmail.Text, RegPassword.Password);
                }
            }
            catch { }
        }

        private void Reg_Back_Click(object sender, RoutedEventArgs e)
        {
            SetErrorTip("");
            LoginView.Visibility = Visibility.Visible;
            RegView.Visibility = Visibility.Collapsed;
            ServerAddress.Text = RegServerAddress.Text;
        }
    }
}
