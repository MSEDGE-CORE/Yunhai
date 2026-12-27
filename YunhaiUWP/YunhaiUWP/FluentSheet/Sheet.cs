using System;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using YunhaiUWP.FluentSheet;

namespace YunhaiUWP
{
    public enum SheetAttachment
    {
        Stretch,
        Center
    }

    public static class Sheet
    {
        private static WeakReference<FluentSheetHost>? _host;
        private static bool _confirmBeforeClose;
        private static bool _hideTitleBarBackground;

        public static bool ConfirmBeforeClose
        {
            get => _confirmBeforeClose;
            set
            {
                _confirmBeforeClose = value;
                TryGetHost()?.UpdateCloseCommandBarVisibility();
            }
        }

        /// <summary>
        /// true 时隐藏 Sheet 顶栏背景 Grid 与底部分隔线 Button（默认 false）。页面切换/关闭 Sheet 时自动重置为 false。
        /// </summary>
        public static bool HideTitleBarBackground
        {
            get => _hideTitleBarBackground;
            set
            {
                _hideTitleBarBackground = value;
                TryGetHost()?.UpdateTitleBarBackgroundVisibility();
            }
        }

        internal static void Attach(FluentSheetHost host)
        {
            _host = new WeakReference<FluentSheetHost>(host);
            host.UpdateCloseCommandBarVisibility();
            host.UpdateTitleBarBackgroundVisibility();
        }

        public static void SetConfirmBeforeClose(bool confirmBeforeClose) => ConfirmBeforeClose = confirmBeforeClose;

        public static void SetHideTitleBarBackground(bool hideTitleBarBackground) => HideTitleBarBackground = hideTitleBarBackground;

        public static Task ShowSheetAsync(Type? pageType = null, object? target = null) => GetHost().ShowSheetAsync(pageType, target);

        public static Task Close() => GetHost().CloseSheetAsync();

        public static void Navigate(Type pageType, object? target = null, NavigationTransitionInfo? transitionInfo = null)
            => GetHost().NavigateSheetPage(pageType, target, transitionInfo);

        public static void GoBack() => GetHost().GoBackInSheet();

        /// <summary>
        /// 优先在 Sheet 内返回上一页（自动忽略栈底 BlankPage）；当前已是第一页则直接关闭 Sheet（不弹确认）。
        /// 返回 true 表示返回了上一页，false 表示关闭了 Sheet。
        /// </summary>
        public static Task<bool> TryGoBack() => GetHost().TryGoBackAsync();

        public static void SetTitle(string? title) => GetHost().SetSheetTitle(title);

        /// <summary>
        /// 在 sheet 工具栏创建一个保存按钮（代码创建，无 XAML 关联问题），返回给调用方接管其 IsEnabled/Visibility。
        /// 点击回调直接绑定调用方的 handler。
        /// </summary>
        public static AppBarButton SetCustomToolBarSaveButton(string content, RoutedEventHandler clickHandler)
            => GetHost().SetCustomToolBarSaveButton(content, clickHandler);

        /// <summary>
        /// 将页面创建的 CommandBar 放到 sheet 右上角自定义工具栏区（与保存按钮相同位置）。
        /// 不改变关闭确认状态。
        /// </summary>
        public static void SetCustomToolBar(CommandBar toolBar) => GetHost().SetCustomToolBar(toolBar);

        /// <summary>
        /// 将任意 UIElement（如固定宽度搜索框）直接放进 SheetCommandBarRightToolBarAreaStackPanel。
        /// 不改变关闭确认状态；页面导航离开时自动清空。
        /// </summary>
        public static void SetCustomToolBar(UIElement content) => GetHost().SetCustomToolBar(content);

        public static SheetAttachment GetAttachment() => GetHost().GetSheetAttachment();

        public static bool IsInSheet()
        {
            var host = TryGetHost();
            return host?.IsSheetOpen == true && host.HasCurrentSheetPage;
        }

        internal static bool IsSheetOpen => TryGetHost()?.IsSheetOpen == true;

        public static bool IsInSheet(this Page page)
        {
            ArgumentNullException.ThrowIfNull(page);
            return TryGetHost()?.ContainsSheetPage(page) == true;
        }

        private static FluentSheetHost GetHost() => TryGetHost() ?? throw new InvalidOperationException("The Sheet host is not available.");

        private static FluentSheetHost? TryGetHost() => _host != null && _host.TryGetTarget(out var host) ? host : null;
    }
}
