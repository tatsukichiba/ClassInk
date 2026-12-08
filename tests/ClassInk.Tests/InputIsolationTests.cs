using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunInputIsolationTests()
    {
        Run("normal tests use a separate desktop even when an inline editor requests focus", () =>
        {
            Check(TestDesktop.CurrentName != TestDesktop.OriginalName);
            Check(TestDesktop.CurrentName.StartsWith("ClassInkTests_",StringComparison.Ordinal));
            var window = RecoveryTestWindow();
            try
            {
                var editor = (NoteEditor)window.FindName("Editor"); editor.InsertText(new Point(80,80));
                Find<TextBox>(editor.Surface)!.Text = "操作中のデスクトップと分離"; DrainDispatcher();
                Check(TestDesktop.CurrentName != TestDesktop.OriginalName);
                Equal("操作中のデスクトップと分離",Find<TextBox>(editor.Surface)!.Text); Check(editor.IsEditingText);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("synthetic Escape ignores unrelated held modifiers and restores their state", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var window = Offscreen(new PresentationWindow(vm)); window.Show();
            try
            {
                var editor = window.EditingSurface; editor.SelectAt(new Point(120,220)); Check(editor.BeginImageCrop());
                using var held = new TestKeyboardState(ModifierKeys.Control | ModifierKeys.Shift);
                Equal(ModifierKeys.Control | ModifierKeys.Shift,Keyboard.Modifiers);
                SendKey(window,Key.Escape); Check(window.IsVisible && !editor.IsCroppingImage);
                Equal(ModifierKeys.Control | ModifierKeys.Shift,Keyboard.Modifiers);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("synthetic arrows use requested Shift instead of unrelated Ctrl and Alt", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var window = Offscreen(new PresentationWindow(vm)); window.Show();
            try
            {
                var editor = window.EditingSurface; var text = vm.CurrentPage!.Objects.OfType<ClassInk.Core.TextObject>().Single();
                var x = text.X; editor.SelectObjects([text.Id]);
                using var held = new TestKeyboardState(ModifierKeys.Control | ModifierKeys.Alt);
                SendKey(window,Key.Right,ModifierKeys.Shift); editor.Flush();
                Equal(x+10,vm.CurrentPage.Objects.Single(o => o.Id == text.Id).X);
                Equal(ModifierKeys.Control | ModifierKeys.Alt,Keyboard.Modifiers);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("synthetic key restores thread state even when an event handler throws", () =>
        {
            var window = Offscreen(new Window()); window.Show();
            try
            {
                window.PreviewKeyDown += (_,_) => throw new InvalidOperationException("simulated key handler failure");
                using var held = new TestKeyboardState(ModifierKeys.Shift);
                Throws<InvalidOperationException>(() => SendKey(window,Key.Escape)); Equal(ModifierKeys.Shift,Keyboard.Modifiers);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
    }
}
