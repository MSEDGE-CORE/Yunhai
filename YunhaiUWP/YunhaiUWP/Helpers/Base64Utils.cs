using System;
using System.Text;

namespace YunhaiUWP.Helpers
{
    internal static class Base64Utils
    {
        public static string? Encode(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                return Convert.ToBase64String(bytes);
            }
            catch
            {
                return null;
            }
        }

        public static string? Decode(string? base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            try
            {
                var bytes = Convert.FromBase64String(base64);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }
    }
}
