using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.Globalization.Collation;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Notifications;
using YunhaiUWP.Helpers;

namespace YunhaiUWP
{
    public class Class_ChatList : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public String ChatId { get; set; }
        public String ContactId { get; set; }

        private String _chatName;
        public String ChatName { get => _chatName; set { if (_chatName != value) { _chatName = value; OnPropertyChanged(nameof(ChatName)); } } }

        private BitmapImage _chatImage;
        public BitmapImage ChatImage { get => _chatImage; set { if (_chatImage != value) { _chatImage = value; OnPropertyChanged(nameof(ChatImage)); } } }

        private String _recentMsg;
        public String RecentMsg { get => _recentMsg; set { if (_recentMsg != value) { _recentMsg = value; OnPropertyChanged(nameof(RecentMsg)); } } }

        private String _recentTime;
        public String RecentTime { get => _recentTime; set { if (_recentTime != value) { _recentTime = value; OnPropertyChanged(nameof(RecentTime)); } } }

        public long RecentMsgUtc { get; set; }

        private int _unreadMsgCount;
        public int UnreadMsgCount
        {
            get => _unreadMsgCount;
            set { if (_unreadMsgCount != value) { _unreadMsgCount = value; OnPropertyChanged(nameof(UnreadMsgCount)); OnPropertyChanged(nameof(ShowValueBadge)); OnPropertyChanged(nameof(ShowDotBadge)); } }
        }

        private int _doNotDisturb;
        public int DoNotDisturb
        {
            get => _doNotDisturb;
            set { if (_doNotDisturb != value) { _doNotDisturb = value; OnPropertyChanged(nameof(DoNotDisturb)); OnPropertyChanged(nameof(ShowInList)); OnPropertyChanged(nameof(ShowValueBadge)); OnPropertyChanged(nameof(ShowDotBadge)); } }
        }

        public bool ShowInList => _doNotDisturb != 2;
        public Visibility ShowValueBadge => (_doNotDisturb == 0 && _unreadMsgCount > 0) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowDotBadge => (_doNotDisturb == 1 && _unreadMsgCount > 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    public class Class_UserInfo
    {
        public String UserId { get; set; }
        public String UserEmail { get; set; }
        public String UserKeyName { get; set; }
        public String UserName { get; set; }
        public String UserPassword { get; set; }
        public BitmapImage UserImage { get; set; }
        public String UserImageBase64 { get; set; }
        public String UserCustomText { get; set; }
        public String UserContacts { get; set; }
    }

    public class Class_ContactInfo
    {
        public String ContactId { get; set; }
        public String ContactKeyName { get; set; }
        public String RemarkForContact { get; set; }
        public String ContactName { get; set; }
        public BitmapImage ContactImage { get; set; }
        public String ContactImageBase64 { get; set; }
        public String ContactCustomText { get; set; }
        public String GroupName { get; set; }

        public String DisplayName
        {
            get;
            set;
        }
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
        public String Direction { get; set; }
    }

    public class Class_NewGroupInvitationInfo
    {
        public String InvitationId { get; set; }
        public String ChatGroupId { get; set; }
        public String FromUser { get; set; }
        public long InvitationUtc { get; set; }
        public String GroupName { get; set; }
        public BitmapImage GroupImage { get; set; }
        public String GroupDescription { get; set; }
        public String ContactId { get; set; }
        public String ContactName { get; set; }
        public BitmapImage ContactImage { get; set; }
        public String ContactDisplayName { get; set; }
        public String InvitationTime { get; set; }
        public int HandledStatus { get; set; }
        public String Direction { get; set; }
    }

    public class Class_GroupMemberInfo
    {
        public String UserId { get; set; }
        public String DisplayName { get; set; }
        public BitmapImage MemberImage { get; set; }

        // 群成员 GridView 内的操作项（邀请/移除入口）；普通成员保持默认 false 即可
        public bool IsActionItem { get; set; }
        public string ActionKind { get; set; } = "";
        public string ActionGlyph { get; set; } = "";
        public Visibility ActionIconVisibility => IsActionItem ? Visibility.Visible : Visibility.Collapsed;
        public Visibility MemberImageVisibility => IsActionItem ? Visibility.Collapsed : Visibility.Visible;
    }

    public class GroupInfoList : List<Class_ContactInfo>
    {
        public GroupInfoList(IEnumerable<Class_ContactInfo> items) : base(items) { }
        public object Key { get; set; }
    }

    /// <summary>
    /// 联系人分组：把「拼音X」与「X」归一化到单套 A-Z + # 骨架，中英混排。
    /// 三处联系人列表（主页 / 新建群 / 邀请成员）共用此实现，避免各自复制导致行为漂移。
    /// </summary>
    public static class ContactGroupHelper
    {
        // 固定 zh-CN：避免随系统语言漂移（en-US 下汉字会返回「漢字/汉字」，整批掉进「其他」）
        private static readonly CharacterGroupings _groupings = new CharacterGroupings("zh-CN");
        // 组内排序固定用 zh-CN collation，中英按拼音/字母混排，不依赖当前区域性
        private static readonly StringComparer _zhComparer =
            StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), false);

