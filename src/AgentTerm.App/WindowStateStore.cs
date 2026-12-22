using System.Text.Json;

namespace AgentTerm_App;

/// <summary>
/// The main window's restore bounds. Position is in physical pixels; size is in DIPs so it looks the same at any scale.
/// <paramref name="Scale"/> is the scale of the screen it was saved on.
/// </summary>
internal sealed record SavedWindow(int X, int Y, double Width, double Height, double Scale, bool Maximized);

/// <summary>State the app remembers by itself, kept apart from the settings the user chooses.</summary>
internal sealed class WindowStateStore(string path)
{
    private sealed record State(int Version, SavedWindow? MainWindow);

    private const int CurrentVersion = 1;
    // Far beyond any desktop, and small enough that pixel arithmetic cannot overflow.
    private const int MaximumCoordinate = 100_000;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentTerm", "state.json");

    /// <summary>Returns null when there is no usable state, so the window opens with its defaults.</summary>
    public SavedWindow? Load()
    {
        try
        {
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            return state is { Version: CurrentVersion, MainWindow: { } window } && IsValid(window) ? window : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Losing window state is harmless, so a failed write is dropped and the next change tries again.</summary>
    public void Save(SavedWindow window)
    {
        // Another copy can save at the same moment, so each save stages its own file.
        var temporaryPath = path + Guid.NewGuid().ToString("B") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new State(CurrentVersion, window)));
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsValid(SavedWindow window) =>
        window is
        {
            X: > -MaximumCoordinate and < MaximumCoordinate,
            Y: > -MaximumCoordinate and < MaximumCoordinate,
            Width: > 0 and < MaximumCoordinate,
            Height: > 0 and < MaximumCoordinate,
            Scale: >= 0.5 and <= 10
        };
}
