using System.Text;

namespace VpnClient.UI.Services;

/// <summary>
/// Преобразует код/название страны в эмодзи-флаг и читаемое отображение.
/// Двухбуквенные ISO-коды (DE, NL, ...) поддерживаются без таблицы;
/// для распространённых названий стран есть таблица псевдонимов (EN/RU/FR/DE).
/// </summary>
public static class CountryFlags
{
    public const string Globe = "🌐";

    private static readonly (string Code, string[] Names)[] KnownCountries =
    [
        ("DE", ["Germany", "Германия", "Allemagne", "Deutschland"]),
        ("NL", ["Netherlands", "Нидерланды", "Pays-Bas", "Niederlande", "Holland", "Голландия"]),
        ("US", ["United States", "США", "États-Unis", "Etats-Unis", "Vereinigte Staaten", "USA", "America", "Америка"]),
        ("GB", ["United Kingdom", "Великобритания", "Royaume-Uni", "Vereinigtes Königreich", "UK", "England", "Англия"]),
        ("FR", ["France", "Франция", "Frankreich"]),
        ("FI", ["Finland", "Финляндия", "Finlande", "Finnland"]),
        ("SE", ["Sweden", "Швеция", "Suède", "Sweden", "Schweden"]),
        ("NO", ["Norway", "Норвегия", "Norvège", "Norwegen"]),
        ("DK", ["Denmark", "Дания", "Danemark", "Dänemark"]),
        ("CH", ["Switzerland", "Швейцария", "Suisse", "Schweiz"]),
        ("AT", ["Austria", "Австрия", "Autriche", "Österreich"]),
        ("PL", ["Poland", "Польша", "Pologne", "Polen"]),
        ("CZ", ["Czechia", "Czech Republic", "Чехия", "Tchéquie", "Tschechien"]),
        ("RO", ["Romania", "Румыния", "Roumanie", "Rumänien"]),
        ("TR", ["Turkey", "Türkiye", "Турция", "Turquie", "Türkei"]),
        ("JP", ["Japan", "Япония", "Japon"]),
        ("SG", ["Singapore", "Сингапур", "Singapour", "Singapur"]),
        ("HK", ["Hong Kong", "Гонконг", "Hongkong"]),
        ("KR", ["South Korea", "Korea", "Южная Корея", "Corée du Sud", "Südkorea"]),
        ("CA", ["Canada", "Канада", "Kanada"]),
        ("BR", ["Brazil", "Бразилия", "Brésil", "Brasilien"]),
        ("AU", ["Australia", "Австралия", "Australie", "Australien"]),
        ("IN", ["India", "Индия", "Inde", "Indien"]),
        ("IT", ["Italy", "Италия", "Italie", "Italien"]),
        ("ES", ["Spain", "Испания", "Espagne", "Spanien"]),
        ("PT", ["Portugal", "Португалия"]),
        ("IE", ["Ireland", "Ирландия", "Irlande", "Irland"]),
        ("BE", ["Belgium", "Бельгия", "Belgique", "Belgien"]),
        ("LU", ["Luxembourg", "Люксембург", "Luxemburg"]),
        ("EE", ["Estonia", "Эстония", "Estonie", "Estland"]),
        ("LV", ["Latvia", "Латвия", "Lettonie", "Lettland"]),
        ("LT", ["Lithuania", "Литва", "Lituanie", "Litauen"]),
        ("UA", ["Ukraine", "Украина", "Ukraine"]),
        ("KZ", ["Kazakhstan", "Казахстан", "Kasachstan"]),
        ("AE", ["United Arab Emirates", "ОАЭ", "Émirats arabes unis", "Vereinigte Arabische Emirate", "UAE", "Emirates"]),
        ("IL", ["Israel", "Израиль", "Israël", "Israel"]),
        ("MX", ["Mexico", "Мексика", "Mexique", "Mexiko"]),
        ("AR", ["Argentina", "Аргентина", "Argentine", "Argentinien"]),
        ("ZA", ["South Africa", "ЮАР", "Afrique du Sud", "Südafrika"]),
        ("IS", ["Iceland", "Исландия", "Islande", "Island"]),
        ("MD", ["Moldova", "Молдова", "Moldavie", "Moldau"]),
        ("RS", ["Serbia", "Сербия", "Serbie", "Serbien"]),
        ("BG", ["Bulgaria", "Болгария", "Bulgarie", "Bulgarien"]),
        ("HU", ["Hungary", "Венгрия", "Hongrie", "Ungarn"]),
        ("SK", ["Slovakia", "Словакия", "Slovaquie", "Slowakei"]),
        ("GR", ["Greece", "Греция", "Grèce", "Griechenland"]),
        ("CY", ["Cyprus", "Кипр", "Chypre", "Zypern"]),
        ("CN", ["China", "Китай", "Chine", "China"]),
        ("ID", ["Indonesia", "Индонезия", "Indonésie", "Indonesien"]),
        ("MY", ["Malaysia", "Малайзия", "Malaisie", "Malaysia"]),
        ("TH", ["Thailand", "Таиланд", "Thaïlande", "Thailand"]),
        ("VN", ["Vietnam", "Вьетнам", "Viêt Nam", "Vietnam"]),
        ("PH", ["Philippines", "Филиппины", "Philippinen"]),
        ("NZ", ["New Zealand", "Новая Зеландия", "Nouvelle-Zélande", "Neuseeland"]),
        ("CL", ["Chile", "Чили", "Chili"]),
        ("CO", ["Colombia", "Колумбия", "Colombie", "Kolumbien"]),
        ("SA", ["Saudi Arabia", "Саудовская Аравия", "Arabie saoudite", "Saudi-Arabien"]),
        ("EG", ["Egypt", "Египет", "Égypte", "Ägypten"]),
        ("NG", ["Nigeria", "Нигерия", "Nigéria"]),
        ("KE", ["Kenya", "Кения", "Kenia"]),
        ("RU", ["Russia", "Russian Federation", "Россия", "Russie", "Russland", "俄罗斯"]),
        ("SC", ["Seychelles", "Сейшелы", "塞舌尔"]),
        ("AL", ["Albania", "Албания", "Albanie", "Albanien", "阿尔巴尼亚"]),
        ("AM", ["Armenia", "Армения", "Arménie", "Armenien", "亚美尼亚"]),
        ("AZ", ["Azerbaijan", "Азербайджан", "Azerbaïdjan", "Aserbaidschan", "阿塞拜疆"]),
        ("BD", ["Bangladesh", "Бангладеш", "孟加拉"]),
        ("BY", ["Belarus", "Беларусь", "Белоруссия", "Biélorussie", "Weißrussland", "白俄罗斯"]),
        ("BZ", ["Belize", "Белиз", "伯利兹"]),
        ("GE", ["Georgia", "Грузия", "Géorgie", "Georgien", "格鲁吉亚"]),
        ("HN", ["Honduras", "Гондурас", "宏都拉斯", "洪都拉斯"]),
        ("HR", ["Croatia", "Хорватия", "Croatie", "Kroatien", "克罗地亚"]),
        ("IQ", ["Iraq", "Ирак", "Irak", "伊拉克"]),
        ("IR", ["Iran", "Иран", "伊朗"]),
        ("KG", ["Kyrgyzstan", "Кыргызстан", "Киргизия", "Kirghizistan", "Kirgisistan", "吉尔吉斯斯坦"]),
        ("KH", ["Cambodia", "Камбоджа", "Cambodge", "Kambodscha", "柬埔寨"]),
        ("LK", ["Sri Lanka", "Шри-Ланка", "斯里兰卡"]),
    ];

