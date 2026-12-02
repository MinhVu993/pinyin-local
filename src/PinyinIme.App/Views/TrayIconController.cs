using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using PinyinIme.App.Native;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Views;

public sealed class TrayIconController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _toggleLanguageItem;
    private readonly ToolStripMenuItem _toggleScriptItem;
    private readonly ToolStripMenuItem _toggleDisplayModeItem;
    private readonly ToolStripMenuItem _togglePunctuationItem;
    private readonly ToolStripMenuItem _skinMenuRoot;
    private readonly List<(string SkinId, ToolStripMenuItem Item)> _skinMenuItems = new();
    private readonly ToolStripMenuItem _handwritingItem;
    private readonly ToolStripMenuItem _voiceItem;
    private readonly ToolStripMenuItem _snippetPaletteItem;
    private readonly ToolStripMenuItem _openSettingsItem;
    private readonly ToolStripMenuItem _restartAsAdminItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Icon _chineseIcon;
    private readonly Icon _englishIcon;
    private readonly Font _boldMenuFont;
    private bool _disposed;

    public TrayIconController()
    {
        _chineseIcon = CreateBadgeIcon("中", Color.FromArgb(0x25, 0x63, 0xEB), fontSize: 16.5f, fontName: "Microsoft YaHei UI");
        _englishIcon = CreateBadgeIcon("EN", Color.FromArgb(0x64, 0x74, 0x8B), fontSize: 12.5f, fontName: "Segoe UI");

        _contextMenu = new ContextMenuStrip();

        _toggleLanguageItem = new ToolStripMenuItem("Bật gõ tiếng Trung (Shift / Ctrl+Space)");
        _toggleLanguageItem.Click += (_, _) => ToggleLanguageRequested?.Invoke();

        _toggleScriptItem = new ToolStripMenuItem("Chữ Phồn thể (繁體) (Ctrl+Shift+F)");
        _toggleScriptItem.Click += (_, _) => ToggleScriptRequested?.Invoke();

        _toggleDisplayModeItem = new ToolStripMenuItem("Chế độ Học tập (Đầy đủ) (Ctrl+Shift+L)");
        _toggleDisplayModeItem.Click += (_, _) => ToggleDisplayModeRequested?.Invoke();

        _togglePunctuationItem = new ToolStripMenuItem("Dấu câu tiếng Trung (Ctrl+.)");
        _togglePunctuationItem.Click += (_, _) => TogglePunctuationRequested?.Invoke();

        _skinMenuRoot = new ToolStripMenuItem("Đổi nhanh Skin");
        foreach (var choice in SkinCatalog.AllChoices)
        {
            var skinId = choice.Id;
            var label = choice.Id == SkinCatalog.SystemSkinId
                ? choice.DisplayName
                : $"{choice.DisplayName} ({choice.Category})";
            var item = new ToolStripMenuItem(label);
            item.Click += (_, _) => SkinSelected?.Invoke(skinId);
            _skinMenuItems.Add((skinId, item));
            _skinMenuRoot.DropDownItems.Add(item);
        }

        _handwritingItem = new ToolStripMenuItem("✍ Bảng viết tay chữ Hán (Ctrl+Shift+H)");
        _handwritingItem.Click += (_, _) => OpenHandwritingRequested?.Invoke();

        _voiceItem = new ToolStripMenuItem("🎙 Nhập giọng nói tiếng Trung (Ctrl+Shift+V)");
        _voiceItem.Click += (_, _) => OpenVoiceRequested?.Invoke();

        _snippetPaletteItem = new ToolStripMenuItem("📋 Kho đoạn mẫu nhanh (Ctrl+Shift+P)");
        _snippetPaletteItem.Click += (_, _) => OpenSnippetPaletteRequested?.Invoke();

        _openSettingsItem = new ToolStripMenuItem("Cài đặt...");
        _boldMenuFont = new Font(_openSettingsItem.Font, FontStyle.Bold);
        _openSettingsItem.Font = _boldMenuFont;
        _openSettingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _restartAsAdminItem = new ToolStripMenuItem("Khởi động lại với quyền Administrator");
        _restartAsAdminItem.Click += (_, _) => RestartAsAdminRequested?.Invoke();

        _exitItem = new ToolStripMenuItem("Thoát");
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _contextMenu.Items.AddRange(new ToolStripItem[]
        {
            _toggleLanguageItem,
            _toggleScriptItem,
            _toggleDisplayModeItem,
            _togglePunctuationItem,
            _handwritingItem,
            _voiceItem,
            _snippetPaletteItem,
            _skinMenuRoot,
            new ToolStripSeparator(),
            _openSettingsItem,
            _restartAsAdminItem,
            new ToolStripSeparator(),
            _exitItem
        });

        _notifyIcon = new NotifyIcon
        {
            Icon = _englishIcon,
            Text = "Pinyin-Việt IME (EN)",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
    }

    public event Action? ToggleLanguageRequested;
    public event Action? ToggleScriptRequested;
    public event Action? ToggleDisplayModeRequested;
    public event Action? TogglePunctuationRequested;
    public event Action<string>? SkinSelected;
    public event Action? OpenHandwritingRequested;
    public event Action? OpenVoiceRequested;
    public event Action? OpenSnippetPaletteRequested;
    public event Action? OpenSettingsRequested;
    public event Action? RestartAsAdminRequested;
    public event Action? ExitRequested;

    public void UpdateState(
        InputLanguageMode lang,
        ChineseScriptMode script,
        CandidateDisplayMode display,
        bool cnPunct,
        string? skinId = null)
    {
        if (_disposed)
        {
            return;
        }

        var isChinese = lang == InputLanguageMode.Chinese;
        _notifyIcon.Icon = isChinese ? _chineseIcon : _englishIcon;

        var langLabel = isChinese ? "Trung" : "Anh";
        var scriptLabel = script == ChineseScriptMode.Traditional ? "繁" : "简";
        var modeLabel = display == CandidateDisplayMode.Learning ? "Học" : "Gọn";
        var tooltip = $"Pinyin-Việt IME: {langLabel} ({scriptLabel} · {modeLabel})";
        _notifyIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];

        _toggleLanguageItem.Checked = isChinese;
        _toggleScriptItem.Checked = script == ChineseScriptMode.Traditional;
        _toggleDisplayModeItem.Checked = display == CandidateDisplayMode.Learning;
        _togglePunctuationItem.Checked = cnPunct;

        if (!string.IsNullOrWhiteSpace(skinId))
        {
            var normalized = SkinCatalog.NormalizeSkinId(skinId);
            foreach (var (id, item) in _skinMenuItems)
            {
                item.Checked = string.Equals(id, normalized, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public void ShowBalloon(string title, string message, int timeoutMs = 3000)
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.BalloonTipTitle = title;
        _notifyIcon.BalloonTipText = message;
        _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(timeoutMs);
    }

    private void OnNotifyIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            ToggleLanguageRequested?.Invoke();
        }
    }

    private static Icon CreateBadgeIcon(string text, Color backgroundColor, float fontSize, string fontName)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            using var path = CreateRoundedRectPath(new RectangleF(1f, 1f, size - 2f, size - 2f), radius: 7f);
            using var bgBrush = new SolidBrush(backgroundColor);
            g.FillPath(bgBrush, path);

            using var font = new Font(fontName, fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.White);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };

            g.DrawString(text, font, textBrush, new RectangleF(0f, 1f, size, size), format);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            Win32Native.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
    {
        var diameter = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _boldMenuFont.Dispose();
        _chineseIcon.Dispose();
        _englishIcon.Dispose();
    }
}
