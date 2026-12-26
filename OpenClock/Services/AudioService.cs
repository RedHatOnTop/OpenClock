using OpenClock.Core.Models;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OpenClock.Services;

public sealed class AudioService : IDisposable
{
    private const int SampleRate = 44100;

    private readonly LogService _log;
    private readonly string _soundsDir;
    private readonly object _sync = new();
    private MediaPlayer? _player;
    private bool _disposed;

    public event EventHandler? PlaybackStateChanged;

    public AudioService(LogService log, string? soundsDir = null)
    {
        _log = log;
        _soundsDir = string.IsNullOrWhiteSpace(soundsDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenClock", "sounds")
            : soundsDir;
    }

    public string SoundsDirectory => _soundsDir;

    public bool IsPlaying { get; private set; }

    public string? CurrentSoundId { get; private set; }

    public void EnsureSoundsGenerated()
    {
        try
        {
            Directory.CreateDirectory(_soundsDir);
            foreach (var info in SoundCatalog.All)
            {
                // Reference OS %WINDIR%\Media\AlarmXX.wav directly at runtime when present (zero copied bytes).
                if (TryGetOsMediaPath(info.FileName) is not null)
                {
                    continue;
                }

                var fallbackPath = GetFallbackPath(info);
                if (!File.Exists(fallbackPath) || new FileInfo(fallbackPath).Length < 44)
                {
                    var samples = SynthesizeSound(info.Id);
                    WriteWavAtomic(fallbackPath, samples, SampleRate);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("Failed to prepare sound assets.", ex);
        }
    }

    public string GetSoundFilePath(string? soundId)
    {
        var info = SoundCatalog.GetById(soundId);
        return TryGetOsMediaPath(info.FileName) ?? GetFallbackPath(info);
    }

    public void Play(string? soundId, bool loop = true, double volume = 0.85)
    {
        var info = SoundCatalog.GetById(soundId);
        var path = TryGetOsMediaPath(info.FileName);
        if (path is null)
        {
            EnsureSoundsGenerated();
            path = GetFallbackPath(info);
        }

        if (!File.Exists(path))
        {
            _log.Warn($"Sound file missing: {path}");
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                StopUnlocked();
                var player = EnsurePlayerUnlocked();
                player.Volume = Math.Clamp(volume, 0.0, 1.0);
                player.IsLoopingEnabled = loop;
                player.Source = MediaSource.CreateFromUri(new Uri(path));
                player.Play();
                IsPlaying = true;
                CurrentSoundId = info.Id;
            }
            catch (Exception ex)
            {
                _log.Error($"Failed to play sound '{info.Id}'.", ex);
                IsPlaying = false;
                CurrentSoundId = null;
            }
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PlayPreview(string? soundId, double volume = 0.75) => Play(soundId, loop: false, volume: volume);

    public void Stop()
    {
        bool changed;
        lock (_sync)
        {
            changed = IsPlaying || CurrentSoundId is not null;
            StopUnlocked();
        }

        if (changed)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private MediaPlayer EnsurePlayerUnlocked()
    {
        if (_player is null)
        {
            _player = new MediaPlayer
            {
                AutoPlay = false,
            };
            _player.MediaEnded += OnMediaEnded;
        }

        return _player;
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        bool raise = false;
        lock (_sync)
        {
            if (!sender.IsLoopingEnabled)
            {
                IsPlaying = false;
                CurrentSoundId = null;
                raise = true;
            }
        }

        if (raise)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void StopUnlocked()
    {
        try
        {
            if (_player is not null)
            {
                _player.Pause();
                _player.Source = null;
            }
        }
        catch
        {
            // Ignore audio device teardown errors.
        }

        IsPlaying = false;
        CurrentSoundId = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopUnlocked();
            if (_player is not null)
            {
                _player.MediaEnded -= OnMediaEnded;
                _player.Dispose();
                _player = null;
            }
        }
    }

    private string GetFallbackPath(SoundInfo info) => Path.Combine(_soundsDir, $"{info.Id}.wav");

    private static string? TryGetOsMediaPath(string fileName)
    {
        try
        {
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var candidate = Path.Combine(windowsDir, "Media", fileName);
            if (File.Exists(candidate) && new FileInfo(candidate).Length >= 44)
            {
                return candidate;
            }
        }
        catch
        {
            // Fall back to synthesized local chimes.
        }

        return null;
    }

    // --- Clean-room procedural WAV synthesis (used only when OS Media file is absent) ---

    private static short[] SynthesizeSound(string id) => id switch
    {
        "alarm02" or "pulse" => SynthPulse(),
        "alarm03" => SynthBreeze(),
        "alarm04" => SynthPulse(),
        "alarm05" => SynthBell(),
        "alarm06" => SynthCalm(),
        "alarm07" or "breeze" => SynthBreeze(),
        "alarm08" => SynthPulse(),
        "alarm09" or "calm" => SynthCalm(),
        "alarm10" => SynthChime(),
        "bell" => SynthBell(),
        _ => SynthChime(),
    };

    private static short[] SynthChime()
    {
        // Warm C5-E5-G5-C6 arpeggio chime (~2.6s)
        var totalSamples = (int)(SampleRate * 2.6);
        var buf = new double[totalSamples];
        (double freq, double start, double dur, double amp)[] notes =
        {
            (523.25, 0.00, 1.35, 0.34), // C5
            (659.25, 0.16, 1.35, 0.30), // E5
            (783.99, 0.32, 1.40, 0.28), // G5
            (1046.50, 0.50, 1.90, 0.32), // C6
        };

        foreach (var (freq, start, dur, amp) in notes)
        {
            AddTone(buf, start, dur, freq, amp, attack: 0.012, decayRate: 3.1, overtone2: 0.18, overtone3: 0.05);
        }

        return NormalizeToPcm16(buf, 0.85);
    }

    private static short[] SynthBreeze()
    {
        // Airy pentatonic pad swell A4-C#5-E5-B5 (~3.0s)
        var totalSamples = (int)(SampleRate * 3.0);
        var buf = new double[totalSamples];
        (double freq, double start, double dur, double amp)[] notes =
        {
            (440.00, 0.00, 2.50, 0.22), // A4
            (554.37, 0.22, 2.35, 0.20), // C#5
            (659.25, 0.44, 2.20, 0.20), // E5
            (987.77, 0.72, 2.00, 0.18), // B5
        };

        foreach (var (freq, start, dur, amp) in notes)
        {
            AddSoftPad(buf, start, dur, freq, amp);
        }

        return NormalizeToPcm16(buf, 0.80);
    }

    private static short[] SynthPulse()
    {
        // Crisp gentle marimba-style double pulse (~2.0s)
        var totalSamples = (int)(SampleRate * 2.0);
        var buf = new double[totalSamples];
        (double freq, double start, double dur, double amp)[] notes =
        {
            (392.00, 0.00, 0.36, 0.34), // G4
            (493.88, 0.16, 0.38, 0.32), // B4
            (587.33, 0.32, 0.55, 0.36), // D5
            (392.00, 0.95, 0.36, 0.30),
            (493.88, 1.11, 0.38, 0.28),
            (587.33, 1.27, 0.65, 0.34),
        };

        foreach (var (freq, start, dur, amp) in notes)
        {
            AddTone(buf, start, dur, freq, amp, attack: 0.008, decayRate: 7.5, overtone2: 0.12, overtone3: 0.04);
        }

        return NormalizeToPcm16(buf, 0.84);
    }

    private static short[] SynthBell()
    {
        // Clear morning bell struck twice with harmonic shimmer (~2.8s)
        var totalSamples = (int)(SampleRate * 2.8);
        var buf = new double[totalSamples];
        double[] strikes = { 0.0, 1.15 };
        foreach (var start in strikes)
        {
            AddBellStrike(buf, start, 1.55, 698.46, 0.36); // F5
            AddBellStrike(buf, start + 0.20, 1.35, 880.00, 0.24); // A5
        }

        return NormalizeToPcm16(buf, 0.88);
    }

    private static short[] SynthCalm()
    {
        // Deep serene meditation resonance F4-C5-A4 (~3.6s)
        var totalSamples = (int)(SampleRate * 3.6);
        var buf = new double[totalSamples];
        AddSoftPad(buf, 0.00, 3.40, 349.23, 0.28); // F4
        AddSoftPad(buf, 0.08, 3.30, 523.25, 0.22); // C5
        AddSoftPad(buf, 0.35, 3.00, 440.00, 0.18); // A4
        AddSoftPad(buf, 0.00, 3.40, 350.80, 0.12); // Subtle beating shimmer
        return NormalizeToPcm16(buf, 0.78);
    }

    private static void AddTone(
        double[] buffer,
        double startSec,
        double durationSec,
        double freq,
        double amp,
        double attack,
        double decayRate,
        double overtone2,
        double overtone3)
    {
        var startIdx = (int)(startSec * SampleRate);
        var len = (int)(durationSec * SampleRate);
        var endIdx = Math.Min(buffer.Length, startIdx + len);

        for (var i = Math.Max(0, startIdx); i < endIdx; i++)
        {
            var t = (i - startIdx) / (double)SampleRate;
            var env = t < attack
                ? t / Math.Max(0.0001, attack)
                : Math.Exp(-decayRate * (t - attack));
            var fadeOut = Math.Clamp((durationSec - t) / 0.06, 0.0, 1.0);
            var wave =
                Math.Sin(2.0 * Math.PI * freq * t) +
                overtone2 * Math.Sin(2.0 * Math.PI * freq * 2.0 * t) +
                overtone3 * Math.Sin(2.0 * Math.PI * freq * 3.0 * t);
            buffer[i] += amp * env * fadeOut * wave;
        }
    }

    private static void AddBellStrike(double[] buffer, double startSec, double durationSec, double freq, double amp)
    {
        var startIdx = (int)(startSec * SampleRate);
        var len = (int)(durationSec * SampleRate);
        var endIdx = Math.Min(buffer.Length, startIdx + len);

        for (var i = Math.Max(0, startIdx); i < endIdx; i++)
        {
            var t = (i - startIdx) / (double)SampleRate;
            var env1 = t < 0.005 ? t / 0.005 : Math.Exp(-2.8 * t);
            var env2 = t < 0.005 ? t / 0.005 : Math.Exp(-6.0 * t);
            var fadeOut = Math.Clamp((durationSec - t) / 0.08, 0.0, 1.0);
            var wave =
                Math.Sin(2.0 * Math.PI * freq * t) * env1 +
                0.42 * Math.Sin(2.0 * Math.PI * freq * 2.0 * t) * env2 +
                0.18 * Math.Sin(2.0 * Math.PI * freq * 2.756 * t) * env2 +
                0.09 * Math.Sin(2.0 * Math.PI * freq * 4.07 * t) * env2;
            buffer[i] += amp * fadeOut * wave;
        }
    }

    private static void AddSoftPad(double[] buffer, double startSec, double durationSec, double freq, double amp)
    {
        var startIdx = (int)(startSec * SampleRate);
        var len = (int)(durationSec * SampleRate);
        var endIdx = Math.Min(buffer.Length, startIdx + len);

        for (var i = Math.Max(0, startIdx); i < endIdx; i++)
        {
            var t = (i - startIdx) / (double)SampleRate;
            var attack = Math.Min(0.45, durationSec * 0.25);
            var env = t < attack
                ? Math.Sin((t / attack) * Math.PI * 0.5)
                : Math.Exp(-1.05 * (t - attack));
            var fadeOut = Math.Clamp((durationSec - t) / 0.35, 0.0, 1.0);
            var wave =
                Math.Sin(2.0 * Math.PI * freq * t) +
                0.12 * Math.Sin(2.0 * Math.PI * freq * 2.0 * t);
            buffer[i] += amp * env * fadeOut * wave;
        }
    }

    private static short[] NormalizeToPcm16(double[] buffer, double peakTarget)
    {
        var peak = 0.0;
        for (var i = 0; i < buffer.Length; i++)
        {
            var abs = Math.Abs(buffer[i]);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        var scale = peak > 0.0001 ? peakTarget / peak : 1.0;
        var pcm = new short[buffer.Length];
        for (var i = 0; i < buffer.Length; i++)
        {
            var v = Math.Clamp(buffer[i] * scale, -1.0, 1.0);
            pcm[i] = (short)Math.Round(v * short.MaxValue);
        }

        return pcm;
    }

    private static void WriteWavAtomic(string targetPath, short[] samples, int sampleRate)
    {
        var tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                var dataBytes = samples.Length * 2;
                bw.Write("RIFF"u8);
                bw.Write(36 + dataBytes);
                bw.Write("WAVE"u8);
                bw.Write("fmt "u8);
                bw.Write(16); // PCM chunk size
                bw.Write((short)1); // PCM format
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2); // Byte rate
                bw.Write((short)2); // Block align
                bw.Write((short)16); // Bits per sample
                bw.Write("data"u8);
                bw.Write(dataBytes);
                for (var i = 0; i < samples.Length; i++)
                {
                    bw.Write(samples[i]);
                }

                bw.Flush();
                fs.Flush(true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
            }
        }
    }
}
