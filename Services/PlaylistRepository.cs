using System;
using System.Collections.Generic;
using Catchy.Models;
using Microsoft.Data.Sqlite;

namespace Catchy.Services;

public static class PlaylistRepository
{
    public static long Create(string name)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT INTO playlists (name)
            VALUES ($name);

            SELECT last_insert_rowid();
            """;

        command.Parameters.AddWithValue("$name", name);

        return Convert.ToInt64(command.ExecuteScalar());
    }

    public static List<Playlist> GetAll()
    {
        var playlists = new List<Playlist>();

        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT id, name
            FROM playlists
            ORDER BY name;
            """;

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            playlists.Add(new Playlist
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1)
            });
        }

        return playlists;
    }

    public static bool Rename(long id, string name)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            UPDATE playlists
            SET name = $name
            WHERE id = $id;
            """;

        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);

        return command.ExecuteNonQuery() > 0;
    }

    public static bool Delete(long id)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            DELETE FROM playlists
            WHERE id = $id;
            """;

        command.Parameters.AddWithValue("$id", id);

        return command.ExecuteNonQuery() > 0;
    }

    public static bool AddSong(long playlistId, long songId)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            INSERT OR IGNORE INTO playlist_songs (
                playlist_id, song_id, position
            )
            SELECT
                $playlistId,
                $songId,
                COALESCE(MAX(position) + 1, 0)
            FROM playlist_songs
            WHERE playlist_id = $playlistId;
            """;

        command.Parameters.AddWithValue("$playlistId", playlistId);
        command.Parameters.AddWithValue("$songId", songId);

        return command.ExecuteNonQuery() > 0;
    }

    public static bool RemoveSong(long playlistId, long songId)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            DELETE FROM playlist_songs
            WHERE playlist_id = $playlistId
              AND song_id = $songId;
            """;

        command.Parameters.AddWithValue("$playlistId", playlistId);
        command.Parameters.AddWithValue("$songId", songId);

        return command.ExecuteNonQuery() > 0;
    }

    public static List<Song> GetSongs(long playlistId)
    {
        var songs = new List<Song>();

        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT
                s.id,
                s.title,
                s.artist,
                s.album,
                s.genre,
                s.year,
                s.track,
                s.cover,
                s.file_path
            FROM songs s
            INNER JOIN playlist_songs ps
                ON ps.song_id = s.id
            WHERE ps.playlist_id = $playlistId
            ORDER BY ps.position;
            """;

        command.Parameters.AddWithValue("$playlistId", playlistId);

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            songs.Add(new Song
            {
                Id = reader.GetInt64(0),
                Title = reader.GetString(1),
                Artist = reader.IsDBNull(2) ? "" : reader.GetString(2),
                Album = reader.IsDBNull(3) ? "" : reader.GetString(3),
                Genre = reader.IsDBNull(4) ? "" : reader.GetString(4),
                Year = reader.IsDBNull(5) ? 0 : (uint)reader.GetInt64(5),
                Track = reader.IsDBNull(6) ? 0 : (uint)reader.GetInt64(6),
                Cover = reader.IsDBNull(7) ? null : (byte[])reader[7],
                FilePath = reader.GetString(8)
            });
        }

        return songs;
    }
}