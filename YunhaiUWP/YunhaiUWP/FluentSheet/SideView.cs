using System;
using System.Threading.Tasks;
using Windows.UI.Xaml.Controls;
using YunhaiUWP.FluentSheet;

namespace YunhaiUWP
{
    public static class SideView
    {
        private static WeakReference<SideViewHost>? _host;

        internal static void Attach(SideViewHost host)
        {
            _host = new WeakReference<SideViewHost>(host);
        }

        /// <summary>
        /// 打开 SideView 并 Navigate 到 pageType。与 Sheet.ShowSheetAsync 一致：
        /// 返回的 Task 在 SideView 关闭后完成。
        /// </summary>
        public static Task ShowSideViewAsync(Type? pageType = null, object? target = null, double topMargin = 0, bool showCloseButton = true, bool goBackAfterClose = true)
            => GetHost().ShowSideViewAsync(pageType, target, topMargin, showCloseButton, goBackAfterClose);

        public static Task Close() => GetHost().CloseSideViewAsync();

        public static void Navigate(Type pageType, object? target = null) => GetHost().NavigateSideViewPage(pageType, target);

        public static void GoBack() => GetHost().GoBackInSideView();

        public static void SetTitle(string? title) => GetHost().SetSideViewTitle(title);

        public static bool IsInSideView()
        {
            var host = TryGetHost();
            return host?.IsSideViewOpen == true && host.HasCurrentSideViewPage;
        }

        public static bool IsInSideView(this Page page)
        {
            ArgumentNullException.ThrowIfNull(page);
            return TryGetHost()?.ContainsSideViewPage(page) == true;
        }

        private static SideViewHost GetHost() => TryGetHost() ?? throw new InvalidOperationException("The SideView host is not available.");

        private static SideViewHost? TryGetHost() => _host != null && _host.TryGetTarget(out var host) ? host : null;
    }
}
