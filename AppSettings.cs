using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ImeIndicator
{
    public enum IndicatorPositionMode { Center, TopCenter, BottomCenter, Custom }

    public sealed class AppSettings
    {
        // 배경만 적용 (1 = 불투명, 0 = 완전 투명). 글자는 항상 선명
        public double BackgroundOpacity { get; set; } = 0.75;
        public int BoxWidth { get; set; } = 440;
        public int BoxHeight { get; set; } = 192;
        public IndicatorPositionMode PositionMode { get; set; } = IndicatorPositionMode.Center;
        // Center 모드에서 화면 높이의 몇 %만큼 위로 올릴지 (음수면 아래로)
        public int VerticalOffsetPercent { get; set; } = 15;
        public int CustomX { get; set; } = 0;
        public int CustomY { get; set; } = 0;
        public int HoldDurationMs { get; set; } = 700;
        public string BackgroundColor { get; set; } = "#484A50";

        public Color GetBackColor()
        {
            try
            {
                var c = ColorTranslator.FromHtml(BackgroundColor);
                // 창 배경색은 불투명해야 하고, 빈 문자열은 Color.Empty가 됨
                if (!c.IsEmpty) return Color.FromArgb(c.R, c.G, c.B);
            }
            catch { }
            return Color.FromArgb(72, 74, 80);
        }

        [JsonIgnore]
        public static string SettingsFilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

        public static AppSettings LoadOrCreateDefault(AppSettings? fallback = null)
        {
            var opts = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            AppSettings s;
            string? json = null;
            try
            {
                if (File.Exists(SettingsFilePath)) json = File.ReadAllText(SettingsFilePath);
                s = json != null
                    ? (JsonSerializer.Deserialize<AppSettings>(json, opts) ?? new AppSettings())
                    : new AppSettings();
            }
            // 편집 중이거나 잘못 쓴 파일은 덮어쓰지 않음
            catch { return fallback ?? new AppSettings(); }
            s.ClampValues();
            // 내용이 달라질 때만 저장 (매번 저장하면 파일 감시가 무한 반복됨)
            if (json != JsonSerializer.Serialize(s, opts)) s.Save();
            return s;
        }

        public void Save()
        {
            ClampValues();
            var opts = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(this, opts));
        }

        public void ClampValues()
        {
            BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0.0, 1.0);
            BoxWidth = Math.Clamp(BoxWidth, 100, 1000);
            BoxHeight = Math.Clamp(BoxHeight, 50, 600);
            VerticalOffsetPercent = Math.Clamp(VerticalOffsetPercent, -45, 45);
            HoldDurationMs = Math.Clamp(HoldDurationMs, 100, 10000);
        }
    }
}