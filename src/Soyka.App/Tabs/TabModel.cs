using System.Collections.ObjectModel;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Soyka.Infrastructure;

namespace Soyka.Tabs;

public sealed record BlockedEntry(string Url, string Kind, string? Rule, DateTime At);


public sealed class TabModel : ObservableObject
{
    public TabModel(WebView2 view)
    {
        View = view;
        LastActiveAt = DateTime.UtcNow;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public WebView2 View { get; set; }
    public CoreWebView2? Core => View.CoreWebView2;

    private string _title = "Новая вкладка";
    public string Title
    {
        get => _title;
        set
        {
            if (Set(ref _title, string.IsNullOrWhiteSpace(value) ? "Новая вкладка" : value))
                Raise(nameof(TooltipTitle));
        }
    }

    private string _url = "";
    public string Url
    {
        get => _url;
        set
        {
            if (Set(ref _url, value ?? ""))
            {
                Raise(nameof(DisplayUrl));
                Raise(nameof(Host));
            }
        }
    }

    public string DisplayUrl => Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        ? Url[8..]
        : Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Url[7..] : Url;

    public string Host
    {
        get
        {
            try
            {
                return Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? uri.Host : Url;
            }
            catch
            {
                return Url;
            }
        }
    }

    public string TooltipTitle => $"{Title}\n{DisplayUrl}"
        + (_isMuted ? "\nзвук выключен" : _isAudible ? "\nиграет звук" : "");

    private ImageSource? _favicon;
    public ImageSource? Favicon
    {
        get => _favicon;
        set => Set(ref _favicon, value);
    }

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        set => Set(ref _isLoading, value);
    }

    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    private bool _isPinned;
    public bool IsPinned
    {
        get => _isPinned;
        set => Set(ref _isPinned, value);
    }

    /// <summary>Палитра «стай» — цветных групп вкладок.</summary>
    public static readonly string[] GroupColorPalette =
    {
        "#E5484D", "#D9A400", "#2E9E5B", "#2B8DE3", "#8E5BE8", "#8B9099",
    };

    public static string NormalizeGroupColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var normalized = value.Trim().ToUpperInvariant();
        return GroupColorPalette.Contains(normalized) ? normalized : "";
    }

    private string _groupColor = "";
    public string GroupColor
    {
        get => _groupColor;
        set
        {
            if (Set(ref _groupColor, NormalizeGroupColor(value)))
            {
                Raise(nameof(HasGroup));
                Raise(nameof(GroupBrush));
            }
        }
    }

    public bool HasGroup => _groupColor.Length > 0;

    public Brush? GroupBrush
    {
        get
        {
            if (_groupColor.Length == 0) return null;
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(_groupColor));
            }
            catch
            {
                return null;
            }
        }
    }

    private bool _isSleeping;
    public bool IsSleeping
    {
        get => _isSleeping;
        set => Set(ref _isSleeping, value);
    }

    private bool _isAudible;
    public bool IsAudible
    {
        get => _isAudible;
        set
        {
            if (Set(ref _isAudible, value))
            {
                Raise(nameof(AudioGlyph));
                Raise(nameof(HasAudio));
                Raise(nameof(TooltipTitle));
            }
        }
    }

    private bool _isMuted;
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (Set(ref _isMuted, value))
            {
                Raise(nameof(AudioGlyph));
                Raise(nameof(HasAudio));
                Raise(nameof(TooltipTitle));
            }
        }
    }

    public bool HasAudio => _isAudible || _isMuted;
    public string AudioGlyph => _isMuted ? "\uE74F" : _isAudible ? "\uE767" : "";

    private bool _isBookmarked;
    public bool IsBookmarked
    {
        get => _isBookmarked;
        set => Set(ref _isBookmarked, value);
    }

    private bool _canGoBack;
    public bool CanGoBack
    {
        get => _canGoBack;
        set => Set(ref _canGoBack, value);
    }

    private bool _canGoForward;
    public bool CanGoForward
    {
        get => _canGoForward;
        set => Set(ref _canGoForward, value);
    }

    private double _zoom = 1.0;
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (Set(ref _zoom, value)) Raise(nameof(ZoomText));
        }
    }

    public string ZoomText => $"{Math.Round(Zoom * 100)}%";
    public bool HasCustomZoom => Math.Abs(Zoom - 1.0) > 0.001;

    private int _blockedCount;
    public int BlockedCount
    {
        get => _blockedCount;
        set
        {
            if (Set(ref _blockedCount, value))
            {
                Raise(nameof(BlockedText));
                Raise(nameof(HasBlocked));
            }
        }
    }

    public bool HasBlocked => BlockedCount > 0;
    public string BlockedText => BlockedCount > 99 ? "99+" : BlockedCount.ToString();

    public DateTime LastActiveAt { get; set; }

    /// <summary>Что заблокировано на этой странице (для логгера).</summary>
    public ObservableCollection<BlockedEntry> BlockedLog { get; } = new();

    public long TrafficRequests { get; set; }
    public long TrafficBytes { get; set; }

    /// <summary>Скриптлеты uBO, которые нужно вставить на этой странице.</summary>
    public string CosmeticScript { get; set; } = "";

    /// <summary>Адрес, на котором вкладка уснула — чтобы проснуться там же.</summary>
    public string? SleepingUrl { get; set; }

    public void NoteBlocked() => BlockedCount++;

    public void ResetBlocked() => BlockedCount = 0;

    public void RefreshNavigation() =>
        Raise(nameof(CanGoBack));
}
