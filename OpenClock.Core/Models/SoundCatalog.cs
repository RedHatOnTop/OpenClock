namespace OpenClock.Core.Models;

public sealed record SoundInfo(
    string Id,
    string DisplayNameKo,
    string DisplayNameEn,
    string FileName);

public static class SoundCatalog
{
    public const string DefaultTimerSoundId = "alarm01";
    public const string DefaultAlarmSoundId = "alarm01";
    public const string DefaultFocusSoundId = "alarm09";

    /// <summary>
    /// Authentic Windows 11 Clock Korean sound list mapped to OS Alarm01.wav-Alarm10.wav
    /// referenced strictly from %WINDIR%\Media\ at runtime (zero copied audio bytes).
    /// </summary>
    public static IReadOnlyList<SoundInfo> All { get; } = new[]
    {
        new SoundInfo("alarm01", "차임벨", "Chimes", "Alarm01.wav"),
        new SoundInfo("alarm02", "실로폰", "Xylophone", "Alarm02.wav"),
        new SoundInfo("alarm03", "화음", "Chords", "Alarm03.wav"),
        new SoundInfo("alarm04", "물수제비", "Tap", "Alarm04.wav"),
        new SoundInfo("alarm05", "징글벨", "Jingle", "Alarm05.wav"),
        new SoundInfo("alarm06", "아지랑이", "Transition", "Alarm06.wav"),
        new SoundInfo("alarm07", "윈드차임", "Descending", "Alarm07.wav"),
        new SoundInfo("alarm08", "바운스", "Bounce", "Alarm08.wav"),
        new SoundInfo("alarm09", "에코", "Echo", "Alarm09.wav"),
        new SoundInfo("alarm10", "물방울", "Bubble", "Alarm10.wav"),
    };

    private static readonly Dictionary<string, string> LegacyIdMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chime"] = "alarm01",
        ["bell"] = "alarm01",
        ["breeze"] = "alarm07",
        ["pulse"] = "alarm08",
        ["calm"] = "alarm09",
    };

    public static SoundInfo GetById(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var resolved = LegacyIdMap.TryGetValue(id, out var mapped) ? mapped : id;
            foreach (var sound in All)
            {
                if (string.Equals(sound.Id, resolved, StringComparison.OrdinalIgnoreCase))
                {
                    return sound;
                }
            }
        }

        return All[0];
    }

    public static string NormalizeId(string? id, string fallbackId = DefaultTimerSoundId)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var resolved = LegacyIdMap.TryGetValue(id, out var mapped) ? mapped : id;
            foreach (var sound in All)
            {
                if (string.Equals(sound.Id, resolved, StringComparison.OrdinalIgnoreCase))
                {
                    return sound.Id;
                }
            }
        }

        return GetById(fallbackId).Id;
    }
}
