using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.RecoPlus.Data;

/// <summary>An entry of Jellyfin's log.</summary>
public sealed record LogEntry(string Time, string Level, string Category, string Message);

/// <summary>Piece of log read from a cursor, and the next cursor.</summary>
public sealed record LogChunk(string Cursor, List<LogEntry> Entries, string File);

/// <summary>
/// Following Jellyfin's log (Log tab, developer mode): reads the end of the day's log file from a cursor
/// (« file|position »), keeps Reco+'s entries (or all), masks what looks like a secret. Nothing is written; the cursor's
/// file name is never used as a path.
/// </summary>
public static partial class LogTail
{
    /// <summary>On the first call, this much of the file is read back.</summary>
    public const int StartBack = 256 * 1024;

    /// <summary>Read at most per call.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Most entries returned per call (the most recent).</summary>
    public const int MaxEntries = 500;

    private const int MaxMessage = 8000;

    // the message is read whole (linear: one unbounded run, anchored); a timeout too, as for every outside text
    [GeneratedRegex(@"^\[(?<t>[^\]]{1,40})\] \[(?<l>[A-Z]{3})\] \[\d{1,9}\] (?<c>[^:\s]{1,200}): ?(?<m>.*)$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Line();

    // the head of an entry, or a failed match (a line too slow to read is a continuation)
    private static Match HeadOf(string line)
    {
        try
        {
            return Line().Match(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return Match.Empty;
        }
    }

    // atomic groups (?>…): the spaces read are never given back, so no backtracking, even on a long run of spaces after
    // « token » (a crafted log line); a timeout too, just in case
    [GeneratedRegex(@"(?i)(api[_-]?key|x-api-key|x-emby-token|x-mediabrowser-token|access[_-]?token|apitoken|token|password|authorization|bearer)((?>[ \t]*)[""']?(?>[ \t]*)[:=](?>[ \t]*)[""']?|(?>[ \t]+))((?:bearer|basic|mediabrowser)(?>[ \t]+))?([^\s""'&,;}]+)", RegexOptions.CultureInvariant, 250)]
    private static partial Regex Secret();

    /// <summary>Masks the values that follow a secret's name (API key, token, password…); timeout exceeded: everything is masked.</summary>
    public static string Redact(string s)
    {
        try
        {
            return Secret().Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + "***");
        }
        catch (RegexMatchTimeoutException)
        {
            return "***";
        }
    }

    /// <summary>Reco+ entry (the plugin's category, or a message that names it).</summary>
    public static bool IsReco(LogEntry e)
        => e.Category.StartsWith("Jellyfin.Plugin.RecoPlus", StringComparison.Ordinal) || e.Message.Contains("Reco+", StringComparison.Ordinal);

    /// <summary>
    /// Splits lines into entries: a line « [time] [LVL] [thread] Category: message » opens an entry, the following lines
    /// (exception stack) are added to it. Lines before the first entry are ignored.
    /// </summary>
    public static List<LogEntry> Parse(IEnumerable<string> lines, bool all)
    {
        var res = new List<LogEntry>();
        StringBuilder? msg = null;
        (string T, string L, string C)? head = null;
        bool keep = false;

        void Close()
        {
            if (head is { } h && msg is not null)
            {
                // filtered first, masked next: only the entries returned go through masking
                var e = new LogEntry(h.T, h.L, h.C, msg.ToString());
                if (keep || all || IsReco(e))
                {
                    res.Add(e with { Message = Redact(e.Message) });
                }
            }

            (head, msg, keep) = (null, null, false);
        }

        foreach (var line in lines.Select(l => l.TrimEnd('\r')))
        {
            var m = HeadOf(line);
            if (m.Success)
            {
                Close();
                head = (m.Groups["t"].Value, m.Groups["l"].Value, m.Groups["c"].Value);
                var first = m.Groups["m"].Value;
                msg = new StringBuilder(first.Length > MaxMessage ? first[..MaxMessage] : first);
                keep = head.Value.C.StartsWith("Jellyfin.Plugin.RecoPlus", StringComparison.Ordinal);
            }
            else if (msg is not null && line.Length > 0 && msg.Length < MaxMessage)
            {
                msg.Append('\n').Append(line.Length > MaxMessage ? line[..MaxMessage] : line);
                keep |= line.Contains("RecoPlus", StringComparison.Ordinal);
            }
        }

        Close();
        return res;
    }

    /// <summary>
    /// Reads the entries written since the cursor in the server's most recent log file (<c>log_*.log</c>; the folder also
    /// holds one per transcoding, often newer). Without a cursor: the end of the
    /// file. File changed (new day): from its start.
    /// </summary>
    public static LogChunk Read(string dir, string? cursor, bool all)
    {
        var file = Directory.Exists(dir)
            ? new DirectoryInfo(dir).EnumerateFiles("*.log").OrderByDescending(f => f.Name.StartsWith("log_", StringComparison.Ordinal)).ThenByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (file is null)
        {
            return new LogChunk(string.Empty, new List<LogEntry>(), string.Empty);
        }

        string? curFile = null;
        long curPos = -1;
        if (!string.IsNullOrEmpty(cursor) && cursor.LastIndexOf('|') is int bar and > 0
            && long.TryParse(cursor.AsSpan(bar + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p))
        {
            (curFile, curPos) = (cursor[..bar], p);
        }

        long len = file.Length;
        long start;
        bool partial;
        if (curFile == file.Name && curPos >= 0 && curPos <= len)
        {
            (start, partial) = (curPos, false);
        }
        else if (curFile is not null && curFile != file.Name)
        {
            (start, partial) = (0, false);                         // new file since the last call
        }
        else
        {
            start = Math.Max(0, len - StartBack);                   // first call (or file shortened): the end
            partial = start > 0;
        }

        int want = (int)Math.Min(MaxBytes, len - start);
        if (want <= 0)
        {
            return new LogChunk(file.Name + "|" + start, new List<LogEntry>(), file.Name);
        }

        var buf = new byte[want];
        int got = 0;
        using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            fs.Seek(start, SeekOrigin.Begin);
            while (got < want)
            {
                int n = fs.Read(buf, got, want - got);
                if (n <= 0)
                {
                    break;
                }

                got += n;
            }
        }

        int last = Array.LastIndexOf(buf, (byte)'\n', Math.Max(0, got - 1));
        if (got == 0 || last < 0)
        {
            return new LogChunk(file.Name + "|" + start, new List<LogEntry>(), file.Name);   // no complete line yet
        }

        var lines = Encoding.UTF8.GetString(buf, 0, last + 1).Split('\n');
        var entries = Parse(partial ? lines.Skip(1) : lines, all);
        if (entries.Count > MaxEntries)
        {
            entries = entries.GetRange(entries.Count - MaxEntries, MaxEntries);
        }

        return new LogChunk(file.Name + "|" + (start + last + 1), entries, file.Name);
    }
}
