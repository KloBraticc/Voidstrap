using System.Windows;
using System.Windows.Controls;
using Voidstrap.Integrations;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class TransactionsPage : UiPage
    {
        public sealed record TransactionRow(string Title, string Meta, string AmountText, int Sign, string Tooltip);

        private const int MaxEntries = 500;

        private readonly SavedAccount _account;

        private static readonly TimeSpan SummaryCacheLifetime = TimeSpan.FromMinutes(2);

        private readonly Dictionary<string, (RobloxTransactionSummary Summary, DateTime FetchedUtc)> _summaryCache = new();

        private CancellationTokenSource? _loadCts;

        public TransactionsPage(SavedAccount account)
        {
            _account = account;
            InitializeComponent();
            AccountText.Text = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName;
            HandleText.Text = string.IsNullOrWhiteSpace(account.Username) ? Strings.Transactions_Subtitle : "@" + account.Username + "  ·  " + Strings.Transactions_Subtitle;
            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            _ = LoadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            CancelLoad();
            SetBusy(false);
        }

        private void CancelLoad()
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = null;
        }

        private async Task LoadAsync(bool force = false)
        {
            const string LOG_IDENT = "TransactionsPage::LoadAsync";
            CancelLoad();
            CancellationTokenSource source = new();
            _loadCts = source;
            CancellationToken token = source.Token;
            string type = SelectedTag(TypeBox, "Purchase");
            string range = SelectedTag(RangeBox, "Month");
            DateTime cutoff = DateTime.UtcNow - range switch
            {
                "Day" => TimeSpan.FromDays(1),
                "Week" => TimeSpan.FromDays(7),
                "Year" => TimeSpan.FromDays(365),
                _ => TimeSpan.FromDays(30),
            };

            ShowStatus(null);
            ShowSummary(null, true);
            ShowHistory([], false);
            EmptyText.Visibility = Visibility.Collapsed;
            SetBusy(true);
            try
            {
                string? cookie = _account.UserId > 0 ? SavedAccounts.ReadCurrentCookie(_account) : null;
                if (force)
                    _summaryCache.Clear();
                Task<RobloxTransactionResult<RobloxTransactionSummary>> summaryTask =
                    _summaryCache.TryGetValue(range, out var cached) && DateTime.UtcNow - cached.FetchedUtc < SummaryCacheLifetime
                        ? Task.FromResult(new RobloxTransactionResult<RobloxTransactionSummary>(RobloxTransactionStatus.Ok, cached.Summary))
                        : RobloxTransactions.GetSummaryAsync(_account.UserId, cookie, range, token);
                Task<(List<RobloxTransactionEntry> Entries, bool Capped, RobloxTransactionStatus Status)> feedTask = LoadFeedAsync(cookie, type, cutoff, token);
                RobloxTransactionResult<RobloxTransactionSummary> summary = await summaryTask;
                (List<RobloxTransactionEntry> entries, bool capped, RobloxTransactionStatus feedStatus) = await feedTask;
                if (token.IsCancellationRequested)
                    return;
                if (summary.Ok)
                    _summaryCache[range] = (summary.Value!, DateTime.UtcNow);
                ShowSummary(summary.Value, summary.Ok);
                ShowHistory(entries, capped);
                RobloxTransactionStatus failure = feedStatus != RobloxTransactionStatus.Ok ? feedStatus : summary.Status;
                if (failure != RobloxTransactionStatus.Ok)
                    ShowStatus(failure);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                if (!token.IsCancellationRequested)
                    ShowStatus(RobloxTransactionStatus.Failed);
            }
            finally
            {
                if (ReferenceEquals(_loadCts, source))
                {
                    _loadCts = null;
                    source.Dispose();
                    SetBusy(false);
                }
            }
        }

        private async Task<(List<RobloxTransactionEntry>, bool, RobloxTransactionStatus)> LoadFeedAsync(string? cookie, string type, DateTime cutoff, CancellationToken token)
        {
            List<RobloxTransactionEntry> entries = new();
            string? cursor = null;
            do
            {
                RobloxTransactionResult<RobloxTransactionFeed> page = await RobloxTransactions.GetFeedAsync(_account.UserId, cookie, type, cursor, token);
                if (!page.Ok)
                    return (entries, false, page.Status);
                foreach (RobloxTransactionEntry entry in page.Value!.Entries)
                {
                    if (entry.CreatedUtc < cutoff)
                        return (entries, false, RobloxTransactionStatus.Ok);
                    if (entries.Count >= MaxEntries)
                        return (entries, true, RobloxTransactionStatus.Ok);
                    entries.Add(entry);
                }
                cursor = page.Value.NextCursor;
            }
            while (cursor != null);
            return (entries, false, RobloxTransactionStatus.Ok);
        }

        private void ShowSummary(RobloxTransactionSummary? summary, bool available)
        {
            string empty = available ? "0" : Strings.Common_NotAvailable;
            IncomingText.Text = summary == null ? empty : FormatRobux(summary.Incoming);
            OutgoingText.Text = summary == null ? empty : FormatRobux(-summary.Outgoing);
            PendingText.Text = summary == null ? empty : summary.Pending.ToString("N0", CultureInfo.CurrentCulture);
            IncomingText.SetResourceReference(TextBlock.ForegroundProperty, summary is { Incoming: > 0 } ? "SystemFillColorSuccessBrush" : "TextFillColorPrimaryBrush");
            OutgoingText.SetResourceReference(TextBlock.ForegroundProperty, summary is { Outgoing: > 0 } ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush");
        }

        private void ShowHistory(List<RobloxTransactionEntry> entries, bool capped)
        {
            HistoryList.ItemsSource = entries.Select(BuildRow).ToList();
            HistorySubtitle.Text = entries.Count == 0 ? string.Empty : string.Format(Strings.Transactions_History_Count, entries.Count);
            EmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            CappedText.Visibility = capped ? Visibility.Visible : Visibility.Collapsed;
            if (capped)
                CappedText.Text = string.Format(Strings.Transactions_History_Capped, MaxEntries);
        }

        private static TransactionRow BuildRow(RobloxTransactionEntry entry)
        {
            string type = TypeLabel(entry.Type);
            string title = entry.Name.Length > 0 ? entry.Name : type.Length > 0 ? type : Strings.Common_NotAvailable;
            string when = entry.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            List<string> meta = [when];
            if (entry.AgentName.Length > 0)
                meta.Add(entry.AgentName);
            if (entry.Pending)
                meta.Add(Strings.Transactions_History_Pending);
            string metaText = string.Join("  ·  ", meta);
            string amount = FormatRobux(entry.Amount);
            return new TransactionRow(title, metaText, amount, Math.Sign(entry.Amount), title + "\n" + (type.Length > 0 ? type + "  ·  " : string.Empty) + metaText + "\n" + amount);
        }

        private static string TypeLabel(string type) =>
            type switch
            {
                "Purchase" => Strings.Transactions_Type_Purchase,
                "Sale" => Strings.Transactions_Type_Sale,
                "CurrencyPurchase" => Strings.Transactions_Type_CurrencyPurchase,
                "GroupPayout" => Strings.Transactions_Type_GroupPayout,
                "PremiumStipend" => Strings.Transactions_Type_PremiumStipend,
                "PremiumPayout" => Strings.Transactions_Type_PremiumPayout,
                "RobuxTransfer" => Strings.Transactions_Type_RobuxTransfer,
                "Trade" or "TradeRobux" => Strings.Transactions_Type_Trade,
                "DevEx" => Strings.Transactions_Type_Devex,
                "AffiliateSale" => Strings.Transactions_Type_AffiliateSale,
                "EngagementPayout" => Strings.Transactions_Type_EngagementPayout,
                "GroupEngagementPayout" => Strings.Transactions_Type_GroupEngagementPayout,
                "Commission" => Strings.Transactions_Type_Commission,
                "AdSpend" => Strings.Transactions_Type_AdSpend,
                "Refund" => Strings.Transactions_Type_Refund,
                _ => type,
            };

        private static string FormatRobux(long amount) =>
            (amount > 0 ? "+" : string.Empty) + amount.ToString("N0", CultureInfo.CurrentCulture);

        private static string SelectedTag(ComboBox box, string fallback) =>
            box.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : fallback;

        private void ShowStatus(RobloxTransactionStatus? status)
        {
            if (status == null)
            {
                StatusBar.IsOpen = false;
                StatusBar.Visibility = Visibility.Collapsed;
                return;
            }
            StatusBar.Severity = status == RobloxTransactionStatus.Unauthorized ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
            StatusBar.Message = status switch
            {
                RobloxTransactionStatus.NoLogin => Strings.Transactions_Error_Login,
                RobloxTransactionStatus.Unauthorized => Strings.Transactions_Error_Unauthorized,
                RobloxTransactionStatus.RateLimited => Strings.Transactions_Error_RateLimit,
                _ => Strings.Transactions_Error_Failed,
            };
            StatusBar.IsOpen = true;
            StatusBar.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            LoadingRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            RefreshButton.IsEnabled = !busy;
        }

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
                _ = LoadAsync();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadAsync(true);
        }

        private void OpenWeb_Click(object sender, RoutedEventArgs e)
        {
            Utilities.OpenWebLink("https://www.roblox.com/transactions");
        }
    }
}
