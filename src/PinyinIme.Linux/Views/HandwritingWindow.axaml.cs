using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PinyinIme.Core.Handwriting;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;

namespace PinyinIme.Linux.Views;

public partial class HandwritingWindow : Window
{
    private readonly UserSettings _settings;
    private readonly DictionaryRepository? _dictionary;
    private readonly ScriptConverter _scriptConverter = new();
    private readonly HandwritingRecognizer? _recognizer;

    private readonly List<List<StrokePoint>> _strokes = new();
    private readonly List<Polyline> _polylines = new();
    private List<StrokePoint>? _activeStroke;
    private Polyline? _activePolyline;
    private bool _isDrawing;

    public HandwritingWindow()
    {
        InitializeComponent();

        var settingsStore = new SettingsStore(SettingsStore.DefaultFilePath);
        (_settings, _, _) = settingsStore.Load();
        LinuxThemeManager.ApplySkin(_settings.SkinId);

        var dictPath = ResolveAssetPath("data", "pinyin_dict.db");
        if (File.Exists(dictPath))
        {
            _dictionary = new DictionaryRepository(dictPath);
        }

        var strokePath = ResolveAssetPath("data", "handwriting_strokes.bin");
        if (File.Exists(strokePath))
        {
            _recognizer = new HandwritingRecognizer(strokePath);
        }

        ApplyLocalization(_settings.UiLanguage);
        UpdateStrokeCountLabel();

        if (_recognizer is null)
        {
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Handwriting stroke database not found (data/handwriting_strokes.bin).",
                UiLanguage.Chinese => "未找到手写笔画数据库 (data/handwriting_strokes.bin)。",
                _ => "Không tìm thấy cơ sở dữ liệu nét viết tay (data/handwriting_strokes.bin)."
            };
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _dictionary?.Dispose();
        base.OnClosed(e);
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetPosition(DrawCanvas);
        _isDrawing = true;
        e.Pointer.Capture(DrawCanvas);

        _activeStroke = [new StrokePoint(point.X, point.Y)];
        var strokeBrush = this.FindResource("ImeTextBrush") as IBrush ?? Brushes.Black;
        _activePolyline = new Polyline
        {
            Stroke = strokeBrush,
            StrokeThickness = 4.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Points = [point]
        };

        DrawCanvas.Children.Add(_activePolyline);
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDrawing || _activeStroke is null || _activePolyline is null)
        {
            return;
        }

        var point = e.GetPosition(DrawCanvas);
        if (point.X < 0 || point.Y < 0 || point.X > DrawCanvas.Bounds.Width || point.Y > DrawCanvas.Bounds.Height)
        {
            return;
        }

        var last = _activeStroke[^1];
        var dx = point.X - last.X;
        var dy = point.Y - last.Y;
        if ((dx * dx) + (dy * dy) < 4.0)
        {
            return;
        }

