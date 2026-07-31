using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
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
            ((Frame.Parent as Grid).Parent as MainPage).AppLogin(ServerAddress.Text,UserID.Text, Password.Password);
        }

        public async void SetErrorTip(string Text)
        {
            SetButtonsEnabled(true);
            LoginErrorTip.Text = Text;
            RegErrorTip.Text = Text;
            await Task.Delay(5000);
            if(LoginErrorTip.Text == Text)
            {
                LoginErrorTip.Text = "";
            }
            if(RegErrorTip.Text == Text)
            {
                RegErrorTip.Text = "";
            }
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
                    UserID.Text = userEmail;
                }
                if (!string.IsNullOrEmpty(password))
                {
                    Password.Password = password;
                }
            }
            catch { }
        }

        private void ButtonReg2_Click(object sender, RoutedEventArgs e)
        {
            SetErrorTip("");
            // 调用注册（使用当前输入的服务器与账号密码）
            try
            {
                var main = (Frame.Parent as Grid).Parent as MainPage;
                if (main != null)
                {
                    // 使用登录表单的 ServerAddress/UserID/Password 字段进行注册
                    main.AppRegister(RegServerAddress.Text, RegUserID.Text, RegPassword.Password);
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
