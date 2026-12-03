using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using PinyinIme.App.Localization;
using PinyinIme.Core.Storage;

namespace PinyinIme.App.ViewModels;

public sealed record ChartBarItem(
    string ShortLabel,
    string TooltipText,
    double BarHeight,
    int Value,
    bool IsToday);

public sealed record TopPhraseItem(
    int Rank,
    string Phrase,
    string PinyinPlain,
    string CountText);

public sealed class TypingStatsViewModel : ObservableObject
{
    private const double MinBarHeight = 4.0;
    private const double MaxBarHeight = 110.0;

    private readonly ITypingStatsStore _statsStore;
    private readonly IUserLexiconStore _userLexicon;

    private int _selectedChartDays = 7;
    private string _todayHanziText = "0";
    private string _todaySubText = string.Empty;
    private string _averageCpmText = "0";
    private string _streakText = string.Empty;
    private string _bestStreakText = string.Empty;
    private string _firstHitRateText = "0%";
    private string _firstHitSubText = string.Empty;
    private string _chartTitle = string.Empty;
    private string _snippetsToolText = string.Empty;
    private string _handwritingToolText = string.Empty;
    private string _voiceToolText = string.Empty;

    public TypingStatsViewModel(ITypingStatsStore statsStore, IUserLexiconStore userLexicon)
    {
        _statsStore = statsStore ?? throw new ArgumentNullException(nameof(statsStore));
        _userLexicon = userLexicon ?? throw new ArgumentNullException(nameof(userLexicon));

        SelectRangeCommand = new RelayCommand<object>(SelectRange);
        RefreshCommand = new RelayCommand(Refresh);
        ResetStatsCommand = new RelayCommand(ResetStats);

        Refresh();
    }

    public int SelectedChartDays
    {
        get => _selectedChartDays;
        set
        {
            var normalized = value == 30 ? 30 : 7;
            if (SetProperty(ref _selectedChartDays, normalized))
            {
                OnPropertyChanged(nameof(Is7DaysSelected));
                OnPropertyChanged(nameof(Is30DaysSelected));
                Refresh();
            }
        }
    }

    public bool Is7DaysSelected => _selectedChartDays == 7;
    public bool Is30DaysSelected => _selectedChartDays == 30;

    public string TodayHanziText
    {
        get => _todayHanziText;
        private set => SetProperty(ref _todayHanziText, value);
    }

    public string TodaySubText
    {
        get => _todaySubText;
        private set => SetProperty(ref _todaySubText, value);
    }

    public string AverageCpmText
    {
        get => _averageCpmText;
        private set => SetProperty(ref _averageCpmText, value);
    }

    public string StreakText
    {
        get => _streakText;
        private set => SetProperty(ref _streakText, value);
    }

    public string BestStreakText
    {
        get => _bestStreakText;
        private set => SetProperty(ref _bestStreakText, value);
    }

    public string FirstHitRateText
    {
        get => _firstHitRateText;
        private set => SetProperty(ref _firstHitRateText, value);
    }

    public string FirstHitSubText
    {
        get => _firstHitSubText;
        private set => SetProperty(ref _firstHitSubText, value);
    }

    public string ChartTitle
    {
        get => _chartTitle;
        private set => SetProperty(ref _chartTitle, value);
    }

    public string SnippetsToolText
    {
        get => _snippetsToolText;
        private set => SetProperty(ref _snippetsToolText, value);
    }

    public string HandwritingToolText
    {
        get => _handwritingToolText;
        private set => SetProperty(ref _handwritingToolText, value);
    }

    public string VoiceToolText
    {
        get => _voiceToolText;
        private set => SetProperty(ref _voiceToolText, value);
    }

    public ObservableCollection<ChartBarItem> ChartBars { get; } = new();

    public ObservableCollection<TopPhraseItem> TopPhrases { get; } = new();

    public bool HasTopPhrases => TopPhrases.Count > 0;
    public bool HasNoTopPhrases => TopPhrases.Count == 0;

    public RelayCommand<object> SelectRangeCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand ResetStatsCommand { get; }

