
using System;
using System.IO;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Catchy.Models;

public class Song
{
    private const int CoverDisplayWidth = 256;

    // Identificador no banco SQLite
    public long Id { get; set; }

    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public uint Year { get; set; }
    public uint Track { get; set; }

    // Mantém os bytes originais da capa no banco de dados.
    public byte[]? Cover { get; set; }

    public static Song ReadSong(string caminho)
    {
        using var file = TagLib.File.Create(caminho);

        return new Song
        {
            FilePath = caminho,

            Title = file.Tag.Title
                    ?? Path.GetFileName(caminho),

            Artist = file.Tag.Performers.Length > 0
                ? file.Tag.Performers[0]
                : "Artista desconhecido",

            Album = file.Tag.Album
                    ?? "Álbum desconhecido",

            Genre = file.Tag.Genres.Length > 0
                ? file.Tag.Genres[0]
                : "Gênero desconhecido",

            Year = file.Tag.Year,
            Track = file.Tag.Track,

            Cover = file.Tag.Pictures.Length > 0
                ? file.Tag.Pictures[0].Data.Data
                : null
        };
    }

    private Bitmap? _coverImage;

    public Bitmap CoverImage
    {
        get
        {
            if (_coverImage != null)
                return _coverImage;

            if (Cover != null && Cover.Length > 0)
            {
                using var stream = new MemoryStream(Cover);

                // Decodifica diretamente em tamanho reduzido,
                // mantendo a proporção original da imagem.
                _coverImage = Bitmap.DecodeToWidth(
                    stream,
                    CoverDisplayWidth
                );
            }
            else
            {
                var uri = new Uri("avares://Catchy/Assets/default-cover.png");

                using var stream = AssetLoader.Open(uri);

                _coverImage = Bitmap.DecodeToWidth(
                    stream,
                    CoverDisplayWidth
                );
            }

            return _coverImage;
        }
    }
}
