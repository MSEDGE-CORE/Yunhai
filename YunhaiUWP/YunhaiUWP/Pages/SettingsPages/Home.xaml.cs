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
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class Home : Page
    {
        private static T FindParentOfType<T>(DependencyObject child) where T : DependencyObject
        {
            if (child == null) return null;
            var parent = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(child);
            while (parent != null)
            {
                if (parent is T typed) return typed;
                parent = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
            }
            return null;
        }

        public static MainPage MainPage
        {
            get { return (Window.Current.Content as Frame)?.Content as MainPage; }
        }

        public Home()
        {
            this.InitializeComponent();
            TextBlock_UserName.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Image_UserImage.Source = (Application.Current as App).CurrentUserInfo.UserImage;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("设置");
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            MainPage.AppLogout();
        }

        private void Button_ToMyDetail_Click(object sender, RoutedEventArgs e)
        {
            var nav = FindParentOfType<Pages.NavPage>(this);
            if (nav != null)
            {
                nav.ContentContainerNavigator(typeof(ContactDetailView), (Application.Current as App).CurrentUserInfo.UserId);

                nav.CloseSheet();
            }
            else
            {
                // 作为回退，尝试通过 MainPage 找到 NavPage
                var rootFrame = Window.Current?.Content as Frame;
                var mainPage = rootFrame?.Content as MainPage;
                var nav2 = mainPage?.FindName("NavPage") as Pages.NavPage;
                if (nav2 != null)
                {
                    nav2.ContentContainerNavigator(typeof(ContactDetailView), (Application.Current as App).CurrentUserInfo.UserId);
                    nav2.CloseSheet();
                }

            }
        }

        private void Button_GoToAbout_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(About), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });

        }

        private void Button_GoToAppearance_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(Appearance), null, new SlideNavigationTransitionInfo() { Effect = SlideNavigationTransitionEffect.FromRight });

        }
    }
}
