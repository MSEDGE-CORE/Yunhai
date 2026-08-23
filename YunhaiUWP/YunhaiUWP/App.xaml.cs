using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace YunhaiUWP
{
    public class Class_ChatList
    {
        public String ChatId { get; set; }
        public String ChatName { get; set; }
        public BitmapImage ChatImage {  get; set; }
        public String RecentMsg { get; set; }
        public String RecentTime { get; set; }
        public long RecentMsgTimeStamp { get; set; }
        public int UnreadMsgCount { get; set; }
    }

    public class Class_ChatMessage
    {
        public String MsgId { get; set; }
        public String FromUserId { get; set; }
        public String ToChatId { get; set; }
        public String MsgType { get; set; }
        public String MsgContent { get; set; }
        public DateTime MsgTime{ get; set; }
        public String MsgQuote { get; set; }

    }

    public class Class_UserInfo //使用者
    {
        public String UserId { get; set; }
        public String UserEmail { get; set; }
        public String UserKeyName { get; set; }
        public String UserName { get; set; }
        public String UserPassword { get; set; }
        public BitmapImage UserImage {  get; set; }
        public String UserCustomText { get; set; } // 个性签名
        public String UserContacts { get; set; } //json
    }

    public class Class_ContactInfo //联系人
    {
        public String ContactId { get; set; }
        public String ContactKeyName { get; set; }
        public String RemarkForContact { get; set; }
        public String ContactName { get; set; }
        public BitmapImage ContactImage { get; set; }
        public String ContactCustomText { get; set; } // 个性签名
        public String GroupName { get; set; }
        public String DisplayName { get; set; }
    }

    public class Class_NewContactRequestInfo
    {
        public String ContactId { get; set; }
        public String ContactKeyName { get; set; }
        public String RemarkForContact { get; set; }
        public String ContactName { get; set; }
        public BitmapImage ContactImage { get; set; }
        public String ContactCustomText { get; set; }
        public String GroupName { get; set; }
        public String DisplayName { get; set; }
        public String FirstMessage { get; set; }
        public String RequestTime { get; set; }
        public long RequestUtc { get; set; }
        public String RequestId { get; set; }
        public int HandledStatus { get; set; }
    }

    public class GroupInfoList : List<Class_ContactInfo>
    {
        public GroupInfoList(IEnumerable<Class_ContactInfo> items) : base(items) { }
        public object Key { get; set; }
    }

    public class Class_ChatGroupInfo //聊天组
    {
        public String ChatId { get; set; }
        public String ChatName { get; set; }
        public BitmapImage ChatImage { get; set; }
        public String GroupMembers { get; set; }
    }

    public class Class_BackgroundChatInfo
    {
        public String ChatId { get; set; }
        public Frame frame { get; set; }
    }

    public class Class_ContactJson 
    {
        public string UserId { get; set; }
    }

    /// <summary>
    /// Provides application-specific behavior to supplement the default <see cref="Application"/> class.
    /// </summary>
    public sealed partial class App : Application
    {
        public Class_UserInfo CurrentUserInfo { get; set; } = null;//用户信息 = new Class_UserInfo() { UserName = "MacBook Pro M5", UserId = "1", UserCustomText = "", UserEmail = "", UserContacts = null, UserImage = null, UserKeyName = "", UserPassword = "" }; 
        public ObservableCollection<Class_ChatList> ChatList { get; set; } = null;// = new ObservableCollection<Class_ChatList>(); //本地聊天列表
        public ObservableCollection<Class_ContactInfo> ContactInfoList { get; set; } = null;// = new ObservableCollection<Class_ContactInfo>(); //联系人
        public ObservableCollection<Class_BackgroundChatInfo> BkgChatList { get; set; } = new ObservableCollection<Class_BackgroundChatInfo>(); //后台
        public ObservableCollection<Class_ChatGroupInfo> ChatGroupInfo { get; set; } = null;// = new ObservableCollection<Class_ChatGroupInfo>(); //聊天组列表
        public ObservableCollection<Class_NewContactRequestInfo> NewContactRequestInfoList { get; set; } = new ObservableCollection<Class_NewContactRequestInfo>();

        /// <summary>
        /// Initializes the singleton application object. This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            InitializeComponent();

            Suspending += OnSuspending;
        }

        public Frame RootFrame;

        /// <inheritdoc/>
        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            // Do not repeat app initialization when the Window already has content,
            // just ensure that the window is active.
            if (Window.Current.Content is not Frame RootFrame)
            {
                // Create a Frame to act as the navigation context and navigate to the first page
                RootFrame = new Frame();
                RootFrame.NavigationFailed += OnNavigationFailed;

                if (e.PreviousExecutionState == ApplicationExecutionState.Terminated)
                {
                    // TODO: Load state from previously suspended application
                }

                // Place the frame in the current Window
                Window.Current.Content = RootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                if (RootFrame.Content == null)
                {
                    // When the navigation stack isn't restored navigate to the first page, configuring
                    // the new page by passing required information as a navigation parameter.
                    RootFrame.Navigate(typeof(MainPage), e.Arguments);
                }

                // Ensure the current window is active
                Window.Current.Activate();
            }
        }

        /// <summary>
        /// Invoked when Navigation to a certain page fails.
        /// </summary>
        /// <param name="sender">The Frame which failed navigation.</param>
        /// <param name="e">Details about the navigation failure.</param>
        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        /// <summary>
        /// Invoked when application execution is being suspended. Application state is saved
        /// without knowing whether the application will be terminated or resumed with the contents
        /// of memory still intact.
        /// </summary>
        /// <param name="sender">The source of the suspend request.</param>
        /// <param name="e">Details about the suspend request.</param>
        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();

            // TODO: Save application state and stop any background activity
            deferral.Complete();
        }
    }
}
