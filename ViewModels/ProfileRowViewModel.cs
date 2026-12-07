using System.ComponentModel;
using System.Windows;

namespace ApoProfileSwitcher.ViewModels;

public sealed class ProfileRowViewModel : INotifyPropertyChanged
{
    private string name = string.Empty;
    private string hotkeyLabel = string.Empty;
    private string mappingHint = string.Empty;
    private bool isActive;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get { return name; }
        set
        {
            if (name == value)
            {
                return;
            }
            name = value;
            Raise(nameof(Name));
            Raise(nameof(Tooltip));
        }
    }

    public string HotkeyLabel
    {
        get { return hotkeyLabel; }
        set
        {
            if (hotkeyLabel == value)
            {
                return;
            }
            hotkeyLabel = value;
            Raise(nameof(HotkeyLabel));
        }
    }

    public string MappingHint
    {
        get { return mappingHint; }
        set
        {
            if (mappingHint == value)
            {
                return;
            }
            mappingHint = value;
            Raise(nameof(MappingHint));
            Raise(nameof(MappingHintVisibility));
            Raise(nameof(Tooltip));
        }
    }

    public bool IsActive
    {
        get { return isActive; }
        set
        {
            if (isActive == value)
            {
                return;
            }
            isActive = value;
            Raise(nameof(IsActive));
            Raise(nameof(ActiveVisibility));
        }
    }

    public Visibility ActiveVisibility
    {
        get { return isActive ? Visibility.Visible : Visibility.Collapsed; }
    }

    public Visibility MappingHintVisibility
    {
        get { return string.IsNullOrEmpty(mappingHint) ? Visibility.Collapsed : Visibility.Visible; }
    }

    /// <summary>Full text for the row tooltip, because a compact row trims long names.</summary>
    public string Tooltip
    {
        get { return string.IsNullOrEmpty(mappingHint) ? name : name + " - " + mappingHint; }
    }

    private void Raise(string propertyName)
    {
        PropertyChangedEventHandler? handler = PropertyChanged;
        if (handler != null)
        {
            handler(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
