using System.IO;
using System.Runtime.InteropServices;
using GameLauncher.Core.Services;

namespace GameLauncher.App.Services;

/// <summary>Rückmeldungen des Konsolenmodus, jede Aktion mit eigenem Klang.</summary>
public enum UiSound
{
    /// <summary>Ein Spiel nach links in der Reihe. Nach rechts klingt es einen Ganzton höher.</summary>
    MoveLeft,

    MoveRight,

    /// <summary>Ein Knopf nach links in der Detailansicht.</summary>
    ButtonLeft,

    ButtonRight,

    /// <summary>Ein Eintrag nach oben im Menü. Nach unten klingt es einen Ganzton tiefer.</summary>
    MenuUp,

    MenuDown,

    /// <summary>Großer Sprung mit LT zum vorigen Buchstaben. Mit RT steigt der Ton statt zu fallen.</summary>
    JumpLeft,

    JumpRight,

    /// <summary>Am Rand, oder die Taste hat gerade nichts zu tun.</summary>
    Bump,

    /// <summary>Detailansicht öffnen.</summary>
    Open,

    /// <summary>Zurück zur Reihe oder eine Rückfrage abbrechen.</summary>
    Close,

    /// <summary>Zwischen "Alle Spiele" und "Favoriten" wechseln.</summary>
    Tab,

    MenuOpen,

    MenuClose,

    /// <summary>Menüeintrag oder Rückfrage bestätigen.</summary>
    Confirm,

    FavoriteOn,

    FavoriteOff,

    /// <summary>Ein Spiel wird gestartet.</summary>
    Launch,
}

/// <summary>
/// Spielt weiche, tiefe Klänge im Stil von Konsolenmenüs. Sie werden beim ersten Gebrauch aus Sinustönen mit
/// etwas Raumhall berechnet, es gibt also keine Klangdateien. Mehrere Stimmen dürfen gleichzeitig klingen,
/// damit beim schnellen Blättern kein Ausklang abgeschnitten wird.
/// </summary>
public sealed class UiSounds : IDisposable
{
    public const int SampleRate = 44100;

    /// <summary>So viele Klänge dürfen sich überlagern; der älteste weicht dem neuesten.</summary>
    private const int VoiceCount = 6;

    private readonly Dictionary<UiSound, (IntPtr Data, int Length)> _sounds = [];
    private readonly List<Voice> _voices = [];
    private int _nextVoice;
    private bool _broken;

    public UiSounds()
    {
        foreach (var sound in Enum.GetValues<UiSound>())
        {
            var samples = Render(sound);
            var bytes = new byte[samples.Length * 2];
            for (var i = 0; i < samples.Length; i++)
            {
                BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), ToPcm(samples[i]));
            }