        /// <summary>
        /// 归一化组键：字母直接用；「拼音X」取末位字母；其余（含空名 / emoji / Lookup 失败）归 #。
        /// </summary>
        public static string NormalizeGroupKey(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName)) return "#";

            // 取首个 Unicode 标量，避免 Substring(0,1) 截断 emoji 等代理对字符
            var first = displayName.EnumerateRunes().First().ToString();
            var label = _groupings.Lookup(first.ToUpperInvariant()) ?? string.Empty;

            // Lookup 失败时返回输入值本身，不能只靠 ?? "#"，必须严格校验标签格式
            if (label.Length == 1 && label[0] >= 'A' && label[0] <= 'Z') return label;
            if (label.Length == 3 && label.StartsWith("拼音", StringComparison.Ordinal)
                && label[2] >= 'A' && label[2] <= 'Z')
                return label[2].ToString();
            return "#";
        }

        public static ObservableCollection<GroupInfoList> BuildGroups(
            IEnumerable<Class_ContactInfo> contacts)
        {
            var list = contacts as IList<Class_ContactInfo> ?? contacts.ToList();
            foreach (var c in list) c.GroupName = NormalizeGroupKey(c.DisplayName);

            var groups = list
                .OrderBy(c => c.DisplayName ?? string.Empty, _zhComparer)
                .GroupBy(c => c.GroupName)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new GroupInfoList(g) { Key = g.Key });
            return new ObservableCollection<GroupInfoList>(groups);
        }
    }

    public class Class_ChatGroupInfo : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public String ChatId { get; set; }

        private String _chatName;
        public String ChatName { get => _chatName; set { if (_chatName != value) { _chatName = value; OnPropertyChanged(nameof(ChatName)); } } }

        private BitmapImage _chatImage;
        public BitmapImage ChatImage { get => _chatImage; set { if (_chatImage != value) { _chatImage = value; OnPropertyChanged(nameof(ChatImage)); } } }

        // 群头像原始图片字节的 Base64，用于持久化并在下次启动还原 ChatImage
        public String ChatImageBase64 { get; set; }

        public String GroupMembers { get; set; }
        public String ChatGroupType { get; set; }
        public String ChatGroupKeyName { get; set; }
        public String ChatGroupDescription { get; set; }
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


    // 云文件：FileId 由服务端生成；FileBase64 只在上传/下载时携带
    public class Class_CloudFile
    {
        public string FileId { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string FileBase64 { get; set; } = string.Empty;
    }

    // 文件/图片/语音类消息的 MessageContent：JSON 数组元素
    public class Class_FileInMessage
    {
        public string FileName { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string FileId { get; set; } = string.Empty;
    }

    public class Class_CloudFileResponse
    {
        public bool Success { get; set; }
        public string FileId { get; set; } = string.Empty;
        public Class_CloudFile CloudFile { get; set; }
    }

    public class Class_ChatMessageDto
    {
        public string MessageId { get; set; }
        public long MessageSentUtc { get; set; }
        public string FromUserId { get; set; }
        public string ToChatGroupId { get; set; }
        public string MessageType { get; set; }
        public string MessageContentJson { get; set; }
        public string MessageQuoteMessageId { get; set; }
        public string MessageStatus { get; set; }
        public string ReadMembers { get; set; }
        public string ToGroupThreadId { get; set; }
        public bool IsFailedHint { get; set; }
        public string FromUserNickName { get; set; }
    }

    public class Class_ChatMessage : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public string MessageId { get; set; }
        public long MessageSentUtc { get; set; }
        public string FromUserId { get; set; }
        public string ToChatGroupId { get; set; }
        private string _messageType;
        public string MessageType { get => _messageType; set { if (_messageType != value) { _messageType = value; OnPropertyChanged(nameof(MessageType)); OnPropertyChanged(nameof(IsTickle)); OnPropertyChanged(nameof(IsPhotoType)); OnPropertyChanged(nameof(IsFileType)); OnPropertyChanged(nameof(IsTextType)); OnPropertyChanged(nameof(IsChatHistoryType)); OnPropertyChanged(nameof(PhotoRedownloadVis)); } } }
        private string _messageContentJson;
        public string MessageContentJson { get => _messageContentJson; set { if (_messageContentJson != value) { _messageContentJson = value; OnPropertyChanged(nameof(MessageContentJson)); } } }
        public string MessageQuoteMessageId { get; set; }
        private string _quoteDisplayText = string.Empty;
        public string QuoteDisplayText { get => _quoteDisplayText; set { if (_quoteDisplayText != value) { _quoteDisplayText = value; OnPropertyChanged(nameof(QuoteDisplayText)); } } }
        private bool _showQuote;
        public bool ShowQuote { get => _showQuote; set { if (_showQuote != value) { _showQuote = value; OnPropertyChanged(nameof(ShowQuote)); } } }
        private double _spacerHeight = 60;
        public double SpacerHeight { get => _spacerHeight; set { if (_spacerHeight != value) { _spacerHeight = value; OnPropertyChanged(nameof(SpacerHeight)); } } }
        private string _messageStatus;
        public string MessageStatus { get => _messageStatus; set { if (_messageStatus != value) { _messageStatus = value; OnPropertyChanged(nameof(MessageStatus)); OnPropertyChanged(nameof(IsRecalled)); OnPropertyChanged(nameof(IsDeleted)); OnPropertyChanged(nameof(IsFailed)); OnPropertyChanged(nameof(RecalledText)); OnPropertyChanged(nameof(IsFromOther)); OnPropertyChanged(nameof(IsPhotoType)); OnPropertyChanged(nameof(IsFileType)); OnPropertyChanged(nameof(IsTextType)); OnPropertyChanged(nameof(ShowSelfBubble)); OnPropertyChanged(nameof(PhotoRedownloadVis)); } } }
        public String ReadMembers { get; set; }
        public string ToGroupThreadId { get; set; }
        public string FromUserNickName { get; set; }

        private string _senderName;
        public string SenderName { get => _senderName; set { if (_senderName != value) { _senderName = value; OnPropertyChanged(nameof(SenderName)); OnPropertyChanged(nameof(RecalledText)); } } }

        private bool _isFromSelf;
        public bool IsFromSelf { get => _isFromSelf; set { if (_isFromSelf != value) { _isFromSelf = value; OnPropertyChanged(nameof(IsFromSelf)); OnPropertyChanged(nameof(IsFromOther)); OnPropertyChanged(nameof(ShowSelfBubble)); OnPropertyChanged(nameof(RecalledText)); } } }

        public bool IsFromOther => !_isFromSelf && !IsRecalled && !IsDeleted && !IsSpacer && !IsTickle && !IsFailedHint;
        public bool ShowSelfBubble => _isFromSelf && !IsRecalled && !IsDeleted && !IsSpacer && !IsTickle && !IsFailedHint;

        private string _displayContent;
        public string DisplayContent { get => _displayContent; set { if (_displayContent != value) { _displayContent = value; OnPropertyChanged(nameof(DisplayContent)); } } }

        private string _displayTime;
        public string DisplayTime { get => _displayTime; set { if (_displayTime != value) { _displayTime = value; OnPropertyChanged(nameof(DisplayTime)); } } }

        private bool _showSenderName;
        public bool ShowSenderName { get => _showSenderName; set { if (_showSenderName != value) { _showSenderName = value; OnPropertyChanged(nameof(ShowSenderName)); } } }

        private BitmapImage _senderImage;
        public BitmapImage SenderImage { get => _senderImage; set { if (_senderImage != value) { _senderImage = value; OnPropertyChanged(nameof(SenderImage)); } } }

        private BitmapImage _photoImage;
        public BitmapImage PhotoImage { get => _photoImage; set { if (_photoImage != value) { _photoImage = value; OnPropertyChanged(nameof(PhotoImage)); } } }

        // 图片消息曾经下载成功过（持久化记录，文件被手动删除后仍为 true），用于「重新下载」始终显示
        private bool _hasPhotoDownloadHistory;
        public bool HasPhotoDownloadHistory
        {
            get => _hasPhotoDownloadHistory;
            set
            {
                if (_hasPhotoDownloadHistory != value)
                {
                    _hasPhotoDownloadHistory = value;
                    OnPropertyChanged(nameof(HasPhotoDownloadHistory));
                    OnPropertyChanged(nameof(PhotoRedownloadVis));
                }
            }
        }

        public bool IsSpacer { get; set; }
        public bool IsFailedHint { get; set; }

        private bool _isStaged;
        public bool IsStaged
        {
            get => _isStaged;
            set { if (_isStaged != value) { _isStaged = value; OnPropertyChanged(nameof(IsStaged)); OnPropertyChanged(nameof(FileDownloadItemVis)); OnPropertyChanged(nameof(FileActionItemsVis)); OnPropertyChanged(nameof(PhotoRedownloadVis)); } }
        }

        private bool _showTime = true;
        public bool ShowTime
        {
            get => _showTime;
            set { if (_showTime != value) { _showTime = value; OnPropertyChanged(nameof(ShowTime)); } }
        }

        private bool _showAvatar = true;
        public bool ShowAvatar
        {
            get => _showAvatar;
            set { if (_showAvatar != value) { _showAvatar = value; OnPropertyChanged(nameof(ShowAvatar)); OnPropertyChanged(nameof(AvatarOpacity)); } }
        }
        public double AvatarOpacity => _showAvatar ? 1.0 : 0.0;

        /// <summary>暂存区本地文件（非空表示尚未上传，点发送时才上传；不入盘）。</summary>
        public StorageFile StagedLocalFile { get; set; }

        public bool IsRecalled => MessageStatus == "recalled";
        public bool IsDeleted => MessageStatus == "deleted";
        public bool IsFailed => MessageStatus == "failed";
        public bool IsPhotoType => MessageType == "Photo" && !IsRecalled && !IsDeleted;
        public bool IsFileType => (MessageType == "File" || MessageType == "MultiFiles" || MessageType == "Voice" || MessageType == "MultiPhotos") && !IsRecalled && !IsDeleted;
        public bool IsTextType => !IsPhotoType && !IsFileType && !IsChatHistoryType && !IsRecalled && !IsDeleted && !IsSpacer && !IsTickle && !IsFailedHint;
        public bool IsTickle => MessageType == "Tickle";
        public bool IsChatHistoryType => MessageType == "ChatHistory" && !IsRecalled && !IsDeleted && !IsSpacer;

        private string _chatHistoryTitle = string.Empty;
        public string ChatHistoryTitle { get => _chatHistoryTitle; set { if (_chatHistoryTitle != value) { _chatHistoryTitle = value; OnPropertyChanged(nameof(ChatHistoryTitle)); } } }
        private string _chatHistoryPreview = string.Empty;
        public string ChatHistoryPreview { get => _chatHistoryPreview; set { if (_chatHistoryPreview != value) { _chatHistoryPreview = value; OnPropertyChanged(nameof(ChatHistoryPreview)); } } }

        public string RecalledText => IsRecalled ? (_isFromSelf ? "你撤回了一条消息" : $"{_senderName}撤回了一条消息") : "";

        // 文件气泡展示
        public string FileId { get; set; }
        public List<Class_FileInMessage> FileEntries { get; set; } = new List<Class_FileInMessage>();

        private string _fileName;
        public string FileName { get => _fileName; set { if (_fileName != value) { _fileName = value; OnPropertyChanged(nameof(FileName)); } } }
        private string _fileSizeText;
        public string FileSizeText { get => _fileSizeText; set { if (_fileSizeText != value) { _fileSizeText = value; OnPropertyChanged(nameof(FileSizeText)); } } }
        private BitmapImage _fileIcon;
        public BitmapImage FileIcon { get => _fileIcon; set { if (_fileIcon != value) { _fileIcon = value; OnPropertyChanged(nameof(FileIcon)); } } }
        private double _downloadProgress;
        public double DownloadProgress { get => _downloadProgress; set { if (_downloadProgress != value) { _downloadProgress = value; OnPropertyChanged(nameof(DownloadProgress)); OnPropertyChanged(nameof(TransferProgress)); } } }
        private bool _isDownloading;
        public bool IsDownloading { get => _isDownloading; set { if (_isDownloading != value) { _isDownloading = value; OnPropertyChanged(nameof(IsDownloading)); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(TransferProgress)); OnPropertyChanged(nameof(FileDownloadItemVis)); OnPropertyChanged(nameof(FileActionItemsVis)); OnPropertyChanged(nameof(FileCancelItemVis)); OnPropertyChanged(nameof(PhotoRedownloadVis)); } } }
        private double _uploadProgress;
        public double UploadProgress { get => _uploadProgress; set { if (_uploadProgress != value) { _uploadProgress = value; OnPropertyChanged(nameof(UploadProgress)); OnPropertyChanged(nameof(TransferProgress)); } } }
        private bool _isUploading;
        public bool IsUploading { get => _isUploading; set { if (_isUploading != value) { _isUploading = value; OnPropertyChanged(nameof(IsUploading)); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(TransferProgress)); OnPropertyChanged(nameof(FileDownloadItemVis)); OnPropertyChanged(nameof(FileActionItemsVis)); OnPropertyChanged(nameof(FileCancelItemVis)); OnPropertyChanged(nameof(PhotoRedownloadVis)); } } }
        private bool _isFileDownloaded;
        public bool IsFileDownloaded { get => _isFileDownloaded; set { if (_isFileDownloaded != value) { _isFileDownloaded = value; OnPropertyChanged(nameof(IsFileDownloaded)); OnPropertyChanged(nameof(FileDownloadItemVis)); OnPropertyChanged(nameof(FileActionItemsVis)); } } }

        // 文件气泡菜单项可见性（传输中只显示「取消」）：
        // 「下载」仅未下载且空闲时可见；「打开文件夹」「重新下载」已下载且空闲时可见；「取消」仅传输中可见
        public Visibility FileDownloadItemVis => (!_isFileDownloaded && !IsBusy && !_isStaged) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FileActionItemsVis => (_isFileDownloaded && !IsBusy && !_isStaged) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FileCancelItemVis => IsBusy ? Visibility.Visible : Visibility.Collapsed;

        // 图片气泡右键「重新下载」：首次下载成功后始终显示（即使本地缓存文件被手动删除）
        public Visibility PhotoRedownloadVis => (IsPhotoType && _hasPhotoDownloadHistory && !IsBusy && !_isStaged) ? Visibility.Visible : Visibility.Collapsed;

        private string _fileTypeText;
        /// <summary>文件扩展名（带点，如 ".exe"），展示在文件气泡里，随元数据刷新。</summary>
        public string FileTypeText { get => _fileTypeText; set { if (_fileTypeText != value) { _fileTypeText = value; OnPropertyChanged(nameof(FileTypeText)); } } }

        // 上传/下载共用一个进度条：仅传输中显示
        public bool IsBusy => _isDownloading || _isUploading;
        public double TransferProgress => _isUploading ? _uploadProgress : _downloadProgress;

        private string _tickleText;
        public string TickleText
        {
            get => _tickleText; set { if (_tickleText != value) { _tickleText = value; OnPropertyChanged(nameof(TickleText)); } }
        }
    }

    public class Class_DynamicFontSizeText
    {
        public string Text { get; set; }
        public int FontSize { get; set; }
    }

    public class Class_MessageWithFile
    {
        public string FileName { get; set; }
        public long FileSize { get; set; }
        public string FileBase64 { get; set; }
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
        public ObservableCollection<Class_NewGroupInvitationInfo> NewGroupInvitationInfoList { get; set; } = new ObservableCollection<Class_NewGroupInvitationInfo>();
        /// <summary>聊天页暂存区（仅内存，按 userId|chatId 隔离；切换会话不丢，重启清空）。</summary>
        public Dictionary<string, List<Class_ChatMessage>> StagedMessagesByChat { get; } = new Dictionary<string, List<Class_ChatMessage>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Initializes the singleton application object. This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public ApplicationDataContainer LocalSettings = ApplicationData.Current.LocalSettings;
        /// <summary>应用程序主题：0=跟随系统，1=浅色，2=深色。</summary>
        public int ThemeSelected = 0;
        private bool _themeHooked = false;

        public App()
        {
            InitializeComponent();

            Suspending += OnSuspending;

            ApplicationDataCompositeValue App_Theme = LocalSettings.Values["App_Theme"] as ApplicationDataCompositeValue;
            if (App_Theme != null && App_Theme["App_Theme"] != null)
            {
                ThemeSelected = (int)App_Theme["App_Theme"];
            }
        }

        public Frame RootFrame;

        /// <summary>NavPage 前台 1s 消息循环是否活跃；后台任务据此决定是否跳过本轮。</summary>
        public static volatile bool IsForegroundMessageLoopActive;

        /// <summary>Toast 点击启动参数（冷启动时由 NavPage 构造消费，热启动时由事件分发）。</summary>
        public static string PendingToastLaunchArguments;
        public static event Action<string> ToastLaunchRequested;

        private static string _lastToastLaunchArgs;
        private static long _lastToastLaunchTicks;

        public static void RaiseToastLaunchRequested(string args)
        {
            if (string.IsNullOrEmpty(args)) return;
            MessageToastService.ParseLaunchArguments(args, out var chatId, out var msgId);
            if (string.IsNullOrEmpty(chatId) || string.IsNullOrEmpty(msgId)) return;

            // ToastNotification.Activated 与 OnActivated 可能同时触发，短时间窗内去重，避免重复定位滚动
            var now = DateTime.UtcNow.Ticks;
            if (string.Equals(args, _lastToastLaunchArgs, StringComparison.Ordinal) &&
                TimeSpan.FromTicks(now - _lastToastLaunchTicks).TotalMilliseconds < 800) return;
            _lastToastLaunchArgs = args;
            _lastToastLaunchTicks = now;

            if (ToastLaunchRequested == null)
                PendingToastLaunchArguments = args;
            else
                ToastLaunchRequested?.Invoke(args);
        }

        /// <inheritdoc/>
        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            // Do not repeat app initialization when the Window already has content,
            // just ensure that the window is active.
            if (Window.Current.Content is not Frame frame)
            {
                // Create a Frame to act as the navigation context and navigate to the first page
                frame = new Frame();
                frame.NavigationFailed += OnNavigationFailed;

                if (e.PreviousExecutionState == ApplicationExecutionState.Terminated)
                {
                    // TODO: Load state from previously suspended application
                }

                // Place the frame in the current Window
                Window.Current.Content = frame;
            }
            RootFrame = Window.Current.Content as Frame;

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

                GetSettings();
                RaiseToastLaunchRequested(e.Arguments);
                _ = BackgroundMessageSyncService.RegisterBackgroundTaskAsync();
            }
        }

        /// <summary>
        /// Toast 点击激活入口：UWP 无论应用是否在前台，点击 Toast 均走 ToastNotification 激活，
        /// 不会进入 OnLaunched，因此必须在此把 launch 参数分发给 NavPage。
        /// </summary>
        protected override void OnActivated(IActivatedEventArgs e)
        {
            base.OnActivated(e);
            if (e == null || e.Kind != ActivationKind.ToastNotification) return;

            var toastArgs = e as ToastNotificationActivatedEventArgs;
            if (Window.Current.Content is not Frame frame)
            {
                frame = new Frame();
                frame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = frame;
            }
            RootFrame = frame;

            if (RootFrame.Content == null)
                RootFrame.Navigate(typeof(MainPage), toastArgs?.Argument);

            Window.Current.Activate();
            GetSettings();
            RaiseToastLaunchRequested(toastArgs?.Argument);
        }

        /// <inheritdoc/>
        protected override void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            base.OnBackgroundActivated(args);
            var deferral = args.TaskInstance.GetDeferral();
            _ = Task.Run(async () =>
            {
                try { await BackgroundMessageSyncService.RunBackgroundRoundAsync().ConfigureAwait(false); }
                catch (Exception ex) { Debug.WriteLine("OnBackgroundActivated error: " + ex); }
                finally { deferral.Complete(); }
            });
        }

        private void GetSettings()
        {
            ApplicationDataCompositeValue App_Theme = LocalSettings.Values["App_Theme"] as ApplicationDataCompositeValue;
            if (App_Theme != null && App_Theme["App_Theme"] != null)
            {
                ThemeSelected = (int)App_Theme["App_Theme"];
            }

            ApplyTheme(ThemeSelected);
        }

        /// <summary>应用深浅色主题并同步自定义标题栏按钮颜色（参考 Edge18，保留透明按钮背景）。</summary>
        public void ApplyTheme(int themeSelected)
        {
            if (themeSelected < 0 || themeSelected > 2) themeSelected = 0;
            ThemeSelected = themeSelected;

            FrameworkElement root = (Window.Current.Content as Frame) ?? Window.Current.Content as FrameworkElement;
            if (root == null) return;

            if (!_themeHooked)
            {
                root.ActualThemeChanged += Root_ActualThemeChanged;
                _themeHooked = true;
            }

            if (themeSelected == 0)
            {
                root.RequestedTheme = ElementTheme.Default;
            }
            else if (themeSelected == 1)
            {
                root.RequestedTheme = ElementTheme.Light;
            }
            else
            {
                root.RequestedTheme = ElementTheme.Dark;
            }

            ApplyTitleBarTheme(root);
        }

        private void Root_ActualThemeChanged(FrameworkElement sender, object args)
        {
            // 跟随系统时，系统深浅色切换后同步标题栏按钮颜色
            if (ThemeSelected == 0)
            {
                ApplyTitleBarTheme(sender);
            }
        }

        private void ApplyTitleBarTheme(FrameworkElement root)
        {
            ApplicationViewTitleBar TitleBar = ApplicationView.GetForCurrentView().TitleBar;
            TitleBar.ButtonBackgroundColor = Colors.Transparent;
            TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

            bool isLight = root.ActualTheme != ElementTheme.Dark;
            if (ThemeSelected == 1) isLight = true;
            else if (ThemeSelected == 2) isLight = false;

            if (isLight)
            {
                TitleBar.ButtonForegroundColor = Colors.Black;
                TitleBar.ButtonHoverForegroundColor = Colors.Black;
                TitleBar.ButtonPressedForegroundColor = Colors.Black;
                TitleBar.ButtonInactiveForegroundColor = Colors.Gray;
                TitleBar.ButtonHoverBackgroundColor = Colors.White;
                TitleBar.ButtonPressedBackgroundColor = Colors.LightGray;
            }
            else
            {
                TitleBar.ButtonForegroundColor = Colors.White;
                TitleBar.ButtonHoverForegroundColor = Colors.White;
                TitleBar.ButtonPressedForegroundColor = Colors.White;
                TitleBar.ButtonInactiveForegroundColor = Colors.DarkGray;
                TitleBar.ButtonHoverBackgroundColor = Colors.Black;
                TitleBar.ButtonPressedBackgroundColor = Colors.Gray;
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

            IsForegroundMessageLoopActive = false;
            deferral.Complete();
        }

        private static readonly System.Text.Json.JsonSerializerOptions _pascalCaseOptions = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = null,
            WriteIndented = false
        };

        public static async Task SaveCurrentUserLocallyAsync(Class_UserInfo user)
        {
            if (user == null) return;
            try
            {
                var dto = new Class_UserInfo
                {
                    UserId = user.UserId ?? string.Empty,
                    UserEmail = user.UserEmail ?? string.Empty,
                    UserKeyName = user.UserKeyName ?? string.Empty,
                    UserName = user.UserName ?? string.Empty,
                    UserCustomText = user.UserCustomText ?? string.Empty,
                    UserContacts = user.UserContacts ?? string.Empty,
                    UserImageBase64 = user.UserImageBase64 ?? string.Empty
                };
                var json = System.Text.Json.JsonSerializer.Serialize(dto, _pascalCaseOptions);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(user.UserId ?? "unknown", CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(folder, "CurrentUser.dpapi", json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveCurrentUserLocallyAsync error: {ex}");
            }
        }

        public static async Task SaveContactsLocallyAsync(string userId, ObservableCollection<Class_ContactInfo> contacts)
        {
            if (string.IsNullOrEmpty(userId) || contacts == null) return;
            try
            {
                var dtoList = contacts.Select(c => new Class_ContactInfo
                {
                    ContactId = c.ContactId ?? string.Empty,
                    ContactKeyName = c.ContactKeyName ?? string.Empty,
                    RemarkForContact = c.RemarkForContact ?? string.Empty,
                    ContactName = c.ContactName ?? string.Empty,
                    ContactImageBase64 = c.ContactImageBase64 ?? string.Empty,
                    ContactCustomText = c.ContactCustomText ?? string.Empty,
                    GroupName = c.GroupName ?? string.Empty,
                    DisplayName = c.DisplayName ?? string.Empty
                }).ToList();
                var json = System.Text.Json.JsonSerializer.Serialize(dtoList, _pascalCaseOptions);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(userId, CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(folder, "Contacts.dpapi", json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveContactsLocallyAsync error: {ex}");
            }
        }

        // 返回是否全部落盘成功；调用方（消息同步）必须在成功后才推进游标
        public static async Task<bool> SaveChatListLocallyAsync(string userId, ObservableCollection<Class_ChatList> chatList, ObservableCollection<Class_ChatGroupInfo> chatGroupInfo)
        {
            if (string.IsNullOrEmpty(userId) || chatList == null) return false;
            if (StorageUsageService.IsClearingMyChatContent) return false;
            bool chatListSaved = false;
            try
            {
                var dtoList = chatList.Select(c => new Class_ChatList
                {
                    ChatId = c.ChatId ?? string.Empty,
                    ContactId = c.ContactId ?? string.Empty,
                    ChatName = c.ChatName ?? string.Empty,
                    RecentMsg = c.RecentMsg ?? string.Empty,
                    RecentTime = c.RecentTime ?? string.Empty,
                    RecentMsgUtc = c.RecentMsgUtc,
                    UnreadMsgCount = c.UnreadMsgCount,
                    DoNotDisturb = c.DoNotDisturb
                }).ToList();
                var json = System.Text.Json.JsonSerializer.Serialize(dtoList, _pascalCaseOptions);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(userId, CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(folder, "ChatList.dpapi", json);
                chatListSaved = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveChatListLocallyAsync error: {ex}");
            }

            if (chatGroupInfo == null) return chatListSaved;
            try
            {
                var dtoGroupList = chatGroupInfo.Select(g => new Class_ChatGroupInfo
                {
                    ChatId = g.ChatId ?? string.Empty,
                    ChatName = g.ChatName ?? string.Empty,
                    GroupMembers = g.GroupMembers ?? string.Empty,
                    ChatGroupType = g.ChatGroupType ?? string.Empty,
                    ChatGroupDescription = g.ChatGroupDescription ?? string.Empty,
                    ChatImageBase64 = g.ChatImageBase64 ?? string.Empty
                }).ToList();
                var json = System.Text.Json.JsonSerializer.Serialize(dtoGroupList, _pascalCaseOptions);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(userId, CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(folder, "ChatGroupInfo.dpapi", json);
                return chatListSaved;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveChatGroupInfoLocallyAsync error: {ex}");
                return false;
            }
        }

        private sealed class MessageSyncState
        {
            // -1 表示尚未跑过服务端游标，首次以 -1 全量拉取消息与 MDU 索引
            public long ServerMessageCursorUtc { get; set; } = -1;
            public List<string> HistorySyncedGroupIds { get; set; } = new List<string>();
            public long UpdatedUtc { get; set; }
        }

        public static async Task<long> LoadMessageSyncStateAsync(string userId)
        {
            var (cursor, _) = await LoadMessageSyncFullStateAsync(userId);
            return cursor;
        }

        public static async Task<(long serverMessageCursorUtc, List<string> historySyncedGroupIds)> LoadMessageSyncFullStateAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return (-1, new List<string>());
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var json = await DpapiStorage.TryReadTextAsync(folder, "MessageSync.dpapi");
                if (string.IsNullOrEmpty(json)) return (-1, new List<string>());
                var state = System.Text.Json.JsonSerializer.Deserialize<MessageSyncState>(json, _pascalCaseOptions);
                if (state == null) return (-1, new List<string>());
                return (state.ServerMessageCursorUtc < 0 ? -1 : state.ServerMessageCursorUtc,
                        state.HistorySyncedGroupIds ?? new List<string>());
            }
            catch (FileNotFoundException) { return (-1, new List<string>()); }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadMessageSyncStateAsync error: {ex}");
                return (-1, new List<string>());
            }
        }

        public static async Task<bool> SaveMessageSyncStateAsync(string userId, long serverMessageCursorUtc, IEnumerable<string> historySyncedGroupIds)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            if (StorageUsageService.IsClearingMyChatContent) return false;
            try
            {
                var state = new MessageSyncState
                {
                    ServerMessageCursorUtc = serverMessageCursorUtc < 0 ? -1 : serverMessageCursorUtc,
                    HistorySyncedGroupIds = historySyncedGroupIds?.Distinct().ToList() ?? new List<string>(),
                    UpdatedUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                };
                var json = System.Text.Json.JsonSerializer.Serialize(state, _pascalCaseOptions);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(userId, CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(folder, "MessageSync.dpapi", json);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveMessageSyncStateAsync error: {ex}");
                return false;
            }
        }

        public static async Task<(List<Class_ChatList> chatList, List<Class_ChatGroupInfo> chatGroupInfo)> LoadChatListLocallyAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return default;
            List<Class_ChatList> chatList = null;
            List<Class_ChatGroupInfo> chatGroupInfo = null;
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var json = await DpapiStorage.ReadTextWithMigrationAsync(folder, "ChatList.dpapi", "ChatList.json");
                if (!string.IsNullOrEmpty(json))
                    chatList = System.Text.Json.JsonSerializer.Deserialize<List<Class_ChatList>>(json, _pascalCaseOptions);
            }
            catch (FileNotFoundException) { }
            catch (Exception ex) { Debug.WriteLine($"LoadChatListLocallyAsync error: {ex}"); }

            try
            {
                var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var json = await DpapiStorage.ReadTextWithMigrationAsync(folder, "ChatGroupInfo.dpapi", "ChatGroupInfo.json");
                if (!string.IsNullOrEmpty(json))
                    chatGroupInfo = System.Text.Json.JsonSerializer.Deserialize<List<Class_ChatGroupInfo>>(json, _pascalCaseOptions);
            }
            catch (FileNotFoundException) { }
            catch (Exception ex) { Debug.WriteLine($"LoadChatGroupInfoLocallyAsync error: {ex}"); }

            return (chatList, chatGroupInfo);
        }

        // 在 UI 线程调用：把落盘的群头像 base64 解码回 ChatGroupInfo.ChatImage，并同步到同群 ChatList.ChatImage
        public static async Task RestoreChatGroupImagesAsync(List<Class_ChatGroupInfo> chatGroupInfo, List<Class_ChatList> chatList)
        {
            if (chatGroupInfo == null) return;
            foreach (var g in chatGroupInfo)
            {
                if (string.IsNullOrEmpty(g.ChatImageBase64)) continue;
                try
                {
                    var bmp = await Base64ToBitmapImageAsync(g.ChatImageBase64);
                    if (bmp == null) continue;
                    g.ChatImage = bmp;
                    var chatItem = chatList?.FirstOrDefault(c => c.ChatId == g.ChatId);
                    if (chatItem != null) chatItem.ChatImage = bmp;
                }
                catch (Exception ex) { Debug.WriteLine($"RestoreChatGroupImagesAsync error: {ex}"); }
            }
        }

        public static async Task<Class_UserInfo> LoadCurrentUserLocallyAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var json = await DpapiStorage.ReadTextWithMigrationAsync(folder, "CurrentUser.dpapi", "CurrentUser.json");
                if (string.IsNullOrEmpty(json)) return null;
                var user = System.Text.Json.JsonSerializer.Deserialize<Class_UserInfo>(json, _pascalCaseOptions);
                return user;
            }
            catch (FileNotFoundException) { return null; }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadCurrentUserLocallyAsync error: {ex}");
                return null;
            }
        }

        public static async Task<List<Class_ContactInfo>> LoadContactsLocallyAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            try
            {
                var folder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var json = await DpapiStorage.ReadTextWithMigrationAsync(folder, "Contacts.dpapi", "Contacts.json");
                if (string.IsNullOrEmpty(json)) return null;
                var contacts = System.Text.Json.JsonSerializer.Deserialize<List<Class_ContactInfo>>(json, _pascalCaseOptions);
                return contacts;
            }
            catch (FileNotFoundException) { return null; }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadContactsLocallyAsync error: {ex}");
                return null;
            }
        }

        // 返回消息缓存是否落盘成功；调用方（消息同步）必须在成功后才推进游标
        public static async Task<bool> SaveChatContentLocallyAsync(string userId, string groupId, List<Class_ChatMessage> messages)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(groupId) || messages == null) return false;
            if (StorageUsageService.IsClearingMyChatContent) return false;
            try
            {
                var dtoList = messages.Where(m => !m.IsSpacer && !m.IsStaged).Select(m => new Class_ChatMessageDto
                {
                    MessageId = m.MessageId ?? string.Empty,
                    MessageSentUtc = m.MessageSentUtc,
                    FromUserId = m.FromUserId ?? string.Empty,
                    ToChatGroupId = m.ToChatGroupId ?? string.Empty,
                    MessageType = m.MessageType ?? "Text",
                    MessageContentJson = m.MessageContentJson ?? string.Empty,
                    MessageQuoteMessageId = m.MessageQuoteMessageId ?? string.Empty,
                    MessageStatus = m.MessageStatus ?? "sent",
                    ReadMembers = m.ReadMembers ?? "[]",
                    ToGroupThreadId = m.ToGroupThreadId ?? string.Empty,
                    IsFailedHint = m.IsFailedHint
                }).ToList();
                var json = System.Text.Json.JsonSerializer.Serialize(dtoList, _pascalCaseOptions);
                var userFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(userId, CreationCollisionOption.OpenIfExists);
                var contentFolder = await userFolder.CreateFolderAsync("ChatContent", CreationCollisionOption.OpenIfExists);
                await DpapiStorage.WriteTextAsync(contentFolder, groupId + ".dpapi", json);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveChatContentLocallyAsync error: {ex}");
                return false;
            }
        }

        public static async Task<Dictionary<string, List<Class_ChatMessage>>> LoadAllChatContentLocallyAsync(string userId, List<string> groupIds)
        {
            var result = new Dictionary<string, List<Class_ChatMessage>>();
            if (string.IsNullOrEmpty(userId) || groupIds == null) return result;
            try
            {
                var userFolder = await ApplicationData.Current.LocalFolder.GetFolderAsync(userId);
                var contentFolder = await userFolder.GetFolderAsync("ChatContent");
                foreach (var gid in groupIds)
                {
                    try
                    {
                        var json = await DpapiStorage.ReadTextWithMigrationAsync(contentFolder, gid + ".dpapi", gid + ".json");
                        if (string.IsNullOrEmpty(json)) continue;
                        var dtoList = System.Text.Json.JsonSerializer.Deserialize<List<Class_ChatMessageDto>>(json, _pascalCaseOptions);
                        if (dtoList == null) continue;
                        var msgs = dtoList.Select(d => new Class_ChatMessage
                        {
                            MessageId = d.MessageId ?? string.Empty,
                            MessageSentUtc = d.MessageSentUtc,
                            FromUserId = d.FromUserId ?? string.Empty,
                            ToChatGroupId = d.ToChatGroupId ?? string.Empty,
                            MessageType = d.MessageType ?? "Text",
                            MessageContentJson = d.MessageContentJson ?? string.Empty,
                            MessageQuoteMessageId = d.MessageQuoteMessageId ?? string.Empty,
                            MessageStatus = d.MessageStatus ?? "sent",
                            ReadMembers = d.ReadMembers ?? "[]",
                            ToGroupThreadId = d.ToGroupThreadId ?? string.Empty,
                            IsFailedHint = d.IsFailedHint
                        }).ToList();
                        result[gid] = msgs;
                    }
                    catch (FileNotFoundException) { }
                    catch (Exception ex) { Debug.WriteLine($"LoadChatContentLocallyAsync [{gid}] error: {ex}"); }
                }
            }
            catch (FileNotFoundException) { }
            catch (Exception ex) { Debug.WriteLine($"LoadAllChatContentLocallyAsync error: {ex}"); }
            return result;
        }

        public static async Task<BitmapImage> Base64ToBitmapImageAsync(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            try
            {
                var bytes = Convert.FromBase64String(base64);
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(stream);
                return bmp;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Base64ToBitmapImageAsync error: {ex}");
                return null;
            }
        }
    }
}
