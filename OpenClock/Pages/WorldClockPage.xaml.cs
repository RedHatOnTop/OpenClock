using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Core.Services;
using OpenClock.Services;
using Windows.Foundation;
using Windows.UI;

namespace OpenClock.Pages;

public sealed partial class WorldClockPage : Page
{
    // Exact linear equirectangular projection aligned to Win11 Clock framing (740x283 centered inside 1000px stage).
    private const double MapLogicalWidth = 740.0;
    private const double MapLogicalHeight = 283.0;
    private const double MapAspect = MapLogicalWidth / MapLogicalHeight; // ~2.615
    private const double LonMin = -180.0;
    private const double LonMax = 180.0;
    private const double LatMax = 83.0;
    private const double LatMin = -55.0;

    private const int SpotlightWidth = 600;
    private const int SpotlightHeight = 240;

    private static readonly double[] RowSinLat = PrecomputeRowTrig(isSin: true);
    private static readonly double[] RowCosLat = PrecomputeRowTrig(isSin: false);
    private static readonly double[] ColLonRad = PrecomputeColLonRad();
    private static readonly double[] RowEdgeFade = PrecomputeRowEdgeFade();
    private static readonly double[] ColEdgeFade = PrecomputeColEdgeFade();

    private WriteableBitmap? _oceanBitmap;
    private readonly byte[] _oceanPixels = new byte[SpotlightWidth * SpotlightHeight * 4];

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clockTimer;
    private bool _isUiReady;
    private bool _isSubscribed;
    private bool _isDialogOpen;
    private bool _suppressSliderEvent;
    private bool _isEditMode;
    private int _compareOffsetMinutes;
    private int _compareAnimGen;
    private Guid? _highlightedCityId;
    private readonly HashSet<Guid> _renderedCityIds = new();

    private static readonly (double Lon, double Lat)[][] CleanRoomLandPolygons = BuildCleanRoomLandPolygons();

    public WorldClockPage()
    {
        InitializeComponent();
        _oceanBitmap = new WriteableBitmap(SpotlightWidth, SpotlightHeight);
        OceanSpotlightImage.Source = _oceanBitmap;
        BuildStaticMapGeometry();
        _isUiReady = true;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Subscribe();
        RefreshAll();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Unsubscribe();
        StopClockTimer();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        StartClockTimer();
        UpdateMapLayout();
        RefreshAll();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
        StopClockTimer();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_isUiReady)
        {
            return;
        }

