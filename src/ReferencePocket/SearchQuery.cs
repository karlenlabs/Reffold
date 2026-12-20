using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ReferencePocket;

internal static partial class ReferenceSearch
{
    // One vocabulary for both sides of a search, including common inflections.
    private static readonly Dictionary<string,string> Synonyms = MakeDictionary();

    private static Dictionary<string,string> MakeDictionary()
    {
        string[] groups =
        [
            "плеер плеера плееры плееров плеере медиаплеер медиаплееры проигрыватель музыка музыкальный музыкальные музыкального музыкальное music player players",
            "настройки настройка настроек настройках параметры параметров settings preferences",
            "дашборд дашборды дашборда дашбордов dashboard dashboards аналитика analytics",
            "каталог каталоги каталога catalog магазин магазина магазины shop ecommerce",
            "сайт сайты сайта сайтов website websites site",
            "лендинг лендинги лендинга landing", "портфолио portfolio",
            "авторизация авторизации логин вход входа регистрация регистрации login signin signup",
            "банкинг банк банка банковский банковское финансы finance banking bank",
            "мессенджеры мессенджер чат чаты чата чатов chat chats messenger",
            "профиль профиля профили profile profiles", "подписки подписка подписку тарифы тариф pricing subscription",
            "календарь календари календаря расписание calendar schedule",
            "вертикальный вертикальные вертикальная вертикальное вертикальных portrait vertical",
            "горизонтальный горизонтальные горизонтальная горизонтальное горизонтальных landscape horizontal",
            "квадратный квадрат квадратные квадратная квадратное square",
            "темный dark темная темное темные темного темной темных темным темную",
            "светлый light светлая светлое светлые светлого светлой светлых светлым светлую",
            "смешанная смешанный смешанные mixed",
            "тема темы темой theme", "кнопка кнопки кнопок кнопку кнопками button buttons",
            "карточка карточки карточек cards card", "меню menu", "поиск поиска search",
            "сообщение сообщения messages", "пароль password", "навигация navigation",
            "красный red", "оранжевый orange", "желтый yellow", "зеленый green",
            "бирюзовый turquoise teal cyan", "синий blue голубой", "фиолетовый purple violet сиреневый",
            "розовый pink", "белый white", "серый grey gray", "черный black"
        ];
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var names = group.Split(' ');
            foreach (var name in names)
            {
                result[name] = names[0];
                if (name.EndsWith("ый") || name == "голубой")
                    foreach (var end in new[] {"ая","ое","ые","ых","ого","ой","ым","ыми","ую","ом","ому"})
                        result[name[..^2]+end] = names[0];
                if (name == "синий")
                    foreach (var form in new[] {"синяя","синее","синие","синих","синего","синей","синим","синими","синюю","синем"})
                        result[form] = names[0];
            }
        }
        return result;
    }


    [GeneratedRegex(@"\d+:\d+|[\p{L}\p{N}]+")]
    private static partial Regex QueryWords();

    internal static string[] Terms(string query)
    {
        var words = QueryWords().Matches(Normalize(query)).Select(m => m.Value).ToArray();
        var terms = words.Where(w => w is not ("с" or "и" or "в" or "на" or "для" or "with" or
            "интерфейс" or "интерфейса" or "экран" or "экрана" or "приложение" or "приложения" or
            "акцент" or "акцентами" or "акцентом")).ToArray();
        return terms.Length == 0 ? words : terms;
    }

    internal static string Index(ReferenceEntry entry)
    {
        var visual = entry.Visual;
        string colors = visual == null ? "" : string.Join(' ', visual.Palette.Select(VisualProfile.Family).Distinct());
        string data = Normalize(string.Join(' ', entry.Title, entry.Text, entry.Note, entry.Source,
            string.Join(' ', entry.Tags), string.Join(' ', entry.Collections ?? []), colors, visual?.Theme, entry.Orientation, VisualProfile.Ratio(entry.Width,entry.Height)));
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in Words().EnumerateMatches(data))
        {
            if (Synonyms.TryGetValue(data.Substring(match.Index, match.Length), out var key)) aliases.Add(key);
        }
        return data + "\n " + string.Join(' ', aliases) + " ";
    }

    internal static bool Matches(string index, string[] terms)
    {
        foreach (string term in terms)
        {
            if (Synonyms.TryGetValue(term, out var key))
            {
                if (!index.Contains($" {key} ", StringComparison.Ordinal)) return false;
            }
            else if (!index.Contains(term, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    public static bool Matches(ReferenceEntry entry, string query, string? category) =>
        (category == null || entry.EffectiveCategory == category) && Matches(Index(entry), Terms(query));
}
