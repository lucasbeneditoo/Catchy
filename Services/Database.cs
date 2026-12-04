using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Catchy.Services;

public static class Database
{
    public static string DatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Catchy",
        "catchy.db");

    public static SqliteConnection OpenConnection()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        connection.Open();

        return connection;
    }

    public static void Initialize()
    {
        Directory.CreateDirectory(
            Path.GetDirectoryName(DatabasePath)!);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
            CREATE TABLE IF NOT EXISTS songs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                title TEXT NOT NULL,
                artist TEXT,
                album TEXT,
                genre TEXT,
                year INTEGER,
                track INTEGER,
                cover BLOB,
                file_path TEXT NOT NULL UNIQUE,
                file_hash TEXT
            );

            CREATE TABLE IF NOT EXISTS playlists (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS playlist_songs (
                playlist_id INTEGER NOT NULL
                    REFERENCES playlists(id) ON DELETE CASCADE,
                song_id INTEGER NOT NULL
                    REFERENCES songs(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                PRIMARY KEY (playlist_id, song_id)
            );

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            """;

        command.ExecuteNonQuery();

        // Migrate existing databases
        using var migration = connection.CreateCommand();

        migration.CommandText = """
            PRAGMA table_info(songs);
            """;

        bool hasFileHash = false;

        using (var reader = migration.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetString(1) == "file_hash")
                {
                    hasFileHash = true;
                    break;
                }
            }
        }

        if (!hasFileHash)
        {
            using var alter = connection.CreateCommand();
            alter.CommandText =
                "ALTER TABLE songs ADD COLUMN file_hash TEXT;";
            alter.ExecuteNonQuery();
        }

        using var index = connection.CreateCommand();
        index.CommandText = """
            CREATE UNIQUE INDEX IF NOT EXISTS
            idx_songs_file_hash
            ON songs(file_hash)
            WHERE file_hash IS NOT NULL;
            """;
        index.ExecuteNonQuery();
    }
}