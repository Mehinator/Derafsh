using System.Text.Json;

namespace Derafsh.Client
{
    // شماره‌ی نسخه، با نسخه‌های آزمایشی: تگ v1.19.0-beta.2 یعنی دومین آزمایشیِ ۱.۱۹.۰؛ نسخه‌ی نهایی (v1.19.0) از همه‌ی آزمایشی‌هایش
    // تازه‌تر است، پس کسی که آزمایشی دارد خود نسخه‌ی نهایی را هم می‌گیرد. توی فایل برنامه، رقم چهارم AssemblyVersion شماره‌ی آزمایشی است
    // (csproj: DerafshBeta، که release.yml از روی تگ می‌دهد) و ۰ یعنی نسخه‌ی نهایی.
    public readonly record struct AppVersion(Version Number, int Beta) : IComparable<AppVersion>
    {
        public static AppVersion Current { get; } = FromAssembly(typeof(AppVersion).Assembly.GetName().Version);

        public static AppVersion FromAssembly(Version? v) =>
            v == null ? new(new Version(0, 0, 0), 0) : new(new Version(v.Major, v.Minor, Math.Max(0, v.Build)), Math.Max(0, v.Revision));

        public static bool TryParse(string? tag, out AppVersion version)
        {
            version = default;
            string[] parts = (tag ?? "").Trim().TrimStart('v', 'V').Split("-beta.");
            if (parts.Length > 2 || !Version.TryParse(parts[0], out var n)) return false;
            int beta = 0;
            if (parts.Length == 2 && (!int.TryParse(parts[1], out beta) || beta <= 0)) return false;
            version = new(new Version(n.Major, n.Minor, Math.Max(0, n.Build)), beta);
            return true;
        }

        public int CompareTo(AppVersion other) =>
            Number.CompareTo(other.Number) is var c and not 0 ? c : (Beta == 0 ? int.MaxValue : Beta).CompareTo(other.Beta == 0 ? int.MaxValue : other.Beta);

        public override string ToString() => Beta == 0 ? Number.ToString(3) : $"{Number.ToString(3)} (آزمایشی {Beta})";

        // تازه‌ترین نسخه در جواب گیت‌هاب: یک ریلیز (‎/releases/latest) یا فهرست ریلیزها که آزمایشی‌ها هم توش هستن (‎/releases)
        public static JsonElement? Newest(JsonElement root, out AppVersion version)
        {
            version = default;
            JsonElement? best = null;
            foreach (var r in root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root })
            {
                if (r.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                if (!r.TryGetProperty("tag_name", out var tag) || !TryParse(tag.GetString(), out var v)) continue;
                if (best != null && v.CompareTo(version) <= 0) continue;
                best = r;
                version = v;
            }
            return best;
        }
    }
}
