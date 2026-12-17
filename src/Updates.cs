using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Sweep;

public sealed class UpdateRow : Notify
{
    public required string Name { get; init; }
    public required string Id { get; init; }
    public required string Current { get; init; }
    public required string Available { get; init; }
    public required string Source { get; init; }
    public string Versions => $"{Current}  →  {Available}";
    public string Detail => string.IsNullOrEmpty(Source) ? Id : $"{Id}  ({Source})";

    bool isChecked; public bool IsChecked { get => isChecked; set => Set(ref isChecked, value); }
    bool done; public bool Done { get => done; set { if (Set(ref done, value)) Raise(nameof(CanTick)); } }
    public bool CanTick => !done;
    string? status; public string? Status { get => status; set { if (Set(ref status, value)) Raise(nameof(StatusVisibility)); } }
    public System.Windows.Visibility StatusVisibility => string.IsNullOrEmpty(status) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    Brush? statusBrush; public Brush? StatusBrush { get => statusBrush; set => Set(ref statusBrush, value); }
}

/// <summary>Talks to winget (built into Windows 11). Runs it with no window.</summary>
public static partial class Winget
{
    public static async Task<(List<UpdateRow> rows, string? error)> ListAsync()
    {
        try
        {
            var (code, text) = await RunAsync("upgrade --accept-source-agreements --disable-interactivity");
            var rows = Parse(text);
            if (rows.Count == 0 && code != 0 && !text.Contains("No installed package", StringComparison.OrdinalIgnoreCase))
                return (rows, "winget could not check for updates: " + LastLine(text));
            return (rows, null);
        }
        catch (Win32Exception)
        {
            return ([], "winget is not available. Install \"App Installer\" from the Microsoft Store to use this tab.");
        }
    }

    public static async Task<(int code, string message)> UpgradeAsync(UpdateRow u)
    {
        var src = string.IsNullOrWhiteSpace(u.Source) ? "" : $" --source \"{u.Source}\"";
        var (code, text) = await RunAsync($"upgrade --id \"{u.Id}\" --exact{src} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity");
        return code == 0 ? (0, "") : (code, $"Failed: {LastLine(text)} (code 0x{code:X8})");
    }

    static async Task<(int code, string text)> RunAsync(string args)
    {
        string exe = "winget.exe";
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        if (File.Exists(alias)) exe = alias;
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await o + await e);
    }

    static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => { var i = l.TrimEnd('\r').LastIndexOf('\r'); var s = l.TrimEnd('\r'); return i >= 0 ? s[(i + 1)..] : s; });

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    /// <summary>Parses winget's text table(s): header line, dashed line, then rows in fixed columns.</summary>
    public static List<UpdateRow> Parse(string text)
    {
        var lines = Lines(text).ToList();
        var rows = new List<UpdateRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            if (!lines[i + 1].TrimStart().StartsWith("---")) continue;
            var header = lines[i];
            var words = Word().Matches(header).ToList();
            var cols = words.GroupBy(m => m.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Index, StringComparer.OrdinalIgnoreCase);
            int idC, verC, avC, srcC;
            if (cols.TryGetValue("Id", out idC) && cols.TryGetValue("Version", out verC) && cols.TryGetValue("Available", out avC))
                srcC = cols.TryGetValue("Source", out var s) ? s : -1;
            else if (words.Count is 4 or 5)
            {
                // Windows in another language: the headers are translated but the column order is the same.
                idC = words[1].Index; verC = words[2].Index; avC = words[3].Index; srcC = words.Count == 5 ? words[4].Index : -1;
            }
            else continue;
            for (int j = i + 2; j < lines.Count; j++)
            {
                var l = lines[j];
                if (l.Length <= avC || string.IsNullOrWhiteSpace(l[..Math.Min(l.Length, idC)])) break;
                string Cut(int from, int to) => from >= l.Length ? "" : l[from..Math.Min(l.Length, to < 0 ? l.Length : to)].Trim();
                var row = new UpdateRow
                {
                    Name = Cut(0, idC), Id = Cut(idC, verC), Current = Cut(verC, avC),
                    Available = Cut(avC, srcC), Source = srcC < 0 ? "" : Cut(srcC, -1),
                };
                if (row.Id.Length == 0 || row.Available.Length == 0 || row.Id.EndsWith('…') || !seen.Add(row.Id)) continue;
                rows.Add(row);
            }
        }
        return rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string LastLine(string text) =>
        Lines(text).Select(l => l.Trim()).LastOrDefault(l => l.Any(char.IsLetter) && !l.Contains('█') && !l.Contains('▒')) ?? "no details";
}
