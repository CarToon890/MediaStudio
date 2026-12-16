using System.Windows.Controls;
using System.Windows.Input;
using MediaStudio.ViewModels;
using MediaStudio.Views;

// v1.2.2: after clicking "-1 s" the button kept focus and Space clicked it again instead of play/pause.
public static class TrimmerShortcutRegression
{
    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var nudge = new Wpf.Ui.Controls.Button();
                Check(TrimmerShortcuts.Handles(Key.Space, ModifierKeys.None, nudge), "Space on a focused button must play/pause");
                Check(TrimmerShortcuts.Handles(Key.Space, ModifierKeys.None, new Button()), "Space on a focused standard button must play/pause");
                Check(TrimmerShortcuts.Handles(Key.OemOpenBrackets, ModifierKeys.None, nudge), "[ works while a button has focus");
                Check(TrimmerShortcuts.Handles(Key.Space, ModifierKeys.None, null), "Space with nothing focused must play/pause");
                Check(!TrimmerShortcuts.Handles(Key.Space, ModifierKeys.None, new TextBox()), "Space in a time box types a space");
                Check(!TrimmerShortcuts.Handles(Key.Space, ModifierKeys.Control, nudge), "Modified Space is left alone");
                Check(!TrimmerShortcuts.Handles(Key.Enter, ModifierKeys.None, nudge), "Enter still activates the focused button");
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;

        Check(TrimmerViewModel.DescribeTrimResult(10, 10.02, "x").Contains("00:00:10.0") && !TrimmerViewModel.DescribeTrimResult(10, 10.02, "").Contains("ไม่ตรง"),
            "Matching length is reported as done with its length");
        Check(TrimmerViewModel.DescribeTrimResult(10, 15.07, "").Contains("ไม่ตรง"), "A longer result must say it does not match the selection");
        Console.WriteLine("PASS: trimmer Space shortcut and result length message");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
