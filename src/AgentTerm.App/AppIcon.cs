using System;
using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AgentTerm_App;

internal static class AppIcon
{
    internal static string FileName(ElementTheme theme) =>
        theme == ElementTheme.Dark ? "AgentTerm.Dark.ico" : "AgentTerm.ico";

    internal static Uri Uri(ElementTheme theme) => new($"ms-appx:///Assets/{FileName(theme)}");

    internal static void Apply(AppWindow window, ElementTheme theme) =>
        window.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", FileName(theme)));
}
