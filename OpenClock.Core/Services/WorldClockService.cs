using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

public sealed class WorldClockService
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private readonly List<WorldCity> _cities = new();

    public event EventHandler? StateChanged;

    public WorldClockService(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public IReadOnlyList<WorldCity> Cities
    {
        get
        {
            lock (_sync)
            {
                return _cities.OrderBy(c => c.SortOrder).Select(c => c.Clone()).ToList();
            }
        }
    }

    public static IReadOnlyList<WorldCity> Catalog { get; } = BuildCatalog();

    public void LoadFrom(IEnumerable<WorldCity> cities)
    {
        ArgumentNullException.ThrowIfNull(cities);
        lock (_sync)
        {
            _cities.Clear();
            var idx = 0;
            foreach (var city in cities.OrderBy(c => c.SortOrder))
            {
                var clone = city.Clone();
                clone.SortOrder = idx++;
                _cities.Add(clone);
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<WorldCity> Snapshot()
    {
        lock (_sync)
        {
            return _cities.OrderBy(c => c.SortOrder).Select(c => c.Clone()).ToList();
        }
    }

    public WorldCity AddCity(WorldCity city)
    {
        ArgumentNullException.ThrowIfNull(city);
        WorldCity added;
        lock (_sync)
        {
            var nextOrder = _cities.Count == 0 ? 0 : _cities.Max(c => c.SortOrder) + 1;
            var clone = city.Clone();
            clone.Id = clone.Id == Guid.Empty ? Guid.NewGuid() : clone.Id;
            clone.SortOrder = nextOrder;
            _cities.Add(clone);
            added = clone.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return added;
    }

    public bool RemoveCity(Guid id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _cities.RemoveAll(c => c.Id == id) > 0;
            if (removed)
            {
                for (var i = 0; i < _cities.Count; i++)
                {
                    _cities[i].SortOrder = i;
                }
            }
        }

        if (removed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public bool MoveCity(Guid id, int newIndex)
    {
        bool moved = false;
        lock (_sync)
        {
            var ordered = _cities.OrderBy(c => c.SortOrder).ToList();
            var oldIndex = ordered.FindIndex(c => c.Id == id);
            if (oldIndex >= 0)
            {
                newIndex = Math.Clamp(newIndex, 0, ordered.Count - 1);
                if (oldIndex != newIndex)
                {
                    var item = ordered[oldIndex];
                    ordered.RemoveAt(oldIndex);
                    ordered.Insert(newIndex, item);
                    for (var i = 0; i < ordered.Count; i++)
                    {
                        ordered[i].SortOrder = i;
                    }

                    moved = true;
                }
            }
        }

        if (moved)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return moved;
    }

    public IReadOnlyList<WorldCity> SearchCatalog(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Catalog;
        }

        var trimmed = query.Trim();
        return Catalog
            .Where(c =>
                c.DisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.EnglishName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.CountryName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.TimeZoneId.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public CityTimeInfo GetCityTimeInfo(WorldCity city, DateTimeOffset? referenceTimeUtc = null)
    {
        ArgumentNullException.ThrowIfNull(city);
        var refUtc = referenceTimeUtc ?? _clock.UtcNow;
        var localTz = _clock.LocalTimeZone;
        var cityTz = ResolveTimeZone(city.TimeZoneId, localTz);

        var localTime = TimeZoneInfo.ConvertTime(refUtc, localTz);
        var cityTime = TimeZoneInfo.ConvertTime(refUtc, cityTz);

        var offsetFromLocal = cityTime.Offset - localTime.Offset;
        var dayDelta = (cityTime.Date - localTime.Date).Days;
        var dayLabel = dayDelta switch
        {
            < 0 => "어제",
            > 0 => "내일",
            _ => "오늘",
        };

        var isSameTz = offsetFromLocal == TimeSpan.Zero;
        var offsetLabel = FormatOffsetFromLocalKo(offsetFromLocal);
        var phase = ClassifyDaylight(cityTime.Hour);
        var isDaytime = cityTime.Hour is >= 6 and < 18;

        return new CityTimeInfo(
            city.Clone(),
            localTime,
            cityTime,
            cityTime.Offset,
            offsetFromLocal,
            dayDelta,
            dayLabel,
            offsetLabel,
            isDaytime,
            phase,
            isSameTz);
    }

    public IReadOnlyList<CityTimeInfo> CompareAtLocalOffset(TimeSpan offsetFromNow)
    {
        var referenceUtc = _clock.UtcNow + offsetFromNow;
        return Cities.Select(c => GetCityTimeInfo(c, referenceUtc)).ToList();
    }

    public static DaylightPhase ClassifyDaylight(int hour24) => hour24 switch
    {
        >= 5 and < 7 => DaylightPhase.Dawn,
        >= 7 and < 17 => DaylightPhase.Day,
        >= 17 and < 20 => DaylightPhase.Dusk,
        _ => DaylightPhase.Night,
    };

    public static string FormatOffsetFromLocalKo(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "현지 시간과 동일";
        }

        var sign = offset > TimeSpan.Zero ? "+" : "-";
        var abs = offset.Duration();
        var hours = (int)abs.TotalHours;
        var minutes = abs.Minutes;
        if (minutes == 0)
        {
            return $"{sign}{hours}시간";
        }

        return $"{sign}{hours}시간 {minutes}분";
    }

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId, TimeZoneInfo? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException)
            {
                if (TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out var winId))
                {
                    try
                    {
                        return TimeZoneInfo.FindSystemTimeZoneById(winId);
                    }
                    catch
                    {
                        // Ignore and fallback below.
                    }
                }
            }
            catch (InvalidTimeZoneException)
            {
                // Ignore and fallback below.
            }
        }

        return fallback ?? TimeZoneInfo.Local;
    }

    private static IReadOnlyList<WorldCity> BuildCatalog()
    {
        static WorldCity City(string ko, string en, string country, string tz, double lat, double lon) => new()
        {
            DisplayName = ko,
            EnglishName = en,
            CountryName = country,
            TimeZoneId = tz,
            Latitude = lat,
            Longitude = lon,
        };

        return new[]
        {
            City("서울", "Seoul", "대한민국", "Korea Standard Time", 37.5665, 126.9780),
            City("부산", "Busan", "대한민국", "Korea Standard Time", 35.1796, 129.0756),
            City("도쿄", "Tokyo", "일본", "Tokyo Standard Time", 35.6762, 139.6503),
            City("오사카", "Osaka", "일본", "Tokyo Standard Time", 34.6937, 135.5023),
            City("베이징", "Beijing", "중국", "China Standard Time", 39.9042, 116.4074),
            City("상하이", "Shanghai", "중국", "China Standard Time", 31.2304, 121.4737),
            City("홍콩", "Hong Kong", "홍콩", "China Standard Time", 22.3193, 114.1694),
            City("타이베이", "Taipei", "대만", "Taipei Standard Time", 25.0330, 121.5654),
            City("싱가포르", "Singapore", "싱가포르", "Singapore Standard Time", 1.3521, 103.8198),
            City("방콕", "Bangkok", "태국", "SE Asia Standard Time", 13.7563, 100.5018),
            City("하노이", "Hanoi", "베트남", "SE Asia Standard Time", 21.0285, 105.8542),
            City("자카르타", "Jakarta", "인도네시아", "SE Asia Standard Time", -6.2088, 106.8456),
            City("마닐라", "Manila", "필리핀", "Singapore Standard Time", 14.5995, 120.9842),
            City("쿠알라룸푸르", "Kuala Lumpur", "말레이시아", "Singapore Standard Time", 3.1390, 101.6869),
            City("뉴델리", "New Delhi", "인도", "India Standard Time", 28.6139, 77.2090),
            City("뭄바이", "Mumbai", "인도", "India Standard Time", 19.0760, 72.8777),
            City("두바이", "Dubai", "아랍에미리트", "Arabian Standard Time", 25.2048, 55.2708),
            City("리야드", "Riyadh", "사우디아라비아", "Arab Standard Time", 24.7136, 46.6753),
            City("이스탄불", "Istanbul", "튀르키예", "Turkey Standard Time", 41.0082, 28.9784),
            City("모스크바", "Moscow", "러시아", "Russian Standard Time", 55.7558, 37.6173),
            City("카이로", "Cairo", "이집트", "Egypt Standard Time", 30.0444, 31.2357),
            City("요하네스버그", "Johannesburg", "남아프리카공화국", "South Africa Standard Time", -26.2041, 28.0473),
            City("아테네", "Athens", "그리스", "GTB Standard Time", 37.9838, 23.7275),
            City("베를린", "Berlin", "독일", "W. Europe Standard Time", 52.5200, 13.4050),
            City("프랑크푸르트", "Frankfurt", "독일", "W. Europe Standard Time", 50.1109, 8.6821),
            City("파리", "Paris", "프랑스", "Romance Standard Time", 48.8566, 2.3522),
            City("로마", "Rome", "이탈리아", "W. Europe Standard Time", 41.9028, 12.4964),
            City("마드리드", "Madrid", "스페인", "Romance Standard Time", 40.4168, -3.7038),
            City("암스테르담", "Amsterdam", "네덜란드", "W. Europe Standard Time", 52.3676, 4.9041),
            City("취리히", "Zurich", "스위스", "W. Europe Standard Time", 47.3769, 8.5417),
            City("스톡홀름", "Stockholm", "스웨덴", "W. Europe Standard Time", 59.3293, 18.0686),
            City("런던", "London", "영국", "GMT Standard Time", 51.5072, -0.1276),
            City("더블린", "Dublin", "아일랜드", "GMT Standard Time", 53.3498, -6.2603),
            City("리스본", "Lisbon", "포르투갈", "GMT Standard Time", 38.7223, -9.1393),
            City("레이캬비크", "Reykjavik", "아이슬란드", "Greenwich Standard Time", 64.1466, -21.9426),
            City("뉴욕", "New York", "미국", "Eastern Standard Time", 40.7128, -74.0060),
            City("워싱턴 D.C.", "Washington, D.C.", "미국", "Eastern Standard Time", 38.9072, -77.0369),
            City("보스턴", "Boston", "미국", "Eastern Standard Time", 42.3601, -71.0589),
            City("토론토", "Toronto", "캐나다", "Eastern Standard Time", 43.6532, -79.3832),
            City("시카고", "Chicago", "미국", "Central Standard Time", 41.8781, -87.6298),
            City("휴스턴", "Houston", "미국", "Central Standard Time", 29.7604, -95.3698),
            City("멕시코시티", "Mexico City", "멕시코", "Central Standard Time (Mexico)", 19.4326, -99.1332),
            City("덴버", "Denver", "미국", "Mountain Standard Time", 39.7392, -104.9903),
            City("피닉스", "Phoenix", "미국", "US Mountain Standard Time", 33.4484, -112.0740),
            City("로스앤젤레스", "Los Angeles", "미국", "Pacific Standard Time", 34.0522, -118.2437),
            City("샌프란시스코", "San Francisco", "미국", "Pacific Standard Time", 37.7749, -122.4194),
            City("시애틀", "Seattle", "미국", "Pacific Standard Time", 47.6062, -122.3321),
            City("밴쿠버", "Vancouver", "캐나다", "Pacific Standard Time", 49.2827, -123.1207),
            City("앵커리지", "Anchorage", "미국", "Alaskan Standard Time", 61.2181, -149.9003),
            City("호놀룰루", "Honolulu", "미국", "Hawaiian Standard Time", 21.3069, -157.8583),
            City("상파울루", "Sao Paulo", "브라질", "E. South America Standard Time", -23.5505, -46.6333),
            City("부에노스아이레스", "Buenos Aires", "아르헨티나", "Argentina Standard Time", -34.6037, -58.3816),
            City("시드니", "Sydney", "호주", "AUS Eastern Standard Time", -33.8688, 151.2093),
            City("멜버른", "Melbourne", "호주", "AUS Eastern Standard Time", -37.8136, 144.9631),
            City("오클랜드", "Auckland", "뉴질랜드", "New Zealand Standard Time", -36.8509, 174.7645),
        };
    }
}
