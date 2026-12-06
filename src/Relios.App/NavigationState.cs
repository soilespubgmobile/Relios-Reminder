using System.Windows;

namespace Relios.App;

// Keep navigation state in the style so pointer, focus and system contrast
// states can all use the same resource palette without local color overrides.
public static class NavigationState
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(NavigationState), new FrameworkPropertyMetadata(false));

    public static void SetIsActive(DependencyObject element, bool value) => element.SetValue(IsActiveProperty, value);
    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);
}
