using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.AccessControl;
using System.Threading;
using System.Threading.Tasks;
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

namespace YunhaiUWP.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class NavPage : Page
    {
        // Cancellation token for message receive loop
        private CancellationTokenSource _messageLoopCts;

        public NavPage()
        {
            this.InitializeComponent();

            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;

            ChatList_ListView.ItemsSource = (Application.Current as App).ChatList;
            ContactList_ListView.ItemsSource = (Application.Current as App).ContactInfoList;
            SheetFrame.Navigate(typeof(BlankPage), null, new SuppressNavigationTransitionInfo());
            // 启动后台消息接收占位循环（1秒一次），保证每次循环在上次完成后再执行
            StartMessageReceiveLoop();

            //
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            // 页面离开时停止后台循环，释放资源
            StopMessageReceiveLoop();
            base.OnNavigatedFrom(e);
        }

        private void StartMessageReceiveLoop()
        {
            try
            {
                _messageLoopCts?.Cancel();
                _messageLoopCts = new CancellationTokenSource();
                var token = _messageLoopCts.Token;

                // Fire-and-forget loop on thread-pool; loop waits 1s after handler completes
                _ = Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            // 在这里放置接收消息的异步逻辑（占位）
                            // 使用 Dispatcher 更新 UI 或 ObservableCollection
                            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                            {
                                // 占位：目前不做任何 UI 更新
                                //Debug.WriteLine("Message receive tick");
                            });

                            // 等待 1 秒，再开始下一次循环（确保上一轮完成）
                            await Task.Delay(1000, token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Message loop error: {ex}");
                            // 出错后等待短暂时间再重试，避免忙循环
                            try { await Task.Delay(1000, token); } catch { break; }
                        }
                    }
                }, token);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"StartMessageReceiveLoop error: {ex}");
            }
        }

        private void StopMessageReceiveLoop()
        {
            try
            {
                _messageLoopCts?.Cancel();
                _messageLoopCts?.Dispose();
                _messageLoopCts = null;
            }
            catch { }
        }

        private void RefreshNavMainListGridVisibility()
        {
            if(NavMyDetailGrid.Visibility == Visibility.Visible)
            {
                NavMainListGrid.Visibility = Visibility.Collapsed;
                if (ActualWidth >= 700)
                {

                }
                else if(ActualWidth > 0 && ContentContainer.Children.Count() > 0)
                {
                    ContentContainer.Children.Clear();
                    Content_Back_Click(null, null);
                }
            }
            else
            {
                if (ActualWidth >= 700)
                {
                    NavMainListGrid.Visibility = Visibility.Visible;
                }
                else if (ActualWidth > 0)
                {
                    if (ContentContainer.Children.Count() == 0)
                    {
                        //ContentBkg.Visibility = Visibility.Collapsed;
                        NavMainListGrid.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        //ContentBkg.Visibility = Visibility.Collapsed;
                        NavMainListGrid.Visibility = Visibility.Collapsed;
                    }
                }
            }

            if (ContentContainer.Children.Count() == 0)
            {
                Content_Back.Visibility = Visibility.Collapsed;
                ChatList_ListView.SelectedIndex = -1;
            }
            else
            {
                Content_Back.Visibility = Visibility.Visible;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth >= 700) // Wide Split
            {
                NavMainListGrid.Width = 350;
                NavMyDetailGrid.Width = 350;
                NavigationButtons.HorizontalAlignment = HorizontalAlignment.Center;
                NavigationButtons.VerticalAlignment = VerticalAlignment.Bottom;
                NavigationButtons.Orientation = Orientation.Horizontal;
                NavigationButtons.Margin = new Thickness(0, 0, 0, -2);

                ContentOutline.Margin = new Thickness(350, 0, 0, 0);

                /*if (ContentContainer.Children.Count() == 0)
                {
                    ContentBkg.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ContentBkg.Visibility = Visibility.Collapsed;
                }*/



                //半模态弹窗 居中720 上下留空
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                GridForSheet.Margin = new Thickness(0, ActualHeight >= 600 ? ActualHeight * 0.15 : ActualHeight * 0.1, 0, ActualHeight >= 600 ? ActualHeight * 0.15 : 0);
            }
            else if (ActualWidth > 0) // Narrow List
            {
                NavMainListGrid.Width = ActualWidth;
                NavigationButtons.HorizontalAlignment = HorizontalAlignment.Center;
                NavigationButtons.VerticalAlignment = VerticalAlignment.Bottom;
                NavigationButtons.Orientation = Orientation.Horizontal;
                NavigationButtons.Margin = new Thickness(0, 0, 0, -2);


                NavMyDetailGrid.Width = ActualWidth;

                ContentOutline.Margin = new Thickness(0, 0, 0, 0);

                

                //半模态弹窗 底部停靠，上方留空。
                GridForSheet.MaxWidth = 700;
                GridForSheet.HorizontalAlignment = HorizontalAlignment.Stretch;
                GridForSheet.VerticalAlignment = VerticalAlignment.Stretch;
                GridForSheet.Margin = new Thickness(0, ActualHeight * 0.1 < 60 ? ActualHeight * 0.1 : 60, 0, 0);

            }

            RefreshNavMainListGridVisibility();
        }

        private void NavDynamicsTab_Click(object sender, RoutedEventArgs e)
        {
            //
            NavDynamicsTab.IsChecked = false;
        }

        private void NavContactsTab_Click(object sender, RoutedEventArgs e)
        {
            ChatListView.Visibility = Visibility.Collapsed;
            ContactListView.Visibility = Visibility.Visible;
            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = true;
            NavChatTab.IsChecked = false;
        }

        private void NavChatTab_Click(object sender, RoutedEventArgs e)
        {
            ChatListView.Visibility = Visibility.Visible;
            ContactListView.Visibility = Visibility.Collapsed;
            NavDynamicsTab.IsChecked = false;
            NavContactsTab.IsChecked = false;
            NavChatTab.IsChecked = true;
        }

        private void Search_ChatList_Click(object sender, RoutedEventArgs e)
        {

        }

        private void More_ChatList_Click(object sender, RoutedEventArgs e)
        {

        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {

        }

        private async void Menu_MyAccount_Click(object sender, RoutedEventArgs e)
        {
            NavMyDetailGrid.Visibility = Visibility.Visible;
            RefreshNavMainListGridVisibility();
            var mainPage = (Window.Current.Content as Frame)?.Content as MainPage;
            if (mainPage != null)
            {
                // 刷新当前用户信息
                await mainPage.FetchAndUpdateUserInfoAsync((Application.Current as App).CurrentUserInfo.UserId, null, null);
            }

            if (NavMyDetailFrame.Content == null || NavMyDetailFrame.Content.GetType() != typeof(ContactDetailView))

                NavMyDetailFrame.Navigate(typeof(ContactDetailView), null, new SuppressNavigationTransitionInfo());
            (NavMyDetailFrame.Content as ContactDetailView).LoadContact((Application.Current as App).CurrentUserInfo.UserId);
        }

        private void Menu_NewChat_Click(object sender, RoutedEventArgs e)
        {
            NewChatGroup("New "+DateTime.Now.ToString(), new List<String> { (Application.Current as App).CurrentUserInfo.UserId });
        }

        private void Menu_AddFriend_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current as App).ContactInfoList.Add(new Class_ContactInfo() { ContactId = DateTime.Now.ToString() + " User", ContactName = DateTime.Now.Ticks.ToString(), ContactImage = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/111.png")) });
        }

        private void Menu_ScanQRCode_Click(object sender, RoutedEventArgs e)
        {

        }

        private void Menu_Settings_Click(object sender, RoutedEventArgs e)
        {
            ShowSheet(typeof(SettingsPage));
        }

        private void ListView_ItemClick(object sender, ItemClickEventArgs e)
        {

        }

        private void ChatList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            //点击消息
            ContentContainerNavigator((e.ClickedItem as Class_ChatList).ChatId);
        }

        private void ContentContainerNavigator(String ChatId = "")
        {
            //此处实现后台管理。
            if (ChatId == null || ChatId == "")
            {
                return;
            }

            foreach (var OnBkgChatItem in (Application.Current as App).BkgChatList)
            {
                if (OnBkgChatItem.ChatId == ChatId)
                {
                    if (ContentContainer.Children.Count() != 0 && ((ContentContainer.Children[0] as Frame).Content as ChatContentView).thisChatId != ChatId)
                    {
                        while (ContentContainer.Children.Count > 0)
                        {
                            ContentContainer.Children.RemoveAt(0);
                        }
                        ContentContainer.Children.Add(OnBkgChatItem.frame);
                    }
                    else if (ContentContainer.Children.Count() == 0)
                    {
                        ContentContainer.Children.Add(OnBkgChatItem.frame);
                    }
                    (OnBkgChatItem.frame.Content as ChatContentView).RefreshChatContent();
                    //Trace.WriteLine((ContentContainer.Children.Count(), (Application.Current as App).BkgChatList.Count()));

                    Page_SizeChanged(null, null);
                    return; //已有Frame
                }
            }

            while (ContentContainer.Children.Count > 0)
            {
                ContentContainer.Children.RemoveAt(0);
            }

            //新增Frame
            Class_BackgroundChatInfo ContentChatInfo = new Class_BackgroundChatInfo { ChatId = ChatId, frame = new Frame() };
            //Class_ChatGroupInfo ChatGroupInfo = (Application.Current as App).ChatGroupInfo.FirstOrDefault(x => x.ChatId == ChatId);

            var ContentFrame = ContentChatInfo.frame;
            ContentFrame.Navigate(typeof(ChatContentView));
            (ContentFrame.Content as ChatContentView).LoadChatContent(ChatId);
            //ContentFrame.Transitions.Add(new PopupThemeTransition());

            (Application.Current as App).BkgChatList.Add(ContentChatInfo);
            ContentContainer.Children.Add(ContentFrame);
            Page_SizeChanged(null, null);
        }

        private void ChatList_ListView_Loaded(object sender, RoutedEventArgs e)
        {
            //
            LoadChatAndContactViews();
        }

        private void Content_Back_Click(object sender, RoutedEventArgs e)
        {
            if (ContentContainer.Children.Count() != 0)
            {
                if (((ContentContainer.Children[0] as Frame).Content as ChatContentView).TryGoBack() == 1)
                {
                    ContentContainer.Children.RemoveAt(0);
                    RefreshNavMainListGridVisibility();
                }
            }
        }

        private void LoadChatAndContactViews()
        {
            //根据新消息，整理recent时间到ChatList。
            //


            Menu2_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Menu_MyAccount.Text = (Application.Current as App).CurrentUserInfo.UserName;
            Page_SizeChanged(null, null);
        }

        private void NewChatGroup(string Name, List<String> GroupMembers)
        {
            string ChatId = "chat" + DateTime.Now.ToString();
            string ChatName = Name;

            //添加到主列表
            (Application.Current as App).ChatList.Add(new Class_ChatList { ChatId = ChatId, ChatName = ChatName, RecentTime = "Now", RecentMsg = "Hello2", ChatImage = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/111.png")) });
            //添加到聊天组记录
            (Application.Current as App).ChatGroupInfo.Add(new Class_ChatGroupInfo { ChatId = ChatId, ChatName = ChatName, GroupMembers = GroupMembers, ChatImage = null });
        }

        private void ContactList_ListView_ItemClick(object sender, ItemClickEventArgs e)
        {

        }

        private void ContactList_ListView_ItemClick_1(object sender, ItemClickEventArgs e)
        {

        }

        private void CloseSheetFrameButton_Click(object sender, RoutedEventArgs e)
        {
            while(SheetFrame.CanGoBack)
            {
                SheetFrame.GoBack();
            }
            GridForSheetBackground.Visibility = Visibility.Collapsed;
        }

        public void ShowSheet(Type pageType = null)
        {
            GridForSheetBackground.Visibility = Visibility.Visible;
            SheetFrame.Navigate(pageType ?? typeof(BlankPage), null, new SuppressNavigationTransitionInfo());
        }

        private void CommandBar_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {

        }

        private void SheetCommandBar_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            //Trace.WriteLine(SheetCommandBar.ActualHeight);
        }

        private void MyDetail_Back_Click(object sender, RoutedEventArgs e)
        {
            NavMyDetailGrid.Visibility = Visibility.Collapsed;
            RefreshNavMainListGridVisibility();
        }
    }
}
