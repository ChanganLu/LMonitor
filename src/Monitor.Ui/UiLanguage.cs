using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using LMonitor.Core.Localization;

namespace LMonitor.Ui;

/// <summary>
/// Applies the current language to controls that were authored with Chinese literals in XAML
/// or created in code. Rebuilding the data views after a switch catches newly generated text.
/// </summary>
public static class UiLanguage
{
    public static void Apply(DependencyObject root)
    {
        if (root == null) return;
        Visit(root);
    }

    private static void Visit(DependencyObject node)
    {
        switch (node)
        {
            case Window window:
                SetText(window.Title, t => window.Title = t);
                break;
            case MenuItem menuItem:
                SetText(menuItem.Header as string, t => menuItem.Header = t);
                break;
            case HeaderedContentControl headered:
                SetText(headered.Header as string, t => headered.Header = t);
                break;
            case ContentControl content:
                SetText(content.Content as string, t => content.Content = t);
                break;
            case TextBlock text:
                SetText(text.Text, t => text.Text = t);
                break;
            case Run run:
                SetText(run.Text, t => run.Text = t);
                break;
        }

        if (node is FrameworkElement element && element.ToolTip is string toolTip)
        {
            element.ToolTip = LanguageManager.TranslateToCurrent(toolTip);
        }

        // The logical tree includes the content of every TabItem, even tabs that have never
        // been selected and therefore have no visual children yet.
        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependencyObject) Visit(dependencyObject);
        }
    }

    private static void SetText(string? text, Action<string> set)
    {
        if (string.IsNullOrEmpty(text)) return;
        var translated = LanguageManager.TranslateToCurrent(text);
        if (!string.Equals(translated, text, StringComparison.Ordinal)) set(translated);
    }
}