            var data = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, data, bytes.Length);
            _sounds[sound] = (data, bytes.Length);
        }
    }

    /// <summary>Lautstärke von 0 bis 1, gilt ab dem nächsten Ton.</summary>
    public double Volume { get; set; } = 1;

    public void Play(UiSound sound)
    {
        if (_broken)
        {
            return;
        }

        try
        {
            if (_voices.Count < VoiceCount)
            {
                _voices.Add(Voice.Open());
            }

            var voice = _voices[_nextVoice % _voices.Count];
            _nextVoice++;
            var (data, length) = _sounds[sound];
            voice.SetVolume(Volume);
            voice.Play(data, length);
        }
        catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Ohne Audiogerät bleibt der Launcher stumm, statt bei jedem Tastendruck zu scheitern.
            Log.Error("Töne lassen sich nicht abspielen", e);
            _broken = true;
        }
    }

    public void Dispose()
    {
        foreach (var voice in _voices)
        {
            voice.Dispose();
        }

        _voices.Clear();
        foreach (var (data, _) in _sounds.Values)
        {
            Marshal.FreeHGlobal(data);
        }

        _sounds.Clear();
    }

    /// <summary>Fertige WAV-Datei mit 16 Bit Mono, z. B. zum Anhören oder Prüfen.</summary>
    public static byte[] CreateWave(UiSound sound)
    {
        var samples = Render(sound);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataSize = samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // Mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataSize);
        foreach (var sample in samples)
        {
            writer.Write(ToPcm(sample));
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Die Klänge: reine, eher tiefe Töne aus einer gemeinsamen Tonart. Was oft erklingt, wie das Blättern,
    /// ist kurz und leise; seltene Aktionen wie der Spielstart dürfen voller klingen.
    /// </summary>
    public static float[] Render(UiSound sound) => sound switch
    {
        // Blättern: tief, kurz und leise, denn es erklingt am häufigsten. Rechts und oben einen Ganzton höher.
        UiSound.MoveLeft => Step(293.7, 0.12),
        UiSound.MoveRight => Step(329.6, 0.12),
        UiSound.ButtonLeft => Step(349.2, 0.11),
        UiSound.ButtonRight => Step(392, 0.11),
        UiSound.MenuDown => Step(349.2, 0.11),
        UiSound.MenuUp => Step(392, 0.11),

        UiSound.JumpLeft => Finish([new(392, 0, 5, 40), new(293.7, 45, 5, 60)], 0.11, wet: 0.16),
        UiSound.JumpRight => Finish([new(293.7, 0, 5, 40), new(392, 45, 5, 60)], 0.11, wet: 0.16),
        UiSound.Bump => Finish([new(146.8, 0, 6, 50), new(293.7, 0, 5, 22, 0.2)], 0.12, wet: 0.12),
        UiSound.Open => Finish([new(293.7, 0, 6, 85), new(440, 50, 6, 125)], 0.13, wet: 0.2),
        UiSound.Close => Finish([new(440, 0, 6, 75), new(293.7, 45, 6, 115)], 0.12, wet: 0.2),
        UiSound.Tab => Finish([new(329.6, 0, 5, 45), new(392, 70, 5, 65)], 0.12, wet: 0.16),
        UiSound.MenuOpen => Finish([new(220, 0, 10, 140), new(329.6, 40, 10, 160), new(440, 80, 10, 200)], 0.13, wet: 0.24),
        UiSound.MenuClose => Finish([new(440, 0, 8, 100), new(329.6, 40, 8, 120), new(220, 80, 8, 160)], 0.12, wet: 0.22),
        UiSound.Confirm => Finish([new(392, 0, 6, 95), new(587.3, 55, 6, 160)], 0.13, wet: 0.22),
        UiSound.FavoriteOn => Finish([new(440, 0, 6, 95), new(554.4, 60, 6, 160), new(659.3, 120, 6, 220)], 0.13, wet: 0.26),
        UiSound.FavoriteOff => Finish([new(440, 0, 6, 85), new(329.6, 55, 6, 140)], 0.12, wet: 0.2),

        // Warmer, aufsteigender Akkord über einem langsam anschwellenden tiefen Grundton.
        UiSound.Launch => Finish(
        [
            new(164.8, 0, 8, 420), new(207.7, 80, 8, 420), new(246.9, 160, 8, 460), new(329.6, 240, 8, 520),
            new(82.4, 0, 300, 480, 0.45),
        ], 0.16, wet: 0.28),
        _ => throw new ArgumentOutOfRangeException(nameof(sound)),
    };

    /// <summary>Ein einzelnes weiches "Plopp" mit leiser Oktave darüber, für jeden Schritt in einer Liste.</summary>
    private static float[] Step(double frequency, double peak) =>
        Finish([new(frequency, 0, 5, 45), new(frequency * 2, 0, 4, 18, 0.12)], peak, wet: 0.15);

    /// <summary>Ein Sinuston, der weich einsetzt und dann ausklingt.</summary>
    /// <param name="AttackMs">Einschwingzeit, kurz für einen Anschlag, lang für ein Anschwellen.</param>
    /// <param name="DecayMs">Zeit, in der die Lautstärke auf gut ein Drittel fällt.</param>
    private sealed record Tone(double Frequency, double StartMs, double AttackMs, double DecayMs, double Level = 1);

    private static float[] Finish(IReadOnlyList<Tone> tones, double peak, double wet)
    {
        var dry = Synthesize(tones);
        var mixed = AddRoom(dry, wet);
        Normalize(mixed, peak);
        mixed = TrimSilence(mixed, peak);
        FadeOut(mixed, 40);
        return mixed;
    }

    /// <summary>Schneidet den unhörbar leisen Rest des Halls ab.</summary>
    private static float[] TrimSilence(float[] samples, double peak)
    {
        var threshold = (float)(peak * 0.01); // 40 dB unter der Spitze, nicht mehr zu hören
        var last = Array.FindLastIndex(samples, s => Math.Abs(s) > threshold);
        var keep = Math.Min(samples.Length, last + (SampleRate / 50));
        return samples[..Math.Max(keep, 1)];
    }

    private static float[] Synthesize(IReadOnlyList<Tone> tones)
    {
        // Jeder Ton läuft, bis er auf unter ein Hundertstel abgeklungen ist.
        var totalMs = tones.Max(t => t.StartMs + t.AttackMs + (t.DecayMs * 5));
        var samples = new float[(int)(totalMs * SampleRate / 1000)];
        foreach (var tone in tones)
        {
            var start = (int)(tone.StartMs * SampleRate / 1000);
            var attack = Math.Max(1, tone.AttackMs * SampleRate / 1000);
            for (var i = 0; start + i < samples.Length; i++)
            {
                var time = (double)i / SampleRate;
                var rise = i < attack ? 0.5 - (0.5 * Math.Cos(Math.PI * i / attack)) : 1;
                var fall = i < attack ? 1 : Math.Exp(-(i - attack) / SampleRate * 1000 / tone.DecayMs);

                // Der Ton setzt eine Spur höher an und sinkt sofort auf seine Höhe, das klingt weicher als ein harter Einsatz.
                var glide = 1 + (0.012 * Math.Exp(-time * 1000 / 12));
                var phase = 2 * Math.PI * tone.Frequency * time * glide;
                samples[start + i] += (float)(Math.Sin(phase) * rise * fall * tone.Level);
            }
        }

        return samples;
    }

    /// <summary>Etwas Raumhall nach Schroeder: vier gedämpfte Echos parallel, dann zwei Allpässe zum Verwischen.</summary>
    private static float[] AddRoom(float[] dry, double wet)
    {
        var tail = (int)(0.45 * SampleRate);
        var input = new float[dry.Length + tail];
        dry.CopyTo(input, 0);
        var room = new float[input.Length];
        foreach (var delayMs in new[] { 29.7, 37.1, 41.1, 43.7 })
        {
            var delay = (int)(delayMs * SampleRate / 1000);
            var buffer = new float[delay];
            var index = 0;
            var damped = 0f;
            for (var i = 0; i < input.Length; i++)
            {
                var echo = buffer[index];
                damped = (echo * 0.6f) + (damped * 0.4f); // höhere Töne verhallen schneller
                buffer[index] = input[i] + (damped * 0.72f);
                index = (index + 1) % delay;
                room[i] += echo * 0.25f;
            }
        }

        foreach (var delayMs in new[] { 5.0, 1.7 })
        {
            room = AllPass(room, (int)(delayMs * SampleRate / 1000), 0.7f);
        }

        var output = new float[input.Length];
        for (var i = 0; i < output.Length; i++)
        {
            output[i] = (float)((input[i] * (1 - wet)) + (room[i] * wet * 2.2));
        }

        return output;
    }

    private static float[] AllPass(float[] input, int delay, float gain)
    {
        var output = new float[input.Length];
        var buffer = new float[delay];
        var index = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var delayed = buffer[index];
            var value = input[i] + (delayed * gain);
            buffer[index] = value;
            output[i] = delayed - (value * gain);
            index = (index + 1) % delay;
        }

        return output;
    }

    private static void Normalize(float[] samples, double peak)
    {
        var max = samples.Max(Math.Abs);
        if (max > 0)
        {
            var factor = (float)(peak / max);
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] *= factor;
            }
        }
    }

    /// <summary>Am Ende sanft auf null, damit kein Knacken entsteht.</summary>
    private static void FadeOut(float[] samples, double ms)
    {
        var length = Math.Min(samples.Length, (int)(ms * SampleRate / 1000));
        for (var i = 0; i < length; i++)
        {
            samples[samples.Length - 1 - i] *= (float)i / length;
        }
    }

    private static short ToPcm(float sample) => (short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue);

    /// <summary>Ein eigener Ausgang bei Windows. Mehrere davon mischt Windows selbst.</summary>
    private sealed class Voice : IDisposable
    {
        private const uint WaveMapper = uint.MaxValue;
        private const uint Prepared = 2;
        private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

        private readonly IntPtr _handle;
        private readonly IntPtr _header = Marshal.AllocHGlobal(HeaderSize);
        private bool _hasHeader;

        private Voice(IntPtr handle) => _handle = handle;

        public static Voice Open()
        {
            var format = new WaveFormat
            {
                FormatTag = 1,
                Channels = 1,
                SamplesPerSecond = SampleRate,
                AverageBytesPerSecond = SampleRate * 2,
                BlockAlign = 2,
                BitsPerSample = 16,
            };
            Check(waveOutOpen(out var handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0), "waveOutOpen");
            return new Voice(handle);
        }

        /// <summary>Lautstärke nur dieses Ausgangs; die Windows-Lautstärke bleibt unberührt.</summary>
        public void SetVolume(double volume)
        {
            var level = (uint)Math.Round(Math.Clamp(volume, 0, 1) * 0xFFFF);
            _ = waveOutSetVolume(_handle, level | (level << 16));
        }

        public void Play(IntPtr data, int length)
        {
            Release();
            Marshal.StructureToPtr(new WaveHeader { Data = data, BufferLength = (uint)length }, _header, false);
            Check(waveOutPrepareHeader(_handle, _header, (uint)HeaderSize), "waveOutPrepareHeader");
            _hasHeader = true;
            Check(waveOutWrite(_handle, _header, (uint)HeaderSize), "waveOutWrite");
        }

        public void Dispose()
        {
            Release();
            _ = waveOutClose(_handle);
            Marshal.FreeHGlobal(_header);
        }

        /// <summary>Beendet einen noch klingenden Ton und gibt den Puffer frei.</summary>
        private void Release()
        {
            if (!_hasHeader)
            {
                return;
            }

            _ = waveOutReset(_handle);
            if ((Marshal.PtrToStructure<WaveHeader>(_header).Flags & Prepared) != 0)
            {
                _ = waveOutUnprepareHeader(_handle, _header, (uint)HeaderSize);
            }

            _hasHeader = false;
        }

        private static void Check(uint result, string call)
        {
            if (result != 0)
            {
                throw new IOException($"{call} meldet Fehler {result}");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormat
        {
            public ushort FormatTag;
            public ushort Channels;
            public int SamplesPerSecond;
            public int AverageBytesPerSecond;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength;
            public uint BytesRecorded;
            public IntPtr User;
            public uint Flags;
            public uint Loops;
            public IntPtr Next;
            public IntPtr Reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveOutSetVolume(IntPtr handle, uint volume);

        [DllImport("winmm.dll")]
        private static extern uint waveOutOpen(out IntPtr handle, uint deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        private static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern uint waveOutReset(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern uint waveOutClose(IntPtr handle);
    }
}
