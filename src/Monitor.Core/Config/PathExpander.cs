using System.Text.RegularExpressions;

namespace LMonitor.Core.Config;

public static class PathExpander
{
    public static string Expand(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var p = path.Trim().Trim('"');
        if (p == "~") return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (p.StartsWith("~/") || p.StartsWith("~\\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            p = Path.Combine(home, p[2..]);
        }
        p = Environment.ExpandEnvironmentVariables(p);
        // 兼容 ${HOME} / $HOME（Linux 远端路径也会经过这里，仅在本地含义下展开）
        var home2 = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        p = Regex.Replace(p, @"\$\{HOME\}|\$HOME", _ => home2.Replace("$", "$$"));
        return p;
    }

    public static string Combine(string dir, string name) =>
        dir.EndsWith('/') || dir.EndsWith('\\') || dir.Length == 0 ? dir + name : dir + "/" + name;
}
