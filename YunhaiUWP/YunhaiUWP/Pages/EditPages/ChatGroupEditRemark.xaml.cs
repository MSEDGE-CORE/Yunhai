using System;
using System.Diagnostics;
using System.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP.Pages.EditPages
{
    /// <summary>
    /// 编辑群备注：仅上传 RemarkForGroup（不碰免打扰与我的群昵称）。
    /// 由 ChatGroupSideDetailView「备注」以 Sheet 打开，参数为 chatGroupId。
    /// </summary>
    public sealed partial class ChatGroupEditRemark : Page
    {
        private AppBarButton Button_SaveChanges;
        private string _chatGroupId = "";

        public ChatGroupEditRemark()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            Sheet.SetTitle("更改备注");
            Button_SaveChanges = Sheet.SetCustomToolBarSaveButton("保存", Button_SaveChanges_Click);

            _chatGroupId = e.Parameter as string ?? "";
            LoadRemark();
        }

        private async void LoadRemark()
        {
            if (string.IsNullOrEmpty(_chatGroupId)) return;
            var navPage = GetNavPage();
            // 先用内存缓存立即填充，避免等待网络期间文本框为空
            var cached = navPage?.GetCachedRemarkForGroup(_chatGroupId) ?? "";
            TextBox_NewRemark.Text = cached;

            var settings = await NavPage.FetchCustomizedChatGroupAsync(_chatGroupId);
            if (settings == null) return;
            var remark = settings.RemarkForGroup ?? "";
            navPage?.SetCachedRemarkForGroup(_chatGroupId, remark);
            // 服务端权威值到达时，仅当用户未修改且未聚焦文本框才覆盖，避免打断输入
            if (TextBox_NewRemark.FocusState == FocusState.Unfocused &&
                string.Equals(TextBox_NewRemark.Text, cached, StringComparison.Ordinal))
                TextBox_NewRemark.Text = remark;
        }

        private async void Button_SaveChanges_Click(object sender, RoutedEventArgs e)
        {
            var app = Application.Current as App;
            if (app == null || string.IsNullOrEmpty(_chatGroupId)) return;

            string remark = TextBox_NewRemark.Text?.Trim() ?? "";
            if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = false;

            // 未传的 doNotDisturb / myNickName 为 null，服务端保留原值
            var success = await NavPage.CustomizeChatGroupForUserAsync(_chatGroupId, remarkForGroup: remark);
            if (!success)
            {
                if (Button_SaveChanges != null) Button_SaveChanges.IsEnabled = true;
                return;
            }

            var navPage = GetNavPage();
            navPage?.SetCachedRemarkForGroup(_chatGroupId, remark);

            var chatItem = app.ChatList?.FirstOrDefault(c => c.ChatId == _chatGroupId);
            var groupInfo = app.ChatGroupInfo?.FirstOrDefault(g => g.ChatId == _chatGroupId);
            // 清空备注时回退到权威群名（不能读 groupInfo.ChatName，它现在可能就是旧备注）
            var displayName = !string.IsNullOrEmpty(remark)
                ? remark
                : (await NavPage.FetchChatGroupDetailAsync(_chatGroupId))?.ChatGroupName;
            if (!string.IsNullOrEmpty(displayName))
            {
                if (chatItem != null) chatItem.ChatName = displayName;
                if (groupInfo != null) groupInfo.ChatName = displayName;
            }

            try
            {
                if (app.CurrentUserInfo != null)
                    await App.SaveChatListLocallyAsync(app.CurrentUserInfo.UserId, app.ChatList, app.ChatGroupInfo);
            }
            catch (Exception ex) { Debug.WriteLine("Save group remark chatlist error: " + ex); }

            GetNavPage()?.CloseSheet();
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
