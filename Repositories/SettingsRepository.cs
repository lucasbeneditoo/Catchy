using System;
using System.Collections.Generic;
using System.Globalization;
using Catchy.Models;
using Catchy.Services;
using Microsoft.Data.Sqlite;

namespace Catchy.Repositories;

public class SettingsRepository
{
    public AppSettings GetSettings()
    {
        using var connection = Database.OpenConnection();

        var settings = new AppSettings
        {
            Volume = ReadInt(connection, "Volume", 50),
            IsMuted = ReadBool(connection, "IsMuted", false),
            IsShuffleEnabled = ReadBool(connection, "IsShuffleEnabled", false),
            RepeatMode = ReadString(connection, "RepeatMode", "Off"),
            LastSongId = ReadNullableLong(connection, "LastSongId"),
            LastPlaylistId = ReadNullableLong(connection, "LastPlaylistId"),
            LastPositionMilliseconds = ReadLong(
                connection,
                "LastPositionMilliseconds",
                0
            )
        };

        settings.Volume = Math.Clamp(settings.Volume, 0, 100);
        settings.LastPositionMilliseconds = Math.Max(
            0,
            settings.LastPositionMilliseconds
        );

        if (!Enum.TryParse<RepeatMode>(settings.RepeatMode, true, out var repeat) ||
            !Enum.IsDefined(typeof(RepeatMode), repeat))
        {
            repeat = RepeatMode.Off;
        }

        settings.RepeatMode = repeat.ToString();
        return settings;
    }

    public void SaveSettings(AppSettings settings)
    {
        using var connection = Database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        var values = new Dictionary<string, string>
        {
            ["Volume"] = Math.Clamp(settings.Volume, 0, 100)
                .ToString(CultureInfo.InvariantCulture),
            ["IsMuted"] = settings.IsMuted.ToString(),
            ["IsShuffleEnabled"] = settings.IsShuffleEnabled.ToString(),
            ["RepeatMode"] = settings.RepeatMode,
            ["LastSongId"] = settings.LastSongId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["LastPlaylistId"] = settings.LastPlaylistId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["LastPositionMilliseconds"] = Math.Max(
                0,
                settings.LastPositionMilliseconds
            ).ToString(CultureInfo.InvariantCulture)
        };

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO settings ("key", "value")
            VALUES ($key, $value)
            ON CONFLICT("key") DO UPDATE SET
                "value" = excluded."value";
            """;

        foreach (var item in values)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$key", item.Key);
            command.Parameters.AddWithValue("$value", item.Value);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static string ReadString(
        SqliteConnection connection,
        string key,
        string defaultValue)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT "value"
            FROM settings
            WHERE "key" = $key;
            """;
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar()?.ToString() ?? defaultValue;
    }

    private static int ReadInt(
        SqliteConnection connection,
        string key,
        int defaultValue)
    {
        string value = ReadString(
            connection,
            key,
            defaultValue.ToString(CultureInfo.InvariantCulture)
        );

        return int.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int result
        ) ? result : defaultValue;
    }

    private static long ReadLong(
        SqliteConnection connection,
        string key,
        long defaultValue)
    {
        string value = ReadString(
            connection,
            key,
            defaultValue.ToString(CultureInfo.InvariantCulture)
        );

        return long.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out long result
        ) ? result : defaultValue;
    }

    private static long? ReadNullableLong(
        SqliteConnection connection,
        string key)
    {
        string value = ReadString(connection, key, string.Empty);

        return long.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out long result
        ) ? result : null;
    }

    private static bool ReadBool(
        SqliteConnection connection,
        string key,
        bool defaultValue)
    {
        string value = ReadString(connection, key, defaultValue.ToString());
        return bool.TryParse(value, out bool result) ? result : defaultValue;
    }
}
