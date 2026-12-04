namespace Catchy.Models;

public class AppSettings
{
    public int Volume { get; set; } = 50;
    public bool IsMuted { get; set; }
    public bool IsShuffleEnabled { get; set; }
    public string RepeatMode { get; set; } = "Off";

    public long? LastSongId { get; set; }
    public long? LastPlaylistId { get; set; }
    public long LastPositionMilliseconds { get; set; }
}
