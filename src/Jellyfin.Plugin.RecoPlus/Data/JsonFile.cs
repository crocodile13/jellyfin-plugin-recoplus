using System.IO;
using System.Text.Json;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>
/// Lecture et écriture des fichiers JSON du plugin, au même endroit pour tous : écriture atomique (fichier temporaire puis
/// renommage, jamais un fichier à moitié écrit) et lecture bornée en taille (un fichier démesuré ou modifié à la main
/// n'épuise pas la mémoire). Les verrous restent à l'appelant, qui sait ce qu'il protège.
/// </summary>
internal static class JsonFile
{
    /// <summary>Écrit <paramref name="json"/> dans <paramref name="path"/> d'un seul coup (dossier créé au besoin).</summary>
    public static void Write(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", json);
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>Sérialise <paramref name="value"/> puis l'écrit comme <see cref="Write(string, string)"/>.</summary>
    public static void Write<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value));

    /// <summary>
    /// Contenu d'un fichier JSON, ou défaut s'il manque, est vide ou dépasse <paramref name="maxBytes"/>. Les erreurs de
    /// lecture et de format remontent à l'appelant, qui dit dans son journal ce qui était illisible.
    /// </summary>
    public static T? Read<T>(string path, long maxBytes) => ReadText(path, maxBytes) is { } text ? JsonSerializer.Deserialize<T>(text) : default;

    /// <summary>Texte d'un fichier, ou null s'il manque, est vide ou dépasse <paramref name="maxBytes"/>.</summary>
    public static string? ReadText(string path, long maxBytes)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length > 0 && fi.Length < maxBytes ? File.ReadAllText(path) : null;
    }
}
