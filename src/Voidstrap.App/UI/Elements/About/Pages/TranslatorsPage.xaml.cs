using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class TranslatorsPage : UiPage
{
    public sealed record TranslatorGroup(string Language, IReadOnlyList<string> Names)
    {
        public int Count => Names.Count;
    }

    private static readonly TranslatorGroup[] Groups =
    [
        new("Čeština", ["DanyCraftCZ", "filip55561", "Franklin_Surten", "imluk", "jasperholo", "letoek", "lunar", "nexpid", "noobkid4545", "radim776", "Rummyffff", "Vinittyy"]),
        new("Deutsch", ["Agent_Phoenix", "avoidr", "hcjohnsgd", "hxmbt", "kale123", "Marvin_Chu", "Nlx095", "nzxt_xll", "Ph1lwtf", "sxckqerz", "TEAM_LILA", "xDevoidx"]),
        new("Español", ["4Xisty", "adrigamer278yt", "Botkid", "casparrulo", "colocky", "D0N-B0T", "Dam20", "Dasp", "devyyxn", "elmichixd1234567890", "Ilayhlinda", "Ilushiouss", "ItzzExcel", "jayces.", "kroesufos", "LaiyLiod", "lyalekin", "NescafeCL", "NezumiDS", "NimuruDP", "purplemanta6754", "Sw7gger", "sxckqerz", "Syngio", "Urzy", "ZakaHaceCosas"]),
        new("Français", ["At0zDx", "Beezled", "built4aiming", "hahaloserz360", "K0ga", "l_ornoir", "Marcssebaa", "MommySernox", "Mugetsu4737", "owentempest8", "Subsical", "thatsirwaffles", "tyundrai", "Waza80", "yobye48", "Zeyroxrblx"]),
        new("Bahasa Indonesia", ["AriaP", "BeaconPower", "cavclyde", "e7leo", "hfzrk", "Linerly", "Merpglerp", "nabbyowo", "Nayottamaa", "niluhfitriani4", "rafaderren", "rifirsyad", "senzore", "SoudBlox", "User_425"]),
        new("Hrvatski", ["DipsiTheCreeper", "Koyroii", "Nemznja"]),
        new("Italiano", ["andreartificialwerewolf", "crow_zxcr", "devyyxn", "domenicoiacono", "hulabulaseop", "lord_moth", "loridori", "Lupo01", "Mishen", "Mogunars", "noocciolina", "pave08", "Seme_", "spectrumbruh", "the.silly.cat"]),
        new("Lietuvių", ["cr0000142", "Duexo", "jessethedev", "Vac31."]),
        new("Magyar", ["DynoPlays", "Elotomka", "xM4rk1"]),
        new("Polski", ["Eztaru", "lunar", "markontm", "my5q", "nemzik2137", "plexar"]),
        new("Português (Brasil)", ["anormalevis", "ErisvaldoBalbino", "G3xneric", "heronkil777-debug", "hnter", "issei_", "iyto.lk", "jhermesn", "JorgeDaPelada", "LwgoDev", "nunk7", "peke7374", "SeeF", "SnoowAce", "Snowzin1", "storm930", "toofastforboo", "VMOICE", "Ye4", "ZaPeZaPe"]),
        new("Română", ["Externalkinetics", "MonochromeAlex", "PlayerValley", "Smuki", "theflopperguy"]),
        new("Suomi", ["gelaxiz", "jes5", "Niko_", "retromaxwell", "SomePinglord", "xxsheepx"]),
        new("Filipino", ["alphjection", "ElectricPH", "faxixing", "FlaminDaPotato", "hankskyjames777", "holloweenowl", "Noblefrix", "pureyourself123", "Reyvenosaur", "RobiTheRobloxer", "shadow01148", "SilentBearPH", "skappa", "tgyt.random", "Wantonpres"]),
        new("Svenska", ["acevvxa", "Axellse", "CroppingFlea479", "FishySpelar", "PineappleSnackz", "simonixen", "thatgurkangurk"]),
        new("Tiếng Việt", ["alexking2068", "baterblx", "Elytronn", "fox810891", "ItsPoofy", "Limer1", "makayu203332", "MEx2/j7x6", "NguyenDat208", "PhucZu", "SomeRandomGuy175", "SonThanhVN", "teaanguyenn", "thanhphomgdep", "Veiiorra"]),
        new("Türkçe", ["canny19133", "cfors55", "drakfreddy", "enisify", "jayces.", "josephisticated", "Karan0", "kerimkerimmech", "nyatie", "PixelArmy", "plants8332", "r02", "siyamicik", "slideglide", "Wanwood", "ydboss"]),
        new("Українська", ["5070", "9zh", "andrey3569s", "DexterBloxxer", "Externalkinetics", "maksimvlad7"]),
        new("Български", ["GrafitNiki", "sidefrappe"]),
        new("Русский", ["3tcy", "andBroz", "AnonymousDudeLOL123", "aperna_of_the_ticks", "arsenijveselov77", "Art3mLapa", "cub-has-injected", "dallyuser", "Dr1mG", "Externalkinetics", "fxstyxx", "Gustodd4202", "harababura", "ImperialRhyme", "IStoleYourCheese", "jayshooze", "khat7", "kostyan", "Maks", "Naveandice", "niktoyou", "nurgament2", "poflexim", "Prob1rka", "Provo", "Quenevelly", "sally13249", "simmon8800", "Skylan031", "Spuffio", "StraiF", "StrayCatSimb", "TheSkout001", "trashers", "Voxel", "XonaShera", "Ziio123", "zor9na90000"]),
        new("العربية", ["busguesjshbahsj", "cq2i", "FarisAmgad", "Mehrath", "mostafagamingx1", "projectp774", "RoRed", "Sakupen", "streoic", "uvq18", "wyfast", "xyplexy", "Zida"]),
        new("ภาษาไทย", ["._bonus_.", "arthurwagon", "marc15772", "punnavice", "rachapol.pat", "Sem1z", "xAom"]),
        new("한국어", ["ADVI50R", "asd123456fghqwerty", "bacon1295", "hellta", "luz3n", "NightPlay", "NoUserName", "oprx64", "sk92376053", "Star_Moon", "swaggytendencies", "xsinew", "yuzegh"]),
        new("中文 (简体)", ["14TQD", "Aling00", "Clock", "crimarz", "edwardcole3715", "ERSN_CERROR", "Typel", "yuhaodatt"]),
        new("中文 (繁體)", ["14TQD", "DOM1Chan", "DXuwu", "ImLoadingUuU", "Kimina898", "kitzure", "superchuckhamsterlover"]),
        new("日本語", ["MintJapan", "mtmtyu", "pimeja7", "yixhuaa"]),
        new("فارسی", ["ahmadahmadi3312300", "Mvtbh", "sadrakalantari4", "VioletBrains"]),
        new("Nederlands", ["4Yuri", "Ardaniho", "Cosmix", "Flemish", "LeventGameing", "m.arefe69420", "Miwwzy", "pikminmario500", "Quickvision1", "smarttubed", "SwecII", "ydbossz", "yuzegh"]),
        new("Bahasa Melayu", ["CormacZ", "cyanpyxl", "ShdyDayz", "so1ehee", "Suchan96"]),
    ];

    public TranslatorsPage()
    {
        InitializeComponent();
        ApplyFilter(string.Empty);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter(SearchBox.Text);
    }

    private void ApplyFilter(string? query)
    {
        string text = query?.Trim() ?? string.Empty;
        List<TranslatorGroup> visible = text.Length == 0 ? [.. Groups] : [.. Groups.Select(group => Match(group, text)).OfType<TranslatorGroup>()];
        ItemsControl[] columns = [Column0, Column1, Column2, Column3];
        List<TranslatorGroup>[] buckets = [[], [], [], []];
        double total = visible.Sum(Weight);
        double target = total / columns.Length;
        double filled = 0;
        int index = 0;
        foreach (TranslatorGroup group in visible)
        {
            if (index < columns.Length - 1 && buckets[index].Count > 0 && filled + Weight(group) / 2 > target * (index + 1))
                index++;
            buckets[index].Add(group);
            filled += Weight(group);
        }
        for (int i = 0; i < columns.Length; i++)
            columns[i].ItemsSource = buckets[i];
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static double Weight(TranslatorGroup group) => group.Count + 2.5;

    private static TranslatorGroup? Match(TranslatorGroup group, string text)
    {
        if (group.Language.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            return group;
        string[] names = [.. group.Names.Where(name => name.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        return names.Length > 0 ? group with { Names = names } : null;
    }
}
