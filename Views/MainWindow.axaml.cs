using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FluentIcons.Common;
using LibVLCSharp.Shared;
using Catchy.Models;
using Catchy.Services;
using Avalonia.Platform.Storage;
using Catchy.ViewModels;

namespace Catchy.Views;

public partial class MainWindow : Window
{
    private readonly AudioPlayer _audioPlayer;
    private readonly PlaybackQueue _queue;
    private readonly DispatcherTimer _progressTimer;
    private readonly DispatcherTimer _statusMessageTimer;

    private bool _statusMessageFadingOut;
    private long? _selectedPlaylistId;

    // A seleção de músicas é independente da reprodução e da lista exibida.
    private readonly Dictionary<long, Song> _selectedSongs = new();
    private readonly Dictionary<long, CheckBox> _selectedSongCheckBoxes = new();

    private static readonly HashSet<string> SupportedFormats = new(
        StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".flac",
        ".wav",
        ".ogg",
        ".m4a",
        ".aac",
        ".wma",
        ".opus"
    };

    private bool _isSeeking;
    private bool _wasPlayingBeforeSeek;
    private bool _updatingProgress;

    private float _pendingPosition;
    private bool _hasPendingSeek;

    // Controle de volume.
    private bool _volumeSliderRevealed;
    private bool _volumeInteracted;
    private bool _isMuted;
    private int _previousVolume = 50;

    // Estado de restauração da última reprodução.
    private long? _pendingRestoreSongId;
    private long _pendingRestorePositionMilliseconds;
    private bool _hasPendingRestorePosition;
    private DateTime _lastPlaybackStateSaveUtc = DateTime.MinValue;

    // Mantém a posição restaurada na interface enquanto o LibVLC atualiza
    // internamente a posição da mídia após o seek.
    private float _restoredPositionTarget;
    private DateTime _restoredPositionHoldUntilUtc = DateTime.MinValue;

    // Controle da animação do título.
    private readonly DispatcherTimer _titleScrollTimer;
    private readonly TranslateTransform _songNameTransform = new();
    private double _titleScrollOffset;
    private double _titleScrollLimit;
    private double _titleScrollDirection = 1;
    private int _titleScrollPauseTicks;

    // Máscaras de fade reutilizadas para permitir transições suaves.
    private LinearGradientBrush? _songFadeBrush;
    private GradientStop? _songFadeLeftStop;
    private GradientStop? _songFadeRightStop;

    private LinearGradientBrush? _artistFadeBrush;
    private GradientStop? _artistFadeRightStop;
    private bool _artistFadeRight;
    private bool _artistFadeInitialized;

    private MainViewModel ViewModel => (MainViewModel)DataContext!;
    private bool _isApplyingSettings;