        _activeStroke.Add(new StrokePoint(point.X, point.Y));
        _activePolyline.Points.Add(point);
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDrawing)
        {
            return;
        }

        _isDrawing = false;
        e.Pointer.Capture(null);

        if (_activeStroke is { Count: > 0 } && _activePolyline is not null)
        {
            _strokes.Add(_activeStroke);
            _polylines.Add(_activePolyline);
        }

        _activeStroke = null;
        _activePolyline = null;

        UpdateStrokeCountLabel();
        RecognizeCurrentStrokes();
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e)
    {
        if (_strokes.Count == 0)
        {
            return;
        }

        _strokes.RemoveAt(_strokes.Count - 1);
        var lastLine = _polylines[^1];
        _polylines.RemoveAt(_polylines.Count - 1);
        DrawCanvas.Children.Remove(lastLine);

        UpdateStrokeCountLabel();
        RecognizeCurrentStrokes();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _strokes.Clear();
        _polylines.Clear();
        DrawCanvas.Children.Clear();
        CandidatesPanel.Children.Clear();
        UpdateStrokeCountLabel();
    }

    private void RecognizeCurrentStrokes()
    {
        CandidatesPanel.Children.Clear();
        if (_recognizer is null || _strokes.Count == 0)
        {
            return;
        }

        var matches = _recognizer.Recognize(
            _strokes,
            _dictionary,
            _scriptConverter,
            _settings.ScriptMode,
            maxResults: 12);

        foreach (var match in matches)
        {
            var stack = new StackPanel
            {
                Spacing = 1,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            stack.Children.Add(new TextBlock
            {
                Text = match.DisplayChar,
                FontSize = 22,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            if (!string.IsNullOrWhiteSpace(match.PinyinTone))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = match.PinyinTone,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = this.FindResource("ImeAccentBrush") as IBrush ?? Brushes.DodgerBlue
                });
            }

            var subGloss = !string.IsNullOrWhiteSpace(match.HanViet) ? match.HanViet : match.MeaningVi;
            if (!string.IsNullOrWhiteSpace(subGloss))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = subGloss,
                    FontSize = 10,
                    MaxWidth = 68,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = this.FindResource("ImeMutedBrush") as IBrush ?? Brushes.Gray
                });
            }

            var btn = new Button
            {
                Content = stack,
                Width = 76,
                Height = 64,
                Margin = new Thickness(3),
                Padding = new Thickness(4),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };

            if (!string.IsNullOrWhiteSpace(match.MeaningVi))
            {
                ToolTip.SetTip(btn, $"{match.DisplayChar} ({match.PinyinTone}) — {match.HanViet}: {match.MeaningVi}");
            }

            var textToCommit = match.DisplayChar;
            btn.Click += async (_, _) => await CommitTextAsync(textToCommit);
            CandidatesPanel.Children.Add(btn);
        }
    }

    private async Task CommitTextAsync(string text)
    {
        if (_settings.EnableTypingStats)
        {
            var hanziCount = JsonTypingStatsStore.CountHanziChars(text);
            if (hanziCount > 0)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var stats = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
                        stats.RecordHandwritingCommit(hanziCount);
                    }
                    catch
                    {
                        // Best-effort analytics persistence.
                    }
                });
            }
        }

        var sent = await LinuxCommitBridge.TrySendCommitAsync(text, 0);
        if (sent)
        {
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => $"Inserted: {text}",
                UiLanguage.Chinese => $"已插入：{text}",
                _ => $"Đã chèn: {text}"
            };
        }
        else
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(text);
            }

            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => $"IBus not active — copied \"{text}\" to clipboard.",
                UiLanguage.Chinese => $"IBus 未运行 — 已复制 “{text}” 到剪贴板。",
                _ => $"IBus chưa chạy — đã sao chép \"{text}\" vào khay nhớ tạm."
            };
        }

        OnClearClick(null, new RoutedEventArgs());
    }

    private void UpdateStrokeCountLabel()
    {
        TxtStrokeCount.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => $"{_strokes.Count} stroke(s)",
            UiLanguage.Chinese => $"{_strokes.Count} 画",
            _ => $"{_strokes.Count} nét"
        };
    }

    private void ApplyLocalization(UiLanguage lang)
    {
        switch (lang)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Chinese Handwriting";
                TxtHeader.Text = "Chinese Handwriting";
                BtnUndo.Content = "Undo";
                BtnClear.Content = "Clear";
                LblCandidates.Text = "Recognized candidates (click to insert):";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 汉字手写输入";
                TxtHeader.Text = "汉字手写输入";
                BtnUndo.Content = "撤销";
                BtnClear.Content = "清空";
                LblCandidates.Text = "识别候选词（点击插入）：";
                break;

            default:
                Title = "Pinyin VG — Viết tay chữ Hán";
                TxtHeader.Text = "Viết tay chữ Hán";
                BtnUndo.Content = "Hoàn tác";
                BtnClear.Content = "Xóa";
                LblCandidates.Text = "Ứng viên nhận dạng (nhấn để chèn):";
                break;
        }
    }

    private static string ResolveAssetPath(string subDir, string fileName)
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            System.IO.Path.Combine(baseDir, subDir, fileName),
            System.IO.Path.Combine("/usr/share/pinyin-vg", subDir, fileName),
            System.IO.Path.Combine(baseDir, fileName)
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return candidates[0];
    }
}
