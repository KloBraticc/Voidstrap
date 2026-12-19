using System.IO.Compression;
using System.Windows;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.About.Pages;

public partial class LicensesPage : UiPage
{
    public sealed record Project(string Name, string License, string Url);

    public sealed record Notice(string Title, string Detail, string[] Lines, bool Inventory = false);

    private static readonly Project[] Projects =
    [
        new("Voidstrap", "GPL3", "https://github.com/KloBraticc/Voidstrap/blob/main/LICENSE"),
        new("WPF-UI", "MIT", "https://github.com/lepoco/wpfui/blob/main/LICENSE"),
        new("ShellLink", "MIT", "https://github.com/securifybv/ShellLink/blob/master/LICENSE.txt"),
        new("DiscordRPC", "MIT", "https://github.com/Lachee/discord-rpc-csharp/blob/master/LICENSE"),
        new("Roblox Studio Mod Manager", "MIT", "https://github.com/MaximumADHD/Roblox-Studio-Mod-Manager/blob/main/LICENSE"),
        new("SharpZipLib", "MIT", "https://github.com/icsharpcode/SharpZipLib/blob/master/LICENSE.txt"),
        new("Markdig", "BSD2", "https://github.com/xoofx/markdig/blob/main/license.txt"),
        new("Jint", "BSD2", "https://github.com/sebastienros/jint/blob/main/LICENSE.txt"),
        new("Sucrase", "MIT", "https://github.com/alangpierce/sucrase/blob/main/LICENSE"),
        new("ts-interface-checker", "Apache", "https://github.com/gristlabs/ts-interface-checker/blob/master/LICENSE"),
        new("lines-and-columns", "MIT", "https://github.com/eventualbuddha/lines-and-columns/blob/main/LICENSE"),
        new("@jridgewell/sourcemaps", "MIT", "https://github.com/jridgewell/sourcemaps/blob/main/LICENSE"),
        new("AvalonEdit", "MIT", "https://github.com/icsharpcode/AvalonEdit/blob/master/LICENSE"),
        new("SharpDX", "MIT", "https://github.com/sharpdx/SharpDX/blob/master/LICENSE"),
        new("NVIDIA Profile Inspector", "MIT", "https://github.com/Orbmu2k/nvidiaProfileInspector/blob/master/LICENSE.txt"),
        new("Newtonsoft.Json", "MIT", "https://github.com/JamesNK/Newtonsoft.Json/blob/master/LICENSE.md"),
        new("Bibata Cursor", "GPL3", "https://github.com/ful1e5/Bibata_Cursor/blob/v2.0.7/LICENSE"),
        new("Twemoji Mozilla", "CC BY 4.0", "https://github.com/mozilla/twemoji-colr/blob/master/LICENSE.md"),
    ];

    private static Task<List<Notice>>? _notices;

    public LicensesPage()
    {
        InitializeComponent();
        ProjectRows.ItemsSource = Projects;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "LicensesPage::OnLoaded";

        Loaded -= OnLoaded;
        try
        {
            _notices ??= Task.Run(ReadNotices);
            List<Notice> notices = await _notices;
            NoticeRows.ItemsSource = notices;
            NoticesCard.Visibility = notices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NoticesStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _notices = null;
            App.Logger.WriteException(LOG_IDENT, ex);
            NoticesStatus.Visibility = Visibility.Collapsed;
            NoticesFailed.Visibility = Visibility.Visible;
        }
    }

    private void OnProjectClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string url)
            Utilities.OpenWebLink(url);
    }

    private void OnNoticeClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Notice notice)
            return;
        DetailTitle.Text = notice.Inventory ? Strings.About_Licenses_Inventory_Title : notice.Title.Length == 0 ? Strings.Ui_Misc3_ThirdPartyNotices : notice.Title;
        DetailLines.ItemsSource = notice.Lines;
        ListView.Visibility = Visibility.Collapsed;
        DetailView.Visibility = Visibility.Visible;
        if (notice.Lines.Length > 0)
            DetailLines.ScrollIntoView(notice.Lines[0]);
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        DetailView.Visibility = Visibility.Collapsed;
        DetailLines.ItemsSource = null;
        ListView.Visibility = Visibility.Visible;
    }

    private static List<Notice> ReadNotices()
    {
        Stream? compressed = typeof(LicensesPage).Assembly.GetManifestResourceStream("Voidstrap.Licenses.Notices.br");
        using Stream stream = compressed is not null
            ? new BrotliStream(compressed, CompressionMode.Decompress)
            : typeof(LicensesPage).Assembly.GetManifestResourceStream("Voidstrap.Licenses.Notices")
            ?? throw new InvalidOperationException("The bundled license notices are missing.");
        using StreamReader reader = new(stream);
        List<string> lines = [];
        while (reader.ReadLine() is string line)
            lines.Add(line);

        List<Notice> notices = [];
        int components = lines.FindIndex(line => line.StartsWith("## Components", StringComparison.Ordinal));
        int texts = lines.FindIndex(line => line.StartsWith("## Full license texts", StringComparison.Ordinal));
        if (components >= 0)
        {
            int end = texts > components ? texts : lines.Count;
            notices.Add(new Notice(string.Empty, string.Empty, [.. lines.GetRange(components + 1, end - components - 1)], true));
        }

        if (texts < 0)
            return notices;

        int start = -1;
        for (int index = texts; index <= lines.Count; index++)
        {
            bool boundary = index == lines.Count || lines[index].StartsWith("### ", StringComparison.Ordinal);
            if (!boundary)
                continue;
            if (start >= 0)
                notices.Add(CreateNotice(lines, start + 1, index));
            start = index;
        }
        return notices;
    }

    private static Notice CreateNotice(List<string> lines, int from, int to)
    {
        string title = string.Empty;
        string detail = string.Empty;
        int body = from;
        for (int index = from; index < to; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0)
                continue;
            if (title.Length == 0)
            {
                title = line;
                body = index + 1;
                continue;
            }
            if (line.StartsWith("Origin:", StringComparison.Ordinal))
            {
                detail = line["Origin:".Length..].Trim();
                body = index + 1;
            }
            break;
        }
        while (body < to && lines[body].Trim().Length == 0)
            body++;
        return new Notice(title, detail, [.. lines.GetRange(body, Math.Max(0, to - body))]);
    }
}