        RefreshAll();
    }

    private void Subscribe()
    {
        if (_isSubscribed)
        {
            return;
        }

        _isSubscribed = true;
        AppServices.Current.WorldClock.StateChanged += OnWorldClockStateChanged;
        AppServices.Current.Coordinator.SettingsChanged += OnSettingsChanged;
        StartClockTimer();
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        AppServices.Current.WorldClock.StateChanged -= OnWorldClockStateChanged;
        AppServices.Current.Coordinator.SettingsChanged -= OnSettingsChanged;
    }

    private void StartClockTimer()
    {
        if (_clockTimer is null)
        {
            var dispatcher = DispatcherQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            if (dispatcher is null)
            {
                return;
            }

            _clockTimer = dispatcher.CreateTimer();
            _clockTimer.Interval = TimeSpan.FromSeconds(15);
            _clockTimer.IsRepeating = true;
            _clockTimer.Tick += (_, _) => RefreshAll();
        }

        if (!_clockTimer.IsRunning)
        {
            _clockTimer.Start();
        }
    }

    private void StopClockTimer()
    {
        if (_clockTimer is not null && _clockTimer.IsRunning)
        {
            _clockTimer.Stop();
        }
    }

    private void OnWorldClockStateChanged(object? sender, EventArgs e)
    {
        var dispatcher = DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(RefreshAll);
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var dispatcher = DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(RefreshAll);
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var targetMapHeight = Math.Round(Math.Clamp(e.NewSize.Width * 0.39, 280.0, 390.0));
        if (Math.Abs(MapStageGrid.Height - targetMapHeight) > 2.0)
        {
            MapStageGrid.Height = targetMapHeight;
        }
    }

    private void OnMapStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMapLayout();
        RenderPinsOnly();
    }

    private (double OffsetX, double OffsetY, double DrawW, double DrawH, double Scale) GetMapRect()
    {
        var containerW = MapStageGrid.ActualWidth;
        var containerH = MapStageGrid.ActualHeight;
        if (containerW <= 10 || containerH <= 10)
        {
            return (130.0, 41.0, MapLogicalWidth, MapLogicalHeight, 1.0);
        }

        // Frame continents cleanly to Win11 Clock exact coords (410..1150, shifted +30px down so Seoul pin locks dead-on cyan).
        var maxW = containerW * 0.74;
        var maxH = Math.Max(120.0, containerH - 54.0);
        var drawW = Math.Min(maxW, maxH * MapAspect);
        var drawH = drawW / MapAspect;
        var scale = drawW / MapLogicalWidth;
        var offsetX = (containerW - drawW) / 2.0;
        var offsetY = Math.Max(28.0, Math.Min(44.0, (containerH - drawH) * 0.38));
        return (offsetX, offsetY, drawW, drawH, scale);
    }

    private void UpdateMapLayout()
    {
        var w = MapStageGrid.ActualWidth;
        var h = MapStageGrid.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        MapClipGeometry.Rect = new Rect(0, 0, w, h);

        var (offsetX, offsetY, _, _, scale) = GetMapRect();
        MapLandCanvas.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        Canvas.SetLeft(MapLandCanvas, offsetX);
        Canvas.SetTop(MapLandCanvas, offsetY);
    }

    private void OnCompareToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        var isOn = CompareToggleButton.IsChecked == true;
        AnimateCompareBar(isOn);

        if (!isOn && _compareOffsetMinutes != 0)
        {
            _compareOffsetMinutes = 0;
            _suppressSliderEvent = true;
            try
            {
                CompareSlider.Value = 0;
            }
            finally
            {
                _suppressSliderEvent = false;
            }
        }

        RefreshAll();
    }

    private void AnimateCompareBar(bool show)
    {
        var gen = ++_compareAnimGen;
        if (!IsLoaded)
        {
            CompareBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            CompareBar.Opacity = show ? 1.0 : 0.0;
            CompareBarTransform.Y = show ? 0.0 : -12.0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        if (show)
        {
            CompareBar.Visibility = Visibility.Visible;
            var fade = new DoubleAnimation { From = CompareBar.Opacity, To = 1.0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = ease };
            Storyboard.SetTarget(fade, CompareBar);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var slide = new DoubleAnimation { From = CompareBarTransform.Y, To = 0.0, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
            Storyboard.SetTarget(slide, CompareBarTransform);
            Storyboard.SetTargetProperty(slide, "Y");

            sb.Children.Add(fade);
            sb.Children.Add(slide);
            sb.Begin();
        }
        else
        {
            var fade = new DoubleAnimation { From = CompareBar.Opacity, To = 0.0, Duration = TimeSpan.FromMilliseconds(140), EasingFunction = ease };
            Storyboard.SetTarget(fade, CompareBar);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var slide = new DoubleAnimation { From = CompareBarTransform.Y, To = -10.0, Duration = TimeSpan.FromMilliseconds(140), EasingFunction = ease };
            Storyboard.SetTarget(slide, CompareBarTransform);
            Storyboard.SetTargetProperty(slide, "Y");

            sb.Children.Add(fade);
            sb.Children.Add(slide);
            sb.Completed += (_, _) =>
            {
                if (_compareAnimGen == gen)
                {
                    CompareBar.Visibility = Visibility.Collapsed;
                }
            };
            sb.Begin();
        }
    }

    private void OnEditModeToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        _isEditMode = EditModeToggleButton.IsChecked == true;
        EditModeIcon.Glyph = _isEditMode ? "\uE73E" : "\uE70F";
        ToolTipService.SetToolTip(EditModeToggleButton, _isEditMode ? "편집 완료" : "도시 편집");
        AutomationProperties.SetName(EditModeToggleButton, _isEditMode ? "편집 완료" : "도시 편집");
        RefreshAll();
    }

    private void OnCompareSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUiReady || _suppressSliderEvent)
        {
            return;
        }

        _compareOffsetMinutes = (int)Math.Round(e.NewValue / 15.0) * 15;
        RefreshAll();
    }

    private void OnResetCompareClick(object sender, RoutedEventArgs e)
    {
        _compareOffsetMinutes = 0;
        _suppressSliderEvent = true;
        try
        {
            CompareSlider.Value = 0;
        }
        finally
        {
            _suppressSliderEvent = false;
        }

        RefreshAll();
    }

    private void RefreshAll()
    {
        var worldClock = AppServices.Current.WorldClock;
        var use24Hour = AppServices.Current.Coordinator.Settings.Use24HourFormat;
        var offset = TimeSpan.FromMinutes(_compareOffsetMinutes);
        var nowUtc = AppServices.Current.Coordinator.Clock.UtcNow;
        var refUtc = nowUtc + offset;
        var refLocal = TimeZoneInfo.ConvertTime(refUtc, AppServices.Current.Coordinator.Clock.LocalTimeZone);
        var realLocal = TimeZoneInfo.ConvertTime(nowUtc, AppServices.Current.Coordinator.Clock.LocalTimeZone);

        var hasOffset = _compareOffsetMinutes != 0;
        ResetCompareButton.Visibility = hasOffset ? Visibility.Visible : Visibility.Collapsed;
        CompareOffsetDetailText.Text = hasOffset
            ? $"({FormatMinutesOffsetKo(_compareOffsetMinutes)})"
            : "(현재 시간)";

        var localDayPrefix = (refLocal.Date - realLocal.Date).Days switch
        {
            < 0 => "어제 ",
            > 0 => "내일 ",
            _ => string.Empty,
        };
        CompareReferenceText.Text = $"기준 시간: {localDayPrefix}{TimeFormatter.FormatClockTimeKo(refLocal.Hour, refLocal.Minute, use24Hour)}";

        UpdateSolarSpotlight(refUtc);

        var localAnchor = FindLocalAnchorCity();
        var infos = worldClock.CompareAtLocalOffset(offset);
        RenderCityRows(infos, localAnchor, refLocal, use24Hour);
        RenderPins(infos, localAnchor, refLocal, use24Hour);
    }

    private void RenderPinsOnly()
    {
        var worldClock = AppServices.Current.WorldClock;
        var use24Hour = AppServices.Current.Coordinator.Settings.Use24HourFormat;
        var offset = TimeSpan.FromMinutes(_compareOffsetMinutes);
        var refUtc = AppServices.Current.Coordinator.Clock.UtcNow + offset;
        var refLocal = TimeZoneInfo.ConvertTime(refUtc, AppServices.Current.Coordinator.Clock.LocalTimeZone);
        var infos = worldClock.CompareAtLocalOffset(offset);
        RenderPins(infos, FindLocalAnchorCity(), refLocal, use24Hour);
    }

    private void BuildStaticMapGeometry()
    {
        var landGroup = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var polygon in CleanRoomLandPolygons)
        {
            if (polygon.Length < 3)
            {
                continue;
            }

            var segment = new PolyLineSegment();
            for (var i = 1; i < polygon.Length; i++)
            {
                segment.Points.Add(new Point(LonToX(polygon[i].Lon), LatToY(polygon[i].Lat)));
            }

            var figure = new PathFigure
            {
                StartPoint = new Point(LonToX(polygon[0].Lon), LatToY(polygon[0].Lat)),
                IsClosed = true,
                IsFilled = true,
            };
            figure.Segments.Add(segment);

            var geo = new PathGeometry();
            geo.Figures.Add(figure);
            landGroup.Children.Add(geo);
        }

        ContinentsPath.Data = landGroup;
    }

    private void UpdateSolarSpotlight(DateTimeOffset utcTime)
    {
        if (_oceanBitmap is null)
        {
            return;
        }

        var dayOfYear = utcTime.DayOfYear + (utcTime.Hour + utcTime.Minute / 60.0 + utcTime.Second / 3600.0) / 24.0;
        var declRad = -23.44 * Math.PI / 180.0 * Math.Cos(2.0 * Math.PI / 365.24 * (dayOfYear + 10.0));
        var declDeg = declRad * 180.0 / Math.PI;
        var utcHours = utcTime.Hour + utcTime.Minute / 60.0 + utcTime.Second / 3600.0;
        var b = 2.0 * Math.PI * (dayOfYear - 81.0) / 365.0;
        var eotMinutes = 9.87 * Math.Sin(2.0 * b) - 7.53 * Math.Cos(b) - 1.5 * Math.Sin(b);
        var subSolarLon = NormalizeLongitude((12.0 - utcHours) * 15.0 - eotMinutes / 4.0);
        var subSolarLonRad = subSolarLon * Math.PI / 180.0;

        var isLight = ActualTheme == ElementTheme.Light;

        // Pure vector RadialGradientBrush on ContinentsPath — zero rectangular bitmap seam on ocean in Dark OR Light!
        var centerU = Math.Clamp((subSolarLon - LonMin) / (LonMax - LonMin), 0.0, 1.0);
        var centerV = Math.Clamp((LatMax - declDeg) / (LatMax - LatMin), 0.0, 1.0);
        var landBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(centerU, centerV),
            GradientOrigin = new Point(centerU, centerV),
            RadiusX = 0.44,
            RadiusY = 0.72,
        };
        if (isLight)
        {
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xD2, 0xD9, 0xE3), Offset = 0.0 });
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xB9, 0xC2, 0xCE), Offset = 0.52 });
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xA3, 0xAE, 0xBD), Offset = 1.0 });
        }
        else
        {
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0x70, 0x73, 0x78), Offset = 0.0 });
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0x58, 0x5B, 0x60), Offset = 0.52 });
            landBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0x4A, 0x4D, 0x52), Offset = 1.0 });
        }

        ContinentsPath.Fill = landBrush;

        // Subtle feathered ocean wash (completely invisible in Light mode so zero rectangular crop ever shows).
        var sinDecl = Math.Sin(declRad);
        var cosDecl = Math.Cos(declRad);
        var colCosHa = new double[SpotlightWidth];
        for (var x = 0; x < SpotlightWidth; x++)
        {
            colCosHa[x] = Math.Cos(ColLonRad[x] - subSolarLonRad) * cosDecl;
        }

        var idx = 0;
        for (var y = 0; y < SpotlightHeight; y++)
        {
            var sinLatSinDecl = RowSinLat[y] * sinDecl;
            var cosLat = RowCosLat[y];
            var rowFade = RowEdgeFade[y];

            for (var x = 0; x < SpotlightWidth; x++)
            {
                if (isLight)
                {
                    _oceanPixels[idx++] = 0;
                    _oceanPixels[idx++] = 0;
                    _oceanPixels[idx++] = 0;
                    _oceanPixels[idx++] = 0;
                    continue;
                }

                var sinElev = sinLatSinDecl + cosLat * colCosHa[x];
                var dayT = (sinElev + 0.40) / 0.96;
                if (dayT < 0.0) dayT = 0.0;
                else if (dayT > 1.0) dayT = 1.0;
                var daySmooth = dayT * dayT * (3.0 - 2.0 * dayT);

                var dither = ((((x * 73856093) ^ (y * 19349663)) & 0xFF) / 255.0 - 0.5) * 0.76;
                var oceanA = (1.0 - daySmooth) * 28.0 * rowFade * ColEdgeFade[x] + dither;
                var aO = (byte)Math.Clamp(oceanA + 0.5, 0.0, 255.0);
                var afO = aO / 255.0;
                _oceanPixels[idx++] = (byte)(22 * afO + 0.5);
                _oceanPixels[idx++] = (byte)(16 * afO + 0.5);
                _oceanPixels[idx++] = (byte)(12 * afO + 0.5);
                _oceanPixels[idx++] = aO;
            }
        }

        using (var oceanStream = _oceanBitmap.PixelBuffer.AsStream())
        {
            oceanStream.Seek(0, System.IO.SeekOrigin.Begin);
            oceanStream.Write(_oceanPixels, 0, _oceanPixels.Length);
        }

        _oceanBitmap.Invalidate();
    }

    private static double[] PrecomputeRowTrig(bool isSin)
    {
        var arr = new double[SpotlightHeight];
        for (var y = 0; y < SpotlightHeight; y++)
        {
            var latDeg = LatMax - (y + 0.5) / SpotlightHeight * (LatMax - LatMin);
            var latRad = latDeg * Math.PI / 180.0;
            arr[y] = isSin ? Math.Sin(latRad) : Math.Cos(latRad);
        }

        return arr;
    }

    private static double[] PrecomputeColLonRad()
    {
        var arr = new double[SpotlightWidth];
        for (var x = 0; x < SpotlightWidth; x++)
        {
            var lonDeg = LonMin + (x + 0.5) / SpotlightWidth * (LonMax - LonMin);
            arr[x] = lonDeg * Math.PI / 180.0;
        }

        return arr;
    }

    private static double SmoothStep01(double value)
    {
        var t = Math.Clamp(value, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double[] PrecomputeRowEdgeFade()
    {
        var arr = new double[SpotlightHeight];
        for (var y = 0; y < SpotlightHeight; y++)
        {
            var v = (y + 0.5) / SpotlightHeight;
            arr[y] = SmoothStep01(v / 0.18) * SmoothStep01((1.0 - v) / 0.42);
        }

        return arr;
    }

    private static double[] PrecomputeColEdgeFade()
    {
        var arr = new double[SpotlightWidth];
        for (var x = 0; x < SpotlightWidth; x++)
        {
            var u = (x + 0.5) / SpotlightWidth;
            arr[x] = SmoothStep01(u / 0.16) * SmoothStep01((1.0 - u) / 0.16);
        }

        return arr;
    }

    private void RenderPins(
        IReadOnlyList<CityTimeInfo> infos,
        WorldCity? localAnchor,
        DateTimeOffset refLocal,
        bool use24Hour)
    {
        PinOverlayCanvas.Children.Clear();
        if (MapStageGrid.ActualWidth <= 10 || MapStageGrid.ActualHeight <= 10)
        {
            return;
        }

        var (offsetX, offsetY, _, _, scale) = GetMapRect();
        var isLight = ActualTheme == ElementTheme.Light;
        var pinFill = isLight ? Color.FromArgb(0xFF, 0x2B, 0x31, 0x3C) : Color.FromArgb(0xFF, 0xE2, 0xE4, 0xE8);
        var pinAccent = isLight ? Color.FromArgb(0xFF, 0x00, 0x67, 0xC0) : Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var pinHole = isLight ? Colors.White : Color.FromArgb(0xFF, 0x23, 0x26, 0x2B);
        var captionBg = isLight ? Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD8, 0x22, 0x25, 0x2B);
        var captionFg = isLight ? Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A) : Colors.White;
        var showCaptions = CompareToggleButton.IsChecked == true;

        var localCityEntry = localAnchor is null
            ? null
            : infos.FirstOrDefault(i => i.City.DisplayName == localAnchor.DisplayName && i.City.TimeZoneId == localAnchor.TimeZoneId);

        if (localAnchor is not null && localCityEntry is null)
        {
            var lx = offsetX + LonToX(localAnchor.Longitude) * scale;
            var ly = offsetY + LatToY(localAnchor.Latitude) * scale;
            var localTip = $"로컬 시간 · {localAnchor.DisplayName}\n{TimeFormatter.FormatClockTimeKo(refLocal.Hour, refLocal.Minute, use24Hour)} ({FormatUtcOffset(refLocal.Offset)})";
            AddTeardropPin(lx, ly, pinFill, pinHole, localTip, $"로컬 시간 {localAnchor.DisplayName} 핀", onClick: null, showLabel: false, labelText: null, captionBg, captionFg);
        }

        foreach (var info in infos)
        {
            var px = offsetX + LonToX(info.City.Longitude) * scale;
            var py = offsetY + LatToY(info.City.Latitude) * scale;
            var isHighlighted = _highlightedCityId == info.City.Id;
            var cityId = info.City.Id;
            var timeText = TimeFormatter.FormatClockTimeKo(info.CityLocalTime.Hour, info.CityLocalTime.Minute, use24Hour);
            var tooltip = $"{info.City.DisplayName}, {info.City.CountryName}\n{timeText} · {info.DayDeltaLabelKo}, {info.OffsetLabelKo} ({FormatUtcOffset(info.UtcOffset)})";
            var label = $"{info.City.DisplayName} {info.CityLocalTime.Hour:00}:{info.CityLocalTime.Minute:00}";

            AddTeardropPin(
                px,
                py,
                isHighlighted ? pinAccent : pinFill,
                pinHole,
                tooltip,
                $"{info.City.DisplayName} 지도 핀",
                onClick: () => OnPinClicked(cityId),
                showLabel: showCaptions || isHighlighted,
                labelText: label,
                captionBg,
                captionFg);
        }
    }

    private void AddTeardropPin(
        double tipX,
        double tipY,
        Color fillColor,
        Color holeColor,
        string tooltip,
        string automationName,
        Action? onClick,
        bool showLabel,
        string? labelText,
        Color captionBg,
        Color captionFg)
    {
        var geometry = new PathGeometry();
        var figure = new PathFigure { StartPoint = new Point(8, 22), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new BezierSegment { Point1 = new Point(8, 22), Point2 = new Point(1, 13.8), Point3 = new Point(1, 8.2) });
        figure.Segments.Add(new ArcSegment { Point = new Point(15, 8.2), Size = new Size(7, 7), SweepDirection = SweepDirection.Clockwise, IsLargeArc = true });
        figure.Segments.Add(new BezierSegment { Point1 = new Point(15, 13.8), Point2 = new Point(8, 22), Point3 = new Point(8, 22) });
        geometry.Figures.Add(figure);

        var pinScale = new ScaleTransform { ScaleX = 1, ScaleY = 1, CenterX = 8, CenterY = 22 };
        var pinGrid = new Grid { Width = 16, Height = 22, RenderTransform = pinScale };
        pinGrid.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Fill = new SolidColorBrush(fillColor),
        });
        pinGrid.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(holeColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0),
        });

        var pinButton = new Button
        {
            Width = 18,
            Height = 24,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = pinGrid,
        };
        pinButton.PointerEntered += (_, _) => AnimatePinScale(pinScale, 1.24);
        pinButton.PointerExited += (_, _) => AnimatePinScale(pinScale, 1.0);
        if (onClick is not null)
        {
            pinButton.Click += (_, _) => onClick();
        }

        ToolTipService.SetToolTip(pinButton, tooltip);
        AutomationProperties.SetName(pinButton, automationName);
        Canvas.SetLeft(pinButton, tipX - 9);
        Canvas.SetTop(pinButton, tipY - 22);
        PinOverlayCanvas.Children.Add(pinButton);

        if (showLabel && !string.IsNullOrEmpty(labelText))
        {
            var tb = new TextBlock
            {
                Text = labelText,
                FontSize = 11,
                Foreground = new SolidColorBrush(captionFg),
            };
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            var labelPill = new Border
            {
                Background = new SolidColorBrush(captionBg),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                IsHitTestVisible = false,
                Child = tb,
            };
            Canvas.SetLeft(labelPill, tipX - 28);
            Canvas.SetTop(labelPill, tipY + 4);
            PinOverlayCanvas.Children.Add(labelPill);
        }
    }

    private static void AnimatePinScale(ScaleTransform transform, double target)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        var ax = new DoubleAnimation { To = target, Duration = TimeSpan.FromMilliseconds(120), EasingFunction = ease };
        Storyboard.SetTarget(ax, transform);
        Storyboard.SetTargetProperty(ax, "ScaleX");

        var ay = new DoubleAnimation { To = target, Duration = TimeSpan.FromMilliseconds(120), EasingFunction = ease };
        Storyboard.SetTarget(ay, transform);
        Storyboard.SetTargetProperty(ay, "ScaleY");

        sb.Children.Add(ax);
        sb.Children.Add(ay);
        sb.Begin();
    }

    private void OnPinClicked(Guid cityId)
    {
        _highlightedCityId = _highlightedCityId == cityId ? null : cityId;
        RefreshAll();
    }

    private void RenderCityRows(
        IReadOnlyList<CityTimeInfo> infos,
        WorldCity? localAnchor,
        DateTimeOffset refLocal,
        bool use24Hour)
    {
        CityRowsPanel.Children.Clear();

        var isLight = ActualTheme == ElementTheme.Light;
        var rowBg = isLight ? Color.FromArgb(0xDB, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF);
        var rowBorder = isLight ? Color.FromArgb(0x14, 0x00, 0x00, 0x00) : Color.FromArgb(0x47, 0x00, 0x00, 0x00);
        var accentColor = isLight ? Color.FromArgb(0xFF, 0x00, 0x67, 0xC0) : Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var textPrimary = isLight ? Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A) : Colors.White;
        var textSecondary = isLight ? Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C) : Color.FromArgb(0xFF, 0xCF, 0xD1, 0xD2);
        var textTertiary = isLight ? Color.FromArgb(0xFF, 0x7A, 0x7D, 0x82) : Color.FromArgb(0xFF, 0x9E, 0xA0, 0xA5);
        var dstBg = isLight ? Color.FromArgb(0x1F, 0x00, 0x67, 0xC0) : Color.FromArgb(0x26, 0x4C, 0xC2, 0xFF);

        // Deduplicate if user added the local city (e.g., Seoul): show one unified "로컬 시간" row (with edit delete in Edit mode).
        var localEntryIndex = -1;
        if (localAnchor is not null)
        {
            for (var k = 0; k < infos.Count; k++)
            {
                if (infos[k].City.DisplayName == localAnchor.DisplayName &&
                    infos[k].City.TimeZoneId == localAnchor.TimeZoneId)
                {
                    localEntryIndex = k;
                    break;
                }
            }
        }

        var localEntry = localEntryIndex >= 0 ? infos[localEntryIndex] : null;
        var isLocalDaytime = refLocal.Hour is >= 6 and < 18;
        var localSubtitle = localAnchor is null ? TimeZoneInfo.Local.StandardName : localAnchor.DisplayName;
        var nonLocalCount = infos.Count - (localEntry is not null ? 1 : 0);

        CityRowsPanel.Children.Add(BuildHorizontalCityRow(
            isDaytime: isLocalDaytime,
            localTime: refLocal,
            use24Hour: use24Hour,
            cityName: "로컬 시간",
            subtitle: nonLocalCount == 0 ? string.Empty : localSubtitle,
            dateText: $"{refLocal:yyyy-MM-dd}",
            isDst: TimeZoneInfo.Local.IsDaylightSavingTime(refLocal),
            isHighlighted: localEntry is not null && _highlightedCityId == localEntry.City.Id,
            showEditActions: _isEditMode && localEntry is not null,
            cityId: localEntry?.City.Id ?? Guid.Empty,
            index: localEntryIndex,
            totalCount: infos.Count,
            animateEntrance: false,
            rowBg, rowBorder, accentColor, textPrimary, textSecondary, textTertiary, dstBg));

        var currentVisibleIds = new HashSet<Guid>();
        for (var i = 0; i < infos.Count; i++)
        {
            if (i == localEntryIndex)
            {
                currentVisibleIds.Add(infos[i].City.Id);
                continue;
            }

            var info = infos[i];
            currentVisibleIds.Add(info.City.Id);
            var isNew = _renderedCityIds.Count > 0 && !_renderedCityIds.Contains(info.City.Id);
            var tz = WorldClockService.ResolveTimeZone(info.City.TimeZoneId);
            var isDst = tz.IsDaylightSavingTime(info.CityLocalTime);
            var subtitle = $"{info.DayDeltaLabelKo}, {info.OffsetLabelKo}";
            var dateStr = $"{info.CityLocalTime:yyyy-MM-dd}";
            var isHighlighted = _highlightedCityId == info.City.Id;

            CityRowsPanel.Children.Add(BuildHorizontalCityRow(
                isDaytime: info.IsDaytime,
                localTime: info.CityLocalTime,
                use24Hour: use24Hour,
                cityName: info.City.DisplayName,
                subtitle: subtitle,
                dateText: dateStr,
                isDst: isDst,
                isHighlighted: isHighlighted,
                showEditActions: _isEditMode,
                cityId: info.City.Id,
                index: i,
                totalCount: infos.Count,
                animateEntrance: isNew,
                rowBg, rowBorder, accentColor, textPrimary, textSecondary, textTertiary, dstBg));
        }

        _renderedCityIds.Clear();
        foreach (var id in currentVisibleIds)
        {
            _renderedCityIds.Add(id);
        }

        EmptyHintText.Visibility = nonLocalCount == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildHorizontalCityRow(
        bool isDaytime,
        DateTimeOffset localTime,
        bool use24Hour,
        string cityName,
        string subtitle,
        string dateText,
        bool isDst,
        bool isHighlighted,
        bool showEditActions,
        Guid cityId,
        int index,
        int totalCount,
        bool animateEntrance,
        Color rowBg,
        Color rowBorder,
        Color accentColor,
        Color textPrimary,
        Color textSecondary,
        Color textTertiary,
        Color dstBg)
    {
        var rowSlide = new TranslateTransform { Y = animateEntrance ? 12.0 : 0.0 };
        var row = new Border
        {
            MinHeight = 64,
            Background = new SolidColorBrush(rowBg),
            BorderBrush = new SolidColorBrush(isHighlighted ? accentColor : rowBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(24, 12, 24, 12),
            RenderTransform = rowSlide,
        };

        if (animateEntrance && IsLoaded)
        {
            row.Opacity = 0.0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var sb = new Storyboard();
            var fade = new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
            Storyboard.SetTarget(fade, row);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var slide = new DoubleAnimation { From = 12.0, To = 0.0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
            Storyboard.SetTarget(slide, rowSlide);
            Storyboard.SetTargetProperty(slide, "Y");
            sb.Children.Add(fade);
            sb.Children.Add(slide);
            sb.Begin();
        }

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
            FontSize = 15,
            Glyph = isDaytime ? "\uE706" : "\uE708",
            Foreground = new SolidColorBrush(textSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        ToolTipService.SetToolTip(icon, isDaytime ? "낮" : "밤");
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var timePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (use24Hour)
        {
            var digits = new TextBlock
            {
                Text = $"{localTime.Hour:00}:{localTime.Minute:00}",
                FontFamily = (FontFamily)Application.Current.Resources["ClockDisplayFontFamily"],
                FontSize = 28,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(textPrimary),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            Typography.SetNumeralAlignment(digits, FontNumeralAlignment.Tabular);
            Typography.SetNumeralStyle(digits, FontNumeralStyle.Lining);
            timePanel.Children.Add(digits);
        }
        else
        {
            var hour12 = localTime.Hour % 12;
            if (hour12 == 0)
            {
                hour12 = 12;
            }

            var digits = new TextBlock
            {
                Text = $"{hour12}:{localTime.Minute:00}",
                FontFamily = (FontFamily)Application.Current.Resources["ClockDisplayFontFamily"],
                FontSize = 28,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(textPrimary),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            Typography.SetNumeralAlignment(digits, FontNumeralAlignment.Tabular);
            Typography.SetNumeralStyle(digits, FontNumeralStyle.Lining);
            timePanel.Children.Add(digits);

            timePanel.Children.Add(new TextBlock
            {
                Text = localTime.Hour < 12 ? "오전" : "오후",
                FontSize = 12,
                Foreground = new SolidColorBrush(textSecondary),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
            });
        }

        Grid.SetColumn(timePanel, 1);
        grid.Children.Add(timePanel);

        var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        namePanel.Children.Add(new TextBlock
        {
            Text = cityName,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(textPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        if (!string.IsNullOrEmpty(subtitle))
        {
            namePanel.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Foreground = new SolidColorBrush(textTertiary),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        if (isDst)
        {
            namePanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(dstBg),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "썸머타임",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(accentColor),
                },
            });
        }

        Grid.SetColumn(namePanel, 2);
        grid.Children.Add(namePanel);

        var dateBlock = new TextBlock
        {
            Text = dateText,
            FontSize = 13,
            Foreground = new SolidColorBrush(textSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, showEditActions ? 8 : 24, 0),
        };
        Typography.SetNumeralAlignment(dateBlock, FontNumeralAlignment.Tabular);
        Grid.SetColumn(dateBlock, 3);
        grid.Children.Add(dateBlock);

        if (showEditActions && cityId != Guid.Empty)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
            };

            var upBtn = CreateMiniIconButton("\uE74A", "위로 이동", isEnabled: index > 0);
            upBtn.Click += (_, _) => AppServices.Current.WorldClock.MoveCity(cityId, index - 1);
            actions.Children.Add(upBtn);

            var downBtn = CreateMiniIconButton("\uE74B", "아래로 이동", isEnabled: index < totalCount - 1);
            downBtn.Click += (_, _) => AppServices.Current.WorldClock.MoveCity(cityId, index + 1);
            actions.Children.Add(downBtn);

            var delBtn = CreateMiniIconButton("\uE74D", "삭제", isEnabled: true);
            delBtn.Click += (_, _) =>
            {
                if (_highlightedCityId == cityId)
                {
                    _highlightedCityId = null;
                }

                AppServices.Current.WorldClock.RemoveCity(cityId);
            };
            actions.Children.Add(delBtn);

            Grid.SetColumn(actions, 4);
            grid.Children.Add(actions);

            if (IsLoaded)
            {
                actions.Opacity = 0.0;
                var sb = new Storyboard();
                var fade = new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(fade, actions);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);
                sb.Begin();
            }
        }

        row.Child = grid;
        if (cityId != Guid.Empty)
        {
            row.Tapped += (_, e) =>
            {
                if (e.OriginalSource is FrameworkElement fe && FindAncestor<Button>(fe) is not null)
                {
                    return;
                }

                _highlightedCityId = _highlightedCityId == cityId ? null : cityId;
                RefreshAll();
            };
        }

        return row;
    }

    private Button CreateMiniIconButton(string glyph, string tooltip, bool isEnabled)
    {
        var btn = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            IsEnabled = isEnabled,
            Content = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 13,
                Glyph = glyph,
            },
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }

    private async void OnAddCityClick(object sender, RoutedEventArgs e)
    {
        if (_isDialogOpen || XamlRoot is null)
        {
            return;
        }

        _isDialogOpen = true;
        try
        {
            await ShowAddCityDialogAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private async Task ShowAddCityDialogAsync()
    {
        var use24Hour = AppServices.Current.Coordinator.Settings.Use24HourFormat;
        var worldClock = AppServices.Current.WorldClock;
        var existingKeys = new HashSet<string>(
            worldClock.Cities.Select(c => $"{c.DisplayName}|{c.TimeZoneId}"),
            StringComparer.OrdinalIgnoreCase);

        var isLight = ActualTheme == ElementTheme.Light;
        var textPrimary = isLight ? Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A) : Colors.White;
        var textSecondary = isLight ? Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C) : Color.FromArgb(0xFF, 0xCF, 0xD1, 0xD2);
        var accentColor = isLight ? Color.FromArgb(0xFF, 0x00, 0x67, 0xC0) : Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var badgeBg = isLight ? Color.FromArgb(0x16, 0x00, 0x00, 0x00) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);

        var searchBox = new TextBox
        {
            PlaceholderText = "도시 또는 국가 검색 (예: 뉴욕, Tokyo, UTC)",
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetName(searchBox, "도시 검색");

        var resultsList = new ListView
        {
            Height = 320,
            SelectionMode = ListViewSelectionMode.Single,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(isLight ? Color.FromArgb(0x1A, 0x00, 0x00, 0x00) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(4),
        };

        var statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(textSecondary),
            Margin = new Thickness(0, 6, 0, 0),
        };

        var body = new StackPanel { Width = 360, Spacing = 4 };
        body.Children.Add(searchBox);
        body.Children.Add(resultsList);
        body.Children.Add(statusText);

        var dialog = new ContentDialog
        {
            Title = "도시 추가",
            PrimaryButtonText = "추가",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            Content = body,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
        };

        WorldCity? chosenCity = null;
        var quickConfirmed = false;

        void PopulateResults(string? query)
        {
            var matches = worldClock.SearchCatalog(query);
            resultsList.Items.Clear();

            var nowUtc = AppServices.Current.Coordinator.Clock.UtcNow;
            foreach (var city in matches)
            {
                var info = worldClock.GetCityTimeInfo(city, nowUtc);
                var key = $"{city.DisplayName}|{city.TimeZoneId}";
                var alreadyAdded = existingKeys.Contains(key);

                var rowGrid = new Grid { Padding = new Thickness(4, 6, 4, 6), ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Spacing = 1 };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                titleRow.Children.Add(new TextBlock
                {
                    Text = city.DisplayName,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(alreadyAdded ? textSecondary : textPrimary),
                });
                if (alreadyAdded)
                {
                    titleRow.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(badgeBg),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(6, 1, 6, 1),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "추가됨",
                            FontSize = 10,
                            Foreground = new SolidColorBrush(textSecondary),
                        },
                    });
                }

                left.Children.Add(titleRow);
                left.Children.Add(new TextBlock
                {
                    Text = $"{city.EnglishName} · {city.CountryName}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(textSecondary),
                });
                Grid.SetColumn(left, 0);
                rowGrid.Children.Add(left);

                var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                var timePreview = new TextBlock
                {
                    Text = TimeFormatter.FormatClockTimeKo(info.CityLocalTime.Hour, info.CityLocalTime.Minute, use24Hour),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(alreadyAdded ? textSecondary : accentColor),
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                Typography.SetNumeralAlignment(timePreview, FontNumeralAlignment.Tabular);
                right.Children.Add(timePreview);
                right.Children.Add(new TextBlock
                {
                    Text = FormatUtcOffset(info.UtcOffset),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(textSecondary),
                    HorizontalAlignment = HorizontalAlignment.Right,
                });
                Grid.SetColumn(right, 1);
                rowGrid.Children.Add(right);

                var item = new ListViewItem
                {
                    Content = rowGrid,
                    Tag = (city, alreadyAdded),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = !alreadyAdded,
                };
                resultsList.Items.Add(item);
            }

            statusText.Text = matches.Count == 0
                ? "일치하는 도시가 없습니다."
                : $"검색 결과 {matches.Count}개 도시";
            dialog.IsPrimaryButtonEnabled = false;
            chosenCity = null;
        }

        searchBox.TextChanged += (_, _) => PopulateResults(searchBox.Text);
        resultsList.SelectionChanged += (_, _) =>
        {
            if (resultsList.SelectedItem is ListViewItem { Tag: ValueTuple<WorldCity, bool> tag } && !tag.Item2)
            {
                chosenCity = tag.Item1;
                dialog.IsPrimaryButtonEnabled = true;
            }
            else
            {
                chosenCity = null;
                dialog.IsPrimaryButtonEnabled = false;
            }
        };

        resultsList.DoubleTapped += (_, _) =>
        {
            if (chosenCity is not null)
            {
                quickConfirmed = true;
                dialog.Hide();
            }
        };

        PopulateResults(string.Empty);

        var result = await dialog.ShowAsync();
        if ((result == ContentDialogResult.Primary || quickConfirmed) && chosenCity is not null)
        {
            var added = worldClock.AddCity(chosenCity);
            _highlightedCityId = added.Id;
            RefreshAll();
        }
    }

    private static WorldCity? FindLocalAnchorCity()
    {
        var localTz = TimeZoneInfo.Local;
        var exact = WorldClockService.Catalog.FirstOrDefault(c =>
            string.Equals(WorldClockService.ResolveTimeZone(c.TimeZoneId).Id, localTz.Id, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var localOffset = localTz.GetUtcOffset(DateTimeOffset.UtcNow);
        return WorldClockService.Catalog.FirstOrDefault(c =>
            WorldClockService.ResolveTimeZone(c.TimeZoneId).GetUtcOffset(DateTimeOffset.UtcNow) == localOffset);
    }

    private static string FormatUtcOffset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "UTC+0";
        }

        var sign = offset > TimeSpan.Zero ? "+" : "-";
        var abs = offset.Duration();
        return abs.Minutes == 0
            ? $"UTC{sign}{(int)abs.TotalHours}"
            : $"UTC{sign}{(int)abs.TotalHours}:{abs.Minutes:00}";
    }

    private static string FormatMinutesOffsetKo(int minutes)
    {
        if (minutes == 0)
        {
            return "+0시간";
        }

        var sign = minutes > 0 ? "+" : "-";
        var abs = Math.Abs(minutes);
        var h = abs / 60;
        var m = abs % 60;
        if (h == 0)
        {
            return $"{sign}{m}분";
        }

        return m == 0 ? $"{sign}{h}시간" : $"{sign}{h}시간 {m}분";
    }

    private static double LonToX(double lon) => (lon - LonMin) / (LonMax - LonMin) * MapLogicalWidth;

    private static double LatToY(double lat) => (LatMax - Math.Clamp(lat, LatMin, LatMax)) / (LatMax - LatMin) * MapLogicalHeight;

    private static double NormalizeLongitude(double lon)
    {
        while (lon > 180.0) lon -= 360.0;
        while (lon < -180.0) lon += 360.0;
        return lon;
    }

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        var current = element;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    // Crisp hand-authored clean-room (longitude, latitude) continent and major island outlines.
    private static (double Lon, double Lat)[][] BuildCleanRoomLandPolygons() => new (double Lon, double Lat)[][]
    {
        // North & Central America (refined Hudson Bay, Alaska, Baja, Florida, Panama)
        new (double Lon, double Lat)[]
        {
            (-168.0, 65.8), (-165.0, 68.5), (-156.5, 71.2), (-141.0, 69.8), (-128.0, 70.2),
            (-120.0, 69.0), (-110.0, 68.0), (-96.0, 68.5), (-92.0, 64.5), (-94.5, 59.0),
            (-88.0, 56.8), (-82.5, 54.0), (-79.5, 51.5), (-77.5, 55.5), (-78.0, 62.2),
            (-71.5, 61.5), (-65.0, 60.2), (-60.0, 55.5), (-55.8, 52.0), (-61.0, 50.2),
            (-65.0, 48.8), (-64.2, 46.0), (-60.0, 46.0), (-65.5, 43.5), (-70.0, 42.0),
            (-71.5, 41.4), (-74.0, 40.5), (-75.5, 38.0), (-76.0, 35.2), (-78.8, 33.8),
            (-81.2, 31.0), (-80.2, 25.4), (-81.6, 25.2), (-82.6, 27.5), (-83.5, 29.8),
            (-86.5, 30.3), (-89.2, 29.2), (-93.8, 29.7), (-97.2, 27.8), (-97.5, 23.5),
            (-96.2, 19.2), (-92.2, 18.6), (-90.4, 21.2), (-87.0, 21.4), (-87.6, 18.4),
            (-88.2, 16.0), (-84.0, 15.8), (-83.2, 13.0), (-83.0, 9.8), (-80.0, 9.2),
            (-77.8, 8.2), (-79.2, 7.6), (-82.8, 8.4), (-85.8, 10.6), (-87.8, 12.8),
            (-92.2, 14.6), (-96.0, 15.8), (-101.8, 17.8), (-105.5, 20.5), (-107.2, 24.0),
            (-110.5, 28.0), (-113.5, 31.4), (-114.6, 30.8), (-112.4, 26.8), (-109.9, 23.0),
            (-112.8, 26.2), (-115.6, 29.8), (-117.2, 32.6), (-120.6, 34.5), (-122.4, 37.8),
            (-124.2, 40.5), (-124.4, 43.2), (-124.5, 48.2), (-128.0, 51.0), (-131.5, 55.0),
            (-137.0, 58.6), (-141.0, 60.0), (-147.8, 60.8), (-151.6, 59.2), (-155.0, 57.0),
            (-161.5, 55.0), (-164.0, 55.6), (-158.0, 58.8), (-162.5, 59.8), (-166.2, 60.2),
            (-165.4, 62.5), (-161.8, 63.8), (-165.8, 64.5),
        },
        // Greenland
        new (double Lon, double Lat)[]
        {
            (-44.0, 60.0), (-41.5, 62.5), (-37.0, 65.8), (-29.5, 68.5), (-22.0, 70.5),
            (-19.5, 74.0), (-18.5, 78.2), (-23.0, 81.2), (-33.0, 82.8), (-48.0, 82.6),
            (-62.0, 80.5), (-69.5, 78.0), (-64.0, 75.5), (-56.5, 73.0), (-53.5, 68.5),
            (-52.2, 64.2), (-48.5, 61.0),
        },
        // Baffin Island
        new (double Lon, double Lat)[]
        {
            (-86.0, 73.0), (-78.0, 73.2), (-71.5, 70.5), (-63.5, 66.8), (-66.8, 63.2),
            (-73.5, 64.2), (-77.2, 66.0), (-82.5, 70.0),
        },
        // Cuba
        new (double Lon, double Lat)[]
        {
            (-84.5, 22.0), (-81.2, 23.0), (-77.2, 21.8), (-74.4, 20.1), (-77.8, 20.4), (-82.2, 21.6),
        },
        // South America (tighter authentic taper)
        new (double Lon, double Lat)[]
        {
            (-77.5, 8.6), (-75.2, 10.6), (-71.8, 12.0), (-66.5, 10.6), (-61.2, 9.8),
            (-57.0, 6.2), (-51.8, 3.8), (-49.5, 0.2), (-45.0, -2.0), (-40.2, -3.2),
            (-35.2, -5.8), (-34.8, -8.2), (-38.5, -13.0), (-39.0, -17.5), (-41.0, -22.8),
            (-45.5, -23.6), (-48.6, -26.8), (-51.0, -30.8), (-53.5, -34.2), (-57.2, -37.2),
            (-62.2, -39.0), (-65.0, -42.6), (-65.8, -46.2), (-67.8, -50.2), (-68.4, -54.2),
            (-72.2, -54.4), (-74.8, -51.5), (-74.0, -46.0), (-73.2, -39.5), (-71.6, -33.0),
            (-71.2, -26.5), (-70.4, -18.5), (-74.8, -14.8), (-77.4, -11.5), (-80.8, -6.2),
            (-80.2, -2.2), (-79.0, 1.8), (-77.2, 5.2),
        },
        // Eurasia (crisp Europe, Mediterranean, Black/Red Sea hints, Arabia, India, SE Asia, Korea, Siberia)
        new (double Lon, double Lat)[]
        {
            (-9.2, 37.2), (-8.8, 41.8), (-4.2, 43.4), (-1.4, 43.8), (-2.5, 47.0),
            (-4.6, 48.2), (1.8, 50.8), (4.6, 52.8), (8.4, 54.0), (8.6, 57.0),
            (10.8, 57.5), (10.6, 54.5), (14.5, 54.0), (19.6, 54.8), (22.8, 57.5),
            (24.8, 59.5), (29.0, 60.0), (22.5, 60.8), (21.5, 63.5), (24.8, 65.8),
            (21.2, 63.8), (18.4, 60.0), (16.4, 56.6), (13.0, 55.6), (11.8, 58.6),
            (6.0, 59.2), (5.2, 61.8), (10.5, 64.5), (16.8, 68.5), (24.0, 70.8),
            (31.2, 69.8), (39.5, 67.5), (43.5, 68.2), (53.5, 69.0), (61.5, 69.8),
            (69.5, 72.2), (76.0, 72.0), (86.5, 73.8), (104.0, 76.2), (114.0, 73.6),
            (126.5, 73.0), (142.0, 71.8), (158.0, 70.0), (171.0, 68.8), (178.0, 66.2),
            (172.0, 63.0), (164.0, 60.2), (162.5, 56.5), (158.5, 51.4), (155.5, 56.0),
            (148.5, 59.6), (140.5, 58.5), (136.5, 54.8), (140.5, 50.8), (136.8, 45.8),
            (131.2, 42.6),
            // Korean Peninsula (calibrated tightly around Seoul 126.98E, 37.57N & Busan 129.08E, 35.18N)
            (129.2, 39.2), (129.5, 35.1), (126.2, 34.4), (125.6, 37.6), (124.5, 39.9),
            // China coast
            (121.8, 39.0), (117.6, 38.8), (121.8, 37.0), (120.2, 35.0), (121.9, 31.2),
            (121.2, 28.0), (117.8, 24.4), (114.0, 22.3), (109.6, 20.6), (106.2, 20.4),
            (108.8, 15.2), (109.2, 12.2), (105.0, 8.8), (101.8, 12.8), (100.4, 13.5),
            (100.8, 7.2), (103.8, 1.3), (100.6, 4.4), (98.6, 11.2), (96.8, 16.5),
            (92.6, 21.6), (88.4, 22.0), (84.8, 19.2), (80.3, 13.2), (77.6, 8.1),
            (74.2, 13.8), (72.6, 20.2), (69.0, 23.2), (64.2, 25.2), (57.2, 25.8),
            (54.2, 26.8), (50.0, 29.8), (51.2, 25.6), (59.4, 22.6), (54.0, 17.2),
            (44.0, 12.8), (39.6, 19.8), (35.0, 29.0), (32.6, 31.2), (35.4, 33.8),
            (36.0, 36.6), (29.2, 36.6), (26.6, 38.4), (26.6, 40.2), (28.8, 41.2),
            (25.2, 40.8), (23.2, 37.6), (21.6, 36.8), (19.6, 40.0), (15.0, 44.5),
            (13.2, 45.6), (15.8, 41.8), (18.2, 40.0), (15.8, 38.0), (12.6, 41.6),
            (9.0, 44.2), (4.6, 43.4), (1.0, 40.6), (-0.8, 37.4), (-5.8, 36.0),
        },
        // Great Britain
        new (double Lon, double Lat)[]
        {
            (-5.4, 50.2), (1.4, 51.2), (1.6, 52.8), (-0.2, 54.4), (-1.8, 57.5),
            (-4.8, 58.5), (-5.6, 55.4), (-4.0, 53.2), (-5.0, 51.6),
        },
        // Ireland
        new (double Lon, double Lat)[]
        {
            (-9.8, 51.8), (-6.2, 52.2), (-5.9, 54.8), (-8.4, 55.2), (-9.9, 53.8),
        },
        // Iceland
        new (double Lon, double Lat)[]
        {
            (-24.0, 64.0), (-20.8, 63.5), (-14.2, 64.4), (-15.0, 66.2), (-22.8, 66.0),
        },
        // Africa (crisp Horn, Gulf of Guinea, Cape)
        new (double Lon, double Lat)[]
        {
            (-17.4, 14.8), (-16.2, 20.8), (-13.0, 27.6), (-6.0, 35.6), (2.8, 36.8),
            (10.6, 37.0), (11.2, 33.4), (19.8, 32.6), (24.8, 31.8), (32.4, 31.2),
            (36.2, 23.8), (39.6, 15.8), (43.2, 12.0), (50.8, 11.6), (47.2, 4.4),
            (40.6, -2.8), (40.4, -12.6), (35.4, -19.8), (32.6, -26.2), (27.2, -33.2),
            (18.6, -34.2), (15.2, -26.6), (12.2, -17.8), (12.8, -6.2), (9.2, 2.2),
            (4.8, 5.2), (-2.0, 5.2), (-8.2, 5.0), (-12.4, 7.6), (-15.6, 11.2),
        },
        // Madagascar
        new (double Lon, double Lat)[]
        {
            (44.2, -25.0), (47.0, -24.8), (49.8, -15.6), (49.2, -12.2), (46.2, -15.6), (44.0, -20.8),
        },
        // Sri Lanka
        new (double Lon, double Lat)[]
        {
            (79.9, 6.2), (81.7, 7.4), (80.5, 9.6), (79.8, 7.8),
        },
        // Japan (Honshu + Hokkaido + Kyushu refined)
        new (double Lon, double Lat)[]
        {
            (130.0, 31.4), (131.8, 32.8), (135.5, 33.6), (139.6, 35.1), (140.9, 37.8),
            (141.6, 40.8), (145.4, 43.2), (144.0, 44.8), (141.4, 44.4), (139.8, 41.2),
            (139.2, 37.6), (136.4, 36.6), (132.4, 35.2), (130.2, 33.4),
        },
        // Taiwan
        new (double Lon, double Lat)[]
        {
            (120.2, 22.0), (121.5, 22.6), (121.8, 25.1), (120.6, 24.8), (120.1, 23.0),
        },
        // Philippines (Luzon + Mindanao)
        new (double Lon, double Lat)[]
        {
            (120.0, 14.2), (122.6, 13.2), (123.2, 16.5), (121.6, 18.4), (120.0, 16.2),
        },
        new (double Lon, double Lat)[]
        {
            (122.4, 7.1), (126.0, 6.9), (126.0, 9.4), (123.8, 9.1),
        },
        // Sumatra
        new (double Lon, double Lat)[]
        {
            (95.4, 5.4), (99.0, 3.0), (105.6, -5.6), (103.6, -5.2), (97.6, 1.4),
        },
        // Java
        new (double Lon, double Lat)[]
        {
            (105.9, -6.2), (114.4, -8.2), (113.8, -7.4), (106.6, -5.8),
        },
        // Borneo
        new (double Lon, double Lat)[]
        {
            (109.2, 1.4), (115.2, 4.6), (118.6, 5.0), (117.4, 0.2), (115.2, -3.6), (110.6, -3.0),
        },
        // New Guinea
        new (double Lon, double Lat)[]
        {
            (131.6, -1.6), (136.4, -2.6), (143.8, -4.6), (150.2, -10.0), (146.0, -8.8),
            (140.0, -8.2), (134.6, -4.4),
        },
        // Australia (refined Gulf of Carpentaria + Great Australian Bight)
        new (double Lon, double Lat)[]
        {
            (114.2, -22.2), (122.0, -17.6), (129.8, -12.6), (136.2, -12.4), (137.0, -15.6),
            (141.0, -16.8), (142.4, -11.0), (146.0, -17.2), (150.6, -22.2), (153.2, -27.2),
            (151.4, -33.8), (149.6, -37.5), (141.0, -38.0), (136.2, -34.6), (130.0, -31.8),
            (122.8, -33.8), (115.2, -34.0), (113.6, -26.8),
        },
        // Tasmania
        new (double Lon, double Lat)[]
        {
            (144.8, -40.9), (148.0, -40.9), (147.6, -43.3), (145.6, -43.1),
        },
        // New Zealand - North & South Islands
        new (double Lon, double Lat)[]
        {
            (172.8, -34.8), (174.9, -36.8), (178.2, -37.8), (175.4, -41.2), (173.8, -38.8),
        },
        new (double Lon, double Lat)[]
        {
            (172.4, -40.9), (174.0, -41.8), (171.2, -44.6), (168.0, -46.2), (167.0, -44.6), (170.5, -42.0),
        },
    };
}
