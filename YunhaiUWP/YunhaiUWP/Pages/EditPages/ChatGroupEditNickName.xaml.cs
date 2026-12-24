using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 编辑我在本群的昵称：仅上传 MyNickName（不碰免打扰与群备注）。
    /// 由 ChatGroupSideDetailView「在本群的昵称」以 Sheet 打开，参数为 chatGroupId。
    /// </summary>
    public sealed partial class ChatGroupEditNickName : Page
    {
        private AppBarButton Button_SaveChanges;
        private string _chatGroupId = "";

        public ChatGroupEditNickName()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            Sheet.SetTitle("更改在本群的昵称");
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);

            _chatGroupId = e.Parameter as string ?? "";
            LoadNickName();
        }

        private async void LoadNickName()
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;
            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings != null && TextBox_NewNickName.FocusState == FocusState.Unfocused)
                TextBox_NewNickName.Text = settings.MyNickName ?? "";
        }

        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;

            string myNickName = TextBox_NewNickName.Text?.Trim() ?? "";
            if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = false;

            // 未传的 doNotDisturb / remarkForGroup 为 null，服务端保留原值
            var success = await NavPage.CustomizeChatGroupForUserAsync(_chatGroupId, myNickName: myNickName);
            if (!success)
            {
                if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = true;
                return;
            }

            var navPage = GetNavPage();
            navPage?.SetCachedMyNickName(_chatGroupId, myNickName);
            navPage?.CloseSheet();
        }

        private NavPage GetNavPage()
        {
            var rootFrame = Window.Current?.Content as Frame;
            var mainPage = rootFrame?.Content as MainPage;
            var mainFrame = mainPage?.FindName("MainFrame") as Frame;
            return mainFrame?.Content as NavPage;
        }
    }
}
