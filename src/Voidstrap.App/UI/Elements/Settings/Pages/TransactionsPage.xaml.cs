using System.Windows;
using System.Windows.Controls;
using Voidstrap.Integrations;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class TransactionsPage : UiPage
    {
        private const int MaxEntries = 500;

        private readonly SavedAccount _account;

        private readonly List<RobloxTransactionEntry> _entries = new();

        private CancellationTokenSource? _summaryCts;

        private CancellationTokenSource? _feedCts;

        private string? _cursor;

        private string _type = "Purchase";

        private string _range = "Month";

        private bool _released;

        private int _busy;

        private string? _summaryError;

        private InfoBarSeverity _summaryErrorSeverity;

        private string? _feedError;

        private InfoBarSeverity _feedErrorSeverity;

        public TransactionsPage(SavedAccount account)
        {
            _account = account;
            InitializeComponent();
            AccountText.Text = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName;
            HandleText.Text = string.IsNullOrWhiteSpace(account.Username) ? string.Empty : "@" + account.Username;
            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;
        }

        public void Release()
        {
            if (_released)
                return;
            _released = true;
            _summaryCts?.Cancel();
            _feedCts?.Cancel();
            _summaryCts?.Dispose();
            _feedCts?.Dispose();
            _summaryCts = null;
            _feedCts = null;
            Loaded -= OnPageLoaded;
            Unloaded -= OnPageUnloaded;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            if (_released)
                return;
            _ = ReloadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            _summaryCts?.Cancel();
            _feedCts?.Cancel();
            LoadingRing.Visibility = Visibility.Collapsed;
            RefreshButton.IsEnabled = true;
        }

        private async Task ReloadAsync()
        {
            const string LOG_IDENT = "TransactionsPage::ReloadAsync";
            if (_released)
                return;
            _summaryError = null;
            _feedError = null;
            ShowStatus(null);
            _entries.Clear();
            _cursor = null;
            RenderHistory();
            ResetSummary();
            try
            {
                await Task.WhenAll(LoadSummaryAsync(), LoadFeedPageAsync(false));
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The transactions page could not be refreshed: " + ex.Message);
            }
        }

        private async Task LoadSummaryAsync()
        {
            const string LOG_IDENT = "TransactionsPage::LoadSummaryAsync";
            _summaryCts?.Cancel();
            if (_account.UserId <= 0)
            {
                ApplySummaryFailure(RobloxTransactionStatus.NoLogin);
                return;
            }
            string? cookie = SavedAccounts.ReadCurrentCookie(_account);
            if (string.IsNullOrEmpty(cookie))
            {
                ApplySummaryFailure(RobloxTransactionStatus.NoLogin);
                return;
            }
            CancellationTokenSource source = new();
            _summaryCts = source;
            SetBusy(true);
            try
            {
                RobloxTransactionResult<RobloxTransactionSummary> result = await RobloxTransactions.GetSummaryAsync(
                    _account.UserId,
                    cookie,
                    _range,
                    source.Token
                );
                if (source.IsCancellationRequested || _released)
                    return;
                if (!result.Ok || result.Value == null)
                {
                    ApplySummaryFailure(result.Status);
                    return;
                }
                ApplySummary(result.Value);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The Robux totals could not be loaded: " + ex.Message);
                if (!source.IsCancellationRequested && !_released)
                    ApplySummaryFailure(RobloxTransactionStatus.Failed);
            }
            finally
            {
                if (ReferenceEquals(_summaryCts, source))
                    _summaryCts = null;
                source.Dispose();
                SetBusy(false);
            }
        }

        private async Task LoadFeedPageAsync(bool append)
        {
            const string LOG_IDENT = "TransactionsPage::LoadFeedPageAsync";
            _feedCts?.Cancel();
            if (_account.UserId <= 0)
            {
                ApplyFeedFailure(RobloxTransactionStatus.NoLogin, append);
                return;
            }
            string? cookie = SavedAccounts.ReadCurrentCookie(_account);
            if (string.IsNullOrEmpty(cookie))
            {
                ApplyFeedFailure(RobloxTransactionStatus.NoLogin, append);
                return;
            }
            string? cursor = append ? _cursor : null;
            CancellationTokenSource source = new();
            _feedCts = source;
            SetBusy(true);
            try
            {
                RobloxTransactionResult<RobloxTransactionFeed> result = await RobloxTransactions.GetFeedAsync(
                    _account.UserId,
                    cookie,
                    _type,
                    cursor,
                    source.Token
                );
                if (source.IsCancellationRequested || _released)
                    return;
                if (!result.Ok || result.Value == null)
                {
                    ApplyFeedFailure(result.Status, append);
                    return;
                }
                if (!append)
                    _entries.Clear();
                foreach (RobloxTransactionEntry entry in result.Value.Entries)
                {
                    if (_entries.Count >= MaxEntries)
                        break;
                    _entries.Add(entry);
                }
                _cursor = result.Value.NextCursor;
                RenderHistory();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The transaction history could not be loaded: " + ex.Message);
                if (!source.IsCancellationRequested && !_released)
                    ApplyFeedFailure(RobloxTransactionStatus.Failed, append);
            }
            finally
            {
                if (ReferenceEquals(_feedCts, source))
                    _feedCts = null;
                source.Dispose();
                SetBusy(false);
            }
        }

        private void ApplyFeedFailure(RobloxTransactionStatus status, bool append)
        {
            if (!append)
            {
                _entries.Clear();
                _cursor = null;
                RenderHistory();
            }
            _feedError = StatusMessage(status);
            _feedErrorSeverity = status == RobloxTransactionStatus.Unauthorized ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
            RefreshStatus();
        }

        private void ResetSummary()
        {
            IncomingTotalText.Text = string.Empty;
            OutgoingTotalText.Text = string.Empty;
            PendingTotalText.Text = string.Empty;
            IncomingPanel.Children.Clear();
            OutgoingPanel.Children.Clear();
        }

        private void ApplySummary(RobloxTransactionSummary summary)
        {
            IncomingTotalText.Text = FormatRobux(summary.IncomingTotal);
            IncomingTotalText.SetResourceReference(
                TextBlock.ForegroundProperty,
                summary.IncomingTotal > 0 ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush"
            );
            OutgoingTotalText.Text = FormatRobux(-Math.Abs(summary.OutgoingTotal));
            OutgoingTotalText.SetResourceReference(
                TextBlock.ForegroundProperty,
                summary.OutgoingTotal > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"
            );
            PendingTotalText.Text = summary.PendingTotal.ToString("N0", CultureInfo.CurrentCulture);
            FillSummary(IncomingPanel, summary.Incoming, false);
            FillSummary(OutgoingPanel, summary.Outgoing, true);
            _summaryError = null;
            RefreshStatus();
        }

        private void ApplySummaryFailure(RobloxTransactionStatus status)
        {
            IncomingTotalText.Text = Strings.Common_NotAvailable;
            OutgoingTotalText.Text = Strings.Common_NotAvailable;
            PendingTotalText.Text = Strings.Common_NotAvailable;
            IncomingTotalText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            OutgoingTotalText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            PendingTotalText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            IncomingPanel.Children.Clear();
            OutgoingPanel.Children.Clear();
            _summaryError = StatusMessage(status);
            _summaryErrorSeverity = status == RobloxTransactionStatus.Unauthorized ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
            RefreshStatus();
        }

        private static void FillSummary(StackPanel host, IReadOnlyList<RobloxTransactionSummaryRow> rows, bool outgoing)
        {
            host.Children.Clear();
            if (rows.Count == 0)
            {
                TextBlock empty = new()
                {
                    Text = Strings.Transactions_Summary_Empty,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                host.Children.Add(empty);
                return;
            }
            foreach (RobloxTransactionSummaryRow row in rows)
                host.Children.Add(BuildSummaryRow(row.Label, outgoing ? -Math.Abs(row.Amount) : row.Amount));
        }

        private static Grid BuildSummaryRow(string label, long amount)
        {
            Grid row = new() { Margin = new Thickness(0, 6, 0, 0), ToolTip = label + ": " + FormatRobux(amount) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock name = new()
            {
                Text = label,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            TextBlock value = new()
            {
                Text = FormatRobux(amount),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            Grid.SetColumn(value, 1);
            row.Children.Add(name);
            row.Children.Add(value);
            return row;
        }

        private void RenderHistory()
        {
            HistoryList.Children.Clear();
            for (int index = 0; index < _entries.Count; index++)
            {
                if (index > 0)
                    HistoryList.Children.Add(BuildDivider());
                HistoryList.Children.Add(BuildHistoryRow(_entries[index]));
            }
            _feedError = null;
            RefreshStatus();
            bool empty = _entries.Count == 0;
            UpdateEmptyState();
            HistoryCappedText.Visibility = !empty && _cursor != null && _entries.Count >= MaxEntries ? Visibility.Visible : Visibility.Collapsed;
            if (HistoryCappedText.Visibility == Visibility.Visible)
                HistoryCappedText.Text = string.Format(Strings.Transactions_History_Capped, MaxEntries);
            bool more = !empty && _cursor != null && _entries.Count < MaxEntries;
            ShowMoreButton.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            ShowMoreButton.IsEnabled = more && _busy == 0;
            HistorySubtitle.Text =
                empty ? string.Empty
                : _cursor == null ? string.Format(Strings.Transactions_History_All, _entries.Count)
                : string.Format(Strings.Transactions_History_Count, _entries.Count);
        }

        private void UpdateEmptyState()
        {
            HistoryEmptyText.Visibility = _entries.Count == 0 && _busy == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Border BuildDivider()
        {
            Border divider = new() { Height = 1, Margin = new Thickness(0, 2, 0, 2) };
            divider.SetResourceReference(Border.BackgroundProperty, "ControlStrokeColorDefaultBrush");
            return divider;
        }

        private static Grid BuildHistoryRow(RobloxTransactionEntry entry)
        {
            string meta = BuildMeta(entry);
            string name = string.IsNullOrWhiteSpace(entry.Name) ? TypeLabel(entry.Type) : entry.Name;
            if (string.IsNullOrWhiteSpace(name))
                name = Strings.Common_NotAvailable;
            Grid row = new()
            {
                Margin = new Thickness(0, 7, 0, 7),
                ToolTip = entry.CreatedUtc.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) + "\n" + name + "\n" + meta + "\n" + FormatRobux(entry.Amount),
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            DateTime local = entry.CreatedUtc.ToLocalTime();
            StackPanel when = new() { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            TextBlock day = new()
            {
                Text = local.ToString("d", CultureInfo.CurrentCulture),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            day.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            TextBlock time = new()
            {
                Text = local.ToString("t", CultureInfo.CurrentCulture),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            time.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            when.Children.Add(day);
            when.Children.Add(time);

            StackPanel info = new() { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            TextBlock title = new()
            {
                Text = name,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            info.Children.Add(title);
            if (meta.Length > 0)
            {
                TextBlock details = new()
                {
                    Text = meta,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                details.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                info.Children.Add(details);
            }

            TextBlock amount = new()
            {
                Text = FormatRobux(entry.Amount),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            amount.SetResourceReference(
                TextBlock.ForegroundProperty,
                entry.Amount < 0 ? "SystemFillColorCriticalBrush"
                : entry.Amount > 0 ? "SystemFillColorSuccessBrush"
                : "TextFillColorSecondaryBrush"
            );

            Grid.SetColumn(when, 0);
            Grid.SetColumn(info, 1);
            Grid.SetColumn(amount, 2);
            row.Children.Add(when);
            row.Children.Add(info);
            row.Children.Add(amount);
            return row;
        }

        private static string BuildMeta(RobloxTransactionEntry entry)
        {
            List<string> parts = new();
            string type = TypeLabel(entry.Type);
            if (type.Length > 0)
                parts.Add(type);
            if (!string.IsNullOrWhiteSpace(entry.AgentName))
                parts.Add(entry.AgentName);
            if (entry.Pending)
                parts.Add(Strings.Transactions_History_Pending);
            return string.Join("  ·  ", parts);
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
                _ => type ?? string.Empty,
            };

        private static string FormatRobux(long amount) =>
            (amount > 0 ? "+" : string.Empty) + amount.ToString("N0", CultureInfo.CurrentCulture);

        private static string StatusMessage(RobloxTransactionStatus status) =>
            status switch
            {
                RobloxTransactionStatus.NoLogin => Strings.Transactions_Error_Login,
                RobloxTransactionStatus.Unauthorized => Strings.Transactions_Error_Unauthorized,
                RobloxTransactionStatus.RateLimited => Strings.Transactions_Error_RateLimit,
                _ => Strings.Transactions_Error_Failed,
            };

        private void RefreshStatus()
        {
            if (_feedError != null)
            {
                ShowStatus(_feedError, _feedErrorSeverity);
                return;
            }
            if (_summaryError != null)
            {
                ShowStatus(_summaryError, _summaryErrorSeverity);
                return;
            }
            ShowStatus(null);
        }

        private void ShowStatus(string? message, InfoBarSeverity severity = InfoBarSeverity.Warning)
        {
            if (string.IsNullOrEmpty(message))
            {
                StatusBar.IsOpen = false;
                StatusBar.Visibility = Visibility.Collapsed;
                return;
            }
            StatusBar.Severity = severity;
            StatusBar.Message = message;
            StatusBar.IsOpen = true;
            StatusBar.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            _busy = Math.Max(0, _busy + (busy ? 1 : -1));
            bool active = _busy > 0;
            LoadingRing.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            RefreshButton.IsEnabled = !active;
            if (active)
                ShowMoreButton.IsEnabled = false;
            else if (ShowMoreButton.Visibility == Visibility.Visible)
                ShowMoreButton.IsEnabled = true;
            UpdateEmptyState();
        }

        private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _released)
                return;
            if (TypeBox.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == _type)
                return;
            _type = tag;
            _entries.Clear();
            _cursor = null;
            RenderHistory();
            _ = LoadFeedPageAsync(false);
        }

        private void RangeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _released)
                return;
            if (RangeBox.SelectedItem is not ComboBoxItem { Tag: string tag } || tag == _range)
                return;
            _range = tag;
            ResetSummary();
            _ = LoadSummaryAsync();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            _ = ReloadAsync();
        }

        private void ShowMore_Click(object sender, RoutedEventArgs e)
        {
            if (_cursor == null || _busy > 0)
                return;
            _ = LoadFeedPageAsync(true);
        }

        private void OpenWeb_Click(object sender, RoutedEventArgs e)
        {
            Utilities.OpenWebLink("https://www.roblox.com/transactions");
        }
    }
}
