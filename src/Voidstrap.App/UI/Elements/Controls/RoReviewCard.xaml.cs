using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

public partial class RoReviewCard : UserControl
{
    public static readonly DependencyProperty MaxContentHeightProperty = DependencyProperty.Register(
        nameof(MaxContentHeight),
        typeof(double),
        typeof(RoReviewCard),
        new PropertyMetadata(double.PositiveInfinity)
    );

    private RoReviewEntry? _editRequested;

    static RoReviewCard()
    {
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler(OnWindowPreviewKeyDown));
    }

    public RoReviewCard()
    {
        InitializeComponent();
    }

    public double MaxContentHeight
    {
        get => (double)GetValue(MaxContentHeightProperty);
        set => SetValue(MaxContentHeightProperty, value);
    }

    private static void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        DependencyObject? element = Keyboard.FocusedElement as DependencyObject;
        while (element is not null and not RoReviewCard)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        if (element is not RoReviewCard { DataContext: RoReviewEntry { IsActive: true } review })
            return;
        e.Handled = true;
        if (review.CancelCommand.CanExecute(null))
            review.CancelCommand.Execute(null);
    }

    private void EditButton_Click(object sender, RoutedEventArgs e) => _editRequested = DataContext as RoReviewEntry;

    private void SaveButton_Click(object sender, RoutedEventArgs e) => EditBox.Focus();

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, KeepButton.Focus);
    }

    private void FocusEditor()
    {
        EditBox.Focus();
        EditBox.CaretIndex = EditBox.Text.Length;
    }

    private void Editor_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is RoReviewEntry { IsEditing: true } review && review == _editRequested)
        {
            _editRequested = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusEditor);
        }
        else if (e.NewValue is false && IsKeyboardFocusWithin)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, EditButton.Focus);
    }

    private void EditBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || DataContext is not RoReviewEntry review)
            return;
        e.Handled = true;
        if (review.SaveCommand.CanExecute(null))
            review.SaveCommand.Execute(null);
    }
}
