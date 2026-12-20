using System.Windows;
using MediaStudio.Services;

namespace MediaStudio.Views;

public partial class ShortcutPromptWindow : Window
{
    public ShortcutChoice? Choice { get; private set; }

    public ShortcutPromptWindow() => InitializeComponent();

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        Choice = new ShortcutChoice(DesktopBox.IsChecked == true, StartBox.IsChecked == true);
        DialogResult = true;
    }
}
