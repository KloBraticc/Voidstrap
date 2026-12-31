using System.Collections.Concurrent;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;

namespace Voidstrap.Utility;

internal static partial class WindowAudit
{
    private static void AuditAutoTranslate()
    {
        const string Language = "qaa";
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo store = typeof(TranslationService).GetMethod("Store", Hidden)!;
        MethodInfo translateNode = typeof(LiveLanguageRefresher).GetMethod("TranslateNode", Hidden)!;
        var cache = (ConcurrentDictionary<string, ConcurrentDictionary<string, string>>)
            typeof(TranslationService).GetField("_cache", Hidden)!.GetValue(null)!;
        ConcurrentDictionary<string, string> texts = new();
        string Store(string source, string translated) => (string)store.Invoke(null, [Language, texts, source, translated])!;

        bool autoTranslate = App.Settings.Prop.AutoTranslate;
        string language = App.Settings.Prop.AutoTranslateLanguage;
        try
        {
            App.Settings.Prop.AutoTranslate = false;
            string plain = Strings.Common_Cancel;
            string marked = "marked " + plain;
            Store(plain, marked);
            Store("Downloading {0}%", "marked {0}%");
            cache[Language] = texts;
            App.Settings.Prop.AutoTranslateLanguage = Language;
            App.Settings.Prop.AutoTranslate = true;
            ResourceProxy.Inject();
            string on = Strings.Common_Cancel;
            string english = Strings.ResourceManager.GetString("Common.Cancel", CultureInfo.InvariantCulture)!;

            TextBlock source = new() { Text = "Downloading 1%" };
            TextBlock live = new();
            live.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source });
            translateNode.Invoke(null, [live, true, Language]);
            string first = live.Text;
            source.Text = "Downloading 2%";
            translateNode.Invoke(null, [live, true, Language]);
            string second = live.Text;
            TextBlock edited = new();
            edited.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source, Mode = BindingMode.TwoWay });
            translateNode.Invoke(null, [edited, true, Language]);
            string data = source.Text;
            App.Settings.Prop.AutoTranslate = false;
            translateNode.Invoke(null, [live, false, ""]);

            Emit(
                on == marked && english != marked && Strings.Common_Cancel == plain
                    ? "auto translate audit: PASS, texts of the app follow the setting"
                    : $"auto translate audit: FAIL, the app shows {on}, then {Strings.Common_Cancel}"
            );
            Emit(
                data == "Downloading 2%" && edited.Text == data
                    ? "auto translate user data audit: PASS, a translation is never written back"
                    : $"auto translate user data audit: FAIL, the data became {data}"
            );
            Emit(
                first == "marked 1%" && second == "marked 2%" && live.Text == "Downloading 2%"
                    ? "auto translate live text audit: PASS, a translated text keeps following its source"
                    : $"auto translate live text audit: FAIL, {first}, {second}, {live.Text}"
            );
        }
        finally
        {
            cache.TryRemove(Language, out _);
            App.Settings.Prop.AutoTranslate = autoTranslate;
            App.Settings.Prop.AutoTranslateLanguage = language;
        }

        MethodInfo looksLikeName = typeof(TranslationService).GetMethod("LooksLikeName", Hidden)!;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] sent = [.. new[] { "#5B2EFF", "@user", home, "Saved in " + home, "Save changes" }
            .Where(text => !(bool)looksLikeName.Invoke(null, [text])!)];
        Emit(
            sent is ["Save changes"]
                ? "auto translate privacy audit: PASS, colors, names and folders stay on this computer"
                : "auto translate privacy audit: FAIL, sent " + sent.Length + " of 5"
        );

        string[] kept =
        [
            Store("Starting {product}...", "{Produkt} startet..."),
            Store("Images|*.png;*.jpg", "Bilder | * .png; *. Jpg"),
            Store("{0} of {1}", "{1} von {0}"),
            Store("{0} of {1} files", "{0} Dateien"),
        ];
        Emit(
            kept is ["{product} startet...", "Bilder |*.png;*.jpg", "{1} von {0}", "{0} of {1} files"]
                ? "auto translate placeholder audit: PASS, placeholders and file filters survive"
                : "auto translate placeholder audit: FAIL, " + string.Join(" / ", kept)
        );
    }
}
