using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Catchy.Models;
using Microsoft.Data.Sqlite;

namespace Catchy.Services;

public static class SongRepository
{
    private const string SelectQuery = """
        SELECT id, title, artist, album, genre,
               year, track, cover, file_path
        FROM songs
        """;

    private const string OrderBy =
        " ORDER BY artist, album, title;";

    public static long Add(Song song)
    {
        using var stream = File.OpenRead(song.FilePath);
        string fileHash = Convert.ToHexString(
            SHA256.HashData(stream));

        using var connection = Database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        long? hashId = FindId(
            connection, transaction, "file_hash", fileHash);

        long? pathId = FindId(
            connection, transaction, "file_path", song.FilePath);

        long? existingId = hashId ?? pathId;

        if (hashId.HasValue &&
            pathId.HasValue &&
            hashId.Value != pathId.Value)
        {
            MergeSongs(
                connection,
                transaction,
                hashId.Value,
                pathId.Value);
        }

        if (existingId.HasValue)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;

            update.CommandText = """
                UPDATE songs SET
                    title = $title,
                    artist = $artist,
                    album = $album,
                    genre = $genre,
                    year = $year,
                    track = $track,
                    cover = $cover,
                    file_path = $filePath,
                    file_hash = $fileHash
                WHERE id = $id;
                """;

            update.Parameters.AddWithValue("$id", existingId.Value);
            AddSongParameters(update, song, fileHash);

            update.ExecuteNonQuery();

            song.Id = existingId.Value;
        }
        else
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;

            insert.CommandText = """
                INSERT INTO songs (
                    title, artist, album, genre,
                    year, track, cover, file_path, file_hash
                )
                VALUES (
                    $title, $artist, $album, $genre,
                    $year, $track, $cover, $filePath, $fileHash
                );

                SELECT last_insert_rowid();
                """;

            AddSongParameters(insert, song, fileHash);

            song.Id = Convert.ToInt64(insert.ExecuteScalar());
        }

        transaction.Commit();

        return song.Id;
    }

    public static List<Song> GetAll()
    {
        RemoveMissingFiles();

        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = SelectQuery + OrderBy;

        return ReadSongs(command);
    }

    public static List<Song> Search(string term)
    {
        RemoveMissingFiles();

        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = SelectQuery + """
             WHERE title LIKE $term
                OR artist LIKE $term
                OR album LIKE $term
                OR genre LIKE $term
            """ + OrderBy;

        command.Parameters.AddWithValue("$term", "%" + term + "%");

        return ReadSongs(command);
    }

    public static bool Delete(long id)
    {
        using var connection = Database.OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText =
            "DELETE FROM songs WHERE id = $id;";

        command.Parameters.AddWithValue("$id", id);

        return command.ExecuteNonQuery() > 0;
    }

    private static long? FindId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string column,
        string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = $"""
            SELECT id FROM songs
            WHERE {column} = $value
            LIMIT 1;
            """;

        command.Parameters.AddWithValue("$value", value);

        var result = command.ExecuteScalar();

        return result == null || result == DBNull.Value
            ? null
            : Convert.ToInt64(result);
    }

    private static void MergeSongs(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long targetId,
        long duplicateId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
            INSERT OR IGNORE INTO playlist_songs (
                playlist_id, song_id, position
            )
            SELECT playlist_id, $targetId, position
            FROM playlist_songs
            WHERE song_id = $duplicateId;

            DELETE FROM songs
            WHERE id = $duplicateId;
            """;

        command.Parameters.AddWithValue("$targetId", targetId);
        command.Parameters.AddWithValue("$duplicateId", duplicateId);

        command.ExecuteNonQuery();
    }

    private static void AddSongParameters(
        SqliteCommand command,
        Song song,
        string fileHash)
    {
        command.Parameters.AddWithValue("$title", song.Title);
        command.Parameters.AddWithValue("$artist", song.Artist);
        command.Parameters.AddWithValue("$album", song.Album);
        command.Parameters.AddWithValue("$genre", song.Genre);
        command.Parameters.AddWithValue("$year", (long)song.Year);
        command.Parameters.AddWithValue("$track", (long)song.Track);
        command.Parameters.AddWithValue(
            "$cover", (object?)song.Cover ?? DBNull.Value);
        command.Parameters.AddWithValue("$filePath", song.FilePath);
        command.Parameters.AddWithValue("$fileHash", fileHash);
    }

    private static void RemoveMissingFiles()
    {
        using var connection = Database.OpenConnection();

        var missingIds = new List<long>();

        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT id, file_path FROM songs;";

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string path = reader.GetString(1);

                if (!File.Exists(path))
                    missingIds.Add(id);
            }
        }

        foreach (long id in missingIds)
        {
            using var command = connection.CreateCommand();

            command.CommandText =
                "DELETE FROM songs WHERE id = $id;";

            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
    }

    private static List<Song> ReadSongs(SqliteCommand command)
    {
        var songs = new List<Song>();

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var filePath = reader.GetString(8);

            if (!File.Exists(filePath))
                continue;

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
                FilePath = filePath
            });
        }

        return songs;
    }
}