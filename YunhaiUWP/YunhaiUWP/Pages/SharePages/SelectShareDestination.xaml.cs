using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YunhaiUWP.Helpers;

namespace YunhaiUWP.Pages.SharePages
{
    public sealed class SelectShareDestinationArgs
    {
        public List<Class_ChatMessage> Messages { get; set; } = new List<Class_ChatMessage>();
        public bool Combined { get; set; }
        public string SourceChatId { get; set; }
    }

    /// <summary>转发目标单选页：从 ChatList 选一个会话后点「完成」直接发送。</summary>
    public sealed partial class SelectShareDestination : Page
    {
        private SelectShareDestinationArgs _args;

        public SelectShareDestination()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as SelectShareDestinationArgs;
            var app = Application.Current as App;
            Sheet.SetTitle("转发");
            ChatListForSelection_ListView.ItemsSource = (app?.ChatList ?? new System.Collections.ObjectModel.ObservableCollection<Class_ChatList>())
                .Where(c => c.ShowInList)
                .ToList();
            Button_Forward.IsEnabled = false;
        }

        private void ChatListForSelection_ListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Button_Forward.IsEnabled = ChatListForSelection_ListView.SelectedItem is Class_ChatList;
        }

        private async void Button_Forward_Click(object sender, RoutedEventArgs e)
        {
            if (!(ChatListForSelection_ListView.SelectedItem is Class_ChatList target)) return;
            var messages = _args?.Messages?
                .Where(m => m != null && !m.IsSpacer && m.MessageStatus != "recalled" && m.MessageStatus != "deleted")
                .OrderBy(m => m.MessageSentUtc)
                .ToList();
            if (messages == null || messages.Count == 0) return;

            Button_Forward.IsEnabled = false;
            try
            {
                string error = null;
                if (_args.Combined)
                {
                    var (ok, err) = await MessageSendHelper.SendToChatAsync(
                        target.ChatId, "ChatHistory", ChatHistoryHelper.Serialize(messages));
                    if (!ok) error = err;
                }
                else
                {
                    // 逐条转发：按 MessageSentUtc 升序（先到后）逐条发送
                    foreach (var m in messages)
                    {
                        var (ok, err) = await MessageSendHelper.SendToChatAsync(
                            target.ChatId, m.MessageType ?? "Text", m.MessageContentJson ?? "");
                        if (!ok) { error = err; break; }
                    }
                }

                if (error != null)
                {
                    return;
                    await new ContentDialog
                    {
                        Title = "转发失败",
                        //Content = error,
                        CloseButtonText = "确定"
                    }.ShowAsync();
                    return;
                }

                await Sheet.Close();
            }
            finally
            {
                Button_Forward.IsEnabled = ChatListForSelection_ListView.SelectedItem is Class_ChatList;
            }
        }
    }
}
