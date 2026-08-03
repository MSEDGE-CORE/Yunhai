using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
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
        public ContactDetailView()
        {
            this.InitializeComponent();
        }

        public void LoadContact(string UserId = "")
        {
            if(UserId == (Application.Current as App).CurrentUserInfo.UserId)
            {
                UserImage.Source = (Application.Current as App).CurrentUserInfo.UserImage;
                UserName.Text = (Application.Current as App).CurrentUserInfo.UserName;
                UserCustomText.Text = (Application.Current as App).CurrentUserInfo.UserCustomText;
                UserKeyName.Text = (Application.Current as App).CurrentUserInfo.UserKeyName;
            }
        }

        private void EditButton_Click(object sender, RoutedEventArgs e)
        {
            var rootFrame = Window.Current.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame; // 用 FindName 取得 XAML 中的 MainFrame
            var navPage = mainFrame?.Content as Pages.NavPage;
            navPage?.ShowSheet(typeof(EditMyDetail)); // 或 typeof(BlankPage) 作为占位
        }
    }
}
