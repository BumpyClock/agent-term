using Windows.UI.ViewManagement;

namespace AgentTerm_App;

internal interface IMotionPreferences
{
    bool AnimationsEnabled { get; }
    bool HighContrast { get; }
    bool MotionAllowed => AnimationsEnabled && !HighContrast;
    event Action? Changed;
}

internal sealed class SystemMotionPreferences : IMotionPreferences
{
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private Action? _changed;
    public bool AnimationsEnabled => _settings.AnimationsEnabled;
    public bool HighContrast => _accessibility.HighContrast;
    public event Action? Changed
    {
        add
        {
            if (_changed is null)
            {
                _settings.AnimationsEnabledChanged += SettingsChanged;
                // ColorValuesChanged supports unpackaged hosts where HighContrastChanged throws.
                _settings.ColorValuesChanged += SettingsChanged;
            }
            _changed += value;
        }
        remove
        {
            _changed -= value;
            if (_changed is null)
            {
                _settings.AnimationsEnabledChanged -= SettingsChanged;
                _settings.ColorValuesChanged -= SettingsChanged;
            }
        }
    }
    private void SettingsChanged(UISettings sender, object args) => _changed?.Invoke();
}
