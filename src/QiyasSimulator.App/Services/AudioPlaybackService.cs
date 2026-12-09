using System.IO;
using System.Windows.Threading;
using NAudio.Wave;
using QiyasSimulator.Core.Interfaces;

namespace QiyasSimulator.App.Services;

/// <summary>
/// Strict single-shot, non-pausable, non-scrubbable NAudio playback engine for Qiyas Listening sections
/// and Phase 1 headphone verification.
/// </summary>
public sealed class AudioPlaybackService : IAudioPlaybackService
{
    private readonly Dispatcher _uiDispatcher;
    private readonly DispatcherTimer _progressTimer;
    private IWavePlayer? _waveOut;
    private AudioFileReader? _audioReader;
    private bool _isSingleShotLocked;

    public AudioPlaybackService()
    {
        _uiDispatcher = Dispatcher.CurrentDispatcher;
        _progressTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, OnProgressTick, _uiDispatcher);
    }

    public bool IsPlaying => _waveOut?.PlaybackState == PlaybackState.Playing;

    public event EventHandler<double>? ProgressChanged;
    public event EventHandler? PlaybackCompleted;

    public void PlaySingleShot(string audioFilePath)
    {
        StartPlayback(audioFilePath, isSingleShot: true);
    }

    public void PlayTestClip(string audioFilePath)
    {
        StartPlayback(audioFilePath, isSingleShot: false);
    }

    private void StartPlayback(string audioFilePath, bool isSingleShot)
    {
        StopInternal();

        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            return;
        }

        try
        {
            _isSingleShotLocked = isSingleShot;
            _audioReader = new AudioFileReader(audioFilePath);
            _waveOut = new WaveOutEvent();
            _waveOut.PlaybackStopped += OnPlaybackStopped;
            _waveOut.Init(_audioReader);
            _waveOut.Play();
            _progressTimer.Start();
            ProgressChanged?.Invoke(this, 0.0);
        }
        catch
        {
            StopInternal();
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnProgressTick(object? sender, EventArgs e)
    {
        if (_audioReader is null || _waveOut is null) return;
        double total = _audioReader.TotalTime.TotalMilliseconds;
        double current = _audioReader.CurrentTime.TotalMilliseconds;
        double progress = total > 0 ? Math.Clamp(current / total, 0.0, 1.0) : 0.0;
        ProgressChanged?.Invoke(this, progress);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        _uiDispatcher.BeginInvoke(() =>
        {
            bool wasLocked = _isSingleShotLocked;
            _progressTimer.Stop();
            ProgressChanged?.Invoke(this, 1.0);
            CleanupAudioObjects();
            if (wasLocked || e.Exception is null)
            {
                PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    public void Stop()
    {
        StopInternal();
    }

    private void StopInternal()
    {
        _progressTimer.Stop();
        _isSingleShotLocked = false;
        if (_waveOut is not null)
        {
            _waveOut.PlaybackStopped -= OnPlaybackStopped;
            try { _waveOut.Stop(); } catch { }
        }
        CleanupAudioObjects();
    }

    private void CleanupAudioObjects()
    {
        _waveOut?.Dispose();
        _waveOut = null;
        _audioReader?.Dispose();
        _audioReader = null;
    }

    public void Dispose()
    {
        StopInternal();
    }
}
