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

namespace YunhaiUWP.Pages.SettingsPages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class General : Page
    {
        public General()
        {
            this.InitializeComponent();
            Theme_Selection.SelectedIndex = (Application.Current as App).ThemeSelected;
        }
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // 标题交给 sheet host 显示
            Sheet.SetTitle("基础");
        }

        private void Theme_Selection_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int ThemeSelected = Theme_Selection.SelectedIndex;
            if (ThemeSelected < 0) return;

            var app = Application.Current as App;
            app.ApplyTheme(ThemeSelected);

            Windows.Storage.ApplicationDataCompositeValue App_Theme = new Windows.Storage.ApplicationDataCompositeValue();
            App_Theme["App_Theme"] = ThemeSelected;
            app.LocalSettings.Values["App_Theme"] = App_Theme;
        }

        private void ComboBox_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }

        private void ComboBox_Shift_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }

        private void ComboBox_Control_Enter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }

        private void Switch_SplitView_Toggled(object sender, RoutedEventArgs e)
        {

        }

        private void ComboBox_DefaultOpenPhoto_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }
    }
}
