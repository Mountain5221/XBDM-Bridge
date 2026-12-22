using System.Windows;

namespace XbdmBridge.App;

/// <summary>Presentation-only selection for existing button-based research navigation.</summary>
public static class NavigationState
{
    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.RegisterAttached("IsSelected", typeof(bool), typeof(NavigationState),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsSelected(DependencyObject element) =>
        (bool)element.GetValue(IsSelectedProperty);

    public static void SetIsSelected(DependencyObject element, bool value) =>
        element.SetValue(IsSelectedProperty, value);
}
