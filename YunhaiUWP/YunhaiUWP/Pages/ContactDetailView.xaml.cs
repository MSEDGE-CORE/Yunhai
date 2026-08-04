using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class ContactDetailView : Page
    {
        private string UserIdOnDisplay = "";
        public ContactDetailView()
        {
            this.InitializeComponent();
        }

        public async void LoadContact(string UserId = "", int repetition = 0)
        {
            UserIdOnDisplay = UserId;
            

            if (UserId == (Application.Current as App).CurrentUserInfo.UserId)
            {
                UserImage.Source = (Application.Current as App).CurrentUserInfo.UserImage;
                UserName.Text = (Application.Current as App).CurrentUserInfo.UserName;
                UserCustomText.Text = "个性签名：" + (Application.Current as App).CurrentUserInfo.UserCustomText;
                UserKeyName.Text = "标识名：" + (Application.Current as App).CurrentUserInfo.UserKeyName;

                EditButtonForCurrentUser.Visibility = Visibility.Visible;
                MoreButtonForAllUsers.Visibility = Visibility.Collapsed;

            }
            else
            {
                EditButtonForCurrentUser.Visibility = Visibility.Collapsed;
                MoreButtonForAllUsers.Visibility = Visibility.Visible;

            }
            if (UserId == (Application.Current as App).CurrentUserInfo.UserId && (false)) //非本人且备注名
            {
                RemarkForUser.Visibility = Visibility.Visible;
                UserName.Visibility = Visibility.Visible;
                UserName.FontSize = 16;
                UserName.FontWeight = FontWeights.Medium;
            }
            else
            {
                RemarkForUser.Visibility = Visibility.Collapsed;
                UserName.Visibility = Visibility.Visible;
                UserName.FontSize = 24;
                UserName.FontWeight = FontWeights.Bold;

            }

            if (repetition == 1)
                return;

            var mainPage = (Window.Current.Content as Frame)?.Content as MainPage;
            if (mainPage != null)
            {
                // 使用目标 UserId 刷新目标用户信息（使用当前凭据）
                await mainPage.FetchAndUpdateUserInfoAsync(UserId, null, null);
                LoadContact(UserId, repetition + 1);
            }
        }


        private void MoreButtonForAllUsers_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void EditButtonForCurrentUser_Click(object sender, RoutedEventArgs e)
        {

            if (UserIdOnDisplay != (Application.Current as App).CurrentUserInfo.UserId)
                return;

            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame; // 用 FindName 取得 XAML 中的 MainFrame
            var navPage = mainFrame?.Content as Pages.NavPage;
            await navPage?.ShowSheetAsync(typeof(EditMyDetail));
            LoadContact((Application.Current as App).CurrentUserInfo.UserId);
        }
    }
}
