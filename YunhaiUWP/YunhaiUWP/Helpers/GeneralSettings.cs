using System;
using Windows.Storage;
using Windows.UI.Xaml;

namespace YunhaiUWP.Helpers
{
    /// <summary>
    /// 「设置 - 基础」页各项配置的持久化读写，统一使用 LocalSettings。
    /// 按键动作：0 = 换行，1 = 发送，2 = 暂存发送。
    /// 默认预览方式：0 = 主窗口，1 = 新窗口，2 = 系统。
    /// 照片预览默认背景主题：0 = 跟随系统，1 = 浅色，2 = 深色。
    /// </summary>
    public static class GeneralSettings
    {
        private const string KeySplitView = "general_splitView";
        private const string KeyEnter = "general_keyEnter";
        private const string KeyShiftEnter = "general_keyShiftEnter";
        private const string KeyControlEnter = "general_keyControlEnter";
        private const string KeyDefaultOpenPhoto = "general_defaultOpenPhoto";
        private const string KeyPhotoPreviewTheme = "general_photoPreviewTheme";
        private const string KeyExitSpace = "general_exitSpace";
        private const string KeyExitSwipeDown = "general_exitSwipeDown";
        private const string KeyExitTap = "general_exitTap";

        /// <summary>Enter / Shift+Enter / Control+Enter 的默认动作（1=发送，0=换行，2=暂存发送）。</summary>
        public const int DefaultEnterAction = 1;
        public const int DefaultShiftEnterAction = 0;
        public const int DefaultControlEnterAction = 2;

        private static ApplicationDataContainer Settings => ApplicationData.Current.LocalSettings;

        private static bool ReadBool(string key, bool defaultValue)
        {
            try
            {
                if (Settings.Values.TryGetValue(key, out var value))
                {
                    if (value is bool b) return b;
                    if (value is int i) return i != 0;
                    if (value != null && bool.TryParse(value.ToString(), out var parsed)) return parsed;
                }
            }
            catch { }
            return defaultValue;
        }

        private static int ReadInt(string key, int defaultValue, int min, int max)
        {
            try
            {
                if (Settings.Values.TryGetValue(key, out var value))
                {
                    if (value is int i) return Math.Clamp(i, min, max);
                    if (value != null && int.TryParse(value.ToString(), out var parsed))
                        return Math.Clamp(parsed, min, max);
                }
            }
            catch { }
            return defaultValue;
        }

        private static void Write(string key, object value)
        {
            try { Settings.Values[key] = value; }
            catch { }
        }

        /// <summary>分栏视图总开关：开=宽屏时自动分栏；关=始终不分栏。</summary>
        public static bool SplitViewEnabled
        {
            get => ReadBool(KeySplitView, true);
            set => Write(KeySplitView, value);
        }

        public static int EnterAction
        {
            get => ReadInt(KeyEnter, DefaultEnterAction, 0, 2);
            set => Write(KeyEnter, Math.Clamp(value, 0, 2));
        }

        public static int ShiftEnterAction
        {
            get => ReadInt(KeyShiftEnter, DefaultShiftEnterAction, 0, 2);
            set => Write(KeyShiftEnter, Math.Clamp(value, 0, 2));
        }

        public static int ControlEnterAction
        {
            get => ReadInt(KeyControlEnter, DefaultControlEnterAction, 0, 2);
            set => Write(KeyControlEnter, Math.Clamp(value, 0, 2));
        }

        public static int DefaultOpenPhoto
        {
            get => ReadInt(KeyDefaultOpenPhoto, 0, 0, 2);
            set => Write(KeyDefaultOpenPhoto, Math.Clamp(value, 0, 2));
        }

        /// <summary>照片预览页（主窗口预览层 / 新窗口）默认背景主题：0 = 跟随系统，1 = 浅色，2 = 深色。</summary>
        public static int PhotoPreviewTheme
        {
            get => ReadInt(KeyPhotoPreviewTheme, 0, 0, 2);
            set => Write(KeyPhotoPreviewTheme, Math.Clamp(value, 0, 2));
        }

        /// <summary>将 PhotoPreviewTheme 映射为 ElementTheme（0=Default，1=Light，2=Dark）。</summary>
        public static ElementTheme PhotoPreviewElementTheme
        {
            get
            {
                switch (PhotoPreviewTheme)
                {
                    case 1: return ElementTheme.Light;
                    case 2: return ElementTheme.Dark;
                    default: return ElementTheme.Default;
                }
            }
        }

        public static bool ExitOnSpace
        {
            get => ReadBool(KeyExitSpace, true);
            set => Write(KeyExitSpace, value);
        }

        public static bool ExitOnSwipeDown
        {
            get => ReadBool(KeyExitSwipeDown, true);
            set => Write(KeyExitSwipeDown, value);
        }

        public static bool ExitOnTap
        {
            get => ReadBool(KeyExitTap, true);
            set => Write(KeyExitTap, value);
        }
    }
}
