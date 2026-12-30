using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using RecoPlus.Engine;

namespace Jellyfin.Plugin.RecoPlus.Configuration;

/// <summary>
/// The settings file (XML, written by Jellyfin), checked before Jellyfin reads it: one it cannot read is replaced at once by
/// the default settings, without a word. A forbidden character (typed or pasted into a title, written by .NET but refused
/// when read back) is removed; a file that still cannot be read is set aside, for the administrator to put back.
/// </summary>
internal static partial class StoredSettings
{
    /// <summary>What the check found.</summary>
    public enum State
    {
        /// <summary>Readable, or no file yet.</summary>
        Fine,

        /// <summary>Readable again, without its forbidden characters.</summary>
        Cleaned,

        /// <summary>Unreadable: set aside as <c>.unreadable</c>, Jellyfin starts from the default settings.</summary>
        SetAside,
    }

    /// <summary>Checks the file at <paramref name="path"/>; <paramref name="read"/> reads it as Jellyfin does and throws when it cannot.</summary>
    public static State Check(string path, Action<string> read)
    {
        if (!File.Exists(path) || Reads(path, read))
        {
            return State.Fine;
        }

        try
        {
            var text = File.ReadAllText(path);
            var clean = Clean(text);
            if (clean != text)
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, clean, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (Reads(tmp, read))
                {
                    File.Move(tmp, path, true);
                    return State.Cleaned;
                }

                File.Delete(tmp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // refused by the system: set aside below if it lets us
        }

        try
        {
            File.Move(path, path + ".unreadable", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // it stays in place: Jellyfin meets the same refusal when it writes over it
        }

        return State.SetAside;
    }

    /// <summary>The text without the characters XML 1.0 forbids, written as they are or as a reference (<c>&amp;#xB;</c>).</summary>
    internal static string Clean(string xml)
    {
        var text = Reference().Replace(xml, m => Allowed(m.Groups[1].Success
            ? Convert.ToInt32(m.Groups[1].Value, 16)
            : int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) ? m.Value : string.Empty);
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
            {
                sb.Append(text[i]).Append(text[++i]);
            }
            else if (XmlConvert.IsXmlChar(text[i]))
            {
                sb.Append(text[i]);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Numbers that are none (<c>NaN</c>, <c>INF</c>: valid in the file, refused in JSON, so the settings page could no
    /// longer read anything) back to their default, in the settings and in what they hold.
    /// </summary>
    /// <returns>Something was repaired.</returns>
    public static bool RepairNumbers(object settings)
    {
        bool repaired = false;
        object? defaults = null;
        foreach (var p in settings.GetType().GetProperties().Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0))
        {
            switch (p.GetValue(settings))
            {
                case double d when !double.IsFinite(d):
                    p.SetValue(settings, p.GetValue(defaults ??= Activator.CreateInstance(settings.GetType())!));
                    repaired = true;
                    break;
                case double[] a when a.Any(x => !double.IsFinite(x)):
                    p.SetValue(settings, null);
                    repaired = true;
                    break;
                case List<double> l:
                    repaired |= l.RemoveAll(x => !double.IsFinite(x)) > 0;
                    break;
                case IEnumerable<object> items:
                    repaired = items.Where(Ours).Aggregate(repaired, (r, x) => RepairNumbers(x) || r);
                    break;
                case { } x when Ours(x):
                    repaired |= RepairNumbers(x);
                    break;
            }
        }

        return repaired;
    }

    private static bool Ours(object? x) => x is not null && x.GetType() is { IsClass: true } t && (t.Assembly == typeof(StoredSettings).Assembly || t.Assembly == typeof(EngineSettings).Assembly);

    private static bool Allowed(int c) => c is 0x9 or 0xA or 0xD or (>= 0x20 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF);

    private static bool Reads(string path, Action<string> read)
    {
        try
        {
            read(path);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex("&#(?:x([0-9A-Fa-f]{1,6})|([0-9]{1,7}));", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();
}
