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
    public sealed partial class SearchChatHistoryView : Page
    {
        public SearchChatHistoryView()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            bool inSheet = this.IsInSheet();
            ApplyLayoutForEnvironment(inSheet);
        }

        private void ApplyLayoutForEnvironment(bool inSheet)
        {
            if (inSheet)
            {
                // 隐藏页内 86px 顶栏；搜索框与搜索按钮用代码创建后放入 Sheet 右上角工具栏区
                Sheet.SetTitle("查找聊天内容");
                Sheet.SetCustomToolBar(BuildSheetSearchToolBar());
                //SearchForContactList_ListView.Padding = new Thickness(0, 56, 0, 12);
            }
        }


        private TextBox _sheetSearchBox;
        private Grid _sheetSearchPanel;

        private UIElement BuildSheetSearchToolBar()
        {
            if (_sheetSearchPanel != null) return _sheetSearchPanel;

            _sheetSearchBox = new TextBox
            {
                PlaceholderText = "搜索邮箱或标识名",
                FontFamily = new FontFamily("HarmonyOS Sans SC"),
                FontSize = 16,
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 64, 0),
            };
            //_sheetSearchBox.KeyDown += SearchBox_KeyDown;
            //_sheetSearchBox.Loaded += SearchBox_Loaded;

            var searchButton = new AppBarButton
            {
                Label = "搜索",
                LabelPosition = CommandBarLabelPosition.Collapsed,
                Width = 44,
                Height = 48,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Icon = new FontIcon
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Glyph = "\uE721"
                }
            };
            //searchButton.Click += Button_SearchForContact_Click;

            _sheetSearchPanel = new Grid
            {

                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 0, 8, 0)
            };

            _sheetSearchPanel.Children.Add(_sheetSearchBox);
            _sheetSearchPanel.Children.Add(searchButton);

            return _sheetSearchPanel;
        }

    }
}
