using System.Text;
using System.Text.RegularExpressions;

namespace Derafsh.Client
{
    // پیدا کردن لینک کانفیگ در یک متن (چسبانده‌ی کاربر، اشتراک، فایل لیست‌ها)
    public static class LinkText
    {
        // کروشه فقط دور آدرس IPv6 (…@[2a01::1]:443)؛ وگرنه لینک همان‌جا بریده می‌شد. قبل از اسم پروتکل حرفی نباشد: wss:// کانفیگ ss نیست
        private const string Allowed = @"[a-zA-Z0-9\-\._~:/\?#@!$&'()*+,;=%]";
        private const string Schemes = @"(?<![a-zA-Z0-9])(?:vmess|vless|ss|trojan|hysteria2?|hy2)://";
        public static readonly Regex Links = new($@"{Schemes}(?:{Allowed}+?@\[[0-9a-fA-F:.]+\])?{Allowed}+");
        private static readonly char[] Tail = { ')', ']', '}', '"', '\'', '`' };

        // لینک آن‌طور که در لیست‌ها شناخته می‌شود (ParseFile و حذف از لیست باید یکی حساب کنند)
        public static string Trim(string link) => link.Trim().TrimEnd(Tail);

        // متن چسبانده: اسم بعد از # تا آخر خط یا لینک بعدی، حتی با فاصله و فارسی و پرچم (خیلی کانال‌ها اسم را کدنشده می‌گذارند؛
        // قبلاً اسم همان‌جا بریده می‌شد). کدشده ذخیره می‌شود، پرانتز آخرش هم، تا Trim چیزی از آن کم نکند.
        private static readonly Regex Pasted = new($@"(?<link>{Schemes}(?:{Allowed}+?@\[[0-9a-fA-F:.]+\])?[a-zA-Z0-9\-\._~:/\?@!$&'()*+,;=%]+)(?:\#(?<name>(?:(?!{Schemes})[^\r\n])*))?");

        public static List<string> FromPaste(string text, out string rest)
        {
            var found = new List<string>();
            rest = Pasted.Replace(text, m =>
            {
                string link = Trim(m.Groups["link"].Value), name = m.Groups["name"].Value.Trim().TrimEnd('"', '`', ',');
                if (link.StartsWith("hy2://")) link = "hysteria2://" + link["hy2://".Length..];
                if (link.StartsWith("hysteria://")) return " ";   // نسخه‌ی ۱: موتور ندارد
                if (name.Length > 0) link += "#" + Encode(name);
                if (!found.Contains(link)) found.Add(link);
                return " ";
            });
            return found;
        }

        private static string Encode(string name)
        {
            var sb = new StringBuilder();
            foreach (var r in name.EnumerateRunes())
            {
                string s = r.ToString();
                if (r.IsAscii && (char.IsAsciiLetterOrDigit(s[0]) || "-._~%:@!$&*+,;=/?".Contains(s[0]))) sb.Append(s);
                else foreach (byte b in Encoding.UTF8.GetBytes(s)) sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
