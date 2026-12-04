using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Catchy.Models;
using Catchy.Repositories;
using Catchy.Services;

namespace Catchy.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly SettingsRepository _settingsRepository = new();
    private AppSettings _settings = new();
    private bool _isLoadingSettings;

    [ObservableProperty]
    private string greeting = "Welcome to Catchy!";

    [ObservableProperty]
    private int volume = 50;

    [ObservableProperty]
    private bool isMuted;

    [ObservableProperty]
    private bool isShuffleEnabled;

    [ObservableProperty]
    private RepeatMode repeat = RepeatMode.Off;

    public long? LastSongId => _settings.LastSongId;
    public long? LastPlaylistId => _settings.LastPlaylistId;
    public long LastPositionMilliseconds => _settings.LastPositionMilliseconds;

    public MainViewModel()
    {
        LoadSettings();
    }

    private void LoadSettings()
    {
        _isLoadingSettings = true;

        try
        {
            _settings = _settingsRepository.GetSettings();

            Volume = Math.Clamp(_settings.Volume, 0, 100);
            IsMuted = _settings.IsMuted;
            IsShuffleEnabled = _settings.IsShuffleEnabled;

            if (!Enum.TryParse<RepeatMode>(
                    _settings.RepeatMode,
                    true,
                    out var parsedRepeat) ||
                !Enum.IsDefined(typeof(RepeatMode), parsedRepeat))
            {
                parsedRepeat = RepeatMode.Off;
            }

            Repeat = parsedRepeat;
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void SaveSettings()
    {
        if (_isLoadingSettings)
            return;

        _settings.Volume = Math.Clamp(Volume, 0, 100);
        _settings.IsMuted = IsMuted;
        _settings.IsShuffleEnabled = IsShuffleEnabled;
        _settings.RepeatMode = Repeat.ToString();

        _settingsRepository.SaveSettings(_settings);
    }

    public void SetVolume(int value, bool muted)
    {
        _isLoadingSettings = true;

        try
        {
            Volume = Math.Clamp(value, 0, 100);
            IsMuted = muted;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        SaveSettings();
    }

    public void SetShuffleEnabled(bool enabled)
    {
        _isLoadingSettings = true;

        try
        {
            IsShuffleEnabled = enabled;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        SaveSettings();
    }

    public void SetRepeat(RepeatMode value)
    {
        _isLoadingSettings = true;

        try
        {
            Repeat = value;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        SaveSettings();
    }

    public void SavePlaybackState(
        long? songId,
        long? playlistId,
        long positionMilliseconds)
    {
        _settings.LastSongId = songId;
        _settings.LastPlaylistId = playlistId;
        _settings.LastPositionMilliseconds = Math.Max(
            0,
            positionMilliseconds
        );

        SaveSettings();
    }

    partial void OnVolumeChanged(int value) => SaveSettings();
    partial void OnIsMutedChanged(bool value) => SaveSettings();
    partial void OnIsShuffleEnabledChanged(bool value) => SaveSettings();
    partial void OnRepeatChanged(RepeatMode value) => SaveSettings();
}