    // Дополнительные локализованные названия для распознавания страны по отображаемому имени сервера.
    private static readonly (string Code, string[] Names)[] ExtraAliases =
    [
        ("US", ["美国", "美國", "États-Unis", "Etats-Unis"]),
        ("GB", ["英国", "英國", "Великобритания", "Англия"]),
        ("DE", ["德国", "德國", "Германия"]),
        ("FR", ["法国", "法國", "Франция"]),
        ("NL", ["荷兰", "荷蘭", "Нидерланды", "Голландия"]),
        ("IT", ["意大利", "義大利", "Италия"]),
        ("JP", ["日本", "Япония"]),
        ("SG", ["新加坡", "Сингапур"]),
        ("HK", ["香港", "Гонконг"]),
        ("KR", ["韩国", "韓國", "Корея", "Южная Корея"]),
        ("CA", ["加拿大", "Канада"]),
        ("TR", ["土耳其", "Турция"]),
        ("IN", ["印度", "Индия"]),
        ("AU", ["澳大利亚", "澳洲", "Австралия"]),
        ("BR", ["巴西", "Бразилия"]),
        ("ES", ["西班牙", "Испания"]),
        ("SE", ["瑞典", "Швеция"]),
        ("FI", ["芬兰", "芬蘭", "Финляндия"]),
        ("CH", ["瑞士", "Швейцария"]),
        ("PL", ["波兰", "波蘭", "Польша"]),
        ("UA", ["乌克兰", "烏克蘭", "Украина"]),
        ("AE", ["阿联酋", "阿聯酋", "ОАЭ"]),
        ("IL", ["以色列", "Израиль"]),
        ("TH", ["泰国", "泰國", "Таиланд"]),
        ("VN", ["越南", "Вьетнам"]),
        ("MY", ["马来西亚", "馬來西亞", "Малайзия"]),
        ("ID", ["印尼", "印度尼西亚", "Индонезия"]),
        ("PH", ["菲律宾", "菲律賓", "Филиппины"]),
        ("AR", ["阿根廷", "Аргентина"]),
        ("MX", ["墨西哥", "Мексика"]),
        ("ZA", ["南非", "ЮАР"]),
        ("RO", ["罗马尼亚", "羅馬尼亞", "Румыния"]),
        ("CZ", ["捷克", "Чехия"]),
        ("AT", ["奥地利", "奧地利", "Австрия"]),
        ("NO", ["挪威", "Норвегия"]),
        ("DK", ["丹麦", "丹麥", "Дания"]),
        ("IE", ["爱尔兰", "愛爾蘭", "Ирландия"]),
        ("BE", ["比利时", "比利時", "Бельгия"]),
        ("PT", ["葡萄牙", "Португалия"]),
        ("GR", ["希腊", "希臘", "Греция"]),
        ("HU", ["匈牙利", "Венгрия"]),
        ("BG", ["保加利亚", "保加利亞", "Болгария"]),
        ("RS", ["塞尔维亚", "塞爾維亞", "Сербия"]),
        ("KZ", ["哈萨克斯坦", "Казахстан"]),
        ("MD", ["摩尔多瓦", "Молдова"]),
        ("CY", ["塞浦路斯", "Кипр"]),
        ("IS", ["冰岛", "冰島", "Исландия"]),
        ("NZ", ["新西兰", "紐西蘭", "Новая Зеландия"]),
        ("CL", ["智利", "Чили"]),
        ("CO", ["哥伦比亚", "Колумбия"]),
        ("SA", ["沙特", "Саудовская Аравия"]),
        ("EG", ["埃及", "Египет"]),
        ("NG", ["尼日利亚", "Нигерия"]),
        ("KE", ["肯尼亚", "Кения"]),
        ("RU", ["俄罗斯", "俄羅斯"]),
        ("SC", ["塞舌尔", "塞席爾"]),
        ("AL", ["阿尔巴尼亚", "Албания"]),
        ("AM", ["亚美尼亚", "Армения"]),
        ("AZ", ["阿塞拜疆", "Азербайджан"]),
        ("BD", ["孟加拉", "Бангладеш"]),
        ("BY", ["白俄罗斯", "Беларусь"]),
        ("GE", ["格鲁吉亚", "Грузия"]),
        ("HR", ["克罗地亚", "Хорватия"]),
        ("IQ", ["伊拉克", "Ирак"]),
        ("IR", ["伊朗", "Иран"]),
        ("KG", ["吉尔吉斯斯坦", "Киргизия"]),
        ("KH", ["柬埔寨", "Камбоджа"]),
        ("LK", ["斯里兰卡", "Шри-Ланка"]),
    ];

