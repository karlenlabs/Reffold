using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace ReferencePocket;

internal static partial class ReferenceAnalysis
{
    private static readonly (string Category, string Tag, string[] Clues)[] Categories =
    [
        ("Медиаплееры", "плеер", ["recently played", "now playing", "up next", "playlist", "playlists", "плейлист", "воспроизведение", "прослушивания", "альбом", "плеер"]),
        ("Настройки", "настройки", ["settings", "preferences", "appearance", "shortcuts", "настройки", "параметры", "внешний вид"]),
        ("Дашборды", "дашборд", ["dashboard", "analytics", "team activity", "analytics overview", "дашборд", "аналитика", "отчёты", "метрики"]),
        ("Каталоги", "каталог", ["add to cart", "checkout", "shop now", "add to bag", "каталог", "корзина", "в корзину", "оформить заказ"]),
        ("Сайты", "сайт", ["contact us", "about us", "selected work", "портфолио", "наши работы", "о компании", "оставить заявку"]),
        ("Авторизация", "вход", ["sign in", "log in", "login", "sign up", "forgot password", "password", "войти", "пароль", "регистрация", "забыли пароль"]),
        ("Банкинг", "финансы", ["account balance", "transactions", "transfer money", "card number", "баланс", "переводы", "счета", "транзакции", "платежи"]),
        ("Мессенджеры", "чат", ["messages", "chats", "type a message", "new chat", "сообщения", "чаты", "новый чат", "написать сообщение"]),
        ("Профиль", "профиль", ["edit profile", "followers", "following", "подписчики", "подписки", "редактировать профиль"]),
        ("Подписки", "тарифы", ["pricing", "choose a plan", "monthly", "annually", "free trial", "тарифы", "пробный период", "в месяц", "в год"]),
        ("Календари", "календарь", ["calendar", "schedule", "new event", "add event", "календарь", "расписание", "новое событие", "добавить событие"])
    ];

    internal static System.Collections.Generic.IEnumerable<string> CategoryNames => Categories.Select(rule => rule.Category);

    internal readonly record struct Result(string Category, string[] Tags, string Text, AnalysisState State, VisualProfile? Visual = null)
    {
        public ReferenceEntry Merge(ReferenceEntry entry) => entry with
        {
            Category = Category.Length > 0 || (State == AnalysisState.Ready && Text.Length > 0) ? Category : entry.Category,
            AutoTags = Visual == null ? entry.AutoTags : Tags,
            Text = State == AnalysisState.Ready ? Text : entry.Text,
            Analysis = State,
            Visual = Visual ?? entry.Visual
        };
    }

    public static async Task<Result> AnalyzeAsync(string path, string thumbnail, ReferenceEntry? existing = null, bool reuseText = false)
    {
        var image = ImageCodec.AnalysisImage(path, thumbnail);
        var visual = VisualProfile.Analyze(image);
        if (reuseText && existing != null)
            return Describe(visual, existing.Text, existing.Analysis, existing);

        var state = AnalysisState.Ready;
        var text = "";
        try
        {
            var ocr = await RecognizeAsync(path).ConfigureAwait(false);
            if (ocr is null) state = AnalysisState.NoLanguage;
            else text = ocr;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            AppErrors.Record(ex);
            state = AnalysisState.Failed;
        }

        if (state != AnalysisState.Ready && existing != null) text = existing.Text;
        return Describe(visual, text, state, existing);
    }

    internal static Result Describe(VisualProfile visual, string text, AnalysisState state, ReferenceEntry? existing = null)
    {
        var tags = new List<string>();
        if (visual.Theme.Length > 0) tags.Add(visual.Theme);
        if (visual.Accent is int accent) tags.Add(VisualProfile.Family(accent));
        else if (visual.Palette.Length > 0) tags.Add(VisualProfile.Family(visual.Palette[0]));
        if (existing != null) tags.Add(VisualProfile.Orientation(existing.Width, existing.Height));
        var normalized = ReferenceSearch.Normalize(text);
        var clues = ReferenceSearch.Words().Matches(normalized).Select(m => m.Value).ToArray();
        var tokens = new HashSet<string>(clues);
        var sentence = " " + string.Join(' ', clues) + " ";
        var ranked = Categories.Select(rule => (rule.Category, rule.Tag,
            Score: rule.Clues.Sum(clue => Weight(ReferenceSearch.Normalize(clue)))))
            .OrderByDescending(rule => rule.Score).ToArray();
        var winner = ranked[0];
        var category = winner.Score >= 2 && winner.Score > ranked[1].Score ? winner.Category : "";
        if (category.Length > 0) tags.Insert(0, winner.Tag);
        return new(category, tags.Distinct().ToArray(), text, state, visual);

        int Weight(string clue)
        {
            if (clue.Contains(' ')) return sentence.Contains($" {clue} ", StringComparison.Ordinal) ? 3 : 0;
            if (!tokens.Contains(clue)) return 0;
            return clue is "password" or "пароль" or "войти" or "баланс" or "счета" or "подписки" or
                "followers" or "following" or "monthly" or "annually" or "сообщения" or "messages" or
                "appearance" or "метрики" or "корзина" or "schedule" ? 1 : 2;
        }
    }

    internal static async Task<string?> RecognizeAsync(string path, System.Windows.Int32Rect? region = null)
    {
        var engines = new[] { "ru", "en" }
            .Select(tag => OcrEngine.TryCreateFromLanguage(new Language(tag)))
            .OfType<OcrEngine>().ToList();
        if (engines.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } profile) engines.Add(profile);
        if (engines.Count == 0) return null;

        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var longestSide = region is { } crop ? Math.Max(crop.Width,crop.Height) :
            Math.Max((double)decoder.PixelWidth, decoder.PixelHeight);
        var scale = Math.Min(1, OcrEngine.MaxImageDimension / longestSide);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Floor(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Floor(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        // WinRT applies scaling before cropping. Small regions keep the source resolution.
        if (region is { } box)
        {
            uint x = Math.Min(transform.ScaledWidth - 1, (uint)(box.X * scale));
            uint y = Math.Min(transform.ScaledHeight - 1, (uint)(box.Y * scale));
            transform.Bounds = new BitmapBounds
            {
                X = x, Y = y,
                Width = Math.Min(transform.ScaledWidth - x, Math.Max(1, (uint)(box.Width * scale))),
                Height = Math.Min(transform.ScaledHeight - y, Math.Max(1, (uint)(box.Height * scale)))
            };
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var lines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var engine in engines)
        {
            var result = await engine.RecognizeAsync(bitmap);
            foreach (var line in result.Lines)
                if (!string.IsNullOrWhiteSpace(line.Text)) lines.Add(line.Text);
        }
        return string.Join('\n', lines);
    }

}