    public void Refresh()
    {
        var summary = _statsStore.GetSummary(_selectedChartDays);

        TodayHanziText = summary.TodayHanzi.ToString("N0", CultureInfo.CurrentCulture);
        TodaySubText = LocalizationManager.Format("Str_Stats_KpiTodaySubFormat", summary.Last7DaysHanzi, summary.TotalHanzi);
        AverageCpmText = summary.AverageCpm.ToString("N0", CultureInfo.CurrentCulture);
        StreakText = LocalizationManager.Format("Str_Stats_KpiStreakValueFormat", summary.CurrentStreakDays);
        BestStreakText = LocalizationManager.Format("Str_Stats_KpiStreakBestFormat", summary.BestStreakDays);
        FirstHitRateText = string.Format(CultureInfo.CurrentCulture, "{0:0.#}%", summary.FirstCandidateRatePercent);
        FirstHitSubText = LocalizationManager.Format("Str_Stats_KpiFirstHitSubFormat", summary.TotalCommits);
        ChartTitle = LocalizationManager.Format("Str_Stats_ChartTitleFormat", _selectedChartDays);

        SnippetsToolText = LocalizationManager.Format(
            "Str_Stats_ToolsSnippetsValueFormat",
            summary.TotalSnippets,
            summary.TotalSnippetCharsSaved);
        HandwritingToolText = LocalizationManager.Format("Str_Stats_ToolsCountFormat", summary.TotalHandwriting);
        VoiceToolText = LocalizationManager.Format("Str_Stats_ToolsCountFormat", summary.TotalVoice);

        ChartBars.Clear();
        var maxHanzi = 1;
        for (var i = 0; i < summary.DailySeries.Count; i++)
        {
            if (summary.DailySeries[i].HanziCount > maxHanzi)
            {
                maxHanzi = summary.DailySeries[i].HanziCount;
            }
        }

        var todayKey = DateTimeOffset.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        for (var i = 0; i < summary.DailySeries.Count; i++)
        {
            var day = summary.DailySeries[i];
            var shortLabel = FormatShortLabel(day.Date, _selectedChartDays);
            var tooltip = LocalizationManager.Format("Str_Stats_ChartTooltipFormat", day.Date, day.HanziCount);
            var height = day.HanziCount <= 0
                ? MinBarHeight
                : Math.Clamp(
                    MinBarHeight + ((double)day.HanziCount / maxHanzi) * (MaxBarHeight - MinBarHeight),
                    MinBarHeight,
                    MaxBarHeight);
            var isToday = string.Equals(day.Date, todayKey, StringComparison.Ordinal);

            ChartBars.Add(new ChartBarItem(shortLabel, tooltip, height, day.HanziCount, isToday));
        }

        TopPhrases.Clear();
        var top = _userLexicon.GetTopLearnedPhrases(10);
        for (var i = 0; i < top.Count; i++)
        {
            var entry = top[i];
            var countText = LocalizationManager.Format("Str_Stats_PhraseCountFormat", entry.UseCount);
            TopPhrases.Add(new TopPhraseItem(i + 1, entry.Phrase, entry.PinyinPlain, countText));
        }

        OnPropertyChanged(nameof(HasTopPhrases));
        OnPropertyChanged(nameof(HasNoTopPhrases));
    }

    public void RefreshLocalization()
    {
        Refresh();
    }

    private void SelectRange(object? parameter)
    {
        if (parameter is int days)
        {
            SelectedChartDays = days;
        }
        else if (parameter is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            SelectedChartDays = parsed;
        }
    }

    private void ResetStats()
    {
        var result = System.Windows.MessageBox.Show(
            LocalizationManager.Get("Str_Stats_ResetConfirmBody"),
            LocalizationManager.Get("Str_Stats_ResetConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _statsStore.ResetAll();
        Refresh();
    }

    private static string FormatShortLabel(string isoDate, int chartDays)
    {
        if (DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return chartDays <= 7
                ? date.ToString("dd/MM", CultureInfo.InvariantCulture)
                : date.ToString("dd", CultureInfo.InvariantCulture);
        }

        return isoDate;
    }
}