    private static readonly Dictionary<string, string> NameToCode = BuildNameMap();

    public static string GetCountryCode(string? country)
    {
        var parsed = Parse(country);
        return parsed.Code;
    }

    public static string GetFlag(string? country)
    {
        var parsed = Parse(country);
        return parsed.Flag;
    }

    /// <summary>
    /// Определяет код страны по полю страны, а при его отсутствии — по отображаемому имени сервера
    /// (флаг-эмодзи, код в начале имени, английское/русское/французское/немецкое/китайское название).
    /// </summary>
    public static string ResolveCountryCode(string? country, string? displayName)
    {
        var parsed = Parse(country);
        if (parsed.Code.Length == 2)
        {
            return parsed.Code;
        }

        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return string.Empty;
        }

        if (TryReadFlagAtStart(name, out var flagCode, out _))
        {
            return flagCode;
        }

        var maxLength = Math.Min(name.Length, 20);
        for (var length = maxLength; length >= 2; length--)
        {
            if (!HasCountryPrefixBoundary(name, length))
            {
                continue;
            }

            if (NameToCode.TryGetValue(name[..length], out var known))
            {
                return known;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Граница после названия/кода страны: двухбуквенный код не должен срабатывать
    /// на обычных словах («Amsterdam» → AM, «Node» → NO), а английские названия — на словах вроде «Usable».
    /// </summary>
    private static bool HasCountryPrefixBoundary(string name, int length)
    {
        if (length >= name.Length)
        {
            return true;
        }

        var next = name[length];
        return length == 2 ? !char.IsLetter(next) : !char.IsAsciiLetter(next);
    }

    /// <summary>Читаемое отображение страны без эмодзи (код ISO или исходное значение).</summary>
    public static string GetDisplayText(string? country, string? displayName)
    {
        var code = ResolveCountryCode(country, displayName);
        if (code.Length == 2)
        {
            return code;
        }

        var trimmed = country?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? "—" : trimmed;
    }

    /// <summary>Флаг и название/код страны; для пустого значения — «🌐 —».</summary>
    public static string Format(string? country)
    {
        var trimmed = country?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return Globe + " —";
        }

        var parsed = Parse(trimmed);
        if (parsed.HasFlag)
        {
            return trimmed;
        }

        if (parsed.Code.Length == 0)
        {
            return Globe + " " + trimmed;
        }

        return parsed.Name.Length == 0 || string.Equals(parsed.Name, parsed.Code, StringComparison.OrdinalIgnoreCase)
            ? parsed.Flag + " " + parsed.Code
            : parsed.Flag + " " + parsed.Name;
    }

    private static (string Code, string Flag, string Name, bool HasFlag) Parse(string? country)
    {
        var trimmed = country?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return (string.Empty, Globe, string.Empty, false);
        }

        if (TryReadFlagAtStart(trimmed, out var flagCode, out var flagLength))
        {
            var rest = trimmed[flagLength..].Trim();
            return (flagCode, trimmed[..flagLength], rest, true);
        }

        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1]))
        {
            var code = trimmed.ToUpperInvariant();
            return (code, CodeToFlag(code), code, false);
        }

        if (NameToCode.TryGetValue(trimmed, out var known))
        {
            return (known, CodeToFlag(known), trimmed, false);
        }

        // Иногда страна приходит как "DE Germany" или "DE - Germany".
        if (trimmed.Length > 3 && char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1])
            && (trimmed[2] == ' ' || trimmed[2] == '-' || trimmed[2] == ':' || trimmed[2] == '|'))
        {
            var code = trimmed[..2].ToUpperInvariant();
            var rest = trimmed[3..].TrimStart(' ', '-', ':', '|').Trim();
            return (code, CodeToFlag(code), rest.Length == 0 ? code : rest, false);
        }

        return (string.Empty, Globe, trimmed, false);
    }

    private static bool TryReadFlagAtStart(string value, out string code, out int length)
    {
        code = string.Empty;
        length = 0;
        if (value.Length < 4)
        {
            return false;
        }

        var first = char.ConvertToUtf32(value, 0);
        if (!IsRegionalIndicator(first))
        {
            return false;
        }

        var secondIndex = char.IsSurrogatePair(value, 0) ? 2 : 1;
        if (secondIndex >= value.Length)
        {
            return false;
        }

        var second = char.ConvertToUtf32(value, secondIndex);
        if (!IsRegionalIndicator(second))
        {
            return false;
        }

        var builder = new StringBuilder(2);
        builder.Append((char)('A' + (first - 0x1F1E6)));
        builder.Append((char)('A' + (second - 0x1F1E6)));
        code = builder.ToString();
        length = secondIndex + (char.IsSurrogatePair(value, secondIndex) ? 2 : 1);
        return true;
    }

    private static bool IsRegionalIndicator(int codePoint) => codePoint is >= 0x1F1E6 and <= 0x1F1FF;

    private static string CodeToFlag(string code)
    {
        if (code.Length != 2 || !char.IsAsciiLetter(code[0]) || !char.IsAsciiLetter(code[1]))
        {
            return Globe;
        }

        var builder = new StringBuilder(4);
        builder.Append(char.ConvertFromUtf32(0x1F1E6 + (char.ToUpperInvariant(code[0]) - 'A')));
        builder.Append(char.ConvertFromUtf32(0x1F1E6 + (char.ToUpperInvariant(code[1]) - 'A')));
        return builder.ToString();
    }

    private static Dictionary<string, string> BuildNameMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, names) in KnownCountries)
        {
            map[code] = code;
            foreach (var name in names)
            {
                map[name] = code;
            }
        }

        foreach (var (code, names) in ExtraAliases)
        {
            map[code] = code;
            foreach (var name in names)
            {
                map[name] = code;
            }
        }

        return map;
    }
}