    public MainWindow()
    {
        _isApplyingSettings = true;

        InitializeComponent();

        DataContext ??= new MainViewModel();

        _statusMessageTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2500)
        };

        _statusMessageTimer.Tick += StatusMessageTimer_Tick;

        InitializeFadeMasks();
        SongNameText.RenderTransform = _songNameTransform;

        _titleScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };

        _titleScrollTimer.Tick += SongTitleScrollTimer_Tick;

        _audioPlayer = new AudioPlayer();
        _queue = new PlaybackQueue();

        // Restaura as configurações gerais do player.
        int savedVolume = Math.Clamp(ViewModel.Volume, 0, 100);
        _previousVolume = savedVolume > 0 ? savedVolume : 50;
        _isMuted = ViewModel.IsMuted;

        VolumeSlider.Value = _isMuted ? 0 : savedVolume;
        _audioPlayer.Volume = _isMuted ? 0 : savedVolume;

        _queue.Shuffle = ViewModel.IsShuffleEnabled;
        _queue.Repeat = ViewModel.Repeat;

        UpdateVolumeIcon(_audioPlayer.Volume);

        _isApplyingSettings = false;

        AddHandler(
            InputElement.PointerPressedEvent,
            Window_PointerPressed,
            RoutingStrategies.Tunnel
        );

        AddHandler(
            InputElement.PointerReleasedEvent,
            Window_PointerReleased,
            RoutingStrategies.Tunnel
        );

        _audioPlayer.Playing += AudioPlayer_Playing;
        _audioPlayer.Paused += AudioPlayer_Paused;
        _audioPlayer.Stopped += AudioPlayer_Stopped;
        _audioPlayer.EndReached += AudioPlayer_EndReached;

        LoadLibrary();

        UpdatePlaybackModeIcons();

        _progressTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };

        _progressTimer.Tick += UpdateProgress;
        _progressTimer.Start();
    }

    // Exibe uma mensagem temporária com animação.
    private void ShowStatusMessage(string message)
    {
        _statusMessageTimer.Stop();
        _statusMessageFadingOut = false;

        PlaylistActionStatusText.Opacity = 0;
        PlaylistActionStatusText.Text = message;
        PlaylistActionStatusText.IsVisible = true;

        Dispatcher.UIThread.Post(() =>
        {
            PlaylistActionStatusText.Opacity = 1;
        });

        _statusMessageTimer.Interval = TimeSpan.FromMilliseconds(2500);
        _statusMessageTimer.Start();
    }

    // Controla o desaparecimento da mensagem.
    private void StatusMessageTimer_Tick(object? sender, EventArgs e)
    {
        if (!_statusMessageFadingOut)
        {
            PlaylistActionStatusText.Opacity = 0;
            _statusMessageFadingOut = true;
            _statusMessageTimer.Interval = TimeSpan.FromMilliseconds(250);
        }
        else
        {
            _statusMessageTimer.Stop();
            PlaylistActionStatusText.Text = "";
            PlaylistActionStatusText.IsVisible = false;
            _statusMessageFadingOut = false;
        }
    }

    // Limpa a mensagem imediatamente.
    private void ClearStatusMessage()
    {
        _statusMessageTimer.Stop();
        _statusMessageFadingOut = false;

        PlaylistActionStatusText.Opacity = 0;
        PlaylistActionStatusText.Text = "";
        PlaylistActionStatusText.IsVisible = false;
    }

    // Carrega a biblioteca musical e restaura o contexto anterior.
    private void LoadLibrary()
    {
        var audioFolder = Path.Combine(AppContext.BaseDirectory, "Audio");

        if (Directory.Exists(audioFolder))
        {
            foreach (var filePath in Directory.EnumerateFiles(
                audioFolder,
                "*",
                SearchOption.AllDirectories))
            {
                if (!SupportedFormats.Contains(Path.GetExtension(filePath)))
                    continue;

                try
                {
                    var song = Song.ReadSong(filePath);
                    SongRepository.Add(song);

                    Console.WriteLine(
                        $"Music found: {song.Artist} - {song.Title}"
                    );
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"Error reading music {filePath}: {ex.Message}"
                    );
                }
            }
        }

        var songs = SongRepository.GetAll();

        Console.WriteLine($"Total songs: {songs.Count}");

        SongListBox.ItemsSource = songs;
        UpdateSongSelectionActions();
        LoadPlaylists();

        RestorePlaybackState(songs);
    }

    // Restaura a playlist e a última música sem iniciar a reprodução automaticamente.
    private void RestorePlaybackState(List<Song> allSongs)
    {
        List<Song> songs = allSongs;
        _selectedPlaylistId = null;

        if (ViewModel.LastPlaylistId is long savedPlaylistId)
        {
            var playlists = PlaylistRepository.GetAll();
            var savedPlaylist = playlists.Find(
                playlist => playlist.Id == savedPlaylistId
            );

            if (savedPlaylist != null)
            {
                PlaylistListBox.SelectedItem = savedPlaylist;
                _selectedPlaylistId = savedPlaylist.Id;
                songs = PlaylistRepository.GetSongs(savedPlaylist.Id);
                LibraryTitleText.Text = savedPlaylist.Name;
                SongListBox.ItemsSource = songs;
            }
        }

        if (_selectedPlaylistId == null)
        {
            PlaylistListBox.SelectedItem = null;
            LibraryTitleText.Text = "Todas as músicas";
            SongListBox.ItemsSource = allSongs;
            songs = allSongs;
        }

        int startIndex = 0;
        long? savedSongId = ViewModel.LastSongId;

        if (savedSongId is long songId)
        {
            startIndex = songs.FindIndex(song => song.Id == songId);

            // Se a faixa não pertence mais à playlist salva, tenta encontrá-la
            // na biblioteca completa e restaura a visualização geral.
            if (startIndex < 0)
            {
                int libraryIndex = allSongs.FindIndex(
                    song => song.Id == songId
                );

                if (libraryIndex >= 0)
                {
                    _selectedPlaylistId = null;
                    PlaylistListBox.SelectedItem = null;
                    LibraryTitleText.Text = "Todas as músicas";
                    SongListBox.ItemsSource = allSongs;
                    songs = allSongs;
                    startIndex = libraryIndex;
                }
                else
                {
                    startIndex = 0;
                }
            }
        }

        _queue.SetQueue(songs, startIndex);
        UpdateSongInfo(_queue.Current);

        if (_queue.Current != null &&
            savedSongId == _queue.Current.Id &&
            ViewModel.LastPositionMilliseconds > 0)
        {
            _pendingRestoreSongId = _queue.Current.Id;
            _pendingRestorePositionMilliseconds =
                ViewModel.LastPositionMilliseconds;
            _hasPendingRestorePosition = true;

            // Atualiza a representação visual da seekbar sem iniciar o player.
            RestoreSavedProgressDisplay(_queue.Current);
        }
        else
        {
            _pendingRestoreSongId = null;
            _pendingRestorePositionMilliseconds = 0;
            _hasPendingRestorePosition = false;
        }
    }

    // Exibe a posição salva na seekbar mesmo antes de carregar a mídia no LibVLC.
    // A duração é lida das tags do arquivo para calcular a posição proporcional.
    private void RestoreSavedProgressDisplay(Song song)
    {
        if (ViewModel.LastPositionMilliseconds <= 0 ||
            string.IsNullOrWhiteSpace(song.FilePath) ||
            !File.Exists(song.FilePath))
        {
            return;
        }

        try
        {
            using var mediaFile = TagLib.File.Create(song.FilePath);
            long duration = (long)mediaFile.Properties.Duration.TotalMilliseconds;

            if (duration <= 0)
                return;

            long savedPosition = Math.Clamp(
                ViewModel.LastPositionMilliseconds,
                0,
                Math.Max(0, duration - 1000)
            );

            float progress = (float)savedPosition / duration;

            _updatingProgress = true;
            ProgressSlider.Value = progress;
            _updatingProgress = false;

            PlaybackTimeText.Text =
                $"{FormatTime(savedPosition)} / {FormatTime(duration)}";
        }
        catch (Exception ex)
        {
            _updatingProgress = false;
            Console.WriteLine(
                $"Could not preview saved playback position: {ex.Message}"
            );
        }
    }

    // Salva a faixa atual, a playlist e a posição em milissegundos.
    private void SaveCurrentPlaybackState(long? positionOverride = null)
    {
        long positionMilliseconds = 0;

        if (positionOverride.HasValue)
        {
            positionMilliseconds = Math.Max(0, positionOverride.Value);
        }
        else if (_hasPendingRestorePosition)
        {
            // Preserva a posição original caso a janela seja fechada
            // antes de o usuário iniciar a faixa restaurada.
            positionMilliseconds = _pendingRestorePositionMilliseconds;
        }
        else if ((_audioPlayer.State == VLCState.Playing ||
                  _audioPlayer.State == VLCState.Paused) &&
                 _audioPlayer.Length > 0)
        {
            positionMilliseconds = Math.Max(
                0,
                (long)(_audioPlayer.Length * _audioPlayer.Position)
            );
        }

        ViewModel.SavePlaybackState(
            _queue.Current?.Id,
            _selectedPlaylistId,
            positionMilliseconds
        );

        _lastPlaybackStateSaveUtc = DateTime.UtcNow;
    }

    // Aplica a posição salva quando o LibVLC informa que a mídia está pronta para seek.
    // Retorna true quando a restauração foi aplicada nesta chamada.
    private bool TryRestorePlaybackPosition()
    {
        if (!_hasPendingRestorePosition || !_audioPlayer.IsSeekable)
            return false;

        long duration = _audioPlayer.Length;

        if (duration <= 0)
            return false;

        long positionMilliseconds = Math.Clamp(
            _pendingRestorePositionMilliseconds,
            0,
            Math.Max(0, duration - 1000)
        );

        float position = (float)positionMilliseconds / duration;

        // Envia o seek ao LibVLC e atualiza a interface no mesmo ciclo,
        // sem esperar o próximo tick do timer.
        _audioPlayer.Position = position;

        _updatingProgress = true;
        ProgressSlider.Value = position;
        _updatingProgress = false;

        UpdatePlaybackTime(position);

        // O LibVLC pode levar alguns milissegundos para refletir o seek na
        // propriedade Position. Durante esse intervalo, não sobrescrevemos
        // o valor restaurado com uma leitura antiga (normalmente zero).
        _restoredPositionTarget = position;
        _restoredPositionHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(750);

        _hasPendingRestorePosition = false;
        _pendingRestoreSongId = null;
        _pendingRestorePositionMilliseconds = 0;

        SaveCurrentPlaybackState(positionMilliseconds);
        return true;
    }

    // Carrega as playlists salvas no banco.
    private void LoadPlaylists(long? selectedPlaylistId = null)
    {
        var playlists = PlaylistRepository.GetAll();
        PlaylistListBox.ItemsSource = playlists;

        if (selectedPlaylistId == null)
            return;

        foreach (var playlist in playlists)
        {
            if (playlist.Id == selectedPlaylistId.Value)
            {
                PlaylistListBox.SelectedItem = playlist;
                break;
            }
        }
    }

    // Mostra todas as músicas da biblioteca.
    private void LibraryButton_Click(object? sender, RoutedEventArgs e)
    {
        _selectedPlaylistId = null;

        var songs = SongRepository.GetAll();
        ClearSongSelection();

        SongListBox.ItemsSource = songs;
        UpdateSongSelectionActions();

        LibraryTitleText.Text = "Todas as músicas";
        PlaylistListBox.SelectedItem = null;

        ClearStatusMessage();
        SaveCurrentPlaybackState();
    }

    // Mostra as músicas da playlist selecionada.
    private void PlaylistListBox_SelectionChanged(
        object? sender,
        SelectionChangedEventArgs e)
    {
        if (PlaylistListBox.SelectedItem is not Playlist playlist)
            return;

        _selectedPlaylistId = playlist.Id;
        var songs = PlaylistRepository.GetSongs(playlist.Id);

        ClearSongSelection();
        SongListBox.ItemsSource = songs;
        UpdateSongSelectionActions();

        LibraryTitleText.Text = playlist.Name;
        ClearStatusMessage();
    }

    // Cria uma playlist.
    private void CreatePlaylistButton_Click(object? sender, RoutedEventArgs e)
    {
        string name = PlaylistNameTextBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
            return;

        long playlistId = PlaylistRepository.Create(name);
        PlaylistNameTextBox.Text = "";
        LoadPlaylists(playlistId);
    }

    // Renomeia a playlist selecionada.
    private void RenamePlaylistButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedPlaylistId == null)
            return;

        string name = PlaylistNameTextBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
            return;

        PlaylistRepository.Rename(_selectedPlaylistId.Value, name);
        PlaylistNameTextBox.Text = "";
        LoadPlaylists(_selectedPlaylistId);
    }

    // Exclui a playlist selecionada.
    private void DeletePlaylistButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedPlaylistId == null)
            return;

        PlaylistRepository.Delete(_selectedPlaylistId.Value);
        _selectedPlaylistId = null;
        LoadPlaylists();
        LibraryButton_Click(sender, e);
    }

    // Atualiza a seleção quando o estado da caixa de seleção muda.
    private void SongSelectionCheckBox_IsCheckedChanged(
        object? sender,
        RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox ||
            checkBox.DataContext is not Song song)
        {
            return;
        }

        if (checkBox.IsChecked == true)
        {
            _selectedSongs[song.Id] = song;
            _selectedSongCheckBoxes[song.Id] = checkBox;
        }
        else
        {
            _selectedSongs.Remove(song.Id);
            _selectedSongCheckBoxes.Remove(song.Id);
        }

        UpdateSongSelectionActions();
    }

    // Impede que o clique na caixa de seleção chegue até a linha da música.
    private void SongSelectionCheckBox_Tapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
    }

    // Atualiza as ações conforme a quantidade de caixas marcadas.
    private void UpdateSongSelectionActions()
    {
        int selectedCount = _selectedSongs.Count;

        AddToPlaylistButton.IsEnabled = selectedCount > 0;
        AddToPlaylistButton.IsVisible = selectedCount > 0;
        AddToPlaylistButton.Content = selectedCount > 1
            ? $"Adicionar à playlist ({selectedCount})"
            : "Adicionar à playlist";
    }

    // Retorna uma cópia das músicas marcadas pelo usuário.
    private List<Song> GetSelectedSongs()
    {
        return new List<Song>(_selectedSongs.Values);
    }

    // Limpa as caixas marcadas sem alterar a fila de reprodução.
    private void ClearSongSelection()
    {
        var checkBoxes = new List<CheckBox>(_selectedSongCheckBoxes.Values);

        foreach (var checkBox in checkBoxes)
            checkBox.IsChecked = false;

        _selectedSongs.Clear();
        _selectedSongCheckBoxes.Clear();
        UpdateSongSelectionActions();
    }

    // Um único clique na linha reproduz a faixa.
    private void SongList_Tapped(object? sender, TappedEventArgs e)
    {
        var song = (sender as Control)?.DataContext as Song;
        if (song == null)
            return;

        var songs = _selectedPlaylistId == null
            ? SongRepository.GetAll()
            : PlaylistRepository.GetSongs(_selectedPlaylistId.Value);

        int index = songs.FindIndex(item => item.Id == song.Id);
        if (index < 0)
            return;

        _queue.SetQueue(songs, index);
        PlaySong(song);
    }

    private async void ImportFolderButton_Click(
        object? sender,
        RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Selecionar pasta de músicas",
                AllowMultiple = false
            });

        if (folders.Count == 0)
            return;

        var folderPath = folders[0].Path.LocalPath;
        int importedCount = 0;

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(
                folderPath,
                "*",
                SearchOption.AllDirectories))
            {
                if (!SupportedFormats.Contains(Path.GetExtension(filePath)))
                    continue;

                try
                {
                    var song = Song.ReadSong(filePath);
                    SongRepository.Add(song);
                    importedCount++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"Error importing {filePath}: {ex.Message}"
                    );
                }
            }

            // Importar adiciona músicas à biblioteca, sem alterar a fila.
            var songs = _selectedPlaylistId == null
                ? SongRepository.GetAll()
                : PlaylistRepository.GetSongs(_selectedPlaylistId.Value);

            ClearSongSelection();
            SongListBox.ItemsSource = songs;
            UpdateSongSelectionActions();

            ShowStatusMessage(
                $"{importedCount} música(s) importada(s) para a biblioteca."
            );

            Console.WriteLine(
                $"Import completed: {importedCount} songs processed."
            );
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Import error: {ex.Message}");
        }
    }

    // Adiciona todas as músicas selecionadas à playlist escolhida.
    private async void AddToPlaylistButton_Click(
        object? sender,
        RoutedEventArgs e)
    {
        var selectedSongs = GetSelectedSongs();
        if (selectedSongs.Count == 0)
            return;

        var playlists = PlaylistRepository.GetAll();

        if (playlists.Count == 0)
        {
            await ShowInfoDialogAsync(
                "Você ainda não criou nenhuma playlist."
            );
            return;
        }

        var playlistListBox = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            Height = Math.Min(250, Math.Max(88, playlists.Count * 42)),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };

        foreach (var playlist in playlists)
        {
            playlistListBox.Items.Add(new ListBoxItem
            {
                Content = playlist.Name,
                Padding = new Thickness(12, 8)
            });
        }

        playlistListBox.SelectedIndex = 0;

        var cancelButton = new Button
        {
            Content = "Cancelar",
            MinWidth = 90
        };

        var addButton = new Button
        {
            Content = selectedSongs.Count == 1
                ? "Adicionar 1 música"
                : $"Adicionar {selectedSongs.Count} músicas",
            MinWidth = 150,
            IsDefault = true
        };

        var summaryText = new TextBlock
        {
            Text = selectedSongs.Count == 1
                ? "Selecione a playlist de destino:"
                : $"Selecione onde adicionar as {selectedSongs.Count} músicas:",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };

        var dialog = new Window
        {
            Title = "Adicionar à playlist",
            Width = 420,
            Height = Math.Min(500, playlistListBox.Height + 190),
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    summaryText,
                    playlistListBox,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelButton, addButton }
                    }
                }
            }
        };

        cancelButton.Click += (_, _) => dialog.Close(null);
        addButton.Click += (_, _) =>
        {
            int selectedIndex = playlistListBox.SelectedIndex;
            if (selectedIndex >= 0 && selectedIndex < playlists.Count)
                dialog.Close(playlists[selectedIndex]);
        };

        var targetPlaylist = await dialog.ShowDialog<Playlist?>(this);
        if (targetPlaylist == null)
            return;

        var existingSongIds = new HashSet<long>();

        foreach (var existingSong in PlaylistRepository.GetSongs(targetPlaylist.Id))
            existingSongIds.Add(existingSong.Id);

        int addedCount = 0;
        int alreadyAddedCount = 0;

        foreach (var song in selectedSongs)
        {
            if (!existingSongIds.Add(song.Id))
            {
                alreadyAddedCount++;
                continue;
            }

            PlaylistRepository.AddSong(targetPlaylist.Id, song.Id);
            addedCount++;
        }

        if (_selectedPlaylistId == targetPlaylist.Id)
            SongListBox.ItemsSource = PlaylistRepository.GetSongs(targetPlaylist.Id);

        ClearSongSelection();

        string statusMessage;

        if (addedCount == 0)
        {
            statusMessage = selectedSongs.Count == 1
                ? $"Essa música já está em {targetPlaylist.Name}."
                : $"As {alreadyAddedCount} músicas já estavam em {targetPlaylist.Name}.";
        }
        else if (alreadyAddedCount == 0)
        {
            statusMessage = addedCount == 1
                ? $"Música adicionada a {targetPlaylist.Name}."
                : $"{addedCount} músicas adicionadas a {targetPlaylist.Name}.";
        }
        else
        {
            statusMessage =
                $"{addedCount} músicas adicionadas; {alreadyAddedCount} já estavam em {targetPlaylist.Name}.";
        }

        ShowStatusMessage(statusMessage);
    }

    // Exibe uma mensagem simples em uma janela modal.
    private async System.Threading.Tasks.Task ShowInfoDialogAsync(string message)
    {
        var okButton = new Button
        {
            Content = "OK",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            MinWidth = 80
        };

        var dialog = new Window
        {
            Title = "Playlists",
            Width = 340,
            Height = 150,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    okButton
                }
            }
        };

        okButton.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    // Atualiza as informações da música no mini-player.
    private void UpdateSongInfo(Song? song)
    {
        if (song == null)
        {
            SongNameText.Text = "Nenhuma música";
            ArtistNameText.Text = "";
            CoverImage.Source = null;
            PlaybackTimeText.Text = "0:00 / 0:00";
            UpdateSongInfoWidths();
            ResetSongTitleScroll();
            return;
        }

        SongNameText.Text = song.Title;
        ArtistNameText.Text = song.Artist;
        CoverImage.Source = null;

        if (song.Cover != null)
        {
            using var stream = new MemoryStream(song.Cover);
            CoverImage.Source = new Bitmap(stream);
        }

        UpdateSongInfoWidths();
        ResetSongTitleScroll();
    }

    // Ajusta a largura dos dois textos ao conteúdo, até o limite visual de 240 px.
    // Assim, o botão de coração fica próximo dos nomes curtos, sem perder
    // o espaço necessário para a animação de títulos compridos.
    private void UpdateSongInfoWidths()
    {
        const double maxWidth = 240;
        const double extraSpace = 4;

        double titleWidth = MeasureTextWidth(SongNameText);
        double artistWidth = MeasureTextWidth(ArtistNameText);

        double contentWidth = Math.Min(
            maxWidth,
            Math.Max(titleWidth, artistWidth) + extraSpace
        );

        SongNameViewport.Width = contentWidth;
        ArtistNameViewport.Width = contentWidth;
    }

    // Mede a largura real do texto, sem limitar pelo Canvas.
    private static double MeasureTextWidth(TextBlock textBlock)
    {
        var textMeasure = new TextBlock
        {
            Text = textBlock.Text ?? string.Empty,
            FontFamily = textBlock.FontFamily,
            FontSize = textBlock.FontSize,
            FontWeight = textBlock.FontWeight,
            TextWrapping = TextWrapping.NoWrap
        };

        textMeasure.Measure(
            new Size(double.PositiveInfinity, double.PositiveInfinity)
        );

        return Math.Ceiling(textMeasure.DesiredSize.Width);
    }

    // Prioriza Width porque ele é atualizado conforme o tamanho dos nomes.
    // Bounds pode ainda conter a largura da música anterior até o próximo layout.
    private static double GetViewportWidth(Canvas viewport)
    {
        if (!double.IsNaN(viewport.Width) && !double.IsInfinity(viewport.Width))
            return Math.Max(0, viewport.Width);

        return Math.Max(0, viewport.Bounds.Width);
    }

    // Cria uma máscara de gradiente reutilizável.
    private static LinearGradientBrush CreateFadeBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative)
        };

        brush.GradientStops.Add(new GradientStop(Colors.Black, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Black, 0.08));
        brush.GradientStops.Add(new GradientStop(Colors.Black, 0.92));
        brush.GradientStops.Add(new GradientStop(Colors.Black, 1));

        return brush;
    }

    // Inicializa as máscaras uma única vez.
    private void InitializeFadeMasks()
    {
        _songFadeBrush = CreateFadeBrush();
        _songFadeLeftStop = _songFadeBrush.GradientStops[0];
        _songFadeRightStop = _songFadeBrush.GradientStops[3];
        SongNameViewport.OpacityMask = _songFadeBrush;

        _artistFadeBrush = CreateFadeBrush();
        _artistFadeRightStop = _artistFadeBrush.GradientStops[3];
        ArtistNameViewport.OpacityMask = _artistFadeBrush;
    }

    // Converte a intensidade do fade em alfa para a máscara.
    private static Color GetFadeEdgeColor(double fadeStrength)
    {
        fadeStrength = Math.Clamp(fadeStrength, 0, 1);
        byte alpha = (byte)Math.Round((1 - fadeStrength) * 255);
        return Color.FromArgb(alpha, 0, 0, 0);
    }

    private static double SmoothStep(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    // Ajusta a intensidade dos fades do título conforme sua posição atual.
    private void UpdateSongTitleFade()
    {
        if (_songFadeLeftStop == null || _songFadeRightStop == null)
            return;

        double leftFade = 0;
        double rightFade = 0;

        if (_titleScrollLimit > 2)
        {
            double fadeDistance = Math.Min(32, _titleScrollLimit);
            leftFade = SmoothStep(_titleScrollOffset / fadeDistance);
            rightFade = SmoothStep(
                (_titleScrollLimit - _titleScrollOffset) / fadeDistance
            );
        }

        _songFadeLeftStop.Color = GetFadeEdgeColor(leftFade);
        _songFadeRightStop.Color = GetFadeEdgeColor(rightFade);
    }

    // O artista recebe fade à direita somente quando ultrapassa a largura disponível.
    private void UpdateArtistFade()
    {
        if (_artistFadeRightStop == null)
            return;

        double viewportWidth = GetViewportWidth(ArtistNameViewport);
        bool fadeRight =
            viewportWidth > 0 &&
            MeasureTextWidth(ArtistNameText) > viewportWidth + 1;

        if (_artistFadeInitialized && fadeRight == _artistFadeRight)
            return;

        _artistFadeRightStop.Color = GetFadeEdgeColor(fadeRight ? 1 : 0);
        _artistFadeRight = fadeRight;
        _artistFadeInitialized = true;
    }

    // Começa a rolar o título ao passar o mouse.
    private void SongNameText_PointerEntered(
        object? sender,
        PointerEventArgs e)
    {
        _titleScrollTimer.Stop();

        double viewportWidth = GetViewportWidth(SongNameViewport);
        double fullTitleWidth = MeasureTextWidth(SongNameText);

        _titleScrollLimit = Math.Max(0, fullTitleWidth - viewportWidth);

        if (_titleScrollLimit <= 2)
        {
            ResetSongTitleScroll();
            return;
        }

        _titleScrollOffset = 0;
        _titleScrollDirection = 1;
        _titleScrollPauseTicks = 0;
        _songNameTransform.X = 0;

        UpdateSongTitleFade();
        _titleScrollTimer.Start();
    }

    // Move o título até o final e depois retorna ao início em loop.
    private void SongTitleScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (_titleScrollPauseTicks > 0)
        {
            _titleScrollPauseTicks--;
            return;
        }

        const double speedPerTick = 0.85;

        if (_titleScrollDirection > 0)
        {
            _titleScrollOffset = Math.Min(
                _titleScrollOffset + speedPerTick,
                _titleScrollLimit
            );

            if (_titleScrollOffset >= _titleScrollLimit)
            {
                _titleScrollOffset = _titleScrollLimit;
                _titleScrollDirection = -1;
                _titleScrollPauseTicks = 28;
            }
        }
        else
        {
            _titleScrollOffset = Math.Max(
                _titleScrollOffset - speedPerTick,
                0
            );

            if (_titleScrollOffset <= 0)
            {
                _titleScrollOffset = 0;
                _songNameTransform.X = 0;
                _titleScrollDirection = 1;
                _titleScrollPauseTicks = 28;
                UpdateSongTitleFade();
                return;
            }
        }

        _songNameTransform.X = -_titleScrollOffset;
        UpdateSongTitleFade();
    }

    // Para a animação e retorna ao começo quando o mouse sai.
    private void SongNameText_PointerExited(
        object? sender,
        PointerEventArgs e)
    {
        ResetSongTitleScroll();
    }

    // Reinicia a animação e recalcula os fades dos dois textos.
    private void ResetSongTitleScroll()
    {
        _titleScrollTimer.Stop();

        _titleScrollOffset = 0;
        _titleScrollDirection = 1;
        _titleScrollPauseTicks = 0;
        _songNameTransform.X = 0;

        double viewportWidth = GetViewportWidth(SongNameViewport);
        double fullTitleWidth = MeasureTextWidth(SongNameText);

        _titleScrollLimit = Math.Max(0, fullTitleWidth - viewportWidth);

        UpdateSongTitleFade();
        UpdateArtistFade();
    }

    // Reproduz uma música.
    private void PlaySong(Song song)
    {
        // Identifica se esta é a faixa cuja posição foi salva na sessão anterior.
        bool isRestoringSavedSong =
            _hasPendingRestorePosition && song.Id == _pendingRestoreSongId;

        // Se o usuário escolheu outra faixa antes da restauração da posição,
        // descarta a posição antiga.
        if (_hasPendingRestorePosition && !isRestoringSavedSong)
        {
            _hasPendingRestorePosition = false;
            _pendingRestoreSongId = null;
            _pendingRestorePositionMilliseconds = 0;
            _restoredPositionHoldUntilUtc = DateTime.MinValue;
        }

        UpdateSongInfo(song);

        // Não zeramos a seekbar ao iniciar a faixa restaurada. Ela já está
        // mostrando a posição salva e deve permanecer nela até o seek do LibVLC.
        if (!isRestoringSavedSong)
        {
            _updatingProgress = true;
            ProgressSlider.Value = 0;
            _updatingProgress = false;
            PlaybackTimeText.Text = "0:00 / 0:00";
        }

        _audioPlayer.Play(song.FilePath);

        if (_hasPendingSeek)
            _pendingPosition = Math.Clamp(_pendingPosition, 0f, 1f);

        // Uma nova faixa começa do início, exceto quando é a faixa restaurada.
        if (!_hasPendingRestorePosition)
            SaveCurrentPlaybackState(0);
        else
            SaveCurrentPlaybackState(_pendingRestorePositionMilliseconds);
    }

    // Botão play/pause.
    private void PlayButton_Click(object? sender, RoutedEventArgs e)
    {
        switch (_audioPlayer.State)
        {
            case VLCState.Playing:
                _audioPlayer.Pause();
                SaveCurrentPlaybackState();
                break;

            case VLCState.Paused:
                _audioPlayer.Resume();
                break;

            default:
                if (_queue.Current != null)
                    PlaySong(_queue.Current);
                break;
        }
    }

    // Próxima música.
    private void NextButton_Click(object? sender, RoutedEventArgs e)
    {
        var nextSong = _queue.Next();
        if (nextSong != null)
            PlaySong(nextSong);
    }

    // Música anterior.
    private void PreviousButton_Click(object? sender, RoutedEventArgs e)
    {
        var previousSong = _queue.Previous();
        if (previousSong != null)
            PlaySong(previousSong);
    }

    // Atualiza a seekbar, a contagem de tempo e salva a posição periodicamente.
    private void UpdateProgress(object? sender, EventArgs e)
    {
        if (_isSeeking)
            return;

        if (_audioPlayer.State != VLCState.Playing &&
            _audioPlayer.State != VLCState.Paused)
        {
            return;
        }

        if (!_audioPlayer.IsSeekable)
            return;

        // Se a restauração acabou de ser aplicada, não lemos a posição antiga
        // do LibVLC neste mesmo tick: isso causava um salto visual para o início.
        if (TryRestorePlaybackPosition())
            return;

        // Enquanto o LibVLC ainda prepara a mídia para o seek, preserva a
        // posição previamente exibida em vez de mostrar zero temporariamente.
        if (_hasPendingRestorePosition)
            return;

        float position = _audioPlayer.Position;

        // Aguarda o LibVLC refletir o seek na leitura de Position. Se ainda
        // estiver retornando o valor antigo, mantém a seekbar no alvo salvo.
        if (DateTime.UtcNow < _restoredPositionHoldUntilUtc &&
            Math.Abs(position - _restoredPositionTarget) > 0.01f)
        {
            return;
        }

        _restoredPositionHoldUntilUtc = DateTime.MinValue;

        _updatingProgress = true;
        ProgressSlider.Value = position;
        _updatingProgress = false;

        UpdatePlaybackTime(position);

        if (_audioPlayer.State == VLCState.Playing &&
            (DateTime.UtcNow - _lastPlaybackStateSaveUtc).TotalSeconds >= 5)
        {
            SaveCurrentPlaybackState();
        }
    }

    // Formata o tempo em minutos e segundos.
    private static string FormatTime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(milliseconds);

        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss")
            : time.ToString(@"m\:ss");
    }

    private void UpdatePlaybackTime(float position)
    {
        long duration = _audioPlayer.Length;

        if (duration <= 0)
        {
            PlaybackTimeText.Text = "0:00 / 0:00";
            return;
        }

        long currentTime = (long)(duration * position);

        PlaybackTimeText.Text =
            $"{FormatTime(currentTime)} / {FormatTime(duration)}";
    }

    private void ProgressSlider_ValueChanged(
        object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingProgress)
            return;

        float position = (float)e.NewValue;
        UpdatePlaybackTime(position);

        if (_isSeeking)
            return;

        if (_audioPlayer.State == VLCState.Playing ||
            _audioPlayer.State == VLCState.Paused)
        {
            if (!_audioPlayer.IsSeekable)
                return;

            _audioPlayer.Position = position;
            UpdatePlaybackTime(position);
        }
        else
        {
            _pendingPosition = position;
            _hasPendingSeek = true;
        }
    }

    // Atualiza o ícone de reprodução.
    private void SetPlayIcon(Symbol symbol)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PlayIcon.Symbol = symbol;
        });
    }

    // Atualiza o volume pelo slider.
    private void VolumeSlider_ValueChanged(
        object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isApplyingSettings)
            return;

        int volume = (int)Math.Round(e.NewValue);
        _audioPlayer.Volume = volume;

        if (volume > 0)
        {
            _previousVolume = volume;
            _isMuted = false;
            ViewModel.SetVolume(volume, false);
        }
        else
        {
            _isMuted = true;
            ViewModel.SetVolume(_previousVolume, true);
        }

        UpdateVolumeIcon(volume);
    }

    // Mostra o slider ao passar pelo botão de volume.
    private void VolumeButton_PointerEntered(
        object? sender,
        PointerEventArgs e)
    {
        _volumeSliderRevealed = true;
        SetVolumeSliderVisibility(true);
    }

    private void Window_PointerReleased(
        object? sender,
        PointerReleasedEventArgs e)
    {
        if (!_isSeeking)
            return;

        float position = (float)ProgressSlider.Value;
        long duration = _audioPlayer.Length;

        if (duration > 1000)
        {
            float maxPosition = (duration - 1000f) / duration;
            position = Math.Clamp(position, 0f, maxPosition);
        }

        _updatingProgress = true;
        ProgressSlider.Value = position;
        _updatingProgress = false;

        UpdatePlaybackTime(position);

        bool resume = _wasPlayingBeforeSeek;
        _audioPlayer.Position = position;

        _isSeeking = false;
        _wasPlayingBeforeSeek = false;

        SaveCurrentPlaybackState((long)(_audioPlayer.Length * position));

        if (resume)
            _audioPlayer.Resume();
    }

    // Detecta quando o mouse sai do mini-player.
    private void MiniPlayer_PointerExited(
        object? sender,
        PointerEventArgs e)
    {
        if (_volumeInteracted)
            return;

        _volumeSliderRevealed = false;
        SetVolumeSliderVisibility(false);
    }

    // Marca interação ao pressionar o slider.
    private void VolumeSlider_PointerPressed(
        object? sender,
        PointerPressedEventArgs e)
    {
        _volumeInteracted = true;
    }

    // Esconde somente ao clicar fora do conjunto de volume.
    private void Window_PointerPressed(
        object? sender,
        PointerPressedEventArgs e)
    {
        var seekPosition = e.GetPosition(ProgressSlider);

        bool insideSeekbar =
            seekPosition.X >= 0 &&
            seekPosition.Y >= 0 &&
            seekPosition.X <= ProgressSlider.Bounds.Width &&
            seekPosition.Y <= ProgressSlider.Bounds.Height;

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            insideSeekbar &&
            _audioPlayer.IsSeekable &&
            (_audioPlayer.State == VLCState.Playing ||
             _audioPlayer.State == VLCState.Paused))
        {
            if (!_isSeeking)
            {
                _isSeeking = true;
                _wasPlayingBeforeSeek = _audioPlayer.IsPlaying;

                if (_wasPlayingBeforeSeek)
                    _audioPlayer.Pause();
            }
        }

        if (!_volumeSliderRevealed)
            return;

        var position = e.GetPosition(VolumeControl);

        bool insideVolumeControl =
            position.X >= 0 &&
            position.Y >= 0 &&
            position.X <= VolumeControl.Bounds.Width &&
            position.Y <= VolumeControl.Bounds.Height;

        if (insideVolumeControl)
        {
            _volumeInteracted = true;
            return;
        }

        _volumeSliderRevealed = false;
        _volumeInteracted = false;
        SetVolumeSliderVisibility(false);
    }

    // Controla a visibilidade do slider.
    private void SetVolumeSliderVisibility(bool visible)
    {
        VolumeSlider.Opacity = visible ? 1 : 0;
        VolumeSlider.IsHitTestVisible = visible;
    }

    // Botão de volume: mute e restauração.
    private void VolumeButton_Click(
        object? sender,
        RoutedEventArgs e)
    {
        _volumeInteracted = true;
        _isApplyingSettings = true;

        if (!_isMuted)
        {
            if (_audioPlayer.Volume > 0)
                _previousVolume = _audioPlayer.Volume;

            _isMuted = true;
            VolumeSlider.Value = 0;
            _audioPlayer.Volume = 0;
            UpdateVolumeIcon(0);
        }
        else
        {
            int volumeToRestore = _previousVolume > 0
                ? _previousVolume
                : 50;

            _isMuted = false;
            VolumeSlider.Value = volumeToRestore;
            _audioPlayer.Volume = volumeToRestore;
            UpdateVolumeIcon(volumeToRestore);
        }

        _isApplyingSettings = false;

        ViewModel.SetVolume(_previousVolume, _isMuted);
    }

    // Atualiza o ícone de volume.
    private void UpdateVolumeIcon(int volume)
    {
        VolumeIcon.Symbol = volume switch
        {
            0 => Symbol.SpeakerOff,
            <= 50 => Symbol.Speaker1,
            _ => Symbol.Speaker2
        };
    }

    private void UpdatePlaybackModeIcons()
    {
        RepeatIcon.Symbol = _queue.Repeat switch
        {
            RepeatMode.One => Symbol.ArrowRepeat1,
            _ => Symbol.ArrowRepeatAll
        };

        RepeatIcon.Opacity = _queue.Repeat == RepeatMode.Off ? 0.4 : 1.0;
        ShuffleIcon.Opacity = _queue.Shuffle ? 1.0 : 0.4;
    }

    // Eventos do AudioPlayer.
    private void AudioPlayer_Playing(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TryRestorePlaybackPosition();

            if (_hasPendingSeek && _audioPlayer.IsSeekable)
            {
                _audioPlayer.Position = _pendingPosition;
                _hasPendingSeek = false;
            }

            PlayIcon.Symbol = Symbol.Pause;
        });
    }

    private void AudioPlayer_Paused(object? sender, EventArgs e)
    {
        SetPlayIcon(Symbol.Play);
    }

    private void AudioPlayer_Stopped(object? sender, EventArgs e)
    {
        SetPlayIcon(Symbol.Play);
    }

    private void RepeatButton_Click(object? sender, RoutedEventArgs e)
    {
        _queue.Repeat = _queue.Repeat switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };

        ViewModel.SetRepeat(_queue.Repeat);
        UpdatePlaybackModeIcons();
    }

    private void ShuffleButton_Click(object? sender, RoutedEventArgs e)
    {
        _queue.Shuffle = !_queue.Shuffle;
        ViewModel.SetShuffleEnabled(_queue.Shuffle);
        UpdatePlaybackModeIcons();
    }

    // Ao terminar uma música, avança automaticamente.
    private void AudioPlayer_EndReached(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var nextSong = _queue.Next(automatic: true);

            if (nextSong != null)
            {
                PlaySong(nextSong);
                return;
            }

            PlayIcon.Symbol = Symbol.Play;

            _updatingProgress = true;
            ProgressSlider.Value = 0;
            _updatingProgress = false;

            SaveCurrentPlaybackState(0);
        });
    }

    // Libera os recursos.
    protected override void OnClosed(EventArgs e)
    {
        SaveCurrentPlaybackState();

        _progressTimer.Stop();
        _titleScrollTimer.Stop();
        _statusMessageTimer.Stop();

        _audioPlayer.Playing -= AudioPlayer_Playing;
        _audioPlayer.Paused -= AudioPlayer_Paused;
        _audioPlayer.Stopped -= AudioPlayer_Stopped;
        _audioPlayer.EndReached -= AudioPlayer_EndReached;

        _audioPlayer.Dispose();

        base.OnClosed(e);
    }
}
