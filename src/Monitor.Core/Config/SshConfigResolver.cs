using System.Text.RegularExpressions;

namespace LMonitor.Core.Config;

/// <summary>极简 ~/.ssh/config 读取器：用于 host 写成别名时解析 HostName/User/Port/IdentityFile。</summary>
public static class SshConfigResolver
{
    public sealed record Entry(string Alias, string HostName, string? User, int? Port, string? IdentityFile);

    private static string SshConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");

    public static Entry? Resolve(string alias)
    {
        try
        {
            if (!File.Exists(SshConfigPath)) return null;
            var lines = File.ReadAllLines(SshConfigPath);
            var blocks = new List<(List<string> patterns, Dictionary<string, string> values)>();
            Dictionary<string, string>? current = null;
            var patterns = new List<string>();

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var idx = line.IndexOfAny(new[] { ' ', '\t', '=' });
                if (idx < 0) continue;
                var key = line[..idx].Trim().ToLowerInvariant();
                var value = line[(idx + 1)..].Trim();
                if (key == "host")
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    patterns = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                    blocks.Add((patterns, current));
                }
                else if (current != null)
                {
                    current[key] = value;
                }
            }

            foreach (var b in blocks)
            {
                if (b.patterns.Any(p => p == alias || (p.Contains('*') && GlobMatch(p, alias))))
                {
                    var v = b.values;
                    if (!v.TryGetValue("hostname", out var hostName) || string.IsNullOrWhiteSpace(hostName)) continue;
                    int? port = v.TryGetValue("port", out var ps) && int.TryParse(ps, out var pv) ? pv : null;
                    var idFile = v.TryGetValue("identityfile", out var idf) ? PathExpander.Expand(idf) : null;
                    var user = v.TryGetValue("user", out var u) && !string.IsNullOrWhiteSpace(u) ? u : null;
                    return new Entry(alias, hostName, user, port, idFile);
                }
            }
        }
        catch
        {
            // 解析失败时按普通主机名处理
        }
        return null;
    }

    public static string? FirstExistingKey()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var name in new[] { "id_ed25519", "id_rsa", "id_ecdsa" })
        {
            var p = Path.Combine(home, ".ssh", name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static bool GlobMatch(string pattern, string text)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase);
    }
}
